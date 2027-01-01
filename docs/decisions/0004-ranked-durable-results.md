# ADR-0004: Durable ranked results on wire version 3

- **Status** Accepted
- **Date** 2026-12-21

## Context

[ADR-0003](0003-ranked-server-dotnet-round-channel.md) established the WSS lobby and UDP round channel. A v2 server could acknowledge a score held only in memory. A player could see an official result and lose it on restart. The game needs a clear signal that the host can preserve a result and show it again at sign-in.

## Decision

Require ranked wire version **3** on the existing `/ranked/v1` endpoint. Reject any other version with `versionMismatch` before ticket verification. The game sends v3 and stops on a mismatch. It never retries with v2.

The Kestrel host owns SQLite. It takes an exclusive maintenance lock, initializes the configured database before admission and keeps the lock through shutdown. A bounded writer commits each completed or aborted round and its replay together. Both round transports use this writer. Only a confirmed commit permits `roundEnded`. The result includes the best and rank decision from that transaction.

Sign-in returns the player's current best and global rank in `welcome.best`. The host checks that the connection and its verified Steam session are still current immediately before committing first-seen data. An earlier loss rolls back that transaction. A later loss can still prevent a welcome. Only a current verification can take the player's registration, so an abandoned replacement leaves the incumbent connected.

Top and Friends queries use paged WSS replies even after a channel binds. The game assembles a complete reply before replacing its standings. SQLite and local maintenance commands remain on the server.

## Integration of the parallel storage work

The storage work in [#21](https://github.com/Koh-Henry/PrecisionArena/pull/21) and [#22](https://github.com/Koh-Henry/PrecisionArena/pull/22) used the same version numbers for different formats. Keep the existing Godot contract. Friends requests carry `part` and `last`, each reply carries at most 20 entries, and every page comes from one snapshot. The separate offset-based prototype cannot exchange leaderboard messages with this client. Deploy the matching binaries together.

Keep the playtest database schema and board pins. The server refuses the separate prototype's application ID. Keep any prototype database separate. Each board read seeks the first eligible round per player using the existing ordered index, then ranks those winners. This avoids ranking every historical attempt and keeps invalidation, undo and erasure consistent without maintaining a second copy of each best.

Limit new starts per Steam ID and reserve disk space for active rounds. Refresh blocks outside the connection lock. A blocked player can finish a running round and receives no rank. After refresh, the next start is refused. Limit concurrent board reads to two per host to keep socket processing responsive.

Keep erasure offline under the maintenance lock. A confirmed erasure removes the block too. A new sign-in can create fresh history, so always preview again before repeating an erasure. Stage backups in a private file and publish the final name only after verification.

## Consequences

- Deploy matching game and server builds. A v3 game refuses a v2 host, and a v3 host refuses a v2 game. Earlier in-memory results have no durable history to migrate.
- Confirmation adds the save time. A definite failure yields `saveFailed`. An uncertain commit yields `saveUnconfirmed`. A lost acknowledgement can also leave the game uncertain. Never retry an uncertain insert or invent an award.
- If an orderly DTLS close arrives first, the game stops sending immediately and gives WSS up to two seconds to deliver the closing error. Play never switches back to WSS after binding.
- Keep the live database outside the publish tree. Follow the [operator guide](../ranked-admin.md) for verification, backup, restore and erasure.
- Practice, Chaos v1 scoring, board identity, timing and round transport are unchanged. This decision used record format 2. [ADR-0005](0005-ranked-receipt-and-replay.md) updates the stored timing evidence. Audit retains the protocol claims recorded with each replay.

See the [ranked storage and leaderboard design](../superpowers/specs/2026-12-21-ranked-storage-and-board-design.md) for ranking, paging and failure rules.
