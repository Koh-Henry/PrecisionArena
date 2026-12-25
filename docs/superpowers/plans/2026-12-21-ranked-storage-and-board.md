# Ranked Storage, Leaderboard and Local Admin Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Save every terminal Chaos record with its replay, acknowledge official results after commit, serve global standings and give the owner local inspection and maintenance commands.

**Architecture:** The Kestrel host owns SQLite, a bounded writer and short independent lobby operations. A round place stays reserved from start through settlement, even after disconnect. Ranked v3 adds WSS queries and pages, with a single assembler in ClientCore for [Plan 4A](2026-12-21-ranked-godot.md).

**Tech Stack:** .NET SDK 10.0.403, net10.0, Microsoft.Data.Sqlite, System.Text.Json source generation, xUnit, PowerShell 7.

**Spec:** [Phase 2, Plan 3 · Ranked results, leaderboard and local administration](../specs/2026-12-21-ranked-storage-and-board-design.md). Begin from the approved design built on `12afaec`.

## Global Constraints

- Keep simulation, practice, Chaos v1 scoring, target generation, transport, timing, board identity, ranked record format 2 and golden files unchanged.
- Introduce SQLite only in the host. Keep the ranked domain engine-free. Preserve locked restores, warnings as errors and the existing 80% line coverage gates.
- Serve ranked wire version 3 on `/ranked/v1` only once the production host persists results. Limit strict JSON to 4,096 bytes and depth 4. Keep existing rate and outbox limits.
- Reserve up to `MaxRounds` (default 32). No storage, compression, queries or waits under the connection lock or on the scheduler. Keep pings and acknowledgements live.
- Never accept client scores or admin commands over the network. Never persist IPs, tickets, friend lists or persona names. Keep keys, replay bytes, parameters and raw failures out of logs and wire errors.
- Use temporary files, loopback, test certificates and fake Steam identities. Hosting, public exposure and the owner's live rounds are separate.

## Review Focus

1. A shorter board ID can collide despite different full rules hashes. Refuse reuse and leave prior results intact (Task 1).
2. A later equal score can carry an earlier wall time after a clock correction. Preserve the earlier database winner across restarts (Task 3).
3. The commit succeeds just before its acknowledgement fails. Never retry the insert or send a definite failure (Task 7).
4. The first page request was busy, then the previous lookup finished between Friends parts. Consume the continuation and refuse exactly once (Task 10).
5. A previous session ends while its replacement is playing. No late result or place release belongs to the replacement (Task 8).

---

## File map and test cycle

Paths in the tasks expand from the following roots. Define the host contracts used by integration tests as public types, keeping SQL helpers and connection internals internal. Braces list separate files. Each task's **Files** line is its complete staging list, including its tests. Create new test classes in the matching test root. Keep helpers local to those classes unless listed separately.

| Root | Ownership |
|---|---|
| `S` = `server/PrecisionArena.Server` | New `Storage/` for schema, records, ranking, audit and commands. New `Rounds/RankedWriter.cs` for scheduling. Modify host, connection, drain and stats where indicated. |
| `P` = `shared/Protocol/Ranked` | Extend typed frames, codec validation, serializer context and version constants. |
| `C` = `shared/ClientCore/Ranked`, `D` = `shared/ClientCore.Channel` | Route pages separately and enforce the lobby path. |
| `U` = `tests/Server.Tests`, `I` = `tests/Ranked.IntegrationTests`, `H` = `tests/Ranked.TestSupport` | Real file tests, deterministic write gates and loopback host fixtures. |
| `PT` = `tests/Protocol.Tests`, `CT` = `tests/ClientCore.Tests` | Codec and client assembly tests. |
| `docs/` | New local operator guide and ADR-0004, update toolchain pins and developer entry points. |

From the repository root, run `dotnet restore PrecisionArena.sln --locked-mode`. Each red or green command below uses this PowerShell helper. Red requires the named missing interface or failed assertion. Green requires a positive test count and zero failures. Assertion excerpts use locals arranged in the stated test. At each commit, expand the task paths, run `git add -- <task paths>` and `git diff --cached --check -- <task paths>`, then `git commit -m "<listed message>" -- <task paths>`. Exclude unrelated changes.

```powershell
function Invoke-RankedCheck([string]$project, [string]$filter) {
    dotnet test "tests/$project/PrecisionArena.$project.csproj" --no-restore --filter $filter
    if ($LASTEXITCODE -ne 0) { throw "Test run failed for $project" }
}
```

### Task 1 — Open, migrate and guard a real database

**Files** — Create `S/Storage/{RankedDatabase,RankedSchema}.cs`, `U/RankedDatabaseTests.cs`. Edit `S/{PrecisionArena.Server.csproj,RankedServerOptions.cs,appsettings.json}`, `{S,U,I}/packages.lock.json`, `docs/toolchain-manifest.md`.

**Interfaces** — Consume `RankedBoard.IdFor(string rulesHash, int generatorVersion, int timingVersion)`. Produce `RankedServerOptions.DatabasePath` (string, empty default), `RankedDatabase(string path)`, `IDisposable AcquireMaintenance()`, `void Initialize()`, `SqliteConnection Open(bool readOnly)` and `RankedSchema.EnsureBoard(SqliteConnection db, SqliteTransaction tx, string rulesHash, int generator, int timing) -> string`.

