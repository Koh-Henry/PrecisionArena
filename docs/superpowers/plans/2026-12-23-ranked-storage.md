# Ranked Storage, Board and Admin Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every ranked round is stored in SQLite with its replay, players get an official result with a rank only once it is stored, the game can read the board, and the owner can run admin commands.

**Architecture:**
- **Storage:** `RankedDatabase` owns the file, schema and connection settings. `SqliteRoundStore` does the game's reads and writes on it. `AdminCli` does the owner's.
- **Off the hot path:** `RoundWriter` is one thread that saves rounds. `PlayerConnection` holds a completed round's `roundEnded` until the writer calls back. `StoreWatch` checks blocks, forgets and disk space once a second.
- **Engine-free:** packing a replay and checking a stored round live in `PrecisionArena.Ranked`.

**Tech stack:** .NET 10 (SDK 10.0.403), ASP.NET Core Kestrel, xUnit 2.9.3, `Microsoft.Data.Sqlite` `[10.0.16]` (new).

**Spec:** `docs/superpowers/specs/2026-12-23-ranked-storage-design.md` (read it with this plan).

## Context
- **Merged and working:** ranked rounds over WSS and the UDP channel, Steam sign-in, limits, the drain, `RankedAudit`, and `RankedRecordSerializer`. `RoundEndedMessage` already has `NewBest` and `Rank`, and `WelcomeMessage` already has `Best`; the server fills them with placeholders.
- **Baseline on 2026-12-23 at `f1e981b`, linux-arm64:** 1,345 tests pass and 2 are skipped across the seven projects listed under Verification.
- **Out of scope:** everything under `client/`, `ISteamIdentity`, deployment and the runbook (plan 4).

## Global constraints
- `Directory.Build.props` applies: Nullable on, ImplicitUsings off, warnings are errors.
- Shared code and `server/PrecisionArena.Ranked` stay engine-free and never reference SQLite.
- **No store call runs under `PlayerConnection._gate`.** The writer calls back holding no lock.
- Every SQL value is a parameter. The only text put into SQL is a constant from the source.
- Logs and admin output never contain a ticket, a private key, a round key or replay JSON.
- Golden fixtures in `tests/fixtures/` don't change.
- Changed `packages.lock.json` files are committed; restores use `--locked-mode`.
- Tests use the repo's sentence-with-underscores names. Each test file gets its own temporary folder.
- Commits are small Conventional Commits with no AI attribution. Commit through `git-manager`.
- On the VPS, first run `export PATH=$HOME/.dotnet:$PATH DOTNET_ROOT=$HOME/.dotnet`.

## File map

| File | Responsibility | Task |
|---|---|---|
| `shared/Protocol/Ranked/RankedClientMessages.cs`, `RankedServerMessages.cs`, `RankedPayloadLimits.cs`, `RankedProtocol.cs` | leaderboard messages and rules | 1 (version bump: 7) |
| `shared/ClientCore/Ranked/RankedConnection.cs` | a separate queue for board pages | 1 |
| `server/PrecisionArena.Server/Storage/RankedDatabase.cs` | open, create, migrate, connection settings | 2 |
| `server/PrecisionArena.Server/Storage/StoreTypes.cs` | `PlayerSignIn`, `SavedRound`, `PlayerAccess` | 2 |
| `server/PrecisionArena.Ranked/Replay/StoredReplay.cs` | gzip and hash; bounded unpacking | 3 |
| `server/PrecisionArena.Ranked/Replay/StoredRoundAudit.cs` | a stored row and its replay checked together | 3 |
| `server/PrecisionArena.Server/Storage/SqliteRoundStore.cs` | sign-in, save, board reads, block lookup | 4 |
| `server/PrecisionArena.Server/Rounds/RoundWriter.cs` | the save queue and its thread | 5 |
| `server/PrecisionArena.Server/Rounds/RoundStartLimiter.cs` | start limit per Steam ID | 5 |
| `server/PrecisionArena.Server/Storage/StoreWatch.cs` | the once-a-second check | 5 |
| `server/PrecisionArena.Server/Connections/ConnectionRegistry.cs` | `SignedIn()` snapshot | 5 |
| `server/PrecisionArena.Server/Connections/PlayerConnection.cs` | the pending result; then board, blocks and limits | 6, then 7 |
| `server/PrecisionArena.Server/Rounds/IRoundStore.cs` | the new interface | 6 |
| `server/PrecisionArena.Server/RankedServerHost.cs`, `RankedServerOptions.cs`, `Program.cs` | wiring | 6 (`Program.cs` admin branch: 9) |
| `tests/Ranked.TestSupport/TestStore.cs`, `TestServer.cs`, `StoredRounds.cs` | the SQLite store with test controls | 6 |
| `server/PrecisionArena.Server/Admin/AdminCli.cs`, `Admin/AdminDatabase.cs` | arguments and output; the SQL | 8 |

**Deleted in Task 6:** `Identity/IBlockList.cs`, `Rounds/InMemoryRoundStore.cs`.

## Execution order

```
PR A  feature/ranked-storage-core      1 ─┐
      (adds code nothing uses yet)     2 ─┼─► 4 ─┐
                                       3 ─┘   5 ─┴─► A-check
PR B  feature/ranked-storage           6 ─► 7 ─┐
      (turns it on)                    8 ──────┴─► 9 ─► 10 security review ─► B-check
```

- **Wave 1:** Tasks 1, 2 and 3 in parallel. No shared files.
- **Wave 2:** Tasks 4 and 5 in parallel, after wave 1 is merged. Task 5 takes delegates, so it doesn't need Task 4.
- **Wave 3:** Tasks 6 and 8 in parallel, after PR A.
- **Then:** 7 after 6, because both edit `PlayerConnection.cs`. 9 after 7 and 8. 10 last.

**Swarm rules.** One implementer (Sonnet) per task, each in its own worktree on a branch from the PR branch. The lead merges each branch before the next wave starts. Every agent takes a `ws-admit` ticket and releases it. Only one runs a build at a time on this host, so an agent takes a `build` ticket before `dotnet`. At most three agents run at once: more would share files.

**Why two PRs:** PR A changes no behaviour, so it is safe to merge early, and it gives the ranked-screens work the leaderboard message types. PR B carries all the risk.

---

## PR A — `feature/ranked-storage-core`

### Task 1: Leaderboard messages

**Files:**
- Modify: `shared/Protocol/Ranked/RankedClientMessages.cs`, `RankedServerMessages.cs`, `RankedPayloadLimits.cs`, `RankedProtocol.cs`
- Modify: `shared/ClientCore/Ranked/RankedConnection.cs`
- Test: create `tests/Protocol.Tests/LeaderboardMessageTests.cs`; modify `tests/ClientCore.Tests/RankedConnectionTests.cs`

**Interfaces produced** (used by Tasks 4 and 7):

```csharp
// RankedClientMessages.cs, plus [JsonDerivedType(typeof(LeaderboardMessage), "leaderboard")] on RankedClientMessage
/// <summary>Asks for one page of the board. Lobby only, and always over WSS.</summary>
public sealed record LeaderboardMessage : RankedClientMessage
{
    public required int RequestId { get; init; }
    public required string Kind { get; init; }
    public required int Offset { get; init; }
    public required IReadOnlyList<ulong> FriendIds { get; init; }
}

// RankedServerMessages.cs, plus [JsonDerivedType(typeof(LeaderboardPageMessage), "leaderboardPage")] on RankedServerMessage
public sealed record LeaderboardEntryDto
{
    public required int Rank { get; init; }
    public required ulong SteamId { get; init; }
    public required int Score { get; init; }
    public required int Misses { get; init; }

    /// <summary>When the round was stored, in Unix milliseconds (UTC).</summary>
    public required long AchievedUtcMs { get; init; }
}

/// <summary>Answers one <c>leaderboard</c>. With <see cref="Refused"/> set there are no entries.</summary>
public sealed record LeaderboardPageMessage : RankedServerMessage
{
    public required int RequestId { get; init; }
    public required IReadOnlyList<LeaderboardEntryDto> Entries { get; init; }
    public required LeaderboardEntryDto? YourEntry { get; init; }
    public required string? Refused { get; init; }
}

// RankedProtocol.cs
public const int LeaderboardPageSize = 25;   // in RankedProtocol
public const int LeaderboardTopCount = 100;  // in RankedProtocol

public static class RankedLeaderboardKinds
{
    public const string Top = "top";
    public const string Friends = "friends";
}

public static class RankedBoardRefusals
{
    public const string Busy = "busy";
    public const string RateLimited = "rateLimited";
    public const string Unavailable = "unavailable";

    public static bool IsKnown(string? refusal) => refusal is Busy or RateLimited or Unavailable;
}

// RankedConnection.cs
public bool TryDequeueLeaderboard(out LeaderboardPageMessage page);
```

`RankedProtocol.Version` stays 2 here. Task 7 changes it, together with the server's answer.

- [ ] **Step 1: Write the failing protocol tests.** In `LeaderboardMessageTests.cs`:

