# Ranked Storage, Board and Admin (Phase 2, plan 3): Design
2026-12-23 · PrecisionArena · Workstream P2, milestone 4 · Status: approved

This builds on `2026-11-27-ranked-foundation-design.md` ("the foundation spec"), which already approves SQLite, one board, stored replays and the admin commands. This spec settles what that one left open. Where they differ, this one wins; "Changes to approved specs" lists every difference.

Items marked **(my call)** were decided while writing this up. The owner approved the rest on 2026-12-23, including the changes to earlier specs.

## Problem and goal
Ranked rounds are played and audited today, but `InMemoryRoundStore` forgets them when the server stops, `roundEnded` always says `newBest: false, rank: null`, `welcome.best` is always null, and nobody can be blocked. After this work:
1. Every ended round is stored with its replay and survives a restart, unless its save fails, which is logged.
2. A player gets an official result only once it is stored, with its rank and whether it is a new best.
3. The game can ask for the top 100 and for friends' entries.
4. The owner can verify, invalidate, block, unblock, forget, back up and read stats from the command line.

## Non-goals
- Anything under `client/`, friend IDs or persona names in `ISteamIdentity`, and merging board pages for display: plan 4.
- The Linux publish, runbook, systemd unit, backup timer and off-server copies: plan 4.
- Remote admin, a web page, seasons, showing old boards, player-visible replays.
- A retention period for rounds.

## Flows
**Completed round.** The round ends → `shotDecided` (if a shot ended it) goes out at once → the record is queued → one writer thread stores it → `roundEnded` goes out with `newBest` and `rank`.

**Aborted round.** `roundEnded` goes out at once, as today, and the record is stored in the background. It has no score, rank or best to wait for, and waiting would delay the restart key.

**The save fails.**
- Completed round: the game gets `internalError` and the connection closes. No official result is sent (owner decision). `RankedSessionClient` already handles an error in place of `roundEnded`.
- Aborted round: logged as an error only (my call). No result was ever claimed.

**Empty board.** A page with no entries and a null `yourEntry`.

## Design

### Saving off the tick thread
One `RoundScheduler` thread ticks every player, and `PlayerConnection` calls `_store.Save` on it under the connection's lock. A slow disk there would freeze every round, so no store call may run under `_gate`.

`RoundWriter` is a hosted service: one thread over a first-in, first-out queue. `TryEnqueue` never blocks.
- **Completed rounds are never refused while the writer runs.** Each keeps its round place until it is saved, so at most `MaxRounds` (32) wait.
- **Aborted rounds** are refused once 256 of them wait, or after the writer has stopped. A refusal counts as a failed save.

While a completed round's save is pending, the connection holds the unsent `roundEnded` and behaves like this:

| Event | Behaviour |
|---|---|
| `startRound` | `busy` |
| `stopRound` | ignored, as for any round that has ended |
| a late shot | `rejected` with `notRunning`, carrying the round's final hits and misses (not 0/0) |
| `leaderboard` | refused `busy` |
| channel bind or switch | treated as if the round still runs, so one round's messages stay on one path |
| drain starts | treated as a running round: the result goes out first, then `serverShutdown` |
| the connection closes, or the player is replaced | the save still finishes; nobody is told; the round place is released when it finishes |
| the drain's time runs out | the game gets `serverShutdown` and no result; the record is still written |

The writer stops after Kestrel and the scheduler, and gets up to 10 s to empty its queue. That comes on top of the drain and Kestrel's 15 s margin, so whatever supervises the server must wait at least the drain plus 25 s before it kills it (plan 4's systemd unit). Whatever it abandons is logged by round id.

**When the round place is released.** Exactly once, at the first of these that applies:
- The save finishes and the server isn't draining, or the connection is on WSS: released as the result, or the error, is posted.
- The save finishes while draining on the channel: the place is kept until the game acknowledges `roundEnded` or the existing 2 s grace ends, as today. Releasing it sooner would let the drain close the channel before the result arrives.
- The connection closed first: released when the save finishes. If it closes during that acknowledgement wait, released by the close, as today.

So a round passes through two separate states, *pending save* and then, only on a draining channel, *pending acknowledgement*.

**Lock order:** `_gate`, then the writer's queue lock. The writer calls back holding no lock.