- [ ] Write `Only_startup_creates_and_lease_excludes_erasure` with two handles to one absolute temp path. Before init assert `Assert.Throws<FileNotFoundException>(() => database.Open(true)); Assert.False(File.Exists(path));`. With one lease held assert `Assert.Throws<IOException>(() => other.AcquireMaintenance());`. Check lease reuse after disposal, a relative path, bad parent, foreign tables at version 0, newer version and failed migration rollback.
- [ ] Write `Same_prefix_different_full_hash_refuses_reuse`. Change only the final hex digit of the stored full hash, reopen and assert `Assert.Throws<InvalidDataException>(database.Initialize); Assert.Equal(oldHash, persistedHash);`.
- [ ] Run `Invoke-RankedCheck Server.Tests RankedDatabaseTests`. Expect missing database types.
- [ ] Resolve the highest stable 10.0 patch once with the command below. Record the reviewed exact version as a bracketed pin in the server project and manifest. Restore with `dotnet restore PrecisionArena.sln --force-evaluate`, inspect transitive native assets and audit warnings, then run the locked restore. Keep only dependency-related lock changes.

```powershell
$versions = (Invoke-RestMethod 'https://api.nuget.org/v3-flatcontainer/microsoft.data.sqlite/index.json').versions
$pin = $versions | Where-Object { $_ -match '^10\.0\.\d+$' } | Sort-Object { [version]$_ } | Select-Object -Last 1
if (!$pin) { throw 'No stable 10.0 patch' }
"Microsoft.Data.Sqlite [$pin]"
```

- [ ] Implement the path and lease in `RankedDatabase`. Require one fully qualified canonical file path for all commands. Use a persistent adjacent `.lock` file opened with `FileShare.None` for the server lifetime or confirmed erasure. Throw FileNotFoundException for a missing existing file. Use unpooled connections, mode ReadOnly or ReadWrite for existing files, a 1 s default command timeout, foreign keys on every connection, WAL on initialization and synchronous FULL on writers. Refuse unrecognized layouts before changing journal mode.
- [ ] Implement schema v1 in a [transaction](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/transactions) with `PRAGMA user_version=1`. Only Initialize may use ReadWriteCreate. Validate required columns, keys and version on reopen. Bind all values. Seed and compare the full current pins from `RankedRound.RulesHash`, `RankedTargetSource.GeneratorVersion` and `TimingRules.V1.Version`. Add the following tables.

| Table | Columns and constraints |
|---|---|
| players | steam TEXT PK (positive invariant ulong decimal), first_seen_ms nullable, blocked default 0, block_reason nullable |
| boards | board TEXT PK, rules_hash, generator, timing |
| rounds | seq INTEGER PRIMARY KEY AUTOINCREMENT, round_id unique signed INTEGER including 0, steam and board FKs, finished_ms UTC, terminal, tick, abort_reason, hits, misses, expired, rejected, score, accuracy_bp, median_ticks, mean_ticks_x1000, build_id, protection_status, protocol_version, transport, replay_hash BLOB, invalidated default 0, invalid_reason |
| replays | round_id PK references rounds(round_id) ON DELETE CASCADE, gzip BLOB |
| storage_health | one row with id = 1 and a probe bit, initialized to 0 |

- [ ] Run `Invoke-RankedCheck Server.Tests RankedDatabaseTests`. Expect pass including a second initialization without losing rows.
- [ ] Commit `feat(server): initialize versioned ranked storage under a maintenance lease`.

### Task 2 — Store and verify one immutable record pair

**Files** — Create `S/Storage/{StoredReplay,RoundRows,StoredAudit}.cs`, `U/{StoredRoundTests,RankedFileFixture}.cs`. Edit `U/PrecisionArena.Server.Tests.csproj` to copy `tests/fixtures/ranked_rounds/{aborted_in_countdown,completed_with_charges}.json` to test output.

**Interfaces** — Consume Task 1 connections and `RankedRecordSerializer.Serialize(RankedRoundRecord)`, `Deserialize(string)`, `RankedAudit.Verify(RankedRoundRecord)`. Produce `StoredReplay(byte[] Hash, byte[] Gzip)` with static `Pack(RankedRoundRecord) -> StoredReplay`, `Unpack() -> RankedRoundRecord`, `RoundRows.Insert(SqliteConnection db, SqliteTransaction tx, RankedRoundRecord record, DateTimeOffset finishedUtc, StoredReplay replay) -> long` returning seq, and `StoredAudit.Check(SqliteConnection db, long roundId) -> IReadOnlyList<string>` returning sanitized categories.

