# Ranked results, leaderboard and local administration

Phase 2 · Plan 3 · 2026-12-21 · Draft for owner review

Build from the merged Steam sign-in work at `12afaec`. Read this with the [ranked foundation](2026-11-27-ranked-foundation-design.md), [round channel](2026-11-29-ranked-round-channel-design.md), [Steam sign-in](2026-12-11-ranked-steam-login-and-hardening-design.md) and [ADR-0003](../../decisions/0003-ranked-server-dotnet-round-channel.md). This spec refines the foundation's storage and leaderboard sections. The [Godot design](2026-12-21-ranked-godot-design.md) consumes this contract.

## Outcome and decisions

Players should be able to quit, come back after a server restart and see the same best and rank, unless the standings changed. The owner should be able to reproduce a result, correct the board and back up the database from the server machine.

The owner chose leaderboard and admin tools plus Ranked in Godot first, including the persistence they need. The owner also chose **confirmation after saving** and will play the live ranked rounds at the end. The approved foundation already fixes SQLite, Chaos v1, the tie order, Top 100, Friends and local admin commands. The implementation choices and numerical bounds below are proposals for review.

### Approaches

- **Save before showing the official result, selected.** One transaction stores the result and replay. The player sees a short wait and gets one authoritative answer. Where the answer cannot be confirmed, the UI says so.
- **Show a provisional score and follow it with confirmation.** Gives earlier feedback, but requires a second state and can show a score that never reaches the board. The owner preferred the first approach.
- **Run the transaction directly inside the current save call.** Simple, but `PlayerConnection.AfterRoundCallLocked` can run on the one scheduler thread for all players. A disk stall would affect unrelated targets and pings. Use a bounded single writer and asynchronous completion instead.

### Scope and invariants

- The Kestrel host owns SQLite, local commands and asynchronous work. Keep `PrecisionArena.Ranked` engine-free, use its existing board identity, record serializer and audit, and keep database dependencies out of shared code and the game. Use the pinned .NET 10 SDK and locked restores.
- A successful completion must correspond to one durable round and one matching replay. No client-submitted result, replay, rank, player name, score override or admin message. The signed-in identity alone selects the player. Both transports count equally.
- Keep every completed and aborted round, including countdown, disconnect, replacement, shutdown and Steam withdrawal aborts, subject to confirmed storage failures or an abrupt process loss before commit. No partial rows, fabricated result, automatic award on failure or silent fallback to RAM.
- One current board, no seasons, no separate friends ranking, no changes to simulation, scoring, compensation, golden replays or practice. Cloud setup, public hosting, threat-model completion and live tester acceptance stay separate.

## Durable data

Use one local SQLite file through `Microsoft.Data.Sqlite`. Pin the exact .NET 10-compatible package and lock its native dependencies at implementation. Use WAL, foreign keys on each connection, full commit durability, parameterized statements and a bounded busy timeout. The server and local commands take the same explicit absolute `Ranked:DatabasePath` (`Ranked__DatabasePath` in the environment). The development example points under ignored `artifacts/`. Keep the live database outside a replaceable publish directory. Log a clear startup error if the path is missing or the database cannot be initialized. Only normal server startup may create the file or migrate a recognized schema, in a transaction, before accepting players. Refuse unknown or newer schemas. Never create a fresh empty file for a mistyped admin path.

| Data | Contract |
|---|---|
| Players | Canonical, positive decimal Steam ID stored as text, supporting the full unsigned 64-bit range. Record first successful sign-in in UTC. Keep a blocked flag and optional private reason. A preemptive block may precede first sign-in. Never reset the flag on upsert. |
| Boards | Existing `RankedBoard.CurrentId`, full rules hash, generator version and timing version. Check all pins before reusing an ID. A new combination starts a fresh board. Retain older boards for inspection. |
| Rounds | Unique server round ID, player, board, server finish UTC, monotonic database sequence, terminal state and tick, exact abort reason, all result fields, claims, transport, replay hash and a separate invalidation flag and reason. Use the server wall clock for display and the sequence for ordering. |
| Replays | Exactly one gzip-compressed canonical ranked record per round, keyed by its round ID. The replay contains the envelope and sensitive round key. Only the host and local admin have access. |