### The database
`Microsoft.Data.Sqlite` `[10.0.16]`, the .NET 10 LTS line (native SQLite 3.54.0). NuGet's audit reported no known advisories on 2026-12-23.

- WAL, `synchronous=FULL`, `secure_delete=ON`, foreign keys on, `Default Timeout` 5 s for the server and 30 s for admin. All but WAL are set on every connection.
- **Why FULL:** with NORMAL, a power cut can lose rounds whose results were already shown. A typical save measured 2.6–3.2 ms at the median and 7–10 ms at p99 with FULL, against 0.47 ms at the median with NORMAL (linux-arm64).
- `application_id` identifies the file and `user_version` is the schema version, 1. Only the server creates or migrates, inside one immediate transaction. A newer version or a foreign file stops startup.
- Every statement is parameterized.

**Tables**

```sql
CREATE TABLE players(
  id INTEGER PRIMARY KEY AUTOINCREMENT,
  steam_id INTEGER NOT NULL UNIQUE,
  first_seen_utc INTEGER,
  blocked INTEGER NOT NULL DEFAULT 0 CHECK(blocked IN (0,1)),
  block_reason TEXT) STRICT;
CREATE TABLE rounds(
  seq INTEGER PRIMARY KEY AUTOINCREMENT,
  round_id INTEGER NOT NULL UNIQUE,
  player_id INTEGER NOT NULL REFERENCES players(id),
  board_id TEXT NOT NULL,
  status INTEGER NOT NULL CHECK(status IN (0,1)),
  abort_reason TEXT,
  score INTEGER NOT NULL, hits INTEGER NOT NULL, misses INTEGER NOT NULL,
  expired INTEGER NOT NULL, rejected INTEGER NOT NULL,
  accuracy_bp INTEGER NOT NULL, median_acq_ticks INTEGER, mean_acq_x1000 INTEGER,
  build_id TEXT NOT NULL, protection_status TEXT NOT NULL,
  protocol_version INTEGER NOT NULL, transport TEXT NOT NULL,
  replay_sha256 BLOB NOT NULL CHECK(length(replay_sha256)=32),
  ended_utc INTEGER NOT NULL,
  invalidated INTEGER NOT NULL DEFAULT 0 CHECK(invalidated IN (0,1)),
  invalid_reason TEXT) STRICT;
CREATE INDEX rounds_player ON rounds(player_id, board_id, score DESC, misses, seq);
CREATE TABLE replays(
  seq INTEGER PRIMARY KEY REFERENCES rounds(seq) ON DELETE CASCADE,
  gzip_json BLOB NOT NULL) STRICT;
CREATE TABLE boards(
  board_id TEXT NOT NULL,
  player_id INTEGER NOT NULL REFERENCES players(id),
  score INTEGER NOT NULL, misses INTEGER NOT NULL,
  seq INTEGER NOT NULL REFERENCES rounds(seq),
  achieved_utc INTEGER NOT NULL,
  PRIMARY KEY(board_id, player_id)) STRICT, WITHOUT ROWID;
CREATE INDEX boards_order ON boards(board_id, score DESC, misses, seq);
CREATE INDEX boards_seq ON boards(seq);
```

- **Status:** 0 is completed, 1 is aborted. **Times** are Unix milliseconds in UTC, stamped by the store: `ServerClock` is monotonic and says nothing about the date.
- **Steam IDs** are stored as `unchecked((long)id)`.
- **`boards` holds each player's best entry.** With 1,000 players and 100,000 rounds, working out the top 100 from `rounds` took 164 ms; from this table, 0.4 ms. It is updated in the same transaction as the round.
- **Ties** go to the round stored first (`seq`). Round ids are random and the server's clock restarts, so neither can order rounds.
- **`players.id` is internal and never reused.** The connection gets it at sign-in, and a save uses that id, never the Steam ID. After `forget` the id is gone, so a late save fails its foreign key instead of bringing the player back.

The database spike measured a schema keyed by Steam ID. The internal id adds one indexed lookup to the board queries; the plan's store tests recheck the query plans.

**A save, in one transaction:** insert the round, insert its replay, and if it completed, upsert `boards` when it beats the entry there. `newBest` is whether the upsert changed a row. Then read the rank and commit. Serializing, hashing and compressing happen on the writer thread before the transaction.