- [ ] Write `Golden_pairs_round_trip_and_audit` in separate fresh files for each fixture. Seed the player and board, insert and reopen. Assert `Assert.Empty(StoredAudit.Check(db, id)); Assert.Equal(SHA256.HashData(canonicalUtf8), packed.Hash); Assert.Equal(originalJson, RankedRecordSerializer.Serialize(packed.Unpack()));` where originalJson is the canonical serialization. Cover ulong.MaxValue and ID 0 with storage-only cases.
- [ ] Write `Replay_failure_rolls_back_both_rows` using a temporary SQLite trigger raising ABORT on replay insert. Roll back and assert `Assert.Equal((0L, 0L), (roundCount, replayCount));`. A duplicate round ID must preserve the original pair. Test missing pair, oversized expansion (4 MiB + 1), broken/truncated gzip, invalid UTF-8, wrong hash, version, claims, terminal, board, each result field and regenerated target mismatch with `Assert.InRange(errors.Count, 1, 100); Assert.DoesNotContain(errors, e => e.Contains(roundKey, StringComparison.Ordinal));`.
- [ ] Run `Invoke-RankedCheck Server.Tests StoredRoundTests`. Expect missing storage helpers.
- [ ] Implement Pack before the transaction. Enforce `RankedRecordSerializer.MaxBytes` on canonical UTF-8, hash the uncompressed bytes and gzip them. Stream Unpack with a hard 4 MiB output bound, reject damaged streams, decode strictly, check hash and canonical reserialization, then verify format.
- [ ] Implement Insert with explicit parameter mapping from `record.Envelope`, `record.Replay.Terminal` and `record.Replay.Result` to Task 1 columns. Validate identity and pins. Preserve null metrics and exact abort reason. Use ordinary INSERT for both rows, never overwrite.
- [ ] Implement Check using one consistent read per pair. Compare full board pins, identity, claims, transport, terminal, tick and every score field. Include the domain audit even for aborted or invalidated records. Translate mismatches into fixed category names, capped at 100 per ID. Keep invalidation and server finish wall time outside the replay comparison.
- [ ] Run `Invoke-RankedCheck Server.Tests StoredRoundTests`. Expect pass and no fixture changes.
- [ ] Commit `feat(server): persist and audit canonical ranked replay pairs`.

### Task 3 — Compute bests and global standings in the commit snapshot

**Files** — Create `S/Storage/{RankedStore,BoardQueries,BoardSnapshot}.cs`, `U/BoardQueriesTests.cs`. Edit `S/Storage/RankedSchema.cs` for indexes before any production deployment.

**Interfaces** — Consume Tasks 1–2. Produce `RankedStore(RankedDatabase database)` with `CheckIn(ulong steamId, DateTimeOffset now) -> Admission`, `Save(RankedRoundRecord record, DateTimeOffset finishedUtc) -> SaveReceipt`, `ReadBoard(ulong caller, ulong[]? friendIds) -> BoardSnapshot`, `void Probe()`. Records are `Admission(bool Blocked, BestEntryDto? Best)`, `SaveReceipt(bool NewBest, int? Rank)`, `BoardRow(int Rank, ulong SteamId, int Score, int Misses, DateTimeOffset AchievedUtc)`, `BoardSnapshot(string BoardId, BoardRow[] Entries, BoardRow? YourEntry)`. Null filter selects Top 100, empty array selects no friends.

- [ ] Write `Best_changes_only_when_order_improves` using the approved Aster/Rook sequence. Assert `Assert.Equal(new SaveReceipt(true, 2), rook6800With8); Assert.Equal(new SaveReceipt(true, 1), rook6900); Assert.Equal(new SaveReceipt(false, 1), laterLower);`. Hide 6900 and assert `Assert.Equal(2, Assert.Single(friends.Entries).Rank);`. Include first zero, abort, blocked, unblock, never seen, rotated board and caller at rank 101 outside Top 100.
- [ ] Write `Restart_and_backward_clock_preserve_sequence`. Save an equal score/misses after reopening with an earlier UTC. Assert `Assert.Equal(new SaveReceipt(false, 2), tied); Assert.Equal(firstUtc, own.AchievedUtc); Assert.Equal(100, top.Entries.Length);` using a second seeded population for the cap. Change visibility during a paused read and verify one consistent own row and page set.
- [ ] Run `Invoke-RankedCheck Server.Tests BoardQueriesTests`. Expect missing RankedStore.
- [ ] Implement CheckIn as a short transaction preserving first successful sign-in and preemptive blocks. Return blocked without populating first_seen_ms. Save validates an existing player, inserts the pair, computes the winner by returned sequence and reads rank before commit. An abort or hidden player yields false/null. Return only after commit. Probe commits a toggle of the storage_health bit without changing player or round data.
- [ ] Implement the single ranking expression below in `BoardQueries` with an index on `(board,terminal,invalidated,steam,score DESC,misses,seq)`. Select Top by rank ≤100 or apply distinct bound IDs to the global rows. Include caller separately even if filtered out. Materialize in rank order and end the snapshot before delivery. Bind every command to its transaction. Preserve UTC at millisecond precision. Reuse the expression for welcome, save and stats.

```sql
WITH candidates AS (
  SELECT r.*, row_number() OVER (
    PARTITION BY r.steam ORDER BY r.score DESC,r.misses,r.seq
  ) AS pick
  FROM rounds r JOIN players p ON p.steam=r.steam
  WHERE r.board=$board AND r.terminal='completed' AND r.invalidated=0 AND p.blocked=0
), ranked AS (
  SELECT *, row_number() OVER (ORDER BY score DESC,misses,seq) AS global_rank
  FROM candidates WHERE pick=1
)
```

- [ ] Run `Invoke-RankedCheck Server.Tests BoardQueriesTests`. Expect pass for both snapshots and all eligibility cases.
- [ ] Commit `feat(server): rank visible personal bests in the save transaction`.