Keep replay, result and ranking inputs immutable after insertion. Only owner invalidation changes a round's visibility. Explicit erasure is the exception to retention. Store no IP addresses, Steam tickets, friend lists or persona names in SQLite. Keep credentials, keys, replay bodies, SQL parameter values and raw exception payloads out of logs and client errors.

### Finishing a round

1. Reserve the existing round place on start. At terminal state detach the frozen record once, stamp finish UTC, stop ticking it, send any earlier decisions in order and enter a saving state. Hand ownership to the writer without blocking. Keep the place through persistence even after a disconnect. Admit at most the configured `MaxRounds` active or saving rounds, 32 by default. The finalization queue has that capacity and is reserved for those rounds.
2. One worker takes records in submission order. Serialize with `RankedRecordSerializer` to canonical UTF-8, enforce its 4 MiB limit, hash those uncompressed bytes with SHA-256, then gzip them. Never serialize, compress, wait on disk, or run a board query under the connection lock or on the scheduler. Run sign-in and lobby database work separately from the reserved save queue.
3. Within one transaction validate the board and player, insert both rows, and compute the player's new best and rank in that same snapshot. Use a unique round ID. Reject a collision without replacing data or crediting it twice. No automatic retry after an uncertain commit. Roll back the entire transaction on a known failure.
4. After a successful commit, post exactly one matching `roundEnded` to the original connection if its transport is usable. Keep pings and acknowledgements live throughout. Release the place exactly once, preserving the existing shutdown acknowledgement wait. Never route a result by Steam ID into a replacement session. A late stop, shot or disconnect cannot turn a detached completion into an abort or schedule another save.
5. A definite failure before commit or after confirmed rollback sends the closing WSS error `saveFailed` when possible. An indeterminate commit sends `saveUnconfirmed` when possible. Neither sends a successful terminal message. A lost acknowledgement is also unconfirmed from the game's point of view. Keep an operator-visible count and log the round ID and a sanitized failure category. Refuse new starts with `busy` while the writer is unhealthy. A successful database write probe or restart restores admission. A hard storage failure cannot promise recovery of the affected record.
6. During a save, do not admit another round or query for that connection. Refuse starts with `busy` and queries with the request-specific `leaderboardBusy` below. The normal client serializes these actions. On loss of the connection, finish the queued write independently. On graceful stop, include saves in the existing 70 s drain, including saves already in progress when the signal arrives. Preserve WSS ordering and the channel's 2 s result acknowledgement grace within the drain. At cutoff, enqueue aborts for remaining live rounds. Allow a bounded final flush within the host's existing 15 s margin. Report any unfinished IDs and exit unsuccessfully if the flush fails. Never claim they were saved.

### Closing while a record is pending

Keep the original connection in a closing state for a forced abort while its transport is usable. Replacement, Steam withdrawal, rate limits, malformed input and shutdown cutoff revoke play immediately. Sign out the old registration by connection identity, stop accepting play and submit the terminal record once. Give that connection up to 2 s for the write, within the shutdown margin at cutoff. A replacement can sign in independently. A dead socket needs no delivery wait.

On commit send the terminal message before the original closing error on WSS. On a bound channel send and flush the terminal there before tearing it down, then send the closing error on WSS. The two transports may deliver in either order. Keep the established acknowledgement wait for normal completions during graceful shutdown. At cutoff keep the listener alive for pending deliveries within the bounded close window.

If the forced **abort** write fails or its delivery wait expires, retain the original policy or shutdown error, send no invented terminal message and account for the storage outcome separately. If the round had already **completed** before the close request, the confirmed result or a save error takes precedence while deliverable. If still pending at the close deadline, report an unconfirmed result where possible. A delivery timeout never cancels the write or releases its reservation early. Observe all late completions even after transport teardown.

## Board rules

The source of truth is the set of visible rounds. Calculate the board from it with indexed queries so invalidation, block and unblock need no manual rebuild. A reader takes one consistent snapshot for all pages and the caller's own row. There is no long-lived read transaction while waiting on a client.