**Blocked players** never appear on the board or in anyone's rank. A blocked player's own `newBest` is false and `rank` null, though their `boards` entry is kept up to date, so `unblock` restores the right one.

**Stored replay:** gzip of the `RankedRecordSerializer` JSON as UTF-8, with the SHA-256 of the uncompressed bytes in the row.

### Interfaces
```csharp
public interface IRoundStore
{
    PlayerSignIn SignIn(ulong steamId);                       // creates the player on first sign-in, unless blocked
    SavedRound Save(long playerId, RankedRoundRecord record); // writer thread only; atomic; throws on failure
    BoardPage Top(string boardId, long playerId, int offset, int count);
    BoardPage Friends(string boardId, long playerId, IReadOnlyList<ulong> steamIds);
    IReadOnlyDictionary<long, bool> BlockedById(IReadOnlyCollection<long> playerIds); // a forgotten id is absent
}
public sealed record PlayerSignIn(long PlayerId, bool Blocked, BestEntryDto? Best);
public sealed record SavedRound(bool NewBest, int? Rank);
public sealed record BoardPage(IReadOnlyList<LeaderboardEntryDto> Entries, LeaderboardEntryDto? YourEntry);
```
`SignIn` replaces `IBlockList` and `EmptyBlockList`, which are removed: the sign-in check runs once, after Steam accepts and outside `_gate`. A failure there is `internalError`, as today. `InMemoryRoundStore` is removed too: the shipped server must not have a store that forgets, and the tests use the SQLite store.

### Blocks, forgets and disk space while running
`StoreWatch`, a hosted service, runs once a second off every lock. It asks `BlockedById` about the signed-in players and reads the free space on the database's disk.
- **Blocked:** a round already running finishes. The next `startRound` gets `blocked` and the connection closes.
- **Forgotten:** the next `startRound` gets `authFailed` with "sign in again" and the connection closes. A round running at the time can't be saved, so it ends as a failed save.
- **Less than 1 GB free** (`MinFreeDiskMb`, default 1024): `startRound` gets `busy`.
- A failed check keeps the last answers and logs once until it recovers.

So a block takes effect at the next round started more than about a second later. The board drops the player at once.

### Limiting round starts
The foundation spec allows unlimited attempts and stores every round. The message limit lets a script start and stop about 18 rounds a second, at a measured 1.3 KB each: about 2 GB a day from one account.

A token bucket per Steam ID allows 10 quick starts and then one every 3 s. Over it, `startRound` gets `busy` and no round begins. It is per Steam ID, so reconnecting doesn't reset it. It lives in memory, and a full bucket is dropped. That caps the aborted-round case at about 38 MB a day per account. The 3 s countdown means normal play shouldn't reach it.

### Leaderboard messages
A full top-100 page is about 9.8 KB and a 250-friend request about 4.6 KB, but a frame is at most 4,096 bytes in both directions. So the board is read in pages of 25 (`RankedProtocol.LeaderboardPageSize`).

```csharp
public sealed record LeaderboardMessage : RankedClientMessage        // "leaderboard"
{
    public required int RequestId { get; init; }
    public required string Kind { get; init; }                       // "top" | "friends"
    public required int Offset { get; init; }                        // top: 0, 25, 50, 75; friends: 0
    public required IReadOnlyList<ulong> FriendIds { get; init; }    // top: empty; friends: 0-25
}
public sealed record LeaderboardEntryDto
{
    public required int Rank { get; init; }
    public required ulong SteamId { get; init; }
    public required int Score { get; init; }
    public required int Misses { get; init; }
    public required long AchievedUtcMs { get; init; }
}
public sealed record LeaderboardPageMessage : RankedServerMessage    // "leaderboardPage"
{
    public required int RequestId { get; init; }
    public required IReadOnlyList<LeaderboardEntryDto> Entries { get; init; }
    public required LeaderboardEntryDto? YourEntry { get; init; }
    public required string? Refused { get; init; }                   // null | "busy" | "rateLimited" | "unavailable"
}
```

**Validation**
- Request: `RequestId` ≥ 0; a known kind; top needs offset 0, 25, 50 or 75 and no IDs; friends needs offset 0 and at most 25 IDs, none zero or repeated.
- Page: at most 25 entries, none null, unique Steam IDs, ranks never decreasing. Each entry: rank ≥ 1, Steam ID not 0, score and misses ≥ 0, `AchievedUtcMs` in 0..253402300799999. When `Refused` is set, it is a known value, `Entries` is empty and `YourEntry` is null.