### Task 4 — Inspect results from the server executable

**Files** — Create `S/Storage/{AdminCommand,AdminInspection}.cs`, `U/AdminInspectionTests.cs`. Edit `S/Program.cs`.

**Interfaces** — Consume `RankedDatabase.Open(bool readOnly)`, `StoredAudit.Check(SqliteConnection, long)` and Task 3's ranking expression. Produce `AdminCommand.Run(string[] args, string databasePath, TextWriter output, TextWriter error) -> int` with the leading `admin` removed.

- [ ] Write `Inspection_needs_neither_Steam_nor_certificate`. Run the built server DLL with `admin stats` and only a temp `Ranked__DatabasePath`. Assert `Assert.Equal(0, exit); Assert.Contains("replays=2", stdout); Assert.DoesNotContain("Steam", stderr);`. Exercise an empty path and a typo without file creation. Use direct Run calls for `verify 0`, missing IDs and malformed verbs.
- [ ] Write `Verify_all_counts_past_corruption` with three records, one damaged. Assert `Assert.Equal(1, exit); Assert.Contains("checked=3 failed=1", stdout); Assert.DoesNotContain(secret, stdout + stderr);`. Include a missing replay, orphan replay, blocked player, invalidation and an older board.
- [ ] Run `Invoke-RankedCheck Server.Tests AdminInspectionTests`. Expect missing dispatcher.
- [ ] Dispatch in Program immediately after configuration, before host validation, Steam, TLS or sockets. Validate the exact grammar before opening an existing schema. Use invariant nonnegative long round IDs including 0. Emit short usage on stderr and exit 2 for syntax, 1 for missing targets, audit or operational failures, 0 for success. Catch and sanitize boundary failures.
- [ ] Implement `stats` aggregate counts for players, blocked players, completions, aborts, invalidations, replays and current eligible players. For `verify all`, iterate the union of both ID sets, inspecting one pair at a time. Print counts and bounded named categories per failed ID. Keep verification read-only.
- [ ] Run `Invoke-RankedCheck Server.Tests AdminInspectionTests`. Expect pass including process exit and log hygiene.
- [ ] Commit `feat(server): inspect and verify ranked data from local commands`.

### Task 5 — Moderate, back up and erase safely

**Files** — Create `S/Storage/{AdminChanges,RankedBackup}.cs`, `U/AdminChangesTests.cs`, `docs/ranked-admin.md`. Edit `S/Storage/AdminCommand.cs`.

**Interfaces** — Extend Task 4's Run. Consume `RankedDatabase.AcquireMaintenance()`. Produce `RankedBackup.Create(RankedDatabase source, string destination) -> void` and `AdminChanges.Run(RankedDatabase database, string[] args, TextWriter output) -> int` for validated verbs.

- [ ] Write `First_reason_and_preemptive_block_survive`. Invalidate twice, block ulong.MaxValue before first login, then block an active player. Assert `Assert.Equal("first", reason); Assert.True(preLogin.Blocked); Assert.Null(whileBlocked.Rank); Assert.Equal(2, restored.Rank);` after unblock and fallback. Cover bad IDs, missing reason, quoted reasons, missing target and repeated block/unblock.
- [ ] Write `Forget_requires_exclusive_confirm`. Assert `Assert.Equal(0, preview); Assert.Equal(1, confirmedWhileServing); Assert.Equal((0, 0, 0), remainingPlayerRoundReplayCounts);` after an offline confirmed erase spanning two boards. Check another player and a fresh unblocked login.
- [ ] Write `Live_WAL_backup_reopens_without_sidecars`. Keep a reader open during a later commit. Verify the copy independently with `Assert.Equal(0, verifyExit); Assert.Equal(sourceCounts, copyCounts);`. Refuse existing destination, source aliases and failed verification without damaging prior files.
- [ ] Run `Invoke-RankedCheck Server.Tests AdminChangesTests`. Expect unrecognized commands.
- [ ] Implement parameterized, short transactions for `invalidate <roundId> <reason>`, `block <steamId> [reason]` and `unblock <steamId>`. Validate positive canonical ulong IDs. Keep the first invalidation reason and all replays. Blocking affects reads and future logins immediately. Leave active sessions connected.
- [ ] Implement `forget <steamId>` as counts only. For the exact trailing `--confirm`, acquire the startup lease before opening for writes. Delete rounds across boards with cascading replay deletion and the player including block decision atomically. Report counts without sensitive data.
- [ ] Implement `backup <path>` with exclusive CreateNew reservation and [SQLite online backup](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/backup). Account for temporary writer contention. Close and reopen the standalone copy, check integrity, foreign keys and schema, then run verify all. Retain the source unchanged. Document these commands, exit codes, access restrictions, restore to an isolated directory, comparison with stats and independent retention of logs and backups. Explain the hash's integrity limits.
- [ ] Run `Invoke-RankedCheck Server.Tests AdminChangesTests`. Expect pass including restore rehearsal.
- [ ] Commit `feat(server): add local moderation backup and guarded deletion`.

### Task 6 — Define bounded lobby frames

**Files** — Edit `P/{RankedClientMessages,RankedServerMessages,RankedProtocol,RankedPayloadLimits,RankedJsonContext}.cs`. Create `PT/LeaderboardCodecTests.cs`. Keep the existing `RankedCodec` entry points.