1. Filter to the current board, completed rounds, unblocked players and non-invalidated rounds.
2. Per player, choose the highest score, then fewest misses, then earliest saved round. For a full tie, the smaller unique database sequence wins. This defines “earlier” across simultaneous finishes, restarts and clock changes. Keep that same order across players. Rank is one plus the count of better entries.
3. The first qualifying completion, even a zero, is a new best. A worse or fully tied round leaves the earlier best in place. On a completed round, `newBest` means the just-inserted row won and `rank` is the player's global best rank at commit, even if this round was worse. For an abort or an ineligible player use false and null. The result's score always belongs to the round just played.
4. At successful sign-in, `welcome.best` is the saved score, misses and global rank or null. Resolve the block check and best after Steam verification and before welcoming, outside the connection lock. Fail closed if that lookup fails and release the Steam session. Keep the existing replacement and withdrawal checks.
5. Top 100 returns at most the first 100 eligible players. Friends filters an already globally ranked set by the supplied IDs. Include the caller's own entry separately even outside the top 100 or absent from the filter. No best is represented by null. A refresh can show newer standings than the result screen.

**Example.** Aster saves 6,800 with 8 misses before Rook saves 6,800 with 10. Aster ranks first. Rook's next 6,800 with 8 misses is a new best but still second. A later 6,900 takes first. Invalidating that round restores Rook's 6,800 with 8 misses in second place. Filtering to Rook alone still shows global rank 2.

## Lobby protocol

Use ranked wire version **3** on the existing `/ranked/v1` path. An old server can report success after a memory-only save, so require the usual `versionMismatch` in both directions. Record this change in a new ADR, leaving ADR-0003 as the historical transport decision. Keep the practice protocol, ranked replay format, board ID, round transport and timing versions unchanged. Old records still audit with their original claims.

The foundation's conceptual request for 250 decimal Steam IDs and a single Top 100 response each exceed the **4,096-byte** frame limit in the worst case. Use the following WSS-only messages even after channel binding. Preserve source-generated strict JSON, depth 4, existing validation, rate limits and unknown-member rejection.

| Type | Body |
|---|---|
| `leaderboard` | Positive, increasing 32-bit `requestId` per new query, `kind` of `top` or `friends`, zero-based `part`, Boolean `last`, and `friendIds` as an array of numeric positive unsigned 64-bit IDs. Top sends one empty final part. Friends sends up to 125 IDs per part, at most two parts and 250 IDs total. |
| `leaderboardPage` | Echo `requestId`, `kind`, `boardId`, zero-based `page`, Boolean `last`, `entries` of up to 20 rows and nullable `yourEntry` repeated consistently. Each row has positive global `rank`, numeric `steamId`, `score`, `misses` and server `achievedUtc` in fixed UTC millisecond ISO 8601 format. No names. Send one empty terminal page for an empty result. |
| `leaderboardBusy` | Echo the refused `requestId` over WSS. This recoverable response belongs only to the query. It cannot be mistaken for a round failure. |
| `error` | Extend the known codes with `saveFailed` and `saveUnconfirmed`. They close the connection after the error. Keep `busy` recoverable for a refused request. Never put storage details on the wire. |

- Only run a complete ordered query from a signed-in idle connection. One lookup and one bounded incoming assembly per connection. A non-final first Friends part must contain 125 IDs. Its final part must follow with 1–125 IDs in 5 s. A single final Friends part may be empty. Require the same kind and request ID on continuation, reject repeats or out-of-order parts and count all IDs before deduplication. Discard partial data on close. A malformed, timed-out, wrong-path, unsigned or mid-play query is a protocol violation.
- Decide admission on part zero. If a lookup or save is outstanding, remember the refusal, validate and consume the remaining part even if the earlier work finishes, then send one `leaderboardBusy` for that request. Never query the database for it. Interleaved assemblies violate the protocol. Refuse a start while assembling, querying or saving with the existing `busy` response. It cannot overwrite a terminal result already in progress.
- Read one bounded result off the tick thread. Queue pages in order over WSS and keep existing outbox backpressure. Non-final pages contain 20 entries. Enforce five pages for Top 100 and thirteen for Friends at most, including the aggregate row bounds. Never assemble a board from multiple snapshots. Check the encoded size of worst-case requests and replies in tests. A request can supply arbitrary IDs, so treat Friends as a public standings filter and never as proof of friendship.
- The game assembles a complete response before replacing the display. Validate IDs, bounds, order, duplicate rows, board, page sequence and consistency of the caller's row. Ignore obsolete replies from a previous request or connection. Reject inconsistent current responses. A single owner routes lobby and round messages so a session pump cannot discard pages.