```csharp
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public class LeaderboardMessageTests
{
    private const long MaxUtcMs = 253_402_300_799_999;

    private static LeaderboardMessage Top(int offset = 0) =>
        new() { RequestId = 1, Kind = RankedLeaderboardKinds.Top, Offset = offset, FriendIds = [] };

    private static LeaderboardMessage Friends(params ulong[] ids) =>
        new() { RequestId = 1, Kind = RankedLeaderboardKinds.Friends, Offset = 0, FriendIds = ids };

    private static LeaderboardEntryDto Entry(int rank, ulong steamId) =>
        new() { Rank = rank, SteamId = steamId, Score = 100, Misses = 1, AchievedUtcMs = 1_798_000_000_000 };

    private static LeaderboardPageMessage Page(params LeaderboardEntryDto[] entries) =>
        new() { RequestId = 1, Entries = entries, YourEntry = null, Refused = null };

    private static ulong[] Ids(int count) => Enumerable.Range(0, count).Select(i => ulong.MaxValue - (ulong)i).ToArray();

    [Fact]
    public void Leaderboard_messages_round_trip_byte_for_byte()
    {
        // Records holding lists compare by reference, so the bytes are compared instead.
        byte[] request = RankedCodec.Encode(Friends(1, 2));
        Assert.Equal(request, RankedCodec.Encode(RankedCodec.DecodeClient(request).Message!));
        byte[] page = RankedCodec.Encode(Page(Entry(1, 5), Entry(2, 6)) with { YourEntry = Entry(2, 6) });
        Assert.Equal(page, RankedCodec.Encode(RankedCodec.DecodeServer(page).Message!));
        Assert.StartsWith("{\"type\":\"leaderboardPage\"", Encoding.UTF8.GetString(page));
    }

    [Fact]
    public void A_full_page_and_a_full_request_fit_in_one_frame()
    {
        var largest = new LeaderboardEntryDto
        {
            Rank = int.MaxValue, SteamId = ulong.MaxValue, Score = int.MaxValue, Misses = int.MaxValue, AchievedUtcMs = MaxUtcMs,
        };
        var page = new LeaderboardPageMessage
        {
            RequestId = int.MaxValue,
            Entries = Ids(RankedProtocol.LeaderboardPageSize).Select(id => largest with { SteamId = id }).ToArray(),
            YourEntry = largest,
            Refused = null,
        };
        byte[] pageBytes = RankedCodec.Encode(page);
        byte[] requestBytes = RankedCodec.Encode(Friends(Ids(RankedProtocol.LeaderboardPageSize)) with { RequestId = int.MaxValue });

        Assert.True(pageBytes.Length <= RankedProtocol.MaxFrameBytes, $"{pageBytes.Length} bytes");
        Assert.True(requestBytes.Length <= RankedProtocol.MaxFrameBytes, $"{requestBytes.Length} bytes");
        Assert.True(RankedCodec.DecodeServer(pageBytes).Ok);
        Assert.True(RankedCodec.DecodeClient(requestBytes).Ok);
    }

    public static IEnumerable<object?[]> Requests()
    {
        yield return [Top(), null];
        yield return [Top(75), null];
        yield return [Friends(), null];
        yield return [Friends(Ids(25)), null];
        yield return [Top() with { RequestId = -1 }, "RequestId must be >= 0"];
        yield return [Top() with { Kind = "all" }, "Kind unknown"];
        yield return [Top(10), "Offset out of range"];
        yield return [Top(100), "Offset out of range"];
        yield return [Top(-25), "Offset out of range"];
        yield return [Top() with { FriendIds = [1] }, "FriendIds must be empty for top"];
        yield return [Friends(1) with { Offset = 25 }, "Offset out of range"];
        yield return [Friends(Ids(26)), "FriendIds too long"];
        yield return [Friends(0), "FriendIds holds a zero"];
        yield return [Friends(7, 7), "FriendIds holds a repeat"];
        yield return [Top() with { FriendIds = null! }, "FriendIds is null"];
    }

    [Theory, MemberData(nameof(Requests))]
    public void Leaderboard_request_rules(LeaderboardMessage message, string? error) =>
        Assert.Equal(error, RankedPayloadLimits.Validate(message));

    public static IEnumerable<object?[]> Pages()
    {
        yield return [Page(), null];
        yield return [Page(Entry(1, 5), Entry(1, 6)), null];
        yield return [Page() with { Refused = RankedBoardRefusals.Busy }, null];
        yield return [Page() with { RequestId = -1 }, "RequestId must be >= 0"];
        yield return [Page() with { Entries = null! }, "Entries is null"];
        yield return [Page(Ids(26).Select(id => Entry(1, id)).ToArray()), "Entries too long"];
        yield return [Page([null!]), "Entry is null"];
        yield return [Page(Entry(2, 5), Entry(1, 6)), "Entries out of order"];
        yield return [Page(Entry(1, 5), Entry(2, 5)), "Entries holds a repeat"];
        yield return [Page(Entry(0, 5)), "Entry.Rank out of range"];
        yield return [Page(Entry(1, 0)), "Entry.SteamId out of range"];
        yield return [Page(Entry(1, 5) with { Score = -1 }), "Entry.Score must be >= 0"];
        yield return [Page(Entry(1, 5) with { Misses = -1 }), "Entry.Misses must be >= 0"];
        yield return [Page(Entry(1, 5) with { AchievedUtcMs = MaxUtcMs + 1 }), "Entry.AchievedUtcMs out of range"];
        yield return [Page() with { YourEntry = Entry(0, 5) }, "Entry.Rank out of range"];
        yield return [Page() with { Refused = "tired" }, "Refused unknown"];
        yield return [Page(Entry(1, 5)) with { Refused = RankedBoardRefusals.Busy }, "a refusal carries no entries"];
        yield return [Page() with { YourEntry = Entry(1, 5), Refused = RankedBoardRefusals.Busy }, "a refusal carries no entries"];
    }

    [Theory, MemberData(nameof(Pages))]
    public void Leaderboard_page_rules(LeaderboardPageMessage message, string? error) =>
        Assert.Equal(error, RankedPayloadLimits.Validate(message));
}
```

- [ ] **Step 2: Run and see it fail** — `dotnet test tests/Protocol.Tests --filter LeaderboardMessageTests` → build error: `LeaderboardMessage` not found.
- [ ] **Step 3: Add the types above, then the rules** in `RankedPayloadLimits.cs`. Add `LeaderboardMessage m => ValidateLeaderboard(m),` and `LeaderboardPageMessage m => ValidateLeaderboardPage(m),` to the two switches, and:

```csharp
private const long MaxUtcMs = 253_402_300_799_999; // 9999-12-31T23:59:59.999Z

private static string? ValidateLeaderboard(LeaderboardMessage m)
{
    if (Count("RequestId", m.RequestId) is { } badId)
        return badId;
    if (m.Kind is not (RankedLeaderboardKinds.Top or RankedLeaderboardKinds.Friends))
        return "Kind unknown";
    if (m.FriendIds is null)
        return "FriendIds is null";
    bool top = m.Kind == RankedLeaderboardKinds.Top;
    bool offsetOk = top
        ? m.Offset >= 0 && m.Offset < RankedProtocol.LeaderboardTopCount && m.Offset % RankedProtocol.LeaderboardPageSize == 0
        : m.Offset == 0;
    if (!offsetOk)
        return "Offset out of range";
    if (top)
        return m.FriendIds.Count == 0 ? null : "FriendIds must be empty for top";
    if (m.FriendIds.Count > RankedProtocol.LeaderboardPageSize)
        return "FriendIds too long";
    var seen = new HashSet<ulong>();
    foreach (ulong id in m.FriendIds)
    {
        if (id == 0)
            return "FriendIds holds a zero";
        if (!seen.Add(id))
            return "FriendIds holds a repeat";
    }
    return null;
}

private static string? ValidateLeaderboardPage(LeaderboardPageMessage m)
{
    if (Count("RequestId", m.RequestId) is { } badId)
        return badId;
    if (m.Entries is null)
        return "Entries is null";
    if (m.Refused is not null)
    {
        if (!RankedBoardRefusals.IsKnown(m.Refused))
            return "Refused unknown";
        return m.Entries.Count == 0 && m.YourEntry is null ? null : "a refusal carries no entries";
    }
    if (m.Entries.Count > RankedProtocol.LeaderboardPageSize)
        return "Entries too long";
    var seen = new HashSet<ulong>();
    int lastRank = 0;
    foreach (LeaderboardEntryDto entry in m.Entries)
    {
        if (ValidateEntry(entry) is { } badEntry)
            return badEntry;
        if (entry.Rank < lastRank)
            return "Entries out of order";
        if (!seen.Add(entry.SteamId))
            return "Entries holds a repeat";
        lastRank = entry.Rank;
    }
    return m.YourEntry is null ? null : ValidateEntry(m.YourEntry);
}

private static string? ValidateEntry(LeaderboardEntryDto? e) => e is null
    ? "Entry is null"
    : Range("Entry.Rank", e.Rank, 1, int.MaxValue)
        ?? (e.SteamId == 0 ? "Entry.SteamId out of range" : null)
        ?? Count("Entry.Score", e.Score)
        ?? Count("Entry.Misses", e.Misses)
        ?? (e.AchievedUtcMs is < 0 or > MaxUtcMs ? "Entry.AchievedUtcMs out of range" : null);
```

- [ ] **Step 4: Run** the same command → PASS.
- [ ] **Step 5: Write the failing ClientCore test** in `RankedConnectionTests.cs`:

```csharp
[Fact]
public async Task A_leaderboard_page_is_queued_apart_from_round_messages()
{
    var (transport, connection, _) = await ReadyAsync();
    using (connection)
    {
        transport.Deliver(new LeaderboardPageMessage { RequestId = 7, Entries = [], YourEntry = null, Refused = null });

        Assert.False(connection.TryDequeue(out _, out _));
        Assert.True(connection.TryDequeueLeaderboard(out var page));
        Assert.Equal(7, page.RequestId);
        Assert.False(connection.TryDequeueLeaderboard(out _));
    }
}
```

- [ ] **Step 6: Implement** in `RankedConnection.cs`: a field `private readonly ConcurrentQueue<LeaderboardPageMessage> _pages = new();`, the case `case LeaderboardPageMessage page: _pages.Enqueue(page); return;` beside `PingMessage` in `OnReceived`, and:

```csharp
/// <summary>The next board page. They're kept apart because the round session drains <see cref="TryDequeue"/> and drops what it doesn't know.</summary>
public bool TryDequeueLeaderboard(out LeaderboardPageMessage page) => _pages.TryDequeue(out page!);
```

- [ ] **Step 7: Run** `dotnet test tests/Protocol.Tests` and `dotnet test tests/ClientCore.Tests` → all pass.
- [ ] **Step 8: Commit** — `feat: add the leaderboard messages`

### Task 2: The database file

**Files:**
- Modify: `server/PrecisionArena.Server/PrecisionArena.Server.csproj`, `.gitignore`, `docs/toolchain-manifest.md`
- Modify (regenerated): `packages.lock.json` in `server/PrecisionArena.Server`, `tests/Server.Tests`, `tests/Ranked.IntegrationTests`
- Create: `server/PrecisionArena.Server/Storage/RankedDatabase.cs`, `Storage/StoreTypes.cs`
- Create: `tests/Ranked.TestSupport/StoreRecords.cs`, `tests/Ranked.TestSupport/TempFolder.cs`
- Modify: `tests/Server.Tests/PrecisionArena.Server.Tests.csproj`, `tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj`
- Test: create `tests/Server.Tests/RankedDatabaseTests.cs`

**Interfaces produced:**

```csharp
// StoreTypes.cs
/// <param name="PlayerId">The database's own id. It dies with <c>forget</c>, so a save that is late for a forgotten player fails.</param>
public sealed record PlayerSignIn(long PlayerId, bool Blocked, BestEntryDto? Best);
public sealed record SavedRound(bool NewBest, int? Rank);
public enum PlayerAccess { Allowed, Blocked, Forgotten }

// RankedDatabase.cs
public sealed class RankedDatabaseException : Exception;     // (string message, Exception? inner = null)
public sealed class RankedDatabase
{
    public const int ApplicationId = 0x50415244; // "PARD"
    public const int SchemaVersion = 1;
    public string Path { get; }
    public static RankedDatabase OpenForServer(string path); // creates or migrates
    public static RankedDatabase OpenForAdmin(string path);  // an existing database of this version, or throws
    public SqliteConnection Connect();                       // the caller disposes it
}
```

This task builds without Task 1: `BestEntryDto` exists already, and `BoardPage`, which needs Task 1's `LeaderboardEntryDto`, belongs to Task 4.

- [ ] **Step 1: Add the package.** In the csproj: `<PackageReference Include="Microsoft.Data.Sqlite" Version="[10.0.16]" />`. Then `dotnet restore PrecisionArena.sln --force-evaluate` and check with `git diff --stat` that exactly the three lock files above changed. Then `dotnet restore PrecisionArena.sln --locked-mode` → succeeds, and `dotnet list server/PrecisionArena.Server package --vulnerable --include-transitive` → none.
- [ ] **Step 2: Add to `.gitignore`:** `*.db`, `*.db-wal`, `*.db-shm`, `*.db.partial`. Add a row to the packages table in `docs/toolchain-manifest.md`: `Microsoft.Data.Sqlite` 10.0.16, for the ranked server's storage (native SQLite 3.54.0 through SQLitePCLRaw 2.1.14).
- [ ] **Step 3: Write the failing tests.** `TempFolder` is an `IDisposable` whose `Path` is `Directory.CreateTempSubdirectory("pa-db-").FullName` and which deletes it recursively, with a `File(string name)` helper.