**Interfaces** — Add required init properties following the polymorphic records in P. The shapes below name types and members. Continue using the existing client/server `Encode`, `DecodeClient` and `DecodeServer` overloads.

```text
leaderboard      LeaderboardMessage     (int RequestId, string Kind, int Part, bool Last, ulong[] FriendIds)
leaderboardPage  LeaderboardPageMessage (int RequestId, string Kind, string BoardId, int Page, bool Last,
                                         LeaderboardEntryDto[] Entries, LeaderboardEntryDto? YourEntry)
leaderboardBusy  LeaderboardBusyMessage (int RequestId)
                 LeaderboardEntryDto    (int Rank, ulong SteamId, int Score, int Misses, string AchievedUtc)
```

- [ ] Write `Worst_case_frames_round_trip` with int.MaxValue request ID, 125 full-width ulong IDs, and separately 20 distinct full-width entries plus an own entry, maximal valid numeric fields, UTC milliseconds and current board. Assert `Assert.InRange(request.Length, 1, 4096); Assert.InRange(reply.Length, 1, 4096); Assert.True(RankedCodec.DecodeClient(request).Ok); Assert.True(RankedCodec.DecodeServer(reply).Ok);`. Verify numeric IDs including ulong.MaxValue.
- [ ] Write `Invalid_shapes_fail_strict_decoding`. For wrong type, duplicate/unknown field, null arrays/elements, excess depth, 4097 bytes, signed/zero IDs, part 2, oversized or short non-final chunks, bad time, bad kind, invalid rank, page 5 top or 13 friends, assert `Assert.False(decoded.Ok);`. Round-trip busy and both new error codes.
- [ ] Run `Invoke-RankedCheck Protocol.Tests LeaderboardCodecTests`. Expect missing frames.
- [ ] Register discriminators and source-generated metadata. Allow only positive request IDs, `top` with empty final part 0, `friends` with 0–125 final IDs at part 0 or 125 followed by 1–125 at final part 1. Enforce per-frame bounds and nonnegative counters without throwing from Validate.
- [ ] Require 20 rows on non-final pages, 1–20 on final pages except empty final page zero. Cap top at 5 pages/100 rows and friends at 13/250, enforcing the smaller final capacity. Require positive ranks and exact invariant `yyyy-MM-dd'T'HH:mm:ss.fff'Z'` UTC. Add known `saveFailed` and `saveUnconfirmed` codes. Leave version activation to Task 12.
- [ ] Run `Invoke-RankedCheck Protocol.Tests Ranked` and `Invoke-RankedCheck Protocol.Tests LeaderboardCodecTests`. Expect all old and new frames green.
- [ ] Commit `feat(protocol): define bounded leaderboard frames and save errors`.

### Task 7 — Isolate the single writer and classify failures

**Files** — Create `S/Rounds/{RankedWriter,SaveOutcome}.cs`, `U/RankedWriterTests.cs`. Edit `S/Storage/RankedStore.cs`, `S/Rounds/{IRoundStore,InMemoryRoundStore}.cs`, `S/Stats/{ServerStats,ServerStatsLog}.cs`, `U/{PlayerConnectionOverflowTests,ServerStatsTests}.cs`, `S/Connections/PlayerConnection.cs` for the changed Save signature.

**Interfaces** — Make `IRoundStore` expose all four Task 3 methods. Implement in RankedStore and explicit test stores. Keep `InMemoryRoundStore.Snapshot()` and return no best/rank from that fixture. Use RankedStore for tests asserting real standings. Produce `RankedWriter(IRoundStore store, int capacity, ServerStats stats, ILogger<RankedWriter> logger)`, `Task<SaveOutcome> Submit(RankedRoundRecord record, DateTimeOffset finishedUtc)`, `bool Healthy`, `long[] PendingIds`, `Task<bool> FinishAsync(CancellationToken limit)`. Outcome is `SaveOutcome(SaveReceipt? Receipt, string? ErrorCode)`, exactly one non-null.

- [ ] Write `Held_write_preserves_FIFO_and_reserved_capacity`. Gate the first Save using a test barrier. Submit 32 distinct records, assert `Assert.False(last.IsCompleted); Assert.Equal(32, writer.PendingIds.Length);` then release and assert `Assert.Equal(submittedIds, observedIds); Assert.Equal(1, maxConcurrentSaves);`. Cover collision without dropping the first job and independent lobby work.
- [ ] Write `Post_commit_fault_is_uncertain_and_never_replayed`. Inject a throwing commit delegate after a real commit. Assert `Assert.Equal("saveUnconfirmed", result.ErrorCode); Assert.Null(result.Receipt); Assert.Equal(1, persistedCount); Assert.Equal(1, attempts);`. For definite precommit failure expect `Assert.Equal("saveFailed", result.ErrorCode); Assert.False(writer.Healthy);`. Test failed then successful probe and sanitized counter/logs.
- [ ] Run `Invoke-RankedCheck Server.Tests RankedWriterTests`. Expect missing writer.
- [ ] Introduce the Task 3 store interface and adapt existing call sites to compile. Give RankedStore an internal testable commit boundary `Action<SqliteTransaction>` defaulting to Commit. Classify known precommit or confirmed rollback failure separately from a thrown commit with unknown outcome. Protect successful receipts from cleanup faults.
- [ ] Use one bounded FIFO Channel with a dedicated consumer for [synchronous SQLite operations](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/async). Use TryWrite, asynchronous continuations and per-submission tracking even for duplicate IDs. Treat impossible admission failure as a counted failure. Never cancel accepted work on socket loss. Complete each waiter once.
- [ ] On failure record the ID, safe category and failure count, mark unhealthy, then try one probe per second on the writer until successful or stopping. FinishAsync seals intake, stops probes and waits within its limit. On timeout return false with pending IDs still inspectable. No repeat saves.
- [ ] Run `Invoke-RankedCheck Server.Tests "RankedWriterTests|ServerStatsTests|PlayerConnectionOverflowTests"`. Expect pass and no blocked threads at teardown.
- [ ] Commit `feat(server): serialize reserved saves and report uncertain commits`.