## Local owner commands

Invoke `PrecisionArena.Server admin <verb> ...` against the configured database before starting Steam, loading the certificate or binding sockets. No remote admin endpoints. Give a short help message, write errors to stderr and return 0 on success, 2 for bad arguments and 1 for an operational failure, missing target or audit mismatch. Never allow an invalid admin command to start the server.

| Command | Effect |
|---|---|
| `verify <roundId>` or `verify all` | Check stored data without changing it. Report checked and failed counts and named mismatch categories by round. Continue past corrupt records when checking all. |
| `invalidate <roundId> <reason>` | Exclude the result. Keep the original row, replay and first reason. The next eligible best automatically takes its place. |
| `block <steamId> [reason]` / `unblock <steamId>` | Store the decision even before first sign-in. A block hides all the player's entries immediately on new reads and denies the next sign-in. It does not forcibly disconnect an existing session. Any subsequent saves while blocked are retained without a visible rank. Unblock restores otherwise eligible results. |
| `forget <steamId>` | Preview the affected player, rounds and replays. Require `--confirm` to erase them together, including block status, across all boards. Require an exclusive maintenance lock shared with server startup for erasure so no in-flight save recreates the player. Existing backups and host logs are separate. A future sign-in starts fresh. |
| `backup <path>` | Online SQLite backup to a new file, including committed WAL data. Refuse the source or any existing destination. Check the copy before reporting success and document a restore rehearsal into a separate directory. |
| `stats` | Report totals for players, blocked players, completed, aborted and invalidated rounds, replay count and current board size. Do not dump individual records. |

For verification, bound decompression to `RankedRecordSerializer.MaxBytes` before materializing the record. Reject invalid UTF-8, broken gzip, unrecognized versions, mismatched canonical hashes, missing pairs and inconsistent metadata. Cross-check stored IDs, claims, transport, board, terminal, score and every result field against the decoded record. Run `RankedAudit.Verify` on the record, including target regeneration, timing and `ReplayRunner`. Limit output to 100 sanitized mismatches per round. A hash detects accidental changes. A privileged operator can replace both record and hash. Do not claim independent tamper evidence.

## Proof before moving to Godot

- Exercise a real temporary on-disk database on Windows and Linux. Restart the host on the same file, sign in again and compare the saved best, rank, completed and aborted records. Run the same verification path as the CLI against integration records and copies of both committed ranked fixtures, without rewriting them.
- Prove rollback between inserts, duplicate-ID rejection, corrupt or oversized replays, invalidation fallback, tied finishes, blocked players, high unsigned IDs, board rotation, backup and recovery, erasure guards and accidental path errors. Include the example above and a caller outside the top 100.
- Hold a write open. Another player's ticks, pings and targets continue. No premature success appears. Exercise failures, concurrent finishes, disconnect during save, replacement and shutdown during save on the channel and WSS. Preserve the existing channel result delivery regression test. Check that all places are released.
- Test both maximum-size queries with the real codec and transport, malformed sequences, stale replies and mixed board IDs. Keep the fake Steam verifier in tests. Never point a test at the operator's database. Keep the network gate compiling and the existing CI/test and coverage requirements.
- Record usage, package pins and the wire change in the developer docs. The owner will perform live play at the end. Local automation uses fixtures, test identities and disposable storage.

## Builder discretion

Choose internal names, file boundaries, SQL indexes and the migration helper during planning. Keep the observable outcomes, write ordering, limits and error distinction above. Any change to the agreed result confirmation rule or to board eligibility needs owner review.