```csharp
public class RankedDatabaseTests
{
    private static object? Scalar(RankedDatabase db, string sql)
    {
        using var c = db.Connect();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    [Fact]
    public void A_new_database_has_the_schema_and_the_safe_settings()
    {
        using var folder = new TempFolder();
        var db = RankedDatabase.OpenForServer(folder.File("r.db"));

        Assert.Equal((long)RankedDatabase.SchemaVersion, Scalar(db, "PRAGMA user_version"));
        Assert.Equal((long)RankedDatabase.ApplicationId, Scalar(db, "PRAGMA application_id"));
        Assert.Equal("wal", Scalar(db, "PRAGMA journal_mode"));
        Assert.Equal(2L, Scalar(db, "PRAGMA synchronous")); // FULL
        Assert.Equal(1L, Scalar(db, "PRAGMA secure_delete"));
        Assert.Equal(1L, Scalar(db, "PRAGMA foreign_keys"));
        Assert.Equal(4L, Scalar(db, "SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name IN ('players','rounds','replays','boards')"));
    }

    [Fact]
    public void Opening_again_keeps_what_is_there()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        Scalar(RankedDatabase.OpenForServer(path), "INSERT INTO players(steam_id) VALUES(5)");
        Assert.Equal(1L, Scalar(RankedDatabase.OpenForServer(path), "SELECT COUNT(*) FROM players"));
    }

    [Theory]
    [InlineData("PRAGMA user_version=2")]
    [InlineData("PRAGMA application_id=7")]
    public void A_newer_or_foreign_database_is_refused_by_both(string change)
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        Scalar(RankedDatabase.OpenForServer(path), change);
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForServer(path));
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForAdmin(path));
    }

    [Fact]
    public void A_file_that_is_no_database_is_refused_and_left_alone()
    {
        using var folder = new TempFolder();
        string path = folder.File("r.db");
        byte[] text = Encoding.UTF8.GetBytes(new string('x', 5000));
        File.WriteAllBytes(path, text);
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForServer(path));
        Assert.Equal(text, File.ReadAllBytes(path));
    }

    [Fact]
    public void Admin_never_creates_a_database()
    {
        using var folder = new TempFolder();
        string path = folder.File("missing.db");
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForAdmin(path));
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative.db")]
    public void The_path_must_be_absolute(string path) =>
        Assert.Throws<RankedDatabaseException>(() => RankedDatabase.OpenForServer(path));

    [Fact]
    public void On_Linux_only_the_owner_can_read_the_database()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var folder = new TempFolder();
        string path = folder.File("r.db");
        var db = RankedDatabase.OpenForServer(path);
        using var open = db.Connect();
        using var cmd = open.CreateCommand();
        cmd.CommandText = "INSERT INTO players(steam_id) VALUES(5)";
        cmd.ExecuteNonQuery();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path + "-wal"));
    }
}
```

- [ ] **Step 4: Run and see it fail** — `dotnet test tests/Server.Tests --filter RankedDatabaseTests` → `RankedDatabase` not found.
- [ ] **Step 5: Implement `RankedDatabase`.** The schema is the spec's DDL, verbatim, in a `private const string SchemaV1`.

```csharp
public sealed class RankedDatabase
{
    private const int NotADatabase = 26; // SQLITE_NOTADB
    private readonly string _connectionString;

    private RankedDatabase(string path, int timeoutSeconds)
    {
        Path = path;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite, // never creates: OpenForServer makes the file itself, readable by its owner only
            ForeignKeys = true,
            DefaultTimeout = timeoutSeconds, // 0 would wait for a lock without limit
            Pooling = false,
        }.ToString();
    }

    public static RankedDatabase OpenForServer(string path)
    {
        RequireAbsolute(path);
        if (!File.Exists(path))
        {
            CreateEmpty(path);
        }

        var db = new RankedDatabase(path, timeoutSeconds: 5);
        db.Guarded(() =>
        {
            using SqliteConnection c = db.Connect();
            if (ReadIdentity(c) is { IsEmpty: false } existing)
            {
                RequireOurs(path, existing);
            }

            // Only now: this writes to the file, so a foreign one is turned away first. It persists.
            Execute(c, "PRAGMA journal_mode=WAL");
            using SqliteTransaction t = c.BeginTransaction(deferred: false);
            if (ReadIdentity(c).IsEmpty)
            {
                Execute(c, SchemaV1 + $"PRAGMA application_id={ApplicationId};PRAGMA user_version={SchemaVersion};");
            }

            t.Commit();
        });
        return db;
    }

    public static RankedDatabase OpenForAdmin(string path)
    {
        RequireAbsolute(path);
        if (!File.Exists(path))
        {
            throw new RankedDatabaseException($"no database at {path}");
        }

        var db = new RankedDatabase(path, timeoutSeconds: 30);
        db.Guarded(() =>
        {
            using SqliteConnection c = db.Connect();
            RequireOurs(path, ReadIdentity(c));
        });
        return db;
    }

    public SqliteConnection Connect()
    {
        var c = new SqliteConnection(_connectionString);
        try
        {
            c.Open();
            Execute(c, "PRAGMA synchronous=FULL;PRAGMA secure_delete=ON");
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    /// <summary>Creates the file so that on Linux only its owner can read it; SQLite gives the WAL files the same mode.</summary>
    internal static void CreateEmpty(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        new FileStream(path, options).Dispose();
    }

    private readonly record struct Identity(long ApplicationId, long Version, long Objects)
    {
        public bool IsEmpty => this is { ApplicationId: 0, Version: 0, Objects: 0 };
    }

    private static Identity ReadIdentity(SqliteConnection c) => new(
        Scalar(c, "PRAGMA application_id"), Scalar(c, "PRAGMA user_version"), Scalar(c, "SELECT COUNT(*) FROM sqlite_schema"));

    private static void RequireOurs(string path, Identity found)
    {
        if (found.ApplicationId != ApplicationId)
        {
            throw new RankedDatabaseException($"{path} is not a ranked database");
        }

        if (found.Version != SchemaVersion)
        {
            throw new RankedDatabaseException($"{path} is version {found.Version}, and this build needs {SchemaVersion}");
        }
    }

    private static void RequireAbsolute(string path)
    {
        if (!System.IO.Path.IsPathFullyQualified(path))
        {
            throw new RankedDatabaseException("Ranked:DatabasePath must be an absolute path");
        }
    }

    private void Guarded(Action open)
    {
        try
        {
            open();
        }
        catch (SqliteException e)
        {
            throw new RankedDatabaseException(
                e.SqliteErrorCode == NotADatabase ? $"{Path} is not a ranked database" : $"{Path} could not be opened: {e.Message}", e);
        }
    }

    // Execute(c, sql) runs a command with ExecuteNonQuery; Scalar(c, sql) returns (long)ExecuteScalar()!. Both take constants only.
}
```

`CreateEmpty` throws `IOException`/`UnauthorizedAccessException` for a missing or closed folder; wrap both in `RankedDatabaseException` in `OpenForServer`.

- [ ] **Step 6: Run** → PASS. Then `dotnet test tests/Server.Tests` → all pass.
- [ ] **Step 7: Add the shared test records**, which Tasks 4, 5, 6, 7 and 8 use.

```csharp
/// <summary>Ranked round records for store tests, made from the committed fixtures.</summary>
public static class StoreRecords
{
    /// <summary>The fixture unchanged, so it audits clean. Its round id is fixed: store it once per database.</summary>
    public static RankedRoundRecord Genuine(bool completed = true);
    /// <summary>A fresh round id, this player and this result, on RankedBoard.CurrentId. It does not audit clean.</summary>
    public static RankedRoundRecord Completed(ulong steamId, int score, int misses);
    public static RankedRoundRecord Aborted(ulong steamId);
}
```

  They read `completed_with_charges.json` and `aborted_in_countdown.json` from `fixtures/ranked_rounds` under `AppContext.BaseDirectory`. A project reference doesn't provide those files to a test's output, so **both** `Server.Tests` and `Ranked.IntegrationTests` get the same item `Ranked.Tests` has: `<None Include="../fixtures/ranked_rounds/*.json" LinkBase="fixtures/ranked_rounds" CopyToOutputDirectory="PreserveNewest" />`. `Server.Tests` doesn't reference `Ranked.TestSupport`, and shouldn't start to, so it compiles the two files in: `<Compile Include="../Ranked.TestSupport/StoreRecords.cs;../Ranked.TestSupport/TempFolder.cs" LinkBase="Support" />`.
- [ ] **Step 8: Commit** — `feat: add the ranked database file and schema`

### Task 3: Packing and checking a stored round

**Files:**
- Create: `server/PrecisionArena.Ranked/Replay/StoredReplay.cs`, `Replay/StoredRoundAudit.cs`
- Test: create `tests/Ranked.Tests/StoredRoundTests.cs`

**Interfaces produced:**

```csharp
public sealed record PackedReplay(byte[] Gzip, byte[] Sha256);

public static class StoredReplay
{
    public static PackedReplay Pack(RankedRoundRecord record);
    /// <summary>Throws InvalidDataException on bad gzip or past RankedRecordSerializer.MaxBytes, without unpacking further.</summary>
    public static byte[] Unpack(byte[] gzip);
}

/// <summary>What a stored round's row says. The board reads the row, so verify checks it against the replay.</summary>
public sealed record StoredRoundRow(
    long RoundId, ulong SteamId, string BoardId, bool Completed, string? AbortReason,
    ReplayResult Result, ClientClaims Claims, string Transport)
{
    public static StoredRoundRow From(RankedRoundRecord record);
}

public enum StoredRoundVerdict { Ok, Failed, OldBoard }
public sealed record StoredRoundReport(StoredRoundVerdict Verdict, IReadOnlyList<string> Mismatches);

public static class StoredRoundAudit
{
    /// <summary>Never throws. <paramref name="gzip"/> is null when the round has no stored replay.</summary>
    public static StoredRoundReport Verify(StoredRoundRow row, byte[] sha256, byte[]? gzip);
}
```

- [ ] **Step 1: Write the failing tests.**

```csharp
public class StoredRoundTests
{
    private static readonly RankedRoundRecord Completed = RankedScenarios.CompletedWithCharges();

    private static StoredRoundReport Verify(RankedRoundRecord record, Func<StoredRoundRow, StoredRoundRow>? change = null)
    {
        PackedReplay packed = StoredReplay.Pack(record);
        var row = StoredRoundRow.From(record);
        return StoredRoundAudit.Verify(change?.Invoke(row) ?? row, packed.Sha256, packed.Gzip);
    }

    [Theory]
    [InlineData("completed"), InlineData("sparseCompleted"), InlineData("abortedInCountdown"), InlineData("abortedMidRound"), InlineData("withRejections")]
    public void Every_scenario_verifies_after_storage(string name)
    {
        StoredRoundReport report = Verify(RankedScenarios.Get(name));
        Assert.Empty(report.Mismatches);
        Assert.Equal(StoredRoundVerdict.Ok, report.Verdict);
    }

    public static TheoryData<string, Func<StoredRoundRow, StoredRoundRow>> RowChanges => new()
    {
        { "row.roundId", r => r with { RoundId = r.RoundId ^ 1 } },
        { "row.steamId", r => r with { SteamId = r.SteamId + 1 } },
        { "row.boardId", r => r with { BoardId = "other" } },
        { "row.status", r => r with { Completed = false } },
        { "row.abortReason", r => r with { AbortReason = "menu" } },
        { "row.score", r => r with { Result = r.Result with { Score = r.Result.Score + 100 } } },
        { "row.misses", r => r with { Result = r.Result with { Misses = r.Result.Misses + 1 } } },
        { "row.claims", r => r with { Claims = r.Claims with { BuildId = "other" } } },
        { "row.transport", r => r with { Transport = r.Transport == "wss" ? "channel" : "wss" } },
    };

    [Theory, MemberData(nameof(RowChanges))]
    public void A_changed_row_is_caught(string field, Func<StoredRoundRow, StoredRoundRow> change)
    {
        StoredRoundReport report = Verify(Completed, change);
        Assert.Equal(StoredRoundVerdict.Failed, report.Verdict);
        Assert.Contains(report.Mismatches, m => m.StartsWith(field, StringComparison.Ordinal));
    }

    [Fact]
    public void A_wrong_hash_a_missing_replay_and_bad_gzip_are_caught()
    {
        PackedReplay p = StoredReplay.Pack(Completed);
        var row = StoredRoundRow.From(Completed);
        Assert.Equal(["replay: hash does not match"], StoredRoundAudit.Verify(row, new byte[32], p.Gzip).Mismatches);
        Assert.Equal(["replay: missing"], StoredRoundAudit.Verify(row, p.Sha256, null).Mismatches);
        Assert.StartsWith("replay: unreadable", Assert.Single(StoredRoundAudit.Verify(row, p.Sha256, [1, 2, 3]).Mismatches));
    }

    [Fact]
    public void A_replay_that_unpacks_past_the_limit_is_refused_early()
    {
        using var small = new MemoryStream();
        using (var gzip = new GZipStream(small, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(new byte[RankedRecordSerializer.MaxBytes + 1]);
        }

        Assert.Throws<InvalidDataException>(() => StoredReplay.Unpack(small.ToArray()));
    }

    [Fact]
    public void Bytes_that_are_not_the_canonical_form_are_caught()
    {
        byte[] json = Encoding.UTF8.GetBytes(RankedRecordSerializer.Serialize(Completed) + "\n");
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(json);
        }

        var report = StoredRoundAudit.Verify(StoredRoundRow.From(Completed), SHA256.HashData(json), packed.ToArray());
        Assert.Equal(["replay: not in canonical form"], report.Mismatches);
    }

    [Fact]
    public void An_envelope_end_that_disagrees_with_the_replay_is_caught()
    {
        var aborted = RankedScenarios.AbortedMidRound();
        // connectionLost maps to Failure in the simulation; restart maps to itself.
        string other = aborted.Envelope.End.AbortReason == "connectionLost" ? "restart" : "connectionLost";
        var changed = aborted with { Envelope = aborted.Envelope with { End = aborted.Envelope.End with { AbortReason = other } } };
        Assert.Contains(Verify(changed).Mismatches, m => m.StartsWith("envelope.end.abortReason", StringComparison.Ordinal));
    }

    [Fact]
    public void A_round_from_an_older_board_is_reported_as_such()
    {
        var old = Completed with { Envelope = Completed.Envelope with { BoardId = "chaos_click_v1/0123456789abcdef/g1/t1" } };
        Assert.Equal(StoredRoundVerdict.OldBoard, Verify(old).Verdict);
    }
}
```