**Server rules**
- WSS only. On the channel it is a `protocolViolation`.
- Refusals use `Refused`, never `error`: `RankedSessionClient` aborts a running round on any `error`.
- `busy` while a round runs, a result is pending, another request is in flight, or two board reads are already running server-wide; the game retries that last case after a short delay (plan 4). `rateLimited` above 15 in a second. `unavailable` when the query fails. None of these close the connection. The general 40 messages/s limit still applies.
- The query runs on the thread pool, outside `_gate`.
- Pages are separate reads, so an entry can repeat or be missed if the board changes between them. The game drops repeats by Steam ID (plan 4).

**Protocol version 3.** A version 2 server would close the connection on `leaderboard`; the bump makes that a clear `versionMismatch` at sign-in. `/ranked/v1` stays. The version 2 recorded in the golden ranked fixtures is a stored claim and stays.

**In `shared/ClientCore`,** `RankedConnection` puts board pages in their own queue, read with `TryDequeueLeaderboard(out LeaderboardPageMessage)`. Otherwise `RankedSessionClient.Pump`, which drains the inbox, would discard them.

### Admin commands
`PrecisionArena.Server admin <command>`, handled after configuration loads and before the certificate and Steam. Unknown arguments never start the server.

**Exit codes:** 0 done · 1 failed or mismatches found · 2 usage · 3 unknown id · 4 database missing, foreign or the wrong version.

Admin never creates or migrates a database. It prints the database path to stderr. It never prints round keys, replays, tickets or certificate settings, and it escapes control characters in stored text. Steam IDs must be decimal and non-zero. Reasons are 1–200 characters without control characters.

| Command | Does | Repeated |
|---|---|---|
| `verify <roundId>` / `verify --all` | audits stored rounds; prints each failing round and the totals | – |
| `invalidate <roundId> <reason>` | flags the round and recomputes that player's board entry | 0, first reason kept |
| `invalidate <roundId> --undo` | clears the flag and recomputes | 0 |
| `block <steamId> [reason]` | works for a player never seen | 0, first reason kept |
| `unblock <steamId>` | clears the flag and reason; deletes the row if it only held a block | 0, or 3 once the row is gone |
| `forget <steamId> --yes` | see below; without `--yes` it prints what it would delete and exits 2 | 3, or 0 when only a block is left |
| `backup <path>` | see below | 1: the file exists |
| `stats` | rounds by status, players, blocked, invalidated, file sizes, free disk; no Steam IDs | – |

**`forget`** deletes the player's rounds and replays in short batches, each its own transaction that also clears their board entries, and the player's row in the last one. A single transaction would hold the write lock too long: 100,000 rounds took 6.9 s, and a save gives up after 5 s, so another player would lose a result. If it is interrupted, the player stays with fewer rounds, and running it again finishes the job. If the player is blocked, a new row is inserted with a new id, holding only the Steam ID and the flag (owner decision); the block reason goes too. It then runs `wal_checkpoint(TRUNCATE)`. If that reports busy it retries for 30 s, then says the deleted bytes may still be in the log file and exits 1; running the same command again retries this.

**`backup`** creates `<path>.partial` (0600 on Linux, never overwriting), uses `SqliteConnection.BackupDatabase`, runs `quick_check`, and renames it without overwriting. On a 460 MB database it took 4–9 s and delayed saves by up to 2 s; on 843 MB the longest delay was 2.7 s. That delays results but not rounds, and stays under the 5 s after which a save gives up. The delay is disk I/O, so back up at a quiet time.

**`verify`** checks, per round:
- `RankedAudit.Verify`
- the row against the record: round id, Steam ID, board, status, abort reason, every result field and every claim
- the envelope's end against the replay's end: the same terminal, and for an aborted round the replay's `AbortReason` is the one `RankedRound` maps the envelope's exact reason to. That mapping is many-to-one, so the names aren't compared directly, and neither are the times, which use different units
- the stored bytes equal their own re-serialization, and match the hash
- a replay exists

It stops decompressing past `RankedRecordSerializer.MaxBytes`. One bad round never stops the run. Rounds from an older board are reported as skipped, because `RankedAudit` pins the current rules. With `--all` it also checks that every `boards` row is the player's true best.