### Task 8 — Settle each round on its original connection

**Files** — Edit `S/{RankedServerHost,Connections/PlayerConnection,Connections/ConnectionRegistry,Rounds/RoundMessages}.cs`, `U/{PlayerConnectionOverflowTests,RoundMessagesTests}.cs`, `H/TestServer.cs`. Create `H/GatedRoundStore.cs`, `I/SaveDeliveryTests.cs`.

**Interfaces** — Inject the singleton Task 7 writer alongside IRoundStore. Add `RoundMessages.Settled(long roundId, RoundEndedEvent ended, SaveReceipt receipt) -> RoundEndedMessage`. Add trailing `IRoundStore? roundStore = null` to `TestServer.StartAsync` and preserve existing memory fixture access for default callers. Define `IRoundCount` with `int RunningRounds { get; }` on ConnectionRegistry, alias the same instance in DI and expose `TestServer.RunningRounds` through it. Keep PlayerConnection internal. Produce `GatedRoundStore(IRoundStore inner)` with `Task Entered`, `void Release()` and `int Submissions` to hold the first save deterministically.

- [ ] Write `No_result_until_commit_on_either_path` for WSS and bound channel. Hold an ending record, observe the preceding decision, pong and another player's target, request another start, then release. Assert `Assert.Empty(earlyEnds); Assert.Equal("busy", refusal.Code); Assert.Equal(id, Assert.Single(ends).RoundId); Assert.Equal(1, store.Submissions);`. Repeat with late shots, stop, disconnect, outbox overflow and both save errors.
- [ ] Write `Replacement_cannot_receive_old_result` using two sessions for the same ID and two places. Hold the old abort past the delivery window while the new round runs. Assert `Assert.Equal(2, heldPlaces); Assert.DoesNotContain(replacementEnds, e => e.RoundId == oldId); Assert.Equal(1, server.RunningRounds);` after release. For prompt abort commits assert terminal before policy error on WSS and a channel flush before teardown. Cover withdrawal, rate limit, malformed input, timeout and failure.
- [ ] Run `Invoke-RankedCheck Ranked.IntegrationTests SaveDeliveryTests`. Expect premature delivery or missing gate.
- [ ] Register one writer per host. Supply both store and writer to the PlayerConnection constructor and its overflow fixture. Detach the frozen record and terminal event in AfterRoundCallLocked, capture UTC and original path, clear with keepPlace, enqueue prior decisions in order, and submit once without awaiting under the lock. Forbid channel migration and new starts during settlement. Keep pings working. Reject starts while unhealthy. Skip subsequent terminal mutation.
- [ ] Add `Task SettleAsync(long id, Task<SaveOutcome> write)` in PlayerConnection, running the completion outside the submitting call and reacquiring the gate only to apply it. Check the same pending operation and original connection. Use Settled to copy rank/newBest onto the event result only on success. Send closing WSS save errors on failure. One owner releases the reservation exactly once at settlement or after drain acknowledgement.
- [ ] Split BeginCloseLocked into immediate revocation/sign-out and final delivery teardown. Freeze the first close reason. For a usable path allow at most 2 s for settlement, bounded by shutdown. For an abort keep the original policy error on failure or timeout. For an already completed round prefer the result or save error, using saveUnconfirmed at the delivery deadline. Queue WSS terminal first or flush BoundChannel before WSS close. On dead transport skip waiting. Observe the write independently and release only when settled.
- [ ] Run `Invoke-RankedCheck Ranked.IntegrationTests "SaveDeliveryTests|RoundWiringTests|ChannelRoundTests|LimitsTests"` and `Invoke-RankedCheck Server.Tests "RoundMessagesTests|PlayerConnectionOverflowTests"`. Expect pass on both paths.
- [ ] Commit `feat(server): send terminal results only after settlement`.

### Task 9 — Drain writes before stopping the listener

**Files** — Edit `S/{ShutdownDrain,RankedServerHost,Connections/PlayerConnection,Program}.cs`, `I/ShutdownTests.cs`, `H/TestServer.cs`. Create `S/Rounds/ShutdownStatus.cs`.

**Interfaces** — Use `ConnectionRegistry<PlayerConnection>.WhenNoRoundsAsync(CancellationToken)` and Task 7 FinishAsync. Produce a host-owned `ShutdownStatus` with `bool Failed` and `long[] UnfinishedIds` readable after RunAsync.