- [ ] **Step 2: Run and see it fail** — `dotnet test tests/Ranked.Tests --filter StoredRoundTests` → types not found.
- [ ] **Step 3: Implement.**
  - `Pack`: UTF-8 bytes of `RankedRecordSerializer.Serialize(record)`, `SHA256.HashData`, `GZipStream` with `CompressionLevel.Optimal`.
  - `Unpack`: read through a 64 KB buffer into a `MemoryStream` and throw `InvalidDataException` as soon as the total passes `MaxBytes`.
  - `Verify`, in this order:
    1. `gzip` null → `replay: missing`, stop.
    2. `Unpack` throws `InvalidDataException` → `replay: unreadable: <message>`, stop.
    3. Hash differs → `replay: hash does not match`, stop.
    4. `RankedRecordSerializer.Deserialize` throws `JsonException` or `InvalidReplayException` → `replay: unreadable: <message>`, stop.
    5. Re-serialized bytes differ → `replay: not in canonical form`.
    6. Compare `row` with `StoredRoundRow.From(record)` field by field, as `row.<field>: expected <replay's>, got <row's>`: roundId, steamId, boardId, status, abortReason, hits, misses, expired, rejected, score, accuracy, median, mean, claims, transport.
    7. The envelope's end against `record.Replay.Terminal`: the same `RoundState`, and the abort reason through the map below.
    8. If the row and envelope agree on a board that isn't `RankedBoard.CurrentId`, and nothing above failed → `OldBoard`. The rules it was played under are no longer in the code, so `RankedAudit` can't judge it.
    9. Otherwise add `RankedAudit.Verify(record).Mismatches`.
  - Cap the list at `RankedAudit.MaxMismatches`.

```csharp
/// <summary>The simulation's reason for an envelope's exact abort name, or null when the name is unknown. Several names share Failure.</summary>
private static AbortReason? SimulationReason(string name)
{
    foreach (RankedAbortReason reason in Enum.GetValues<RankedAbortReason>())
    {
        if (RankedRound.Name(reason) == name)
        {
            return RankedRound.ToSimulation(reason);
        }
    }

    return null;
}
```

- [ ] **Step 4: Run** `dotnet test tests/Ranked.Tests` → all pass.
- [ ] **Step 5: Commit** — `feat: pack ranked replays and audit stored rounds`

### Task 4: The SQLite store

**Files:**
- Create: `server/PrecisionArena.Server/Storage/SqliteRoundStore.cs`
- Modify: `server/PrecisionArena.Server/Storage/StoreTypes.cs` (add `BoardPage`)
- Test: create `tests/Server.Tests/SqliteRoundStoreTests.cs`

**Interfaces produced.** It doesn't implement `IRoundStore` yet, because that interface still has its old shape; Task 6 joins them.

```csharp
public sealed record BoardPage(IReadOnlyList<LeaderboardEntryDto> Entries, LeaderboardEntryDto? YourEntry); // in StoreTypes.cs

public sealed class SqliteRoundStore : IDisposable
{
    public SqliteRoundStore(RankedDatabase database, TimeProvider? time = null);
    public PlayerSignIn SignIn(ulong steamId);
    public SavedRound Save(long playerId, RankedRoundRecord record);
    public BoardPage Top(string boardId, long playerId, int offset, int count);
    public BoardPage Friends(string boardId, long playerId, IReadOnlyList<ulong> steamIds);
    public IReadOnlyDictionary<long, bool> BlockedById(IReadOnlyCollection<long> playerIds);
}
internal static class BoardSql { /* the constants below; Task 8 reuses Recompute */ }
```

- [ ] **Step 1: The SQL**, checked by the tests in Step 2:

```csharp
internal static class BoardSql
{
    // CROSS JOIN keeps boards as the outer loop, so the board index gives the order and nothing is sorted.
    public const string Top = """
        SELECT p.steam_id, b.score, b.misses, b.achieved_utc
        FROM boards b CROSS JOIN players p ON p.id = b.player_id
        WHERE b.board_id = $board AND p.blocked = 0
        ORDER BY b.score DESC, b.misses, b.seq LIMIT $count OFFSET $offset
        """;

    public const string Own = """
        SELECT p.steam_id, b.score, b.misses, b.achieved_utc, b.seq
        FROM boards b JOIN players p ON p.id = b.player_id
        WHERE b.board_id = $board AND b.player_id = $player AND p.blocked = 0
        """;

    public const string Rank = """
        SELECT 1 + COUNT(*) FROM boards b CROSS JOIN players p ON p.id = b.player_id
        WHERE b.board_id = $board AND b.score >= $score AND p.blocked = 0
          AND (b.score > $score OR b.misses < $misses OR (b.misses = $misses AND b.seq < $seq))
        """;

    public const string Friends = """
        WITH ranked AS (
          SELECT p.steam_id, b.score, b.misses, b.achieved_utc,
                 ROW_NUMBER() OVER (ORDER BY b.score DESC, b.misses, b.seq) AS rank
          FROM boards b CROSS JOIN players p ON p.id = b.player_id
          WHERE b.board_id = $board AND p.blocked = 0)
        SELECT rank, steam_id, score, misses, achieved_utc FROM ranked
        WHERE steam_id IN (SELECT value FROM json_each($ids)) ORDER BY rank
        """;

    public const string Upsert = """
        INSERT INTO boards(board_id, player_id, score, misses, seq, achieved_utc)
        VALUES($board, $player, $score, $misses, $seq, $now)
        ON CONFLICT(board_id, player_id) DO UPDATE SET
          score = excluded.score, misses = excluded.misses, seq = excluded.seq, achieved_utc = excluded.achieved_utc
        WHERE excluded.score > boards.score OR (excluded.score = boards.score AND excluded.misses < boards.misses)
        """;

    /// <summary>After deleting a player's entry: puts back their best round that still counts, if any.</summary>
    public const string Recompute = """
        INSERT INTO boards(board_id, player_id, score, misses, seq, achieved_utc)
        SELECT board_id, player_id, score, misses, seq, ended_utc FROM rounds
        WHERE player_id = $player AND board_id = $board AND status = 0 AND invalidated = 0
        ORDER BY score DESC, misses, seq LIMIT 1
        """;
}
```

- [ ] **Step 2: Write the failing tests.** The records come from Task 2's `StoreRecords`; the store doesn't audit what it saves.

```csharp
public sealed class SqliteRoundStoreTests : IDisposable
{
    private static readonly string Board = RankedBoard.CurrentId;
    private readonly TempFolder _folder = new();
    private readonly RankedDatabase _db;
    private readonly SqliteRoundStore _store;

    public SqliteRoundStoreTests()
    {
        _db = RankedDatabase.OpenForServer(_folder.File("r.db"));
        _store = new SqliteRoundStore(_db);
    }

    public void Dispose()
    {
        _store.Dispose();
        _folder.Dispose();
    }

    private SavedRound Play(ulong steamId, int score, int misses) =>
        _store.Save(_store.SignIn(steamId).PlayerId, StoreRecords.Completed(steamId, score, misses));

    [Fact]
    public void NewBest_and_rank_follow_the_board_order()
    {
        Assert.Equal(new SavedRound(true, 1), Play(1, 500, 3));
        Assert.Equal(new SavedRound(true, 1), Play(2, 500, 2));  // fewer misses wins
        Assert.Equal(new SavedRound(true, 3), Play(3, 500, 3));  // a full tie goes to the round stored first
        Assert.Equal(new SavedRound(false, 2), Play(1, 400, 0)); // not a best: the rank is still their entry's
        Assert.Equal(new SavedRound(false, 2), Play(1, 500, 3)); // equal is not better
        Assert.Equal(new SavedRound(true, 1), Play(3, 600, 9));
    }

    [Fact]
    public void An_aborted_round_is_stored_and_never_ranks()
    {
        long id = _store.SignIn(1).PlayerId;
        Assert.Equal(new SavedRound(false, null), _store.Save(id, StoreRecords.Aborted(1)));
        Assert.Empty(_store.Top(Board, id, 0, 25).Entries);
        Assert.Equal(1L, Count("rounds"));
        Assert.Equal(1L, Count("replays"));
    }

    [Fact]
    public void Sign_in_keeps_one_player_and_returns_their_best()
    {
        PlayerSignIn first = _store.SignIn(ulong.MaxValue);
        Assert.Equal((false, null), (first.Blocked, first.Best));
        Play(ulong.MaxValue, 700, 1);
        PlayerSignIn again = _store.SignIn(ulong.MaxValue);
        Assert.Equal(first.PlayerId, again.PlayerId);
        Assert.Equal(new BestEntryDto { Score = 700, Misses = 1, Rank = 1 }, again.Best);
    }

    [Fact]
    public void Board_reads_match_an_oracle_with_many_ties_blocks_and_pages()
    {
        var random = new Random(1);
        var rounds = new List<(ulong Player, int Score, int Misses, int Order)>();
        for (int i = 0; i < 400; i++)
        {
            ulong player = (ulong)random.Next(1, 61);
            int score = random.Next(0, 5) * 100, misses = random.Next(0, 3);
            Play(player, score, misses);
            rounds.Add((player, score, misses, i));
        }

        ulong[] blocked = [3, 17, 42];
        foreach (ulong id in blocked)
        {
            Block(id);
        }

        var expected = rounds.Where(r => !blocked.Contains(r.Player))
            .GroupBy(r => r.Player)
            .Select(g => g.OrderByDescending(r => r.Score).ThenBy(r => r.Misses).ThenBy(r => r.Order).First())
            .OrderByDescending(r => r.Score).ThenBy(r => r.Misses).ThenBy(r => r.Order)
            .Select((r, i) => (Rank: i + 1, r.Player, r.Score, r.Misses)).ToList();

        long viewer = _store.SignIn(expected[30].Player).PlayerId;
        var pages = new[] { 0, 25, 50 }.SelectMany(o => _store.Top(Board, viewer, o, 25).Entries).Select(Key).ToList();
        Assert.Equal(expected, pages);
        Assert.Equal(expected[30], Key(_store.Top(Board, viewer, 0, 25).YourEntry!));

        ulong[] friends = [expected[40].Player, expected[2].Player, 3, 9999];
        Assert.Equal([expected[2], expected[40]], _store.Friends(Board, viewer, friends).Entries.Select(Key));

        static (int, ulong, int, int) Key(LeaderboardEntryDto e) => (e.Rank, e.SteamId, e.Score, e.Misses);
    }

    [Fact]
    public void A_blocked_player_gets_no_rank_but_keeps_their_entry_for_later()
    {
        Play(1, 100, 0);
        Block(1);
        Assert.Equal(new SavedRound(false, null), _store.Save(_store.SignIn(1).PlayerId, StoreRecords.Completed(1, 900, 0)));
        Assert.True(_store.SignIn(1).Blocked);
        Run("UPDATE players SET blocked = 0");
        Assert.Equal(900, _store.SignIn(1).Best!.Score);
    }

    [Fact]
    public void A_save_for_a_forgotten_player_fails_and_adds_nothing()
    {
        long id = _store.SignIn(1).PlayerId;
        Run("DELETE FROM players");
        Assert.Throws<SqliteException>(() => _store.Save(id, StoreRecords.Completed(1, 100, 0)));
        Assert.Equal((0L, 0L, 0L, 0L), (Count("players"), Count("rounds"), Count("replays"), Count("boards")));
        Assert.NotEqual(id, _store.SignIn(1).PlayerId);
        Assert.False(_store.BlockedById([id]).ContainsKey(id));
    }

    [Fact]
    public void A_failed_save_leaves_nothing_and_the_store_still_works()
    {
        long id = _store.SignIn(1).PlayerId;
        var record = StoreRecords.Completed(1, 100, 0);
        _store.Save(id, record);
        Assert.Throws<SqliteException>(() => _store.Save(id, record)); // the same round id
        Assert.Equal((1L, 1L), (Count("rounds"), Count("replays")));
        Assert.True(Play(1, 200, 0).NewBest);
    }

    [Fact]
    public void Rounds_survive_reopening_and_verify_byte_for_byte()
    {
        var record = StoreRecords.Completed(1, 100, 0);
        _store.Save(_store.SignIn(1).PlayerId, record);
        _store.Dispose();
        using var reopened = new SqliteRoundStore(RankedDatabase.OpenForServer(_db.Path));
        Assert.Equal(100, reopened.SignIn(1).Best!.Score);
        byte[] stored = StoredReplay.Unpack((byte[])Scalar("SELECT gzip_json FROM replays"));
        Assert.Equal(RankedRecordSerializer.Serialize(record), Encoding.UTF8.GetString(stored));
        Assert.Equal(SHA256.HashData(stored), (byte[])Scalar("SELECT replay_sha256 FROM rounds"));
    }

    [Theory]
    [InlineData(nameof(BoardSql.Top)), InlineData(nameof(BoardSql.Rank))]
    public void The_board_queries_walk_the_board_index_without_sorting(string name)
    {
        string plan = Explain(name == nameof(BoardSql.Top) ? BoardSql.Top : BoardSql.Rank);
        Assert.Contains("boards_order", plan);
        Assert.DoesNotContain("TEMP B-TREE", plan);
    }

    // Count(table), Scalar(sql), Run(sql), Block(steamId) and Explain(sql) open their own _db.Connect(). Explain runs
    // "EXPLAIN QUERY PLAN " + sql with every parameter bound to 1 and joins the "detail" column with newlines.
}
```