What it proves is consistency. Someone who can write to the database can forge a matching set.

## Security
- **Chain for `leaderboard`:** Steam-verified connection → codec and `RankedPayloadLimits` → general rate limit → path → its own limit → lobby-only check → parameterized read for the connection's own player id.
- **Chain for `startRound`:** the same connection, codec and general limit → path → blocked, forgotten and disk flags → start limit → round place.
- **Database path:** `Ranked:DatabasePath` is required and must be absolute. The server won't start without it. On Linux a new database is created 0600; its WAL files inherit that. `.gitignore` gains `*.db`, `*.db-wal`, `*.db-shm` and `*.db.partial`.
- **What `forget` can't reach:** earlier backups, and logs, which hold Steam IDs. Restoring a backup also undoes later blocks and invalidations. To restore, stop the server and every admin command, delete any leftover `-wal`, `-shm` and `-journal` beside the database, and only then put the backup in its place: a stale `-wal` can bring back data newer than the backup. Plan 4's runbook must say so.
- `security-reviewer` on Opus reviews the store, the admin commands and the connection changes before merge.

## Testing
- **Unit (`Ranked.Tests`, `Protocol.Tests`, `ClientCore.Tests`):** the row-against-record checks, each kind of tampering; message rules; a full page and a full request fit in one frame at the validators' maximums; pages are queued apart from round messages.
- **Store (`Server.Tests`, a temporary file each):** board order and ties against a LINQ oracle; `newBest` and rank; blocked players hidden; reopening keeps everything; a failed write leaves nothing behind; a newer or foreign file is refused; `forget` leaves no Steam ID, hash or replay bytes in the database or WAL; a save after `forget` fails and adds nothing.
- **Admin (`Server.Tests`):** every command's exit codes and output, repeats and unknown ids; a missing file is not created; no output holds a round key; an oversized gzip fails safely; a backup is 0600 on Linux.
- **Integration (`Ranked.IntegrationTests`):**
  - a result waits for its save
  - a slow save doesn't delay another player's pings
  - a failed save gives `internalError` and no result
  - every row of the pending table above
  - the drain delivers a pending result over WSS and over the channel
  - stopping flushes the queue
  - results survive a server restart
  - block and forget while connected
  - the start limit, including after reconnecting
  - the leaderboard rules
  - a save finishing just as the drain starts, as the drain's time runs out, and as the player is replaced, each with a store the test holds and releases
- `TestServer` uses the SQLite store, so the existing replay checks audit what was really stored. Aborted rounds are now saved after `roundEnded`, so test support waits, with a time limit, for the writer to be idle before it reads the store. `StoredRounds.AuditFailures` takes the number of rounds expected and fails when it finds fewer, because auditing nothing passes today.
- **Done** means `tools/test.ps1` and both CI test jobs pass, and `verify --all` exits 0 on a database filled by integration rounds, on Windows and Linux.
- **Coverage:** the 80% line rule covers the engine-free projects. The server project has none today and this doesn't add one.

## Changes to approved specs
1. Leaderboard replies come in pages of 25, and "≤ 250 friends" becomes up to ten requests. The approved messages don't fit the approved frame size.
2. Protocol version 2 → 3.
3. Round starts are limited per Steam ID.
4. New rounds are refused under 1 GB of free disk.
5. `invalidate --undo`.
6. `achievedUtc` is sent as Unix milliseconds, `achievedUtcMs`.

## Decisions
- **What to build next:** plan 3 → next in the roadmap and separate from the ranked screens.
- **A failed save:** no official result → a shown result must exist.
- **Forgetting a blocked player:** keep the Steam ID and the block only → asking to be forgotten can't undo a ban.
- **A background writer, not a direct save:** one slow disk write would freeze every player.
- **A `boards` table, not a query over all rounds:** 0.4 ms against 164 ms.

## Assumptions
- One server process per database. A second process is only ever an admin command.
- Backups aren't encrypted by this tool.
- Database timings come from linux-arm64. Windows and a 1 GB cloud server weren't measured.

## Docs this work updates
- `docs/toolchain-manifest.md`: the new package.
- The foundation and round channel specs: the changes above.
- `GLOSSARY.md`: Board (ties go to the round stored first) and a new term, Invalidated round.
- `research/threat_model.md`'s Phase 2 section stays with plan 4.