- [ ] Write `Drain_includes_already_pending_save` on both transports. Begin shutdown with a gated save, assert `Assert.False(stop.IsCompleted);`, release, then assert `Assert.Single(ends); Assert.Equal(0, server.RunningRounds); Assert.False(status.Failed);`. Exercise channel ack loss and its 2 s grace.
- [ ] Write `Cutoff_waits_for_abort_delivery_but_bounds_flush` with zero drain and a gated abort. Assert `Assert.True(listenerOpenAtFlush); Assert.True(status.Failed); Assert.Contains(id, status.UnfinishedIds);` in the forced timeout case. Include timely commit, dead socket, externally shortened host deadline and a save failure during flush.
- [ ] Run `Invoke-RankedCheck Ranked.IntegrationTests ShutdownTests`. Expect missing pending-write handling.
- [ ] Keep the current 70 s default in StoppingAsync. DrainStarted must recognize pending saves. Begin the existing result sequence/grace logic only on committed channel delivery. Count delivery waits until the final post or timeout, including a drain that starts while the record is queued. At EndDrain enqueue remaining aborts before sealing the writer. Continue listener and scheduler until close delivery waits settle.
- [ ] Use one shared final deadline of at most 12 s inside the host's existing 15 s margin, linked to host cancellation. Await pending deliveries and FinishAsync concurrently. Preserve failure status for failed flush or unfinished IDs, sanitize logs, dispose listener last and propagate exit 1 from Program. Never block subsequent disposal on an unbounded writer join.
- [ ] Run `Invoke-RankedCheck Ranked.IntegrationTests ShutdownTests`. Expect pass including existing result acknowledgement tests.
- [ ] Commit `fix(server): include pending saves and channel delivery in shutdown`.

### Task 10 — Admit signed-in lookups and serve one snapshot

**Files** — Create `S/Connections/LeaderboardRequest.cs`, `I/LeaderboardTests.cs`. Edit `S/Connections/PlayerConnection.cs`, `I/{HandshakeTests,ChannelBindingTests}.cs`, `H/GatedRoundStore.cs`.

**Interfaces** — Consume Task 3 CheckIn and ReadBoard via IRoundStore and Task 6 frames. Produce `LeaderboardRequest.Accept(LeaderboardMessage part, long nowUs, bool busy) -> QueryDecision`, `bool Expired(long nowUs)` and `bool Assembling`. Decision is `QueryDecision(string Status, int RequestId, string Kind, ulong[]? Filter)` with statuses `partial`, `ready`, `busy` or `invalid`.

- [ ] Write `Lookup_runs_after_verification_before_welcome`. Inject delayed check-in and withdrawal. Assert `Assert.Null(lateWelcome); Assert.Equal(1, disposedSessions);`. Include DB outage, preemptive block, external block list, replacement, welcome with and without a best and a ping during a held lookup.
- [ ] Write `Refused_part_zero_stays_refused`. Hold query 1, send 125 IDs for query 2, complete query 1 then send the rest. Assert `Assert.Equal(2, Assert.Single(busy).RequestId); Assert.Equal(1, lookupCount);`. Cover save-in-progress, interleaving, repeated IDs, part timeout at 5 s, unsigned, mid-play, wrong path, starts while busy and disconnect cleanup.
- [ ] Write `Full_queries_stay_on_WSS_after_bind` using actual codecs. Assert `Assert.Equal(5, topPages.Count); Assert.Equal(13, friendPages.Count); Assert.Equal(250, friendPages.Sum(p => p.Entries.Length)); Assert.All(friendPages, p => Assert.Equal(own, p.YourEntry));`. Include zero friends, duplicates across parts and own rank 101. Change one player's visibility after the first page is posted and assert `Assert.Equal(beforeChangeIds, pageIds);` for the completed reply.
- [ ] Run `Invoke-RankedCheck Ranked.IntegrationTests "LeaderboardTests|HandshakeTests"`. Expect missing responses.
- [ ] In VerifyAsync run block checks and CheckIn on worker time after Steam succeeds. Recheck connection state and withdrawal under the gate before accepting the returned Best. Dispose stale sessions. Fail closed on lookup failure.
- [ ] In OnReadyMessageLocked apply the limiter, then enforce WSS and idle state. Track increasing positive IDs, matching ordered parts, at most 250 IDs before deduplication, one 5 s monotonic deadline and refusal captured at part zero. Close protocol violations. Send a single matching busy after validating the last refused part. Refuse starts during assembly, read or save.
- [ ] Run one accepted lookup off the scheduler and lock. Use caller identity from the connection. Materialize rows once, split into ordered 20-entry pages with repeated own row and board, and post via WSS under existing backpressure. Send one final empty page for zero results. Discard late work on close. Close with sanitized internalError on read failure.
- [ ] Run `Invoke-RankedCheck Ranked.IntegrationTests "LeaderboardTests|HandshakeTests|ChannelBindingTests"`. Expect pass.
- [ ] Commit `feat(server): serve authenticated global and friends standings`.

### Task 11 — Assemble complete boards in ClientCore

**Files** — Create `C/LeaderboardClient.cs`, `CT/LeaderboardClientTests.cs`. Edit `C/RankedConnection.cs`, `D/ChannelRankedTransport.cs`, `I/ChannelTransportTests.cs`.