- [ ] **Step 3: Run and see it fail** — `dotnet test tests/Server.Tests --filter SqliteRoundStoreTests`.
- [ ] **Step 4: Implement.** One write connection stays open for the store's life, guarded by a `Lock _writeGate`; it also keeps the WAL from being folded away between reads. Each read opens and disposes its own connection, so reads never wait for a save.

```csharp
public SavedRound Save(long playerId, RankedRoundRecord record)
{
    ArgumentNullException.ThrowIfNull(record);

    // Before the transaction: up to ~20 ms for the largest rounds.
    PackedReplay packed = StoredReplay.Pack(record);
    var row = StoredRoundRow.From(record);
    long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
    lock (_writeGate)
    {
        using SqliteTransaction t = _write.BeginTransaction(deferred: false);
        long seq = InsertRound(playerId, row, packed.Sha256, now); // INSERT … RETURNING seq
        InsertReplay(seq, packed.Gzip);
        bool improved = row.Completed && UpsertBoard(row, playerId, seq, now) > 0;
        LeaderboardEntryDto? own = row.Completed ? ReadOwn(_write, row.BoardId, playerId) : null;
        t.Commit();

        // No entry of a blocked player is visible, their own included.
        return own is null ? new SavedRound(false, null) : new SavedRound(improved, own.Rank);
    }
}

public PlayerSignIn SignIn(ulong steamId)
{
    if (Find(steamId) is not { } player)
    {
        lock (_writeGate)
        {
            // Another connection of the same player may have been first.
            Execute(_write, "INSERT INTO players(steam_id, first_seen_utc) VALUES($steam, $now) ON CONFLICT(steam_id) DO NOTHING",
                ("$steam", unchecked((long)steamId)), ("$now", _time.GetUtcNow().ToUnixTimeMilliseconds()));
        }

        player = Find(steamId) ?? throw new InvalidOperationException("The player was removed during sign-in.");
    }

    if (player.Blocked)
    {
        return new PlayerSignIn(player.Id, true, null);
    }

    using SqliteConnection c = _database.Connect();
    LeaderboardEntryDto? own = ReadOwn(c, RankedBoard.CurrentId, player.Id);
    return new PlayerSignIn(player.Id, false, own is null ? null : new BestEntryDto { Score = own.Score, Misses = own.Misses, Rank = own.Rank });
}
```

  - A player blocked before they were ever seen has a null `first_seen_utc`; leave it, because `unblock` uses it.
  - `ReadOwn` runs `Own`, then `Rank` with that row's score, misses and seq.
  - `Top` and `Friends` run their query and `ReadOwn` inside one `BeginTransaction(deferred: true)`, so the page and `YourEntry` agree. In `Top`, rank is `offset + index + 1`: the order has no ties, because `seq` is unique.
  - `Friends` passes `$ids` as `JsonSerializer.Serialize(steamIds.Select(id => unchecked((long)id)))`. `BlockedById` uses the same `json_each` form.
- [ ] **Step 5: Run** `dotnet test tests/Server.Tests` → all pass.
- [ ] **Step 6: Commit** — `feat: store ranked rounds in sqlite`

### Task 5: The writer, the start limit and the watch

**Files:**
- Create: `server/PrecisionArena.Server/Rounds/RoundWriter.cs`, `Rounds/RoundStartLimiter.cs`, `Storage/StoreWatch.cs`
- Modify: `server/PrecisionArena.Server/Connections/ConnectionRegistry.cs`
- Test: create `tests/Server.Tests/RoundWriterTests.cs`, `RoundStartLimiterTests.cs`, `StoreWatchTests.cs`; modify `ConnectionRegistryTests.cs`

**Interfaces produced:**

```csharp
public sealed class RoundWriter : IHostedService
{
    public const int MaxWaitingAborts = 256;
    public RoundWriter(Func<long, RankedRoundRecord, SavedRound> save, ILogger<RoundWriter> logger, TimeSpan? stopLimit = null); // default 10 s
    /// <summary>Never blocks. False when refused: the caller treats it as a failed save, and `saved` is never called.</summary>
    public bool TryEnqueue(long playerId, RankedRoundRecord record, Action<SavedRound?>? saved);
    /// <summary>Completes once everything queued before the call has been saved and called back.</summary>
    public Task WhenIdleAsync();
    /// <summary>True once its thread has ended. False after StopAsync means a save outlived the limit and still uses the store.</summary>
    public bool HasFinished { get; }
}

public sealed class RoundStartLimiter
{
    public RoundStartLimiter(int burst, int intervalMs);
    public bool TryStart(ulong steamId, long nowUs);
}

public interface IWatchedPlayer
{
    long? PlayerId { get; }
    void SetAccess(PlayerAccess access);
}

public sealed class StoreWatch : BackgroundService
{
    public StoreWatch(
        Func<IReadOnlyCollection<IWatchedPlayer>> players,
        Func<IReadOnlyCollection<long>, IReadOnlyDictionary<long, bool>> blockedById,
        Func<long> freeBytes, long minFreeBytes, TimeSpan interval, ILogger<StoreWatch> logger);
    public bool IsDiskLow { get; }   // volatile
    internal void CheckOnce();
}

// ConnectionRegistry<TConnection>
public IReadOnlyList<TConnection> SignedIn(); // a copy, taken under its lock
```

- [ ] **Step 1: Write the failing `RoundWriter` tests.** Records come from Task 2's `StoreRecords`.

| Test | Arrange and assert |
|---|---|
| `Saves_run_in_order_on_one_thread` | queue 20; the saved ids are in order and every call had the same `Environment.CurrentManagedThreadId` |
| `Enqueueing_never_waits_for_a_save` | `save` waits on a `ManualResetEventSlim`; 10 `TryEnqueue` calls return within 1 s |
| `A_save_that_throws_calls_back_null_and_the_next_one_runs` | first callback gets null, the second gets its `SavedRound` |
| `A_callback_that_throws_does_not_stop_the_writer` | the next save still runs |
| `A_full_queue_refuses_aborts_but_not_completed_rounds` | with `save` held by one round, 256 aborts are accepted, the 257th is refused, and a completed round is accepted |
| `Stopping_saves_what_is_queued` | hold, queue 5, call `StopAsync`, release; all 5 are saved when it returns |
| `Stopping_gives_up_after_its_limit_and_names_the_rounds` | `stopLimit` 200 ms with `save` held: `StopAsync` returns in under 2 s and an error log holds the waiting round ids |
| `An_abandoned_writer_cancels_its_waiters_and_reports_that_it_has_not_finished` | `save` held, a `WhenIdleAsync` waiting, `stopLimit` 200 ms: the wait is cancelled and `HasFinished` is false; after release it becomes true and no queued save runs |
| `Nothing_is_accepted_after_stopping` | `TryEnqueue` returns false for both kinds |

- [ ] **Step 2: Implement `RoundWriter`.**

```csharp
public sealed class RoundWriter : IHostedService
{
    private sealed record Job(long PlayerId, RankedRoundRecord? Record, Action<SavedRound?>? Saved, TaskCompletionSource? Reached);

    private readonly object _gate = new(); // an object, not a Lock: the thread waits on it
    private readonly Queue<Job> _jobs = new();
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _waitingAborts;
    private bool _stopping;
    private bool _abandoned;

    public bool TryEnqueue(long playerId, RankedRoundRecord record, Action<SavedRound?>? saved)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            bool aborted = record.Envelope.End.Terminal != RoundState.Completed;
            if (_stopping || (aborted && _waitingAborts >= MaxWaitingAborts))
            {
                return false;
            }

            _waitingAborts += aborted ? 1 : 0;
            _jobs.Enqueue(new Job(playerId, record, saved, null));
            Monitor.Pulse(_gate);
            return true;
        }
    }

    public Task WhenIdleAsync()
    {
        lock (_gate)
        {
            if (_stopping)
            {
                return _finished.Task;
            }

            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _jobs.Enqueue(new Job(0, null, null, reached));
            Monitor.Pulse(_gate);
            return reached.Task;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        new Thread(Run) { IsBackground = true, Name = "RoundWriter" }.Start();
        return Task.CompletedTask;
    }

    /// <summary>Has its own limit and ignores the host's token: a round already judged is worth the wait.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _stopping = true;
            Monitor.PulseAll(_gate);
        }

        try
        {
            await _finished.Task.WaitAsync(_stopLimit);
        }
        catch (TimeoutException)
        {
            long[] lost;
            lock (_gate)
            {
                _abandoned = true;
                lost = _jobs.Where(j => j.Record is not null).Select(j => j.Record!.Envelope.RoundId).ToArray();
                foreach (Job marker in _jobs.Where(j => j.Reached is not null))
                {
                    marker.Reached!.TrySetCanceled(); // or its waiter would wait for ever
                }

                _jobs.Clear();
            }

            _logger.LogError("The server stopped with rounds unsaved: {RoundIds}", string.Join(", ", lost));
        }
    }

    private void Run()
    {
        while (Next() is { } job)
        {
            if (job.Record is null)
            {
                job.Reached!.TrySetResult();
                continue;
            }

            SavedRound? result = null;
            try
            {
                result = _save(job.PlayerId, job.Record);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Saving round {RoundId} failed", job.Record.Envelope.RoundId);
            }

            try
            {
                job.Saved?.Invoke(result); // no lock is held here: it takes a connection's
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Reporting the save of round {RoundId} failed", job.Record.Envelope.RoundId);
            }
        }

        _finished.TrySetResult();
    }

    /// <summary>The next job, waiting for one; null once stopping with nothing left, or abandoned.</summary>
    private Job? Next()
    {
        lock (_gate)
        {
            while (_jobs.Count == 0 && !_stopping)
            {
                Monitor.Wait(_gate);
            }

            if (_abandoned || !_jobs.TryDequeue(out Job? job))
            {
                return null;
            }

            if (job.Record is { } record && record.Envelope.End.Terminal != RoundState.Completed)
            {
                _waitingAborts--;
            }

            return job;
        }
    }
}
```

  `HasFinished` is `_finished.Task.IsCompleted`. The round being saved when the limit runs out is already off the queue; keep it in a field `_saving` (set in `Next`, cleared after the callback) and add its id to the logged list.
- [ ] **Step 3: `RoundStartLimiter`, test first.** Tests: `Ten_starts_at_once_pass_and_the_11th_is_refused`; `One_start_comes_back_every_interval` (at +2.999 s refused, at +3 s allowed, then refused again); `Players_are_limited_apart`; `A_clock_that_steps_back_never_gives_extra_starts`; `Full_buckets_are_dropped` (10,000 Steam IDs each start once; an hour later one more start leaves at most 1 tracked, read through `internal int Tracked`). Implementation: a `Dictionary<ulong, (double Tokens, long AtUs)>` under a `Lock`; refill by `(nowUs - AtUs) / intervalUs`, never negative, capped at `burst`; when the dictionary holds over 1,024 players, first remove those whose refilled tokens are at `burst`. Constructor throws when either value is below 1.
- [ ] **Step 4: `StoreWatch`, test first.** Drive `CheckOnce()` directly with fake players and delegates. Tests: `A_blocked_player_and_a_forgotten_one_are_told` (true → `Blocked`, false → `Allowed`, absent → `Forgotten`); `An_unblocked_player_is_allowed_again`; `A_player_still_signing_in_is_skipped` (`PlayerId` null); `Low_disk_space_is_seen_and_clears`; `A_failed_check_keeps_the_last_answers_and_logs_once_until_it_recovers`; `A_failed_player_check_does_not_stop_the_disk_check`. `ExecuteAsync` calls `CheckOnce` at once and then on a `PeriodicTimer(interval)`, off the start-up path (`await Task.Yield()` first).
- [ ] **Step 5: `ConnectionRegistry.SignedIn`, test first:** `SignedIn_lists_each_players_current_connection`, including after a replacement and a sign-out.
- [ ] **Step 6: Run** `dotnet test tests/Server.Tests` → all pass.
- [ ] **Step 7: Commit** — three commits: `feat: save ranked rounds on their own thread`, `feat: limit how often a player starts ranked rounds`, `feat: watch blocks and disk space`

**Slice check (PR A):** run every command under Verification → all pass, with no change to an existing test's assertions. `git grep -nE "SqliteRoundStore|RoundWriter|StoreWatch" server/PrecisionArena.Server/Program.cs server/PrecisionArena.Server/RankedServerHost.cs server/PrecisionArena.Server/Connections/PlayerConnection.cs` → nothing: it isn't switched on yet. Then `/check`, and `/land` when the user asks.

---

## PR B — `feature/ranked-storage`

### Task 6: Save before showing the result

**Files:**
- Rewrite: `server/PrecisionArena.Server/Rounds/IRoundStore.cs`
- Delete: `server/PrecisionArena.Server/Rounds/InMemoryRoundStore.cs`, `Identity/IBlockList.cs`
- Modify: `PrecisionArena.Server.csproj` (one `InternalsVisibleTo`), `Storage/SqliteRoundStore.cs` (add `: IRoundStore`), `Connections/PlayerConnection.cs`, `RankedServerHost.cs`, `RankedServerOptions.cs`, `Program.cs`, `Rounds/RoundMessages.cs` (its comment)
- Create: `tests/Ranked.TestSupport/TestStore.cs`, `tests/Ranked.IntegrationTests/SavedResultTests.cs`
- Modify: `tests/Ranked.TestSupport/TestServer.cs`, `StoredRounds.cs`; `tests/Server.Tests/PlayerConnectionOverflowTests.cs`; `tests/Ranked.IntegrationTests/LimitsTests.cs`, `ShutdownTests.cs`; other integration tests only where a count must be passed

**Interfaces produced:** `IRoundStore` as in the spec's "Interfaces", and

```csharp
// RankedServerHost
public static WebApplication Build(
    RankedServerOptions options, X509Certificate2 certificate, IIdentityVerifier verifier, IRoundStore store,
    Action<ILoggingBuilder>? logging = null, Func<long>? freeBytes = null);

// RankedServerOptions
public string DatabasePath { get; set; } = "";          // required, absolute
public int MinFreeDiskMb { get; set; } = 1024;
public int RoundStartBurst { get; set; } = 10;
public int RoundStartIntervalMs { get; set; } = 3000;
public int StoreWatchIntervalMs { get; set; } = 1000;

// TestStore: wraps SqliteRoundStore and implements IRoundStore
public ManualResetEventSlim SavesMayRun { get; }        // set by default; Reset() holds the writer inside Save
public volatile bool FailSaves;                         // Save throws IOException
public volatile bool FailReads;                         // SignIn, Top and Friends throw IOException
public void Block(ulong steamId); public void Unblock(ulong steamId); public void Forget(ulong steamId);
public IReadOnlyList<RankedRoundRecord> Snapshot();     // waits up to 10 s for the writer, then reads every round in stored order

// StoredRounds
public static IReadOnlyList<string> AuditFailures(TestStore store, int expected = 1);
```

- [ ] **Step 1: Test support.**
  - `TestServer.StartAsync(verifier, configure, logs, blocked, freeBytes)`: `blocked` (`params`-free `ulong[]?`) replaces `blockList`. It makes a temporary folder for `DatabasePath` unless `configure` set one, and deletes only its own folder on dispose. `freeBytes` defaults to `() => long.MaxValue`, so tests don't depend on the host's disk. After building, it gives `TestStore` the host's `RoundWriter`.
  - `TestServer.DrainStarted` exposes the registry's token. `PlayerConnection` is internal, so add `<InternalsVisibleTo Include="PrecisionArena.Ranked.TestSupport" />` to the server's csproj.
  - `Snapshot()` throws `TimeoutException` when the writer isn't idle within 10 s, so a held save can't look like an empty store.
  - `AuditFailures` runs `StoredRoundAudit.Verify` on the stored rows and adds `expected N stored rounds, found M` when M < N. Callers that expect none pass 0; `FullRoundTests` passes 2. Go through each call the grep `AuditFailures(` finds and pass the number of rounds that test ends.
  - `LimitsTests`: delete `FixedBlockList` and use `blocked: [Player]`.
- [ ] **Step 2: Write the failing tests** in `SavedResultTests.cs`. Rounds are finished quickly by stopping, or completed by playing to the end; a completed round takes about 63 s of wall time, so put the ones that need one in a single class fixture run or mark them to run in parallel classes as `FullRoundTests` does.

| Test | Asserts |
|---|---|
| `A_completed_result_waits_for_the_save` | saves held: after the last target's time is up, no `roundEnded` for 1 s; release → it arrives with `NewBest` true and `Rank` 1 |
| `A_slow_save_does_not_delay_another_players_pings` | saves held by player A's aborted round; player B gets at least 3 pings in 1 s |
| `A_failed_save_gives_internalError_and_no_result` | `FailSaves`: the next message after the end is `error` `internalError`; close status `PolicyViolation`; nothing stored |
| `Restart_is_not_held_up_by_an_aborted_rounds_save` | saves held: `stopRound` then `startRound` gives `roundEnded` and `roundStarting` within 1 s |
| `StartRound_while_a_save_is_pending_is_busy` | `busy`, and the result still arrives after release |
| `A_late_shot_while_pending_keeps_the_rounds_counts` | `shotDecided` is `rejected`, `notRunning`, with the final hits and misses |
| `Welcome_carries_the_stored_best_after_a_restart` | a second `TestServer` on the same `DatabasePath` |
| `A_failed_best_read_fails_sign_in_with_internalError` | `FailReads` |
| `The_round_place_is_held_until_the_save_ends_even_after_a_disconnect` | `MaxRounds = 1`, saves held, A disconnects: B's start is `busy`; after release B can start |
| `The_drain_delivers_a_pending_result_over_WSS`, `…_over_the_channel` | `ShutdownDrainMs = 20_000`, saves held, stop begins, release: the client gets `roundEnded`, then `serverShutdown` |
| `A_save_finishing_as_the_drain_starts_still_delivers_the_result_on_the_channel` | the exact gap: a callback the test registers on `TestServer.DrainStarted` after the client has signed in runs before the connection's own (they run last-in, first-out). In it, release the save and wait until the store has it and the writer is idle. The client then gets `roundEnded` on the channel before `serverShutdown` |
| `A_drain_that_runs_out_stores_the_round_without_showing_it` | `ShutdownDrainMs = 500`, saves held for 1 s: the client gets `serverShutdown` and no `roundEnded`; the round is stored |
| `A_replaced_players_pending_round_is_still_stored` | sign in again while pending: the round is stored once |
| `Stopping_the_server_flushes_aborted_rounds` | `ShutdownDrainMs = 0`: the running round is in the database when `StopAsync` returns. This pins the host's stop order |

- [ ] **Step 3: Run and see them fail**, then change `PlayerConnection`.
  - The constructor loses `IBlockList` and gains `RoundWriter writer, RoundStartLimiter startLimiter, StoreWatch watch`. Store the last two; Task 7 uses them.
  - New guarded fields: `private long? _playerId;` and `private RoundEndedMessage? _unsaved;`. New helper: `private bool RoundOrResultPendingLocked => _round is not null || _unsaved is not null;`.