**Interfaces** — Consume Task 6 frames, RankedConnection.Post and Welcome. Produce `RankedConnection.TryDequeueLobby(out RankedServerMessage message) -> bool`, `LeaderboardClient(RankedConnection connection)`, `int Begin(ulong[]? friends)`, `BoardReply? Pump()`, `bool Pending` and `BoardReply(int RequestId, string Kind, bool Busy, LeaderboardEntryDto[] Entries, LeaderboardEntryDto? YourEntry)`. Null Begin argument means Top. A protocol inconsistency throws `InvalidDataException` for the owning coordinator to disconnect.

- [ ] Write `Session_pump_cannot_steal_pages`. Interleave ping, round event and pages, pump the session, assert `Assert.Null(board.Pump()); Assert.True(board.Pending);` before the last page, then `Assert.Equal(250, reply.Entries.Length); Assert.False(board.Pending);`. Check one empty result, 100 rows, 125/126/250 IDs and one matching recoverable busy.
- [ ] Write `Ignore_obsolete_but_reject_inconsistent_current_reply`. Assert `Assert.Null(board.Pump());` for an old ID and `Assert.Throws<InvalidDataException>(() => board.Pump());` for future ID, wrong kind/board, duplicate Steam ID, bad page or rank order, changed own row, wrong caller, out-of-filter friend or cap overflow. Verify wrong-path refusal at the transport.
- [ ] Run `Invoke-RankedCheck ClientCore.Tests LeaderboardClientTests`. Expect missing client.
- [ ] Demultiplex lobby replies in OnReceived before the round inbox. Leave ping handling immediate. Enforce WSS for both lobby directions even when bound. Keep all other messages and receipt times intact.
- [ ] Implement one outstanding request per connection. Allocate checked increasing IDs, post ordered chunks, validate each reply against Welcome and the active filter. Require contiguous Top ranks, strictly increasing global Friends ranks and agreement where the caller is listed. Return rows only after a valid final page. Ignore prior settled requests. Busy clears only the matching pending request. Never reuse state across connections.
- [ ] Run `Invoke-RankedCheck ClientCore.Tests "LeaderboardClientTests|RankedConnectionTests|RankedSessionTests"` and `Invoke-RankedCheck Ranked.IntegrationTests ChannelTransportTests`. Expect pass.
- [ ] Commit `feat(client-core): assemble correlated WSS leaderboard replies`.

### Task 12 — Activate durable v3 and prove restart recovery

**Files** — Edit `S/Program.cs`, `P/RankedProtocol.cs`, `I/{FullRoundTests,HandshakeTests,LogHygieneTests}.cs`, `CT/RankedConnectionTests.cs`, `README.md`, `docs/ranked-admin.md`. Create `docs/decisions/0004-ranked-durable-results.md`.

**Interfaces** — Wire Tasks 1–11 through the existing `RankedServerHost.Build` store parameter. The downstream contract is v3 Welcome, Task 11's LeaderboardClient and a committed RoundEndedMessage or a typed failure. No database reference enters the game.

- [ ] Write `Committed_best_survives_restart` using the existing full-round bots with fake identities and disposable file-backed hosts. Play across both paths, retain a countdown abort, stop, reopen, sign in and query. Assert `Assert.Equal(3, RankedProtocol.Version); Assert.Equal(savedRank, welcome.Best!.Rank); Assert.Equal(savedScore, own.Score); Assert.Equal(0, verifyAllExit);`. Ensure both records and their replays are present. Test failure categories without parameters, keys or exception text in logs.
- [ ] Write `Old_wire_cannot_award_memory_only_results` for an incoming v2 hello and v3 game with a simulated v2 rejection. Assert `Assert.Equal("versionMismatch", code); Assert.Empty(ends);`. Keep the existing newer-version rejection and audit older claims unchanged.
- [ ] Run `Invoke-RankedCheck Ranked.IntegrationTests "FullRoundTests|HandshakeTests|LogHygieneTests"` and `Invoke-RankedCheck ClientCore.Tests RankedConnectionTests`. Expect the version assertion to show 2.
- [ ] Switch Program to require absolute `Ranked:DatabasePath`, acquire the lease, initialize before admission and pass RankedStore. Hold the lease through shutdown. Fail startup with a short diagnostic and exit 1 on configuration or storage failure. Keep memory stores reachable only by explicit test injection. Activate wire version 3.
- [ ] Document the version boundary in ADR-0004, leaving ADR-0003 intact. Add a development example using `$env:Ranked__DatabasePath = Join-Path $PWD 'artifacts/ranked-dev.sqlite'` after creating the ignored directory. Link the admin guide and explain production storage outside the publish tree.
- [ ] Run `pwsh tools/test.ps1` on Windows and the matching Linux jobs from `.github/workflows/ci.yml` on Linux. Require locked restore, all unit and integration tests, coverage thresholds, network gate build and unchanged fixtures. Record any platform that could not run. Verify `git diff --check`.
- [ ] Commit `feat(ranked): enable durable v3 results and prove restart recovery`.

## Handoff

Plan 3 is ready for Plan 4A once the real on-disk host passes restart, audit, rollback, delivery and paging checks. Report commits, commands, results and any unavailable platform checks. No hosted deployment or human acceptance is implied.