```csharp
private void AfterRoundCallLocked(RankedRound round, IReadOnlyList<RankedEvent> events)
{
    bool completed = round.Phase is RankedPhase.Completed;
    bool aborted = round.Phase is RankedPhase.Aborted;

    // Not when it was a close that aborted the round: the connection has left Ready then, and waits for nothing.
    bool awaitsResult = aborted && _draining && _switched && _state == ConnectionState.Ready;
    if (completed || aborted)
    {
        // A completed round keeps its place until it's saved, so at most MaxRounds of them ever wait for the writer.
        ClearRoundLocked(completed, keepPlace: completed || awaitsResult);
    }

    uint? resultSequence = null;
    foreach (RankedEvent e in events)
    {
        if (e is ShotDecidedEvent { Status: ShotStatus.Rejected, Reason: RankedRejectReasons.Late })
        {
            _stats.LateRejection();
        }

        RankedServerMessage message = RoundMessages.ToMessage(round.RoundId, e);
        if (completed && message is RoundEndedMessage result)
        {
            // An official result is shown only once it's stored: OnSaved posts it.
            _unsaved = result;
            continue;
        }

        uint? sequence = PostLocked(message);
        if (e is RoundEndedEvent)
        {
            resultSequence = sequence;
        }
    }

    if (completed)
    {
        if (!_writer.TryEnqueue(_playerId!.Value, round.Record, OnSaved))
        {
            _logger.LogError("Round {RoundId} of player {SteamId} was not saved: the writer has stopped", round.RoundId, _steamId);
            OnSavedLocked(null);
        }

        return;
    }

    if (aborted && !_writer.TryEnqueue(_playerId!.Value, round.Record, saved: null))
    {
        _logger.LogError("Aborted round {RoundId} of player {SteamId} was not saved: too many are waiting", round.RoundId, _steamId);
    }

    if (awaitsResult && resultSequence is not null)
    {
        _resultSequence = resultSequence;
        _resultDeadlineUs = ServerClock.NowUs + ResultGraceUs;
    }
    else if (aborted && _draining)
    {
        FailStoppingLocked();
    }
}

/// <summary>On the writer's thread, with no lock held.</summary>
private void OnSaved(SavedRound? saved)
{
    lock (_gate)
    {
        OnSavedLocked(saved);
        CloseIfOverflowedLocked();
    }
}

/// <summary>
/// The completed round is stored, or, with null, could not be. The round's place ends here, unless the server drains and
/// the result went out on the channel: then it's kept until the game acknowledges it (see <see cref="TickReadyLocked"/>).
/// </summary>
private void OnSavedLocked(SavedRound? saved)
{
    RoundEndedMessage result = _unsaved!;
    _unsaved = null;
    if (_state != ConnectionState.Ready)
    {
        ReleaseRoundPlaceLocked();
        return;
    }

    if (saved is null)
    {
        FailLocked(RankedErrorCodes.InternalError, "the round could not be saved");
        return;
    }

    // Asked of the registry too: it starts draining a moment before it tells each connection, and a place released in
    // between would let the drain close the channel ahead of this result.
    _draining |= _registry.IsDraining;
    uint? sequence = PostLocked(result with { NewBest = saved.NewBest, Rank = saved.Rank });
    if (_draining && _switched && sequence is not null)
    {
        _resultSequence = sequence;
        _resultDeadlineUs = ServerClock.NowUs + ResultGraceUs;
        return;
    }

    ReleaseRoundPlaceLocked();
    if (_draining)
    {
        FailStoppingLocked();
    }
}
```

  - `BeginCloseLocked`: `if (_unsaved is null) { ReleaseRoundPlaceLocked(); }`, commented: a pending save releases it when it ends.
  - `OnDrainStarted`: closes only when `!RoundOrResultPendingLocked && _resultSequence is null`; otherwise `_draining = true`. The second half matters when the save finished just before this callback and the result still waits for its acknowledgement.
  - `AttachChannel` and `TrySwitchLocked`: test `RoundOrResultPendingLocked` instead of `_round is not null`.
  - `OnStartRoundLocked`: the first check becomes `if (RoundOrResultPendingLocked)`.
  - `OnShotLocked` with no round: pass `_unsaved?.Hits ?? 0, _unsaved?.Misses ?? 0` to the `ShotDecidedEvent`.
  - `VerifyAsync`: replace `IsBlocked` with `SignInToStore(ulong) → PlayerSignIn?`, called at the same place outside the lock, returning null and logging when it throws. `blocked is null` becomes "no failure and no sign-in". `AcceptLocked(steamId, session, signIn)` sets `_playerId` and sends `Best = signIn.Best`.
- [ ] **Step 4: Wire the host.** Register `RoundWriter` **first** of all hosted services: they stop in reverse order, so it stops last, after Kestrel and the scheduler. Then `RoundStartLimiter` and `StoreWatch` as singletons (`AddHostedService(s => s.GetRequiredService<StoreWatch>())`). `StoreWatch` gets `() => registry.SignedIn()`; `PlayerConnection` implements `IWatchedPlayer`, with `SetAccess` storing a volatile field. Validate the four new numeric options as the others are (each at least 1; `MinFreeDiskMb` at least 0). The default `freeBytes` is:

```csharp
// DriveInfo wants a drive on Windows and takes any path elsewhere.
string folder = Path.GetDirectoryName(options.DatabasePath)!;
var drive = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(folder)! : folder);
freeBytes = () => drive.AvailableFreeSpace;
```

- [ ] **Step 5: `Program.cs`:** after the options, open `RankedDatabase.OpenForServer(options.DatabasePath)` before the certificate and Steam. On `RankedDatabaseException`, write its message to stderr and return 1. Take the `RoundWriter` from `app.Services` before `RunAsync`, which disposes the services. After it returns, dispose the store **only if `writer.HasFinished`**. Otherwise a save is stuck on the disk and still using it: leave it, return, and let the process end. SQLite rolls that transaction back at the next start.
- [ ] **Step 6: Run** `dotnet test tests/Server.Tests` and `dotnet test tests/Ranked.IntegrationTests` → all pass. Run the second three times: a test that relied on a save being immediate shows up as flaky.
- [ ] **Step 7: Commit** — `feat: show a ranked result only once it is stored`

### Task 7: The board, blocks and limits on a connection

**Files:**
- Modify: `server/PrecisionArena.Server/Connections/PlayerConnection.cs`, `shared/Protocol/Ranked/RankedProtocol.cs` (`Version = 3`)
- Test: create `tests/Ranked.IntegrationTests/LeaderboardTests.cs`, `tests/Ranked.IntegrationTests/RoundStartTests.cs`

**Consumes:** `IRoundStore.Top/Friends`, `RoundStartLimiter`, `StoreWatch.IsDiskLow`, `PlayerAccess` (Tasks 4–6).

- [ ] **Step 1: Write the failing tests.** Fill the board by saving `StoreRecords` through `server.Store`.

`LeaderboardTests`:

| Test | Asserts |
|---|---|
| `Top_pages_return_entries_in_board_order` | 60 players: offsets 0, 25, 50 give 25, 25, 10 entries, ranks 1–60, and `YourEntry` on each |
| `An_empty_board_gives_an_empty_page` | no entries, null `YourEntry`, null `Refused` |
| `Friends_returns_only_the_requested_players_with_global_ranks` | an unknown and a blocked ID are left out |
| `A_request_during_a_round_is_refused_and_the_round_continues` | `Refused` `busy`; the round's target still arrives |
| `A_request_while_a_result_is_pending_is_refused` | saves held: `busy` |
| `Too_many_requests_are_refused_without_closing` | 16 requests one after another inside a second: the last has `rateLimited`; the connection still answers pings |
| `A_second_request_in_flight_is_refused` | `TestStore` holds reads: the second gets `busy`, the first its page after release |
| `A_failing_query_answers_unavailable` | `FailReads` set after sign-in; the connection stays |
| `A_leaderboard_on_the_channel_is_a_protocol_violation` | `protocolViolation` and close |
| `A_board_is_read_over_WSS_after_the_switch` | the page arrives on WSS while pings run on the channel |

`RoundStartTests`:

| Test | Asserts |
|---|---|
| `The_11th_quick_start_gets_busy_and_a_later_one_works` | `RoundStartIntervalMs = 500` |
| `Reconnecting_does_not_reset_the_start_limit` | same, across two connections of one player |
| `A_player_blocked_while_connected_finishes_the_round_and_cannot_start_another` | block mid-round: the running round goes on; the next start gets `blocked` and the connection closes |
| `A_forgotten_player_must_sign_in_again` | `authFailed`, "sign in again"; signing in again works and `Best` is null |
| `Forgetting_a_player_mid_round_leaves_nothing_behind` | after the round is stopped, zero rounds stored |
| `Low_disk_space_refuses_new_rounds_and_recovers` | the `freeBytes` delegate returns 0, then plenty |

  Set `StoreWatchIntervalMs = 50` in these.
- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement.** In `OnReadyMessageLocked`:

```csharp
case LeaderboardMessage when via == MessagePath.Channel:
    FailLocked(RankedErrorCodes.ProtocolViolation, "leaderboard is only valid on WSS");
    break;
case LeaderboardMessage request:
    OnLeaderboardLocked(request, arrivalUs);
    break;
```

```csharp
private const int MaxBoardRequestsPerSecond = 15;

// Guarded by _gate.
private readonly MessageRateLimiter _boardRate = new(MaxBoardRequestsPerSecond, MaxBoardRequestsPerSecond);
private Task? _boardRead;
private bool _readingBoard;

/// <summary>Refusals go in the page, never as an error: the game's round session ends its round on any error.</summary>
private void OnLeaderboardLocked(LeaderboardMessage request, long arrivalUs)
{
    if (!_boardRate.TryCount(arrivalUs, isShot: false))
    {
        PostLocked(Refusal(request, RankedBoardRefusals.RateLimited));
        return;
    }

    if (RoundOrResultPendingLocked || _resultSequence is not null || _readingBoard)
    {
        PostLocked(Refusal(request, RankedBoardRefusals.Busy));
        return;
    }

    _readingBoard = true;
    long playerId = _playerId!.Value;
    _boardRead = Task.Run(() => ReadBoard(request, playerId)); // never under the lock: it waits for the disk
}

private void ReadBoard(LeaderboardMessage request, long playerId)
{
    LeaderboardPageMessage answer;
    try
    {
        BoardPage page = request.Kind == RankedLeaderboardKinds.Top
            ? _store.Top(RankedBoard.CurrentId, playerId, request.Offset, RankedProtocol.LeaderboardPageSize)
            : _store.Friends(RankedBoard.CurrentId, playerId, request.FriendIds);
        answer = new LeaderboardPageMessage { RequestId = request.RequestId, Entries = page.Entries, YourEntry = page.YourEntry, Refused = null };
    }
    catch (Exception e)
    {
        _logger.LogError(e, "Reading the board for player {SteamId} failed", _steamId);
        answer = Refusal(request, RankedBoardRefusals.Unavailable);
    }

    lock (_gate)
    {
        _readingBoard = false;
        if (_state == ConnectionState.Ready)
        {
            PostLocked(answer);
            CloseIfOverflowedLocked();
        }
    }
}

private static LeaderboardPageMessage Refusal(LeaderboardMessage request, string reason) =>
    new() { RequestId = request.RequestId, Entries = [], YourEntry = null, Refused = reason };
```

  `RunAsync` awaits `_boardRead` where it awaits `_verification`, so no read outlives its connection. `TravelsOnChannel` doesn't change: a page isn't in it, so it always goes over WSS.

  In `OnStartRoundLocked`, after the pending check and before `TryStartRound`:

```csharp
switch (_access)
{
    case PlayerAccess.Blocked:
        FailLocked(RankedErrorCodes.Blocked, "this player is blocked");
        return;
    case PlayerAccess.Forgotten:
        FailLocked(RankedErrorCodes.AuthFailed, "sign in again");
        return;
}

if (_watch.IsDiskLow)
{
    PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "the server can't store rounds right now" });
    return;
}

if (!_startLimiter.TryStart(_steamId!.Value, arrivalUs))
{
    PostLocked(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "too many round starts: wait a few seconds" });
    return;
}
```

- [ ] **Step 4: Bump `RankedProtocol.Version` to 3.** Leave the 2 in `tests/fixtures/ranked_rounds/*.json` and `tests/Ranked.Tests/RoundHarness.cs`: those are recorded claims.
- [ ] **Step 5: Extend `LogHygieneTests`** so its run also asks for the board. Run the Protocol, ClientCore, Server, Ranked and Ranked.Integration tests → all pass.
- [ ] **Step 6: Commit** — `feat: serve the ranked board and refuse blocked players`, `feat: raise the ranked protocol to version 3`

### Task 8: Admin commands

**Files:**
- Create: `server/PrecisionArena.Server/Admin/AdminCli.cs`, `Admin/AdminDatabase.cs`
- Test: create `tests/Server.Tests/AdminCliTests.cs`

**Consumes:** `RankedDatabase`, `SqliteRoundStore` (tests only), `BoardSql.Recompute`, `StoredRoundAudit`. It doesn't touch `Program.cs`; Task 9 does.

**Interfaces produced:**

```csharp
public static class AdminCli
{
    public const int Done = 0, Failed = 1, Usage = 2, UnknownId = 3, NoDatabase = 4;
    public static int Run(IReadOnlyList<string> args, string databasePath, TextWriter output, TextWriter error);
}
```

- [ ] **Step 1: Write the failing tests.** Each runs `AdminCli.Run` with two `StringWriter`s against a store filled through `SqliteRoundStore`.

| Test | Asserts |
|---|---|
| `Bad_arguments_print_the_usage_and_exit_2` | `[]`, `["nope"]`, `["block"]`, `["block","abc"]`, `["block","0"]`, `["invalidate","1"]`, `["verify"]`, `["backup"]`, an extra argument, a 201-character reason, a reason with a newline |
| `A_missing_database_exits_4_and_is_not_created` | |
| `Every_command_names_the_database_on_stderr` | stderr holds the path |
| `Verify_passes_good_rounds_and_names_bad_ones` | both `StoreRecords.Genuine` rounds pass; after `UPDATE rounds SET score=score+100` on one, exit 1 and its id is printed |
| `Verify_all_finds_a_wrong_board_entry_and_a_missing_one` | change a `boards` score; delete a `boards` row |
| `Verify_one_unknown_round_exits_3` | |
| `Invalidate_moves_the_player_to_their_next_best_round` | board shows the second best; repeat exits 0 and keeps the first reason |
| `Invalidating_the_only_round_removes_the_player_from_the_board` | |
| `Undo_restores_the_round_and_the_entry` | |
| `Block_works_for_a_player_never_seen_and_unblock_removes_them_again` | the row is gone; a second unblock exits 3 |
| `Block_hides_a_player_and_unblock_brings_the_entry_back` | |
| `Forget_without_yes_changes_nothing_and_exits_2` | prints the counts |
| `Forget_leaves_no_trace_in_the_files` | after `forget --yes` with the server's store still open, the bytes of `.db` and `-wal` hold neither the Steam ID as 8 big-endian bytes, nor the replay's gzip, nor its hash |
| `Forgetting_a_blocked_player_keeps_only_the_block` | one row: a new id, blocked 1, null reason, null first_seen; signing in is still refused; a second forget exits 0 |
| `Backup_is_a_whole_private_copy_and_never_overwrites` | opens with `OpenForAdmin`, same counts, mode 0600 on Linux, no `.partial` left; an existing target exits 1 unchanged |
| `Stats_prints_counts_and_no_steam_id` | |
| `No_output_holds_a_round_key` | run every command, then search all output for each stored round key |
| `Stored_text_is_printed_without_control_characters` | a build id with an escape character, written by SQL |

- [ ] **Step 2: Run and see them fail.**
- [ ] **Step 3: Implement `AdminCli`:** check arguments completely before opening the database. Print `database: <path>` to stderr. `RankedDatabaseException` → its message, exit 4. `SqliteException` or `IOException` → its message, exit 1. Steam IDs parse with `ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, …)` and must not be 0. `Clean(string)` replaces each `char.IsControl` character with `?`.
- [ ] **Step 4: Implement `AdminDatabase`.** Every write is one `BeginTransaction(deferred: false)`.
  - **invalidate:** find the round's `seq`, player, board and flag (none → 3; already set → 0). Set the flag and reason, `DELETE FROM boards WHERE board_id=$board AND player_id=$player`, then `BoardSql.Recompute`. Undo clears both columns and recomputes the same way.
  - **block:** `INSERT INTO players(steam_id, blocked, block_reason) VALUES($steam, 1, $reason) ON CONFLICT(steam_id) DO UPDATE SET blocked=1, block_reason=$reason WHERE players.blocked=0`.
  - **unblock:** `first_seen_utc` null → delete the row; otherwise clear the flag and reason.
  - **forget:** in this order, for the foreign keys: `DELETE FROM boards WHERE player_id=$id`; `DELETE FROM rounds WHERE player_id=$id` (replays cascade); `DELETE FROM players WHERE id=$id`; and if they were blocked, `INSERT INTO players(steam_id, blocked) VALUES($steam, 1)`. After the commit, run `PRAGMA wal_checkpoint(TRUNCATE)` every 500 ms for up to 30 s until its first column is 0. If it never is, print that deleted data may still be in the log file until the next checkpoint, and exit 1.
  - **backup:** target or `<target>.partial` exists → 1. `RankedDatabase.CreateEmpty(partial)`, open it, `source.BackupDatabase(target)`, then on the copy `PRAGMA journal_mode=DELETE` (one file, no `-wal`) and `PRAGMA quick_check` = `ok`. Close it and `File.Move(partial, path, overwrite: false)`. On any failure delete the `.partial` it created.
  - **verify --all:** read the highest `seq` once, then one row at a time by `seq`, each in its own short read, so the WAL can still be checkpointed. A round deleted meanwhile is skipped. `LEFT JOIN replays` finds missing replays. Then:

```sql
SELECT p.steam_id FROM (
  SELECT player_id, board_id FROM boards
  UNION SELECT player_id, board_id FROM rounds WHERE status = 0 AND invalidated = 0) k
JOIN players p ON p.id = k.player_id
LEFT JOIN boards b ON b.player_id = k.player_id AND b.board_id = k.board_id
LEFT JOIN rounds r ON r.seq = (
  SELECT seq FROM rounds WHERE player_id = k.player_id AND board_id = k.board_id AND status = 0 AND invalidated = 0
  ORDER BY score DESC, misses, seq LIMIT 1)
WHERE b.seq IS NOT r.seq OR b.score IS NOT r.score OR b.misses IS NOT r.misses OR b.achieved_utc IS NOT r.ended_utc
```

  - Output: one line per failing round with its mismatches indented, then `N ok, N failed, N from an older board`.
- [ ] **Step 5: Run** `dotnet test tests/Server.Tests` → all pass.
- [ ] **Step 6: Commit** — `feat: add the ranked admin commands`

### Task 9: Switch on admin, and the documents

**Files:** Modify `server/PrecisionArena.Server/Program.cs`, `GLOSSARY.md`, `docs/phase_2_test_checklist.md`, `docs/decisions/0003-ranked-server-dotnet-round-channel.md`, `docs/superpowers/specs/2026-11-27-ranked-foundation-design.md`, `docs/superpowers/specs/2026-11-29-ranked-round-channel-design.md`, `tools/dev_certificate.ps1`. Test: `tests/Server.Tests/ProgramTests.cs`, `tests/Ranked.IntegrationTests/FullRoundTests.cs`.

- [ ] **Step 1: Failing test** `Arguments_never_start_the_server`: start the built `PrecisionArena.Server.dll` with `dotnet`, `Ranked__DatabasePath` set to a missing file and no certificate. `admin stats` exits 4, `nope` exits 2, and both within 10 s. Without the branch both exit 1 with the certificate message.
- [ ] **Step 2: Implement,** right after the options are read:

```csharp
if (args.Length > 0)
{
    if (args[0] == "admin")
    {
        return AdminCli.Run(args[1..], options.DatabasePath, Console.Out, Console.Error);
    }

    Console.Error.WriteLine("usage: PrecisionArena.Server [admin <command>]");
    return AdminCli.Usage;
}
```

- [ ] **Step 3: Verify real rounds end to end.** `FullRoundTests` already plays two whole rounds over the channel. At its end, stop the server and call `AdminCli.Run(["verify", "--all"], databasePath, output, error)` on its database: exit 0, and the output ends with `2 ok, 0 failed, 0 from an older board`. Do the same after one aborted round in `RoundWiringTests.Stop_aborts_the_round_and_stores_it`, expecting `1 ok`. Both CI jobs run this project, so this is the spec's check on Windows and on Linux. Give `TestServer` a public `DatabasePath`.
- [ ] **Step 4: Documents.**
  - `GLOSSARY.md`: **Board** gains "a full tie goes to the round stored first". **Block list** drops "Until plan 3 … the list is empty" and says it lives in the ranked database. New term **Invalidated round**: a stored round the owner has excluded from the board; its replay is kept.
  - Foundation spec: the message table (pages of 25, `requestId`, `offset`, `achievedUtcMs`, `refused`), the limits table (start limit, disk floor), the admin list (`--undo`), and a note that the storage spec wins where they differ. Round channel spec: protocol version 3, and `leaderboard` stays on WSS.
  - ADR-0003: protocol version 3; the package and `synchronous=FULL`.
  - `tools/dev_certificate.ps1` also prints a line setting `Ranked__DatabasePath` to `artifacts/dev-ranked.db`; the checklist's setup says so.
  - New checklist rows: S10 play a round, stop the server, start it, and the best is still there; S11 `admin verify --all` exits 0 on that database; S12 `admin block` while connected; S13 `admin backup` while a round runs.
- [ ] **Step 5: Run** the Verification commands. **Commit** — `feat: run admin commands from the server binary`, `docs: record ranked storage`

### Task 10: Security review

- [ ] **Step 1:** `security-reviewer` with `model: "opus"` reads the whole PR B diff together with the spec's Security section. It answers, with evidence: can any store call run under `_gate`; can a result be shown unsaved; can a forgotten player's data return; does any path print or log a round key or ticket; is every SQL value a parameter; can one player still fill the disk or hold the writer; are the database, WAL and backup private on Linux.
- [ ] **Step 2:** Check each finding against the code. Fix the real ones, test first.
- [ ] **Step 3: Measure on this host** with a filled database (1,000 players, 100,000 rounds, through a throwaway script outside the repo): `Top`, `Friends` with 25 IDs, and `Save`. The spec's figures came from a schema keyed by Steam ID. If `Top` is over 5 ms or a save over 20 ms at the median, stop and report before merging.

**Slice check (PR B):** the Verification commands all pass, and on a database filled by hand with one real round, `dotnet run --project server/PrecisionArena.Server -- admin verify --all` prints `1 ok, 0 failed, 0 from an older board` and exits 0. Then `/check`, and `/land` when the user asks.

---

## Verification

```bash
export PATH=$HOME/.dotnet:$PATH DOTNET_ROOT=$HOME/.dotnet
dotnet restore PrecisionArena.sln --locked-mode
for p in Simulation.Tests Protocol.Tests ClientCore.Tests ClientCore.Steam.Tests Ranked.Tests Server.Tests Ranked.IntegrationTests; do
  dotnet test tests/$p --no-restore || break
done
dotnet build tests/Ranked.NetworkGate --no-restore
dotnet build tools/RankedDevClient --no-restore
git diff --exit-code origin/main -- tests/fixtures client
```

- **Expected:** no failures, and no fewer than the baseline's 1,345 passes minus the tests this plan deletes (none). The last command prints nothing.
- **Only in CI:** `tools/test.ps1` with its 80% coverage rule, the Windows run, and the Godot export.
- **Only by hand, by the owner:** checklist rows S10–S13, which need Steam.

**Spec coverage**

| Spec section | Task |
|---|---|
| Saving off the tick thread, the pending table, releasing the round place | 5, 6 |
| The database, tables, a save | 2, 4 |
| Interfaces | 4, 6 |
| Blocks, forgets and disk space; the start limit | 5, 7 |
| Leaderboard messages, version 3 | 1, 7 |
| Admin commands, `verify` | 3, 8, 9 |
| Security | 7, 8, 10 |
| Documents | 2, 9 |
