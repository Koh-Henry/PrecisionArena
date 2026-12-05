# Ranked Round and Network Gate Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A ranked Chaos round played over secure WebSocket against an authoritative .NET server with a test-only login. Every round is stored as a record that audits exactly, and a measured network gate decides whether the WSS transport stays.

**Architecture:**
- Engine-free round logic in `server/PrecisionArena.Ranked` owns the target clocks, the compensation window, start-tick charges, round end and the round record. It runs the unchanged `RoundSimulation` in round ticks.
- A Kestrel host in `server/PrecisionArena.Server` wraps the round logic in WSS connections, driven by a single 1 ms scheduler thread.
- On the game side, `RankedConnection` and `RankedSessionClient` live in ClientCore.
- A bot drives `RankedSessionClient` in the integration tests and in the gate.

**Tech Stack:**
- .NET 10 (SDK 10.0.403) with ASP.NET Core Kestrel WebSockets
- System.Text.Json source generation
- System.Security.Cryptography: HMAC-SHA256, and ECDSA P-256 for test certificates
- xUnit 2.9.3
- Linux `tc netem` inside WSL2 for the gate

**Spec:** `docs/superpowers/specs/2026-11-27-ranked-foundation-design.md`

**Where this plan sits:** P2 is split into four plans, because milestone 1 is a stop point and its result decides whether the transport stays. This is plan 1. It covers milestone 1 (transport and network gate) and the engine-free half of milestone 2, and it ends at the gate. The other three plans get written only after the gate passes:
- **Plan 2, Steam login and server hardening:**
  - Steamworks.NET on both ends, plus the dev certificate script.
  - The rest of the limits table: connection caps, `replaced`, `busy` at 32 rounds, rate limits.
  - Hostile-client tests and the graceful 70 s shutdown.
- **Plan 3, storage and board:** SQLite, the board and leaderboard messages, replay storage with hashes, and the admin commands.
- **Plan 4, game screens and Linux acceptance:**
  - The Ranked screen, HUD, results and `ranked_server.json`.
  - The export allowlist, the Linux publish, the runbook and the deploy script.
  - The threat model and the Phase 2 checklist.

## Global Constraints

- **Toolchain:**
  - .NET SDK 10.0.403 (`global.json`, `rollForward: disable`), `net10.0`.
  - `Directory.Build.props` applies: Nullable on, ImplicitUsings off, TreatWarningsAsErrors, .NET analyzers.
- **Shared code:** it stays engine-free.
  - P2 may add to `shared/Simulation`, `shared/Protocol` and `shared/ClientCore`, but must not change practice behaviour or existing DTO shapes.
  - Every golden fixture in `tests/fixtures/golden_rounds/` keeps passing untouched.
- **Ruleset:** ranked uses `Ruleset.ChaosClickV1` unchanged: 120 ticks/s, 7200 ticks, radius 32, lifetime 7200 and Chaos motion.
- **Timing rules v1:**

  | Value | Setting |
  |---|---|
  | M (render margin) | 2 ticks |
  | J (jitter tolerance) | 2 ticks |
  | Cap | 18 ticks |
  | MaxAge | 60 ticks |
  | Ping interval | 250 ms |
  | RTT estimate | largest of the last 8 samples, rounded up to ticks |
  | Countdown | 3 s |
  | Hello timeout | 5 s |
  | Steam (verifier) timeout | 10 s |
  | Pong liveness | 3 s |

- **Window and charges:** `W = min(RTT + M + J, Cap)`, and the end wait is `min(RTT + M + J, MaxAge)`. A hit older than W charges `age − W` as the next target's start tick.
- **Messages:**
  - JSON text frames of at most 4096 bytes, depth at most 4, camelCase, with a `type` discriminator first.
  - Unknown types or members, duplicate members, nulls where none are allowed, and string-typed numbers are all refused.
  - A malformed message closes the connection with `protocolViolation`.
- **Error codes** (fixed list): `authFailed`, `versionMismatch`, `blocked`, `busy`, `replaced`, `protocolViolation`, `rateLimited`, `serverShutdown`, `internalError`.
- **Boundaries:**
  - `PrecisionArena.Ranked` references only `System.*` and `PrecisionArena.Simulation`.
  - `PrecisionArena.Server` never references ClientCore or a test assembly.
  - Nothing under `shared/` or `client/` references a `server/` project.
- **Login:**
  - The only `IIdentityVerifier` in the server assembly is `UnavailableIdentityVerifier`, which fails closed. The fake verifier lives in `tests/` only.
  - Plan 2 adds Steam. Until then the server binary signs nobody in.
- **Test projects:**
  - Exact package versions: `xunit` `[2.9.3]`, `Microsoft.NET.Test.Sdk` `[18.12.0]`, `xunit.runner.visualstudio` `[4.0.1]` and `coverlet.msbuild` `[10.1.1]`, with the same asset settings as `tests/Protocol.Tests`.
  - `RestorePackagesWithLockFile` is true, and `packages.lock.json` is committed.
  - Libraries and tools have no packages and no lock file.
- **Secrets:** no keys, certificates or binaries are committed. Test certificates are made in memory. Logs never contain tickets or round keys.
- **Installs:** nothing is installed without the owner's go-ahead. That includes iproute2 in WSL.
- **Commits:** Conventional Commits in the form `type: lowercase imperative summary`, with no period and no attribution trailers. Make several small commits per task.
- **Locking:** every `RankedRound` call runs under its connection's lock, and no lock is held across an `await`.
- **Vocabulary:** use `GLOSSARY.md` terms, for example "decision" for one shot's outcome and "acquisition time", never "reaction time".

## Review Focus

1. **The server running on Windows.** The default timer resolution there is 15.6 ms, which would send target changes late and eat the 17 ms render margin. A reasonable person expects changes on time on the owner's PC.
   - Covered by Task 8: `Scheduler_wakes_at_least_every_four_milliseconds`.
2. **A shot and a scheduler tick on the same round in the same millisecond.** Expected: no interleaving, and the record still audits.
   - Covered by Task 9: `A_busy_round_still_audits`.
3. **Messages that arrive after a round has ended:** late shots, `stopRound`, pongs. Expected: the stored round never changes.
   - Covered by Task 9: `Messages_after_the_round_ended_leave_the_stored_round_unchanged`.
4. **A client that stops reading.** Expected: it is disconnected without stalling other players.
   - Covered by Task 8: `Outbox_refuses_frames_past_its_capacity`, plus the closing rule in `PlayerConnection`.
5. **A late hit whose charge starts the next target past the round's end.** Expected: the round ends after the wait, with the hit counted.
   - Covered by Task 5: `A_target_charged_past_the_end_ends_the_round_after_the_wait`.

---

## File Structure

```
server/
├── PrecisionArena.Ranked/            # engine-free; references Simulation only
│   ├── RankedBoard.cs                # board id
│   ├── Timing/                       # TimingRules, PingSample, RankedTicks, RttMath, RttEstimator
│   ├── Targets/RankedTargetSource.cs # keyed HMAC generator
│   ├── Round/                        # RankedRound, setup, events, enums, ShotChecks, reject reasons
│   └── Replay/                       # envelope records, RankedRecordSerializer, RankedAudit
└── PrecisionArena.Server/            # Kestrel host
    ├── Program.cs, appsettings.json, RankedServerOptions.cs, RankedServerHost.cs
    ├── Identity/                     # IIdentityVerifier, UnavailableIdentityVerifier
    ├── Rounds/                       # IRoundStore, InMemoryRoundStore, RoundMessages
    ├── Connections/                  # PlayerConnection, Outbox
    └── Scheduling/                   # ITickable, RoundScheduler, ServerClock, WindowsTimerResolution
shared/
├── Simulation/Targets/ChaosMotion.cs     # + Follower
├── Simulation/Replay/ReplaySerializer.cs # CreateOptions made public
├── Protocol/PayloadLimits.cs             # Origin accepts Ranked
├── Protocol/Ranked/                      # RankedProtocol, messages, RankedJsonContext, RankedCodec, RankedPayloadLimits
└── ClientCore/Ranked/                    # CertificatePin, endpoint, ISteamIdentity, transport, RankedConnection, RankedSessionClient
tests/
├── Ranked.Tests/                     # PrecisionArena.Ranked units, scenarios, fixtures writer
├── Server.Tests/                     # Outbox, scheduler, message mapping, architecture
├── Ranked.TestSupport/               # certificates, fake verifier, TestServer, RawRankedClient, bot, gate scoring
├── Ranked.IntegrationTests/          # real host in-process + real clients
├── Ranked.NetworkGate/               # gate console
└── fixtures/ranked_rounds/           # ranked golden fixtures
tools/network_gate.ps1, tools/network_gate.sh
docs/ranked-network-gate.md, docs/decisions/0003-ranked-server-dotnet-wss.md
```

Commands used throughout:
- One project: `dotnet test <project.csproj> --filter "FullyQualifiedName~<Class>"`
- The whole gate: `pwsh tools/test.ps1`

---

### Task 1: Chaos follower

**Files:**
- Modify: `shared/Simulation/Targets/ChaosMotion.cs`, adding a factory after the test constructor (line 46).
- Test: `tests/Simulation.Tests/ChaosFollowerTests.cs`

**Interfaces:**
- Produces: `public static ChaosMotion ChaosMotion.Follower(Ruleset rules, ChaosState state)`. It steps `state` without ever drawing. `state.Timer` is ignored.

- [ ] **Step 1: Write the failing tests**

```csharp
public class ChaosFollowerTests
{
    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;
    private static readonly TargetSpawn Spawn = new(0, 0, 200_000, 150_000, 0, 0x1234_5678_9ABC_DEF0UL);

    [Fact]
    public void Follower_reproduces_a_whole_target_life_from_spawn_and_change_states()
    {
        var seeded = new ChaosMotion(Spawn, Rules);
        var follower = ChaosMotion.Follower(Rules, seeded.State);
        int changes = 0;
        for (int tick = 1; tick < Rules.DurationTicks; tick++)
        {
            seeded.Step();
            if (seeded.Changes != changes) { changes = seeded.Changes; follower = ChaosMotion.Follower(Rules, seeded.State); }
            else { follower.Step(); }
            Assert.Equal(seeded.State with { Timer = 0 }, follower.State with { Timer = 0 });
        }
        Assert.True(changes > 100);
    }

    [Fact]
    public void Follower_never_draws_within_a_round()
    {
        var follower = ChaosMotion.Follower(Rules, new ChaosMotion(Spawn, Rules).State with { Timer = 1 });
        for (int i = 0; i < Rules.DurationTicks; i++) follower.Step();
        Assert.Equal(0, follower.Changes);
        Assert.Equal(0, follower.Snaps);
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/Simulation.Tests/PrecisionArena.Simulation.Tests.csproj --filter "FullyQualifiedName~ChaosFollowerTests"`
Expected: build error, `'ChaosMotion' does not contain a definition for 'Follower'`.

- [ ] **Step 3: Implement `Follower`**

`Step` draws only when the decremented timer reaches 0, so the factory is `new(rules, state with { Timer = int.MaxValue }, 0)`. Its doc comment should say why: the game steps server-sent states and never draws.

- [ ] **Step 4: Run the whole Simulation suite**

Run: `dotnet test tests/Simulation.Tests/PrecisionArena.Simulation.Tests.csproj`
Expected: PASS, including every golden replay test.

- [ ] **Step 5: Commit**

```bash
git add shared/Simulation/Targets/ChaosMotion.cs tests/Simulation.Tests/ChaosFollowerTests.cs
git commit -m "feat: let chaos motion follow server-sent states"
```

---

### Task 2: Ranked core project and timing rules

**Files:**
- Create: `server/PrecisionArena.Ranked/PrecisionArena.Ranked.csproj`. Its shape matches `shared/Simulation`'s project: `RootNamespace` `PrecisionArena.Ranked`, and a ProjectReference to `../../shared/Simulation/PrecisionArena.Simulation.csproj`.
- Create: `server/PrecisionArena.Ranked/Timing/TimingRules.cs`, `PingSample.cs`, `RankedTicks.cs`, `RttMath.cs`, `RttEstimator.cs`
- Create: `tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj`
  - Copy `tests/Protocol.Tests`'s project, with ProjectReferences to the Ranked and Simulation projects.
  - Fixtures go in as `<None Include="../fixtures/ranked_rounds/*.json" LinkBase="fixtures/ranked_rounds" CopyToOutputDirectory="PreserveNewest" />`.
  - Add its `packages.lock.json` from `dotnet restore`.
- Create: `tests/Ranked.Tests/TimingTests.cs`, `tests/Ranked.Tests/ArchitectureTests.cs`
- Modify: `PrecisionArena.sln`. Add both projects with `dotnet sln add <path>`, which mirrors the folder layout.
- Modify: `tools/test.ps1`. Add `@{ Name = 'Ranked'; Project = 'tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj'; Include = '[PrecisionArena.Ranked]*' }` to `$targets`.

**Interfaces:**
- Produces (namespace `PrecisionArena.Ranked`):

```csharp
public sealed record TimingRules(int Version, int RenderMarginTicks, int JitterTicks, int CapTicks, int MaxAgeTicks, int PingIntervalMs, int PingWindow)
{
    public static TimingRules V1 { get; }      // (1, 2, 2, 18, 60, 250, 8)
    public int Window(int rttTicks);           // min(rtt + M + J, Cap)
    public int EndWait(int rttTicks);          // min(rtt + M + J, MaxAge)
}
public readonly record struct PingSample(long SentUs, long ReceivedUs)
{
    [JsonIgnore] public long RttUs { get; }    // ReceivedUs − SentUs
}
public static class RankedTicks
{
    public const int TickRate = 120;
    public static int FromMicroseconds(long us);     // floor(us × 120 / 1_000_000); floor division for negatives
    public static long ToMicroseconds(int ticks);    // ceil(ticks × 1_000_000 / 120): the first µs at which FromMicroseconds reaches ticks
}
public static class RttMath
{
    /// <summary>Largest RTT among samples[max(0, count − window) .. count), rounded up to ticks; 0 when count is 0.</summary>
    public static int EstimateTicks(IReadOnlyList<PingSample> samples, int count, int window);
}
public sealed class RttEstimator
{
    public RttEstimator(int window);
    public void Add(PingSample sample);                // ArgumentException when ReceivedUs < SentUs
    public IReadOnlyList<PingSample> Recent { get; }   // the last `window` samples, oldest first
    public long EstimateUs { get; }                    // largest RttUs in Recent; 0 when empty
    public int EstimateTicks { get; }                  // RttMath over Recent
}
```

- [ ] **Step 1: Scaffold the projects and check the empty build**

Run: `dotnet build PrecisionArena.sln` and `dotnet restore tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj`
Expected: the build succeeds and `tests/Ranked.Tests/packages.lock.json` exists.

```bash
git add server/PrecisionArena.Ranked tests/Ranked.Tests PrecisionArena.sln tools/test.ps1
git commit -m "build: add the ranked core project and its tests"
```

- [ ] **Step 2: Write the failing tests**

```csharp
[Fact] public void V1_has_the_spec_values() => Assert.Equal(new TimingRules(1, 2, 2, 18, 60, 250, 8), TimingRules.V1);

[Theory, InlineData(0, 4), InlineData(10, 14), InlineData(14, 18), InlineData(15, 18), InlineData(40, 18)]
public void Window_adds_margin_and_jitter_and_stops_at_the_cap(int rtt, int w) => Assert.Equal(w, TimingRules.V1.Window(rtt));

[Theory, InlineData(10, 14), InlineData(40, 44), InlineData(56, 60), InlineData(100, 60)]
public void EndWait_stops_at_max_age(int rtt, int wait) => Assert.Equal(wait, TimingRules.V1.EndWait(rtt));

[Theory, InlineData(0L, 0), InlineData(8_333L, 0), InlineData(8_334L, 1), InlineData(1_000_000L, 120), InlineData(-1L, -1)]
public void FromMicroseconds_floors(long us, int ticks) => Assert.Equal(ticks, RankedTicks.FromMicroseconds(us));

[Theory, InlineData(1, 8_334L), InlineData(2, 16_667L), InlineData(120, 1_000_000L)]
public void ToMicroseconds_is_the_first_microsecond_of_a_tick(int ticks, long us)
{
    Assert.Equal(us, RankedTicks.ToMicroseconds(ticks));
    Assert.Equal(ticks, RankedTicks.FromMicroseconds(us));
    Assert.Equal(ticks - 1, RankedTicks.FromMicroseconds(us - 1));
}

[Fact]
public void Estimate_is_the_largest_of_the_last_eight_rounded_up_to_ticks()
{
    var e = new RttEstimator(8);
    e.Add(new(0, 100_000));                                         // 12 ticks
    for (int i = 1; i <= 7; i++) e.Add(new(i * 1_000_000L, i * 1_000_000L + 10_000));
    Assert.Equal(12, e.EstimateTicks);
    e.Add(new(8_000_000, 8_010_000));                               // the 100 ms sample falls out
    Assert.Equal(2, e.EstimateTicks);                               // 10 ms is 1.2 ticks
    Assert.Equal(10_000, e.EstimateUs);
    Assert.Equal(8, e.Recent.Count);
}

[Theory, InlineData(8_333L, 1), InlineData(8_334L, 2), InlineData(0L, 0)]
public void One_sample_rounds_up(long rttUs, int ticks) { var e = new RttEstimator(8); e.Add(new(0, rttUs)); Assert.Equal(ticks, e.EstimateTicks); }

[Fact] public void No_samples_estimate_zero() => Assert.Equal(0, new RttEstimator(8).EstimateTicks);
[Fact] public void A_sample_received_before_it_was_sent_is_refused() => Assert.Throws<ArgumentException>(() => new RttEstimator(8).Add(new(10, 9)));
[Fact] public void RttMath_reads_only_the_first_count_samples() =>
    Assert.Equal(2, RttMath.EstimateTicks(new PingSample[] { new(0, 10_000), new(0, 100_000) }, 1, 8));
```

`ArchitectureTests.Ranked_references_only_system_and_Simulation` follows the pattern in `tests/ClientCore.Tests/ArchitectureTests.cs`. It allows exactly `PrecisionArena.Simulation`, `System`, `netstandard` and `System.*`.

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj`
Expected: build errors for the missing types.

- [ ] **Step 4: Implement the five timing files to the signatures above**

- [ ] **Step 5: Run the tests**

Run: `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj`
Expected: PASS.

- [ ] **Step 6: Commit**

```bash
git add server/PrecisionArena.Ranked/Timing tests/Ranked.Tests
git commit -m "feat: add the ranked timing rules and ping estimate"
```

---

### Task 3: Keyed target generator

**Files:**
- Create: `server/PrecisionArena.Ranked/Targets/RankedTargetSource.cs`
- Test: `tests/Ranked.Tests/RankedTargetSourceTests.cs`

**Interfaces:**
- Consumes: `ITargetSource`, `TargetSpawn`, `TargetBounds.For(int)` and `Ruleset` from Simulation.
- Produces:

```csharp
public sealed class RankedTargetSource : ITargetSource
{
    public const int GeneratorVersion = 1;
    public const int KeyBytes = 32;
    public static ReadOnlySpan<byte> Label => "precision-arena/ranked-target/v1"u8;
    public RankedTargetSource(ReadOnlySpan<byte> roundKey, Ruleset rules);  // ArgumentException unless 32 bytes and rules.Mode == Chaos; copies the key
    public TargetSpawn Next(int id, int spawnTick);                         // ArgumentOutOfRangeException when id < 0
    public static byte[] NewRoundKey();                                      // RandomNumberGenerator.GetBytes(32)
}
```

The algorithm is fixed as the generator's v1 byte layout. The modulo bias is below 2⁻⁴⁵ because both spans are under 2¹⁹. The class comment records that as an accepted bias.

```
d  = HMAC-SHA256(roundKey, Label ‖ uint32_le(id))
a  = uint64_le(d[0..8]);  b = uint64_le(d[8..16]);  s = uint64_le(d[16..24])
(minCx, maxCx, minCy, maxCy) = TargetBounds.For(rules.TargetRadius)
cx = minCx + (int)(a % (ulong)(maxCx − minCx + 1))
cy = minCy + (int)(b % (ulong)(maxCy − minCy + 1))
return new TargetSpawn(id, spawnTick, cx, cy, Dir: 0, MotionSeed: s)
```

The vectors below were computed independently with Python's `hmac` module, using key bytes `00 01 … 1f`:

```python
import hmac, hashlib, struct
d = hmac.new(bytes(range(32)), b"precision-arena/ranked-target/v1" + struct.pack('<I', k), hashlib.sha256).digest()
a, b, s = struct.unpack('<QQQ', d[:24]); cx = 12288 + a % 466945; cy = 36864 + b % 227329
```

- [ ] **Step 1: Write the failing tests**

```csharp
private static byte[] Key() => Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

[Theory]
[InlineData(0, 427284, 148891, 7107631138185410720UL)]
[InlineData(1, 426745, 92847, 16152619612139396767UL)]
[InlineData(2, 86001, 48272, 8817547248627965953UL)]
public void Vectors_match_the_independent_reference(int id, int cx, int cy, ulong seed) =>
    Assert.Equal(new TargetSpawn(id, 77, cx, cy, 0, seed), new RankedTargetSource(Key(), Ruleset.ChaosClickV1).Next(id, 77));
```

Then these tests:
- `A_target_depends_only_on_the_key_and_id`:
  - `Next(5, 0)` and `Next(5, 900)` differ only in `SpawnTick`.
  - Asking for ids 3, 1, 2 gives the same targets as asking in order.
- `Different_keys_give_different_targets`: the key with byte 0 set to `0xFF` changes target 0's `(Cx, Cy, MotionSeed)`.
- `Centres_stay_inside_the_target_bounds`: with a `NewRoundKey()`, ids 0–9999 all fall inside `TargetBounds.For(32)`.
- `A_key_that_is_not_32_bytes_is_refused`: 31 and 33 bytes throw `ArgumentException`.
- `A_ruleset_that_is_not_Chaos_is_refused`: `Ruleset.MovingClickV1` throws `ArgumentException`.
- `New_round_keys_are_32_bytes_and_differ`.

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj --filter "FullyQualifiedName~RankedTargetSourceTests"`
Expected: build error for `RankedTargetSource`.

- [ ] **Step 3: Implement `RankedTargetSource` as specified**

- [ ] **Step 4: Run the tests**

Same command. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add server/PrecisionArena.Ranked/Targets tests/Ranked.Tests/RankedTargetSourceTests.cs
git commit -m "feat: add the keyed ranked target generator"
```

---

### Task 4: Ranked round: countdown, target feed and round end

**Files:**
- Create: `server/PrecisionArena.Ranked/RankedBoard.cs`
- Create: `server/PrecisionArena.Ranked/Round/RankedEnums.cs`, `RankedRoundSetup.cs`, `RankedEvents.cs`, `RankedRound.cs`
- Create: `server/PrecisionArena.Ranked/Replay/RankedEnvelope.cs`, holding the envelope records and `RankedRoundRecord`.
- Test: `tests/Ranked.Tests/RoundHarness.cs`, `tests/Ranked.Tests/RankedRoundFeedTests.cs`

**Interfaces:**
- Consumes:
  - From Task 2: `TimingRules`, `PingSample`, `RankedTicks` and `RttMath`.
  - From Task 3: `RankedTargetSource`.
  - From Simulation: `RoundSimulation`, `ReplayRecorder`, `ChaosMotion`, `RulesetHash` and `ReplayRecord`.
- Produces:

```csharp
public static class RankedBoard
{
    public static string IdFor(string rulesHash, int generatorVersion, int timingVersion); // $"chaos_click_v1/{rulesHash[..16]}/g{gen}/t{timing}"
    public static string CurrentId { get; }   // IdFor(RulesetHash.Compute(Ruleset.ChaosClickV1), RankedTargetSource.GeneratorVersion, TimingRules.V1.Version)
}
public enum RankedPhase { Countdown, Running, Ending, Completed, Aborted }
public enum RankedAbortReason { Restart, Menu, FocusLoss, DisplayChange, ConnectionLost, Replaced, ProtocolViolation, ServerShutdown, SteamInvalid }
public sealed record ClientClaims(string BuildId, string ProtectionStatus, int ProtocolVersion);
public sealed record RankedRoundSetup(long RoundId, byte[] RoundKey, ulong SteamId, string BoardId, TimingRules Timing, ClientClaims Claims, IReadOnlyList<PingSample> RecentPings);
public abstract record RankedEvent;
public sealed record TargetSpawnedEvent(int TargetId, int RoundTick, int StartTick, ChaosState State) : RankedEvent;
public sealed record TargetChangedEvent(int TargetId, int TargetTick, ChaosState State) : RankedEvent;
public sealed record ShotDecidedEvent(int Sequence, ShotStatus Status, string? Reason, int TargetId, int Hits, int Misses) : RankedEvent;
public sealed record RoundEndedEvent(RoundResult Result, string? AbortReason) : RankedEvent;   // AbortReason: exact ranked name, null when completed

public sealed record RankedTargetRecord(int TargetId, int RoundTick, int StartTick, long SpawnUs);
public sealed record RankedShotRecord(int Sequence, long ClaimedRoundId, int TargetId, int TargetTick, int X, int Y, long ArrivalUs,
    int? ServerClock, int? Age, int? Window, int PingCount, bool Passed, string? Reason, int? RoundTick, int Charge);
public sealed record RankedEndRecord(RoundState Terminal, string? AbortReason, long AtUs);
public sealed record RankedEnvelope(int FormatVersion, long RoundId, ulong SteamId, string BoardId, string RoundKey, int GeneratorVersion,
    TimingRules Timing, ClientClaims Claims, IReadOnlyList<PingSample> Pings, IReadOnlyList<RankedTargetRecord> Targets,
    IReadOnlyList<RankedShotRecord> Shots, RankedEndRecord End)
{
    public const int CurrentFormatVersion = 1;
}
public sealed record RankedRoundRecord(ReplayRecord Replay, RankedEnvelope Envelope);

public sealed class RankedRound   // not thread-safe: the host serializes calls
{
    public const long CountdownUs = 3_000_000;
    public RankedRound(RankedRoundSetup setup, long startUs);
    public long RoundId { get; }
    public RankedPhase Phase { get; }
    public static string RulesHash { get; }               // RulesetHash.Compute(Ruleset.ChaosClickV1)
    public IReadOnlyList<RankedEvent> Advance(long nowUs);
    public void NotePing(PingSample sample);
    public RankedRoundRecord Record { get; }              // InvalidOperationException until Completed or Aborted
}
```

**Rules:**
- **Times:** every µs input is absolute monotonic time. The envelope stores each one minus `startUs`, so pre-round ping samples are negative.
- **The constructor:**
  - It builds `new RoundSimulation(Ruleset.ChaosClickV1, new RankedTargetSource(setup.RoundKey, rules))`, so target 0 exists at round tick 0.
  - It copies `RecentPings` into the round's ping list.
- **`NotePing`** appends to that list. W always comes from `RttMath.EstimateTicks(pings, pings.Count, Timing.PingWindow)`, so the audit can recompute it.
- **`Advance(now)` during Countdown:** once `now ≥ startUs + CountdownUs`, it switches to Running.
  - Target 0's spawn time is `now`.
  - The feed is `new ChaosMotion(target 0 spawn, rules)`.
  - It emits `TargetSpawnedEvent(0, 0, 0, feed.State)` and records `RankedTargetRecord(0, 0, 0, now − startUs)`.
- **`Advance(now)` during Running and Ending:**
  - The target clock is `StartTick + RankedTicks.FromMicroseconds(now − spawnUs)`, and E = 7200 − B.
  - Step the feed while its clock is below `min(clock, E − 1)`. Each step where `feed.Changes` grew emits `TargetChangedEvent(k, feedClock, feed.State)`.
  - If the phase is Running and `clock ≥ E`, switch to Ending with deadline `E + Timing.EndWait(rtt)`.
  - In the same call, if the phase is Ending and `clock ≥ deadline`, call `sim.AdvanceTo(7200)`. That gives Completed: emit `RoundEndedEvent(sim.Result, null)` and freeze the record.
- **After a terminal phase:** `Advance` returns an empty list.
- **The record:**
  - `Replay = ReplayRecorder.From(sim, rules, seed: null)`.
  - `Envelope.RoundKey` is the key in lowercase hex, `GeneratorVersion` is `RankedTargetSource.GeneratorVersion`, and `End` is `(Completed, null, now − startUs)`.

`RoundHarness` is the shared test helper:
- `StartUs = 10_000_000`.
- `Key` is the bytes `00…1f`.
- The setup: `RoundId 42`, `SteamId 76561198000000001`, `RankedBoard.CurrentId`, `TimingRules.V1`, and claims `("test-build", "none", 1)`.
- Pings: 8 samples of 30 ms ending before `StartUs`. That gives an RTT of 4 ticks, W = 8 and an end wait of 8.
- `Expected(id, roundTick)` returns `new RankedTargetSource(Key, rules).Next(id, roundTick)`.
- `AdvanceToClock(targetId, clock)` calls `Advance(SpawnUs(k) + RankedTicks.ToMicroseconds(clock − StartTick(k)))`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Countdown_lasts_three_seconds_then_target_0_spawns_at_round_tick_0()
{
    var h = new RoundHarness();
    Assert.Empty(h.Round.Advance(RoundHarness.StartUs + 2_999_999));
    Assert.Equal(RankedPhase.Countdown, h.Round.Phase);
    var events = h.Round.Advance(RoundHarness.StartUs + 3_000_000);
    Assert.Equal(new RankedEvent[] { new TargetSpawnedEvent(0, 0, 0, new ChaosMotion(RoundHarness.Expected(0, 0), Ruleset.ChaosClickV1).State) }, events);
    Assert.Equal(RankedPhase.Running, h.Round.Phase);
}
```

Then:
- `Changes_are_sent_when_the_server_clock_reaches_them`:
  - Step a reference `ChaosMotion(Expected(0, 0))` to tick 600 and list `(c, State)` for every tick where `Changes` grew.
  - `AdvanceToClock(0, 600)` returns exactly those as `TargetChangedEvent(0, c, state)`, in order.
  - For the first change c, a fresh harness's `AdvanceToClock(0, c − 1)` excludes it and the next `AdvanceToClock(0, c)` includes it.
- `The_round_completes_after_the_end_wait`:
  - `AdvanceToClock(0, 7207)` emits no `RoundEndedEvent` and leaves the phase at Ending.
  - `AdvanceToClock(0, 7208)` ends with `RoundEndedEvent` where `Result.Terminal == Completed`, `Score == 0` and `AbortReason == null`, and the phase is Completed.
- `No_change_is_sent_at_or_after_round_tick_7200`: every `TargetChangedEvent.TargetTick` is below 7200.
- `Advance_after_the_end_returns_nothing`.
- `Record_is_unavailable_while_running`: throws `InvalidOperationException`.
- `A_completed_record_carries_the_round_identity`, checking:
  - The envelope: `RoundId 42`, the setup's `SteamId`, `BoardId == RankedBoard.CurrentId`, `RoundKey == "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f"`, `GeneratorVersion 1`, `Timing == V1`, `Targets == [ (0, 0, 0, 3_000_000) ]`, 8 pings all with negative times, and `End.Terminal == Completed`.
  - The replay: `Seed == null`, and `Targets[0].MotionSeed == Expected(0, 0).MotionSeed`.
- `Board_id_names_the_rules_generator_and_timing`: `IdFor("0123456789abcdef" + 48 more hex chars, 1, 1)` gives `"chaos_click_v1/0123456789abcdef/g1/t1"`.

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj --filter "FullyQualifiedName~RankedRoundFeedTests"`
Expected: build errors for the new types.

- [ ] **Step 3: Implement the files to the signatures and rules above**

- [ ] **Step 4: Run the tests**

Same command. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add server/PrecisionArena.Ranked tests/Ranked.Tests
git commit -m "feat: add the ranked round countdown, target feed and round end"
```

---

### Task 5: Ranked shots, start-tick charges and aborts

**Files:**
- Create: `server/PrecisionArena.Ranked/Round/ShotChecks.cs`, `RankedRejectReasons.cs`
- Modify: `server/PrecisionArena.Ranked/Round/RankedRound.cs`
- Test: `tests/Ranked.Tests/RankedRoundShotTests.cs`, `tests/Ranked.Tests/RankedRoundAbortTests.cs`. Extend `RoundHarness` with `ShotAt`.

**Interfaces:**
- Consumes: Task 4's round and records.
- Produces:

```csharp
public readonly record struct RankedShotClaim(long RoundId, int Sequence, int TargetId, int TargetTick, int X, int Y);
public static class RankedRejectReasons
{
    public const string NotRunning = "notRunning", WrongRound = "wrongRound", SequenceNotIncreasing = "sequenceNotIncreasing",
        Stale = "stale", NotShown = "notShown", Future = "future", Late = "late", AfterEnd = "afterEnd";
}
public readonly record struct ShotFacts(bool RoundMatches, int Sequence, int LastSequence, int TargetId, int ActiveTargetId,
    int TargetTick, int StartTick, int ServerClock, int RoundTickBase, int MaxAgeTicks, int DurationTicks);
public static class ShotChecks
{
    /// <summary>The first failing check's reason, or null when the shot goes to the simulation. The order is binding (spec "Shots").</summary>
    public static string? FirstFailure(in ShotFacts f);
}
// on RankedRound:
public IReadOnlyList<RankedEvent> Shot(long arrivalUs, RankedShotClaim claim);
public IReadOnlyList<RankedEvent> Abort(RankedAbortReason reason, long nowUs);
public static AbortReason ToSimulation(RankedAbortReason reason);   // Restart, Menu, FocusLoss map to themselves; every other reason is Failure
public static string Name(RankedAbortReason reason);                // camelCase: "restart" … "steamInvalid"
```

`FirstFailure` checks in this order, where `age = ServerClock − TargetTick`:
1. `!RoundMatches` gives wrongRound.
2. `Sequence ≤ LastSequence` gives sequenceNotIncreasing.
3. `TargetId ≠ ActiveTargetId` gives stale.
4. `TargetTick < StartTick` gives notShown.
5. `age < 1` gives future.
6. `age > MaxAgeTicks` gives late.
7. `RoundTickBase + TargetTick ≥ DurationTicks` gives afterEnd.
8. Otherwise the result is null.

**Rules for `Shot`:**
- It calls `Advance(arrivalUs)` first, and the returned list starts with that call's events.
- **Terminal phase:** it returns only `ShotDecidedEvent(rejected, notRunning)`, and nothing is recorded.
- **Countdown:** the shot is rejected as notRunning and recorded, with ServerClock, Age, Window and RoundTick left null.
- **Running or Ending:**
  - Build the facts from the active target.
  - The sequence is consumed (it becomes `LastSequence`, starting from −1) once `RoundMatches && Sequence > LastSequence`.
  - If a check fails, emit `ShotDecidedEvent(Rejected, reason, claim.TargetId, hits, misses)` and record the shot with `Passed: false`, its ServerClock and its Age.
- **When every check passes:**
  - `W = Timing.Window(RttMath…)`.
  - `decision = sim.Submit(new AcceptedShot(claim.Sequence, B + t, X, Y))`.
  - Record the shot with `Passed: true`, its Window, `RoundTick = B + t` and the PingCount.
- **When the decision is a hit:**
  - `charge = max(0, age − W)`, then `sim.AdvanceTo(min(B + t + 1, 7200))`.
  - If the simulation completed, emit ShotDecided, then `RoundEndedEvent`.
  - Otherwise the new target is `sim.ActiveTarget`, with `StartTick = charge`. Its feed is `new ChaosMotion(spawn)` stepped `charge` times silently, its spawn time is `arrivalUs`, and the phase is Running. Emit ShotDecided, then `TargetSpawnedEvent(k + 1, spawn.SpawnTick, charge, feed.State)`.
- **Counts:** hits and misses are counted from the simulation's decisions.
- **Charges** apply only to hits, so the recorded `Charge` is 0 for every other shot.

**Rules for `Abort`:**
- In a terminal phase it returns an empty list.
- Otherwise it calls `sim.Abort(ToSimulation(reason))` without advancing, sets `End = (Aborted, Name(reason), now − startUs)` and emits `RoundEndedEvent(sim.Result, Name(reason))`.

**Harness additions:**
- `RoundHarness.Running()` returns a harness already advanced to target 0's spawn.
- `NowUs` is the last time the harness passed to the round.
- `ShotAt(int targetId, int t, int age, int dx = 0, long? roundId = null, int? sequence = null)`:
  - It aims at the reference centre of `Expected(k, B_k)` stepped `t` times, moved `dx` logical units on X.
  - Arrival is `SpawnUs(k) + RankedTicks.ToMicroseconds(t + age − StartTick(k))`.
  - The sequence increases automatically.

- [ ] **Step 1: Write the failing shot tests**

```csharp
[Fact]
public void A_hit_scores_and_spawns_the_next_target_on_the_following_round_tick()
{
    var h = RoundHarness.Running();
    var events = h.ShotAt(0, t: 100, age: 6);
    Assert.Equal(new ShotDecidedEvent(0, ShotStatus.Hit, null, 0, 1, 0), events[0]);
    Assert.Equal(new TargetSpawnedEvent(1, 101, 0, new ChaosMotion(RoundHarness.Expected(1, 101), Ruleset.ChaosClickV1).State), events[1]);
}

[Theory]
[InlineData("wrongRound"), InlineData("sequenceNotIncreasing"), InlineData("stale"), InlineData("future"), InlineData("late")]
public void Rejections_name_the_first_failing_check(string reason)
{
    var h = RoundHarness.Running();
    if (reason == "sequenceNotIncreasing") h.ShotAt(0, 90, 6, dx: 40);   // a miss that uses sequence 0
    var decided = reason switch
    {
        "wrongRound" => h.ShotAt(0, 100, 6, roundId: 7),
        "sequenceNotIncreasing" => h.ShotAt(0, 100, 6, sequence: 0),
        "stale" => h.ShotAt(1, 100, 6),
        "future" => h.ShotAt(0, 100, 0),
        _ => h.ShotAt(0, 100, 61),
    };
    var d = Assert.IsType<ShotDecidedEvent>(decided.Last());
    Assert.Equal((ShotStatus.Rejected, reason), (d.Status, d.Reason));
    h.Round.Abort(RankedAbortReason.Restart, h.NowUs);
    Assert.Equal((false, reason), (h.Round.Record.Envelope.Shots[^1].Passed, h.Round.Record.Envelope.Shots[^1].Reason));
    Assert.DoesNotContain(h.Round.Record.Replay.Shots, s => s.Sequence == d.Sequence);
}
```

Then:
- `The_next_target_clock_starts_when_the_hit_arrived`: after the hit, `ShotAt(1, 50, 6)` is decided, not rejected, and its record has `ServerClock == 56`.
- `A_miss_keeps_the_target`: `ShotAt(0, 100, 6, dx: 40)` is a Miss with `Misses == 1` and no `TargetSpawnedEvent`.
- `Ages_from_1_to_60_are_judged`, a Theory over 1, 8, 9 and 60: each is a Hit.
- `A_shot_during_the_countdown_is_rejected_notRunning_and_recorded`.
- `A_shot_after_the_round_ended_is_rejected_and_not_recorded`: the envelope's shot count is unchanged.
- `A_hit_older_than_the_window_charges_the_excess_to_the_next_target`:
  - `ShotAt(0, 100, age: 12)` gives `TargetSpawnedEvent(1, 101, StartTick: 4, state)`, where the state is the reference `Expected(1, 101)` stepped 4 times.
  - The envelope shot has `Window == 8` and `Charge == 4`.
- `A_miss_older_than_the_window_is_not_charged`: the recorded `Charge` is 0.
- `A_shot_before_the_start_tick_is_rejected_notShown`: after the charged spawn, `ShotAt(1, 3, 6)` gives notShown.
- `The_window_follows_pings_noted_during_the_round`:
  - `NotePing` with a 100 ms RTT makes W 16.
  - `ShotAt(0, 100, 15)` is a hit with `Charge == 0`.
  - The record shows `Window == 16` and `PingCount == 9`.
- `A_late_hit_during_the_end_wait_continues_the_round`:
  - `AdvanceToClock(0, 7203)` puts the round in Ending.
  - `ShotAt(0, 7195, 8)` gives `TargetSpawnedEvent(1, 7196, 0, …)` and the phase is back to Running.
  - `AdvanceToClock(1, 12)` gives `RoundEndedEvent` with Completed, `Hits == 1` and `Score == 100`.
- `A_hit_on_round_tick_7199_completes_the_round_at_once`: ShotDecided then RoundEnded, with no TargetSpawned.
- `A_shot_at_round_tick_7200_is_rejected_afterEnd`: at clock 7206, during the wait, `ShotAt(0, 7200, 6)` gives afterEnd.
- `Same_tick_twice_is_rejected_by_the_simulation`: two shots at t = 100. The second one is passed, and the replay shows it as `Rejected` with `TickAlreadyUsed`.
- `A_target_charged_past_the_end_ends_the_round_after_the_wait` (Review Focus 5):
  - First `NotePing` with a 150 ms RTT. That's 18 ticks, so W = 18 and the end wait is 22.
  - `ShotAt(0, 7197, age: 21)` is a hit. It arrives at clock 7218, before the deadline of 7222.
  - That gives B = 7198, E = 2 and `StartTick == 3`, so the target starts past its end.
  - `AdvanceToClock(1, 23)` doesn't end the round, and `AdvanceToClock(1, 24)` gives `RoundEndedEvent` with Completed and `Hits == 1`.

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj --filter "FullyQualifiedName~RankedRoundShotTests"`
Expected: build errors for `Shot` and `ShotChecks`.

- [ ] **Step 3: Implement `ShotChecks`, `RankedRejectReasons` and `RankedRound.Shot`**

- [ ] **Step 4: Run the shot tests**

Same command. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add server/PrecisionArena.Ranked/Round tests/Ranked.Tests
git commit -m "feat: judge ranked shots with the window and start-tick charges"
```

- [ ] **Step 6: Write the failing abort tests**

```csharp
[Theory]
[InlineData(RankedAbortReason.Restart, AbortReason.Restart, "restart")]
[InlineData(RankedAbortReason.Menu, AbortReason.Menu, "menu")]
[InlineData(RankedAbortReason.FocusLoss, AbortReason.FocusLoss, "focusLoss")]
[InlineData(RankedAbortReason.DisplayChange, AbortReason.Failure, "displayChange")]
[InlineData(RankedAbortReason.ConnectionLost, AbortReason.Failure, "connectionLost")]
[InlineData(RankedAbortReason.Replaced, AbortReason.Failure, "replaced")]
[InlineData(RankedAbortReason.ProtocolViolation, AbortReason.Failure, "protocolViolation")]
[InlineData(RankedAbortReason.ServerShutdown, AbortReason.Failure, "serverShutdown")]
[InlineData(RankedAbortReason.SteamInvalid, AbortReason.Failure, "steamInvalid")]
public void Abort_keeps_the_exact_reason_and_maps_it_for_the_simulation(RankedAbortReason r, AbortReason sim, string name)
{
    var h = RoundHarness.Running();
    var ended = Assert.IsType<RoundEndedEvent>(Assert.Single(h.Round.Abort(r, h.NowUs)));
    Assert.Equal((RoundState.Aborted, sim, name), (ended.Result.Terminal, ended.Result.AbortReason!.Value, ended.AbortReason!));
    Assert.Equal(name, h.Round.Record.Envelope.End.AbortReason);
}
```

Then:
- `Abort_during_the_countdown_stores_an_aborted_round_with_no_score`:
  - `Abort(Restart, StartUs + 1_000_000)` gives `End == (Aborted, "restart", 1_000_000)` and `Score == 0`.
  - The envelope's `Targets` is empty, and `Replay.Terminal.State == Aborted`.
- `Abort_after_completion_changes_nothing`: the result is empty and `Record` is the same instance as before.
- `Every_round_in_these_tests_replays_exactly`: `ReplayRunner.Run(Record.Replay).Passed` holds for the completed, charged, late-hit and aborted rounds above.

- [ ] **Step 7: Run them, see them fail, implement `Abort`, `ToSimulation` and `Name`, then run them again**

Run: `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj`
Expected: first FAIL (missing `Abort`), then PASS.

- [ ] **Step 8: Commit**

```bash
git add server/PrecisionArena.Ranked/Round tests/Ranked.Tests
git commit -m "feat: abort ranked rounds with their exact reasons"
```

---

### Task 6: Round record serializer, audit and ranked golden fixtures

**Files:**
- Modify: `shared/Simulation/Replay/ReplaySerializer.cs`. Make `CreateOptions()` `public static`, with the doc comment "A new options instance with the replay format's settings." Its behaviour doesn't change.
- Create: `server/PrecisionArena.Ranked/Replay/RankedRecordSerializer.cs`, `RankedAudit.cs`
- Create: `tests/Ranked.Tests/RankedScenarios.cs`, `RankedAuditTests.cs`, `RankedFixtureWriter.cs`, `GoldenRankedTests.cs`
- Create (generated): `tests/fixtures/ranked_rounds/completed_with_charges.json`, `tests/fixtures/ranked_rounds/aborted_in_countdown.json`

**Interfaces:**
- Consumes: Task 4 and 5 records, `ShotChecks`, `RttMath`, `RankedTargetSource`, `ReplayRunner`, `ReplayReport` and `ReplaySerializer.CreateOptions()`.
- Produces:

```csharp
public static class RankedRecordSerializer
{
    public const int MaxBytes = 4 * 1024 * 1024;
    public static string Serialize(RankedRoundRecord record);   // ReplaySerializer.CreateOptions(): camelCase, indented, "\n", ulong as decimal string
    public static RankedRoundRecord Deserialize(string json);   // InvalidReplayException over MaxBytes; JsonException on a bad shape
}
public static class RankedAudit
{
    public const int MaxMismatches = 100;
    public static ReplayReport Verify(RankedRoundRecord record);
}
```

`Verify` works through these steps in order. It appends mismatch strings and stops adding at 100.
1. **Pins:**
   - `Replay.Ruleset == Ruleset.ChaosClickV1`, or report `"ruleset: not chaos_click_v1"`.
   - `Envelope.BoardId == RankedBoard.IdFor(Replay.RulesetHash, GeneratorVersion, Timing.Version)`, or report `"boardId: expected …, got …"`.
   - `FormatVersion` must be 1 and `GeneratorVersion` must be 1.
2. **Round key:** it must be 64 lowercase hex characters. If not, report `"roundKey: missing"` and return at once.
3. **Targets:**
   - For each replay target i, compare it with `new RankedTargetSource(key).Next(i, SpawnTick)`. Each differing cx, cy, dir or motionSeed reports `"targets[i].<field>: does not match the round key"`.
   - Envelope target i must have `TargetId == i` and `RoundTick == Replay.Targets[i].SpawnTick`. Target 0 has `(RoundTick 0, StartTick 0)`.
   - The replay may have exactly one more target than the envelope, and only when the envelope has no targets and `End.Terminal == Aborted`. That is the countdown abort.
4. **Shots:** walk the envelope's shots, keeping the active target index (starting at 0), `LastSequence` (starting at −1) and a cursor into `Replay.Shots`.
   - A shot that arrived before `Targets[0].SpawnUs`, or with no targets at all, must be `notRunning`.
   - Otherwise recompute `ServerClock = StartTick + FromMicroseconds(ArrivalUs − SpawnUs)` and `Age`, and compare each.
   - Compute the expected reason with `ShotChecks.FirstFailure` from the recorded numbers, and compare it with `Passed` and `Reason`.
   - **For a passed shot:**
     - `Window == Timing.Window(RttMath.EstimateTicks(Pings, PingCount, PingWindow))`.
     - `RoundTick == B + TargetTick`.
     - Its sequence, tick, x and y equal the replay shot at the cursor, which then moves on.
     - If that replay shot is a Hit, `Charge == max(0, Age − Window)`. The next envelope target must then have `StartTick == Charge` and `RoundTick == RoundTick + 1`, and the active index moves on. Otherwise `Charge == 0`.
   - `PingCount` must never decrease and must stay at or below `Pings.Count`.
   - Mismatches are reported as `"envelope.shots[i].<field>: expected …, got …"` or `"envelope.shots[i]: does not match replay shots[j]"`. Once the walk ends, every replay shot must have been matched.
5. **Simulation:** append each mismatch from `ReplayRunner.Run(Replay)`, prefixed `"replay: "`.

`RankedScenarios` builds deterministic records with `RoundHarness`:
- `CompletedWithCharges()`:
  - Target k is hit at t = 40, with age 6 for even k and age 12 for odd k.
  - Every fifth target also gets a miss at t = 30 first.
  - Pings are noted every 250 ms of wall time, with RTTs cycling through 20, 30 and 40 ms.
  - The round runs to completion.
- `AbortedInCountdown()`: an abort with Restart 1 s after the start.
- `AbortedMidRound()`: three hits, then an abort with ConnectionLost.
- `WithRejections()`: one shot for each of wrongRound, sequenceNotIncreasing, stale, future, late, notShown and notRunning, then the round runs to completion.

- [ ] **Step 1: Write the failing tests**

```csharp
public static TheoryData<string> Scenarios => new() { "completed", "abortedInCountdown", "abortedMidRound", "withRejections" };

[Theory, MemberData(nameof(Scenarios))]
public void Every_scenario_verifies(string name) => Assert.Empty(RankedAudit.Verify(RankedScenarios.Get(name)).Mismatches);

[Theory, MemberData(nameof(Scenarios))]
public void Serializer_round_trips_every_scenario(string name)
{
    string json = RankedRecordSerializer.Serialize(RankedScenarios.Get(name));
    Assert.Equal(json, RankedRecordSerializer.Serialize(RankedRecordSerializer.Deserialize(json)));
}

[Fact]
public void A_missing_round_key_stops_the_audit() =>
    Assert.Equal(new[] { "roundKey: missing" }, RankedAudit.Verify(Tamper.Envelope(RankedScenarios.Completed(), e => e with { RoundKey = "" })).Mismatches);
```

Then the tampering tests. Each one changes a single field of `CompletedWithCharges()` and asserts that a mismatch starting with the given prefix is present:
- `A_changed_shot_is_caught`: replay shot 3's `X + 5000` gives `"envelope.shots["`.
- `A_changed_target_is_caught`: replay target 2's `Cx + 1` gives `"targets[2].cx: does not match the round key"`.
- `A_changed_window_is_caught`: setting the first passed shot's `Window` to 18 gives `"envelope.shots["` plus `"].window"`.
- `A_changed_age_is_caught`: `Age + 1` gives `"].age"`.
- `A_changed_charge_is_caught`: setting the first charged target's `StartTick` to 0 gives `"envelope.targets["` plus `"].startTick"`.
- `A_ruleset_other_than_chaos_click_v1_is_caught`: `"ruleset: not chaos_click_v1"`.
- `The_mismatch_list_is_capped_at_100`: changing every replay shot's X gives exactly 100 mismatches.

`Tamper` is a test helper that rebuilds records with `with` and LINQ.

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj --filter "FullyQualifiedName~RankedAuditTests"`
Expected: build errors for `RankedAudit` and `RankedRecordSerializer`.

- [ ] **Step 3: Make `ReplaySerializer.CreateOptions` public, run the Simulation suite, and commit**

Run: `dotnet test tests/Simulation.Tests/PrecisionArena.Simulation.Tests.csproj`
Expected: PASS.

```bash
git add shared/Simulation/Replay/ReplaySerializer.cs
git commit -m "refactor: share the replay serializer options"
```

- [ ] **Step 4: Implement `RankedRecordSerializer` and `RankedAudit`, then run the audit tests**

Same command as Step 2. Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add server/PrecisionArena.Ranked/Replay tests/Ranked.Tests
git commit -m "feat: serialize and audit ranked round records"
```

- [ ] **Step 6: Add the fixture writer and golden tests**

`RankedFixtureWriter` copies the `WriteFixturesFactAttribute` pattern from `tests/Simulation.Tests/FixtureWriter.cs`: it is skipped unless `PA_WRITE_FIXTURES=1`. It writes `completed_with_charges.json` and `aborted_in_countdown.json` with `RankedRecordSerializer.Serialize`.

`GoldenRankedTests.Fixture_verifies_and_reserializes_byte_identically`, a Theory over both files, checks two things:
- `RankedAudit.Verify(Deserialize(text)).Passed`.
- `Serialize(Deserialize(text)) == text`.

Run: `$env:PA_WRITE_FIXTURES='1'; dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj --filter "FullyQualifiedName~RankedFixtureWriter"; Remove-Item Env:PA_WRITE_FIXTURES`, then `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj`
Expected: both fixture files are written, and the whole suite passes.

- [ ] **Step 7: Commit**

```bash
git add tests/Ranked.Tests tests/fixtures/ranked_rounds
git commit -m "test: add the ranked golden fixtures"
```

---

### Task 7: Ranked protocol messages and codec

**Files:**
- Create: `shared/Protocol/Ranked/RankedProtocol.cs` for the constants and the code and reason sets.
- Create: `shared/Protocol/Ranked/RankedClientMessages.cs`, `RankedServerMessages.cs`, `RankedJsonContext.cs`, `RankedCodec.cs`, `RankedPayloadLimits.cs`
- Modify: `shared/Protocol/PayloadLimits.cs`, to change the Origin rule and add `RankedOrigin`.
- Modify: `tests/Protocol.Tests/PayloadLimitsTests.cs:291`. Only this line changes: it pins the rule this design changes.
- Test: `tests/Protocol.Tests/RankedSamples.cs`, `RankedCodecTests.cs`, `RankedPayloadLimitsTests.cs`, `tests/ClientCore.Tests/RankedConstantsTests.cs`

**Interfaces:**
- Produces (namespace `PrecisionArena.Protocol`; every DTO is a `sealed record` with `required … { get; init; }` properties, as in `ShotDtos.cs`):

```csharp
public static class RankedProtocol
{
    public const int Version = 1;
    public const string Path = "/ranked/v1";
    public const int MaxFrameBytes = 4096;
    public const int MaxDepth = 4;
    public const int MaxTicketHexLength = 2048;
    public const int DurationTicks = 7200;      // must equal Ruleset.ChaosClickV1.DurationTicks
    public const long MaxSpeedQ8 = 393_216;     // must equal ChaosMotion.SpeedMaxQ8
    public const int MaxStartTick = 240;
}
public static class RankedErrorCodes { public const string AuthFailed = "authFailed", VersionMismatch = "versionMismatch", Blocked = "blocked", Busy = "busy",
    Replaced = "replaced", ProtocolViolation = "protocolViolation", RateLimited = "rateLimited", ServerShutdown = "serverShutdown", InternalError = "internalError";
    public static bool IsKnown(string? code); }
public static class RankedStopReasons { public const string Restart = "restart", Menu = "menu", FocusLoss = "focusLoss", DisplayChange = "displayChange"; public static bool IsKnown(string? r); }
public static class RankedShotStatuses { public const string Hit = "hit", Miss = "miss", Rejected = "rejected"; public static bool IsKnown(string? s); }
public static class RankedTerminals { public const string Completed = "completed", Aborted = "aborted"; }

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HelloMessage), "hello")] [JsonDerivedType(typeof(StartRoundMessage), "startRound")]
[JsonDerivedType(typeof(ShotMessage), "shot")] [JsonDerivedType(typeof(StopRoundMessage), "stopRound")] [JsonDerivedType(typeof(PongMessage), "pong")]
public abstract record RankedClientMessage;
// HelloMessage { int ProtocolVersion; string BuildId; string ProtectionStatus; ulong SteamId; string Ticket }   (ticket: lowercase hex)
// StartRoundMessage { }
// ShotMessage { long RoundId; int Sequence; int TargetId; int TargetTick; int X; int Y }
// StopRoundMessage { long RoundId; string Reason }
// PongMessage { long PingId }

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]  // "welcome" "roundStarting" "targetSpawned" "targetChanged" "shotDecided" "roundEnded" "ping" "error"
public abstract record RankedServerMessage;
// ChaosStateDto { long X; long Y; long Vx; long Vy; long Dx; long Dy }            (Q8, as ChaosState without Timer)
// TimingRulesDto { int Version; int RenderMarginTicks; int JitterTicks; int CapTicks; int MaxAgeTicks; int PingIntervalMs; int PingWindow }
// BestEntryDto { int Score; int Misses; int Rank }
// WelcomeMessage { ulong SteamId; string ServerVersion; string BoardId; TimingRulesDto Timing; BestEntryDto? Best }
// RoundStartingMessage { long RoundId; int CountdownMs; string RulesHash }
// TargetSpawnedMessage { long RoundId; int TargetId; int RoundTick; int StartTick; ChaosStateDto State }
// TargetChangedMessage { long RoundId; int TargetId; int TargetTick; ChaosStateDto State }
// ShotDecidedMessage { long RoundId; int Sequence; string Status; string? Reason; int TargetId; int Hits; int Misses }
// RoundEndedMessage { long RoundId; string Terminal; string? AbortReason; int Score; int Hits; int Misses; int Expired; int Rejected;
//                     int AccuracyBasisPoints; int? MedianAcquisitionTicks; long? MeanAcquisitionTicksX1000; bool NewBest; int? Rank }
// PingMessage { long PingId; int RttMs }
// ServerErrorMessage { string Code; string Message }

public readonly record struct RankedDecodeResult<T>(T? Message, string? Error) where T : class { public bool Ok => Error is null; }
public static class RankedCodec
{
    public static byte[] Encode(RankedClientMessage message);
    public static byte[] Encode(RankedServerMessage message);
    public static RankedDecodeResult<RankedClientMessage> DecodeClient(ReadOnlySpan<byte> utf8);   // size → JSON → RankedPayloadLimits; never throws
    public static RankedDecodeResult<RankedServerMessage> DecodeServer(ReadOnlySpan<byte> utf8);
}
public static class RankedPayloadLimits
{
    public static string? Validate(RankedClientMessage? message);
    public static string? Validate(RankedServerMessage? message);
}
// PayloadLimits: public const string RankedOrigin = "Ranked"; Origin rule → "Origin must be LocalPractice or Ranked"
```

**JSON setup:**
- `RankedJsonContext` is an `internal partial class : JsonSerializerContext` with `[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]` and `[JsonSerializable]` for both base types.
- The codec's options are built at runtime as `new JsonSerializerOptions { TypeInfoResolver = RankedJsonContext.Default, UnmappedMemberHandling = Disallow, NumberHandling = Strict, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, MaxDepth = 4, AllowDuplicateProperties = false }`.
- Decode catches `JsonException` and `NotSupportedException` and turns them into `Error`.
- Frames over 4096 bytes are refused before parsing, with `"frame exceeds 4096 bytes"`.

**Validator rules.** Messages reuse the existing helper phrasings: `"<Field> out of range"`, `"<Field> unknown"`, `"<Field> is null"` and `"<Field> too long"`. A failure inside a nested object prefixes the field with its parent, as in `"State.Vx out of range"` or `"Timing.CapTicks out of range"`.

| Message | Rule |
|---|---|
| hello | ProtocolVersion ≥ 0 (a mismatch is the server's `versionMismatch`, not a shape error); BuildId 1–64 printable ASCII; ProtectionStatus 1–32 printable ASCII; SteamId > 0; Ticket 2–2048 chars, even length, only `0-9a-f` (`"Ticket must be even-length lowercase hex of 2-2048 characters"`) |
| shot | RoundId, Sequence, TargetId ≥ 0; 0 ≤ TargetTick < 7200; X, Y in the playable span (`PayloadLimits.MinX…MaxYExclusive`) |
| stopRound | RoundId ≥ 0; Reason in `RankedStopReasons` |
| pong | PingId ≥ 0 |
| welcome | SteamId > 0; ServerVersion 1–64; BoardId 1–64 printable ASCII. Timing: Version ≥ 1, RenderMarginTicks 0–30, JitterTicks 0–30, CapTicks 1–120, MaxAgeTicks CapTicks–240, PingIntervalMs 50–2000, PingWindow 1–64. Best: null, or Score ≥ 0, Misses ≥ 0 and Rank ≥ 1 |
| roundStarting | RoundId ≥ 0; CountdownMs 0–10000; RulesHash is 64 lowercase hex |
| targetSpawned | RoundId, TargetId ≥ 0; 0 ≤ RoundTick < 7200; 0 ≤ StartTick ≤ 240; State valid |
| targetChanged | RoundId, TargetId ≥ 0; 0 ≤ TargetTick < 7200; State valid |
| state | X in [MinX × 256, MaxXExclusive × 256); Y in [MinY × 256, MaxYExclusive × 256); \|Vx\|, \|Vy\|, \|Dx\|, \|Dy\| ≤ 393216 |
| shotDecided | RoundId, Sequence, TargetId, Hits, Misses ≥ 0; Status in `RankedShotStatuses`; Reason ≤ 64 |
| roundEnded | RoundId ≥ 0; Terminal is completed or aborted; AbortReason null when completed (`"AbortReason must be null unless aborted"`) and required when aborted (`"AbortReason required when aborted"`), ≤ 64; counts ≥ 0; AccuracyBasisPoints 0–10000; Median and Mean null or ≥ 0; Rank null or ≥ 1 |
| ping | PingId ≥ 0; RttMs 0–60000 |
| error | Code in `RankedErrorCodes`; Message ≤ 256 |

- [ ] **Step 1: Write the failing codec tests**

```csharp
[Theory, MemberData(nameof(RankedSamples.ClientMessages), MemberType = typeof(RankedSamples))]
public void Every_client_message_round_trips(RankedClientMessage m) => Assert.Equal(m, RankedCodec.DecodeClient(RankedCodec.Encode(m)).Message);

[Theory, MemberData(nameof(RankedSamples.ServerMessages), MemberType = typeof(RankedSamples))]
public void Every_server_message_round_trips(RankedServerMessage m) => Assert.Equal(m, RankedCodec.DecodeServer(RankedCodec.Encode(m)).Message);

[Fact]
public void Encoded_messages_are_camelCase_with_the_type_first() =>
    Assert.Equal("""{"type":"pong","pingId":3}""", Encoding.UTF8.GetString(RankedCodec.Encode(new PongMessage { PingId = 3 })));

[Theory]
[InlineData(""), InlineData("{"), InlineData("[]"), InlineData("""{"pingId":3}"""), InlineData("""{"type":"nope"}"""),
 InlineData("""{"type":"pong","pingId":3,"extra":1}"""), InlineData("""{"type":"pong"}"""), InlineData("""{"type":"pong","pingId":"3"}"""),
 InlineData("""{"type":"pong","pingId":3,"pingId":4}"""), InlineData("""{"type":"stopRound","roundId":1,"reason":null}"""),
 InlineData("""{"pingId":3,"type":"pong"}""")]
public void Malformed_frames_are_refused_with_a_reason(string json)
{
    var result = RankedCodec.DecodeClient(Encoding.UTF8.GetBytes(json));
    Assert.False(result.Ok);
    Assert.False(string.IsNullOrEmpty(result.Error));
}
```

Then:
- `A_frame_over_4096_bytes_is_refused_before_parsing`: the error is `"frame exceeds 4096 bytes"`.
- `A_server_message_is_not_a_client_message`: `DecodeClient(Encode(new PingMessage{…}))` is not Ok.
- `Decoding_applies_the_payload_limits`: a shot with `TargetTick = 7200` gives `Error == "TargetTick out of range"`.

`RankedPayloadLimitsTests` holds:
- One `Sample_is_valid` test per message, each returning null.
- A Theory per row of the table, at the boundaries. For example:
  - `TargetTick` 7199 is OK, while −1 and 7200 fail.
  - A `Ticket` of `"abc"`, of `"AB"`, or of 2050 chars fails.
  - `SteamId` 0 fails, `Vx` 393217 fails, and `Reason` `"quit"` fails.
  - `MaxAgeTicks` below `CapTicks` fails.
  - A completed round with an `AbortReason` fails, and so does an aborted one without one.
  - `Code` `"nope"` fails.

In `PayloadLimitsTests.cs:291`, the line becomes `Assert.Equal("Origin must be LocalPractice or Ranked", PayloadLimits.Validate(Samples.Result() with { Origin = "Server" }));`. A new test `Ranked_origin_is_accepted` sits next to it.

`RankedConstantsTests` in ClientCore.Tests, because that project sees both sides:
- `Assert.Equal(Ruleset.ChaosClickV1.DurationTicks, RankedProtocol.DurationTicks)`
- `Assert.Equal(ChaosMotion.SpeedMaxQ8, RankedProtocol.MaxSpeedQ8)`

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/Protocol.Tests/PrecisionArena.Protocol.Tests.csproj`
Expected: build errors for the ranked types.

- [ ] **Step 3: Implement the messages, context, codec and validators**

- [ ] **Step 4: Run Protocol and ClientCore tests**

Run: `dotnet test tests/Protocol.Tests/PrecisionArena.Protocol.Tests.csproj` and `dotnet test tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj`
Expected: PASS. The existing invalid-payload fixture tests are untouched and still pass.

- [ ] **Step 5: Commit**

```bash
git add shared/Protocol/Ranked tests/Protocol.Tests/Ranked*.cs tests/ClientCore.Tests/RankedConstantsTests.cs
git commit -m "feat: add the ranked protocol messages and codec"
git add shared/Protocol/PayloadLimits.cs tests/Protocol.Tests/PayloadLimitsTests.cs
git commit -m "feat: accept ranked results in the session result validator"
```

---

### Task 8: Server host: sign-in and pings

**Files:**
- Create: `server/PrecisionArena.Server/PrecisionArena.Server.csproj`
  - `Microsoft.NET.Sdk.Web`, `OutputType Exe`, `InvariantGlobalization true` and `AllowUnsafeBlocks true` (needed for `LibraryImport`).
  - ProjectReferences to Ranked and Protocol.
- Create: `Program.cs`, `appsettings.json`, `RankedServerOptions.cs`, `RankedServerHost.cs`
- Create: `Identity/IIdentityVerifier.cs`, `Identity/UnavailableIdentityVerifier.cs`
- Create: `Rounds/IRoundStore.cs`, `Rounds/InMemoryRoundStore.cs`
- Create: `Connections/PlayerConnection.cs`, `Connections/Outbox.cs`
- Create: `Scheduling/ITickable.cs`, `Scheduling/RoundScheduler.cs`, `Scheduling/ServerClock.cs`, `Scheduling/WindowsTimerResolution.cs`
- Create: `tests/Server.Tests/PrecisionArena.Server.Tests.csproj` and its lock file. Tests: `OutboxTests.cs`, `SchedulerTests.cs`, `ArchitectureTests.cs`.
- Create: `tests/Ranked.TestSupport/PrecisionArena.Ranked.TestSupport.csproj`
  - A class library with no packages, a `FrameworkReference` to `Microsoft.AspNetCore.App`, and ProjectReferences to Server and ClientCore.
  - Files: `TestCertificates.cs`, `FakeIdentityVerifier.cs`, `TestServer.cs`, `RawRankedClient.cs`.
- Create: `tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj` and its lock file, referencing TestSupport. Test file: `HandshakeTests.cs`.
- Modify: `PrecisionArena.sln` to add all four projects.
- Modify: `tools/test.ps1`. After the coverage loop, add plain `dotnet test --no-restore` runs, without coverage, of Server.Tests and Ranked.IntegrationTests. Write logs and trx the same way, and fail the script on a non-zero exit.

**Interfaces:**
- Consumes: Task 4's `RankedBoard.CurrentId`, `TimingRules.V1`, `RttEstimator` and `RankedRoundRecord`, and Task 7's codec and messages.
- Produces:

```csharp
namespace PrecisionArena.Server;
public sealed class RankedServerOptions
{
    public string ListenAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 7443;
    public string CertificatePath { get; set; } = "";
    public string? CertificatePassword { get; set; }
    public int HelloTimeoutMs { get; set; } = 5000;
    public int VerifyTimeoutMs { get; set; } = 10000;
    public int PongTimeoutMs { get; set; } = 3000;
    public int OutboxCapacity { get; set; } = 256;
}
public enum IdentityVerdict { Accepted, Rejected, Unavailable }
public interface IIdentityVerifier
{
    /// <summary>Accepted only when the ticket proves the Steam ID. Never throws for a bad ticket.</summary>
    Task<IdentityVerdict> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, CancellationToken cancellationToken);
    void End(ulong steamId);
}
public sealed class UnavailableIdentityVerifier : IIdentityVerifier;   // always Unavailable: fails closed until plan 2 adds Steam
public interface IRoundStore { void Save(RankedRoundRecord record); }
public sealed class InMemoryRoundStore : IRoundStore { public IReadOnlyList<RankedRoundRecord> Snapshot(); }   // thread-safe
public interface ITickable { void OnTick(long nowUs); }
public static class ServerClock { public static long NowUs { get; } }   // Stopwatch timestamp → µs with exact integer maths (Int128)
public sealed class RoundScheduler : IHostedService
{
    public RoundScheduler(ILogger<RoundScheduler> logger);
    public void Register(ITickable tickable);
    public void Unregister(ITickable tickable);
}   // one dedicated thread: each pass ticks a snapshot of registrations, then Thread.Sleep(1); timeBeginPeriod(1)/timeEndPeriod(1) on Windows via [LibraryImport("winmm.dll")]; an exception from one tickable is logged and doesn't stop the others
public sealed class Outbox
{
    public Outbox(int capacity);
    public bool TryPost(byte[] frame);      // false and Overflowed once full
    public bool Overflowed { get; }
    public ChannelReader<byte[]> Reader { get; }
    public void Complete();
}
public static class RankedServerHost
{
    public static WebApplication Build(RankedServerOptions options, X509Certificate2 certificate, IIdentityVerifier verifier, IRoundStore store);
}
namespace PrecisionArena.Ranked.TestSupport;
public static class TestCertificates { public static X509Certificate2 CreateServer(); }   // ECDSA P-256, CN=localhost, SAN localhost + 127.0.0.1, valid now−1h..now+1d, re-imported via X509CertificateLoader.LoadPkcs12 so SslStream on Windows accepts it
public sealed class FakeIdentityVerifier : IIdentityVerifier
{
    public static byte[] TicketFor(ulong steamId);        // UTF-8 "ticket-{steamId}"
    public IdentityVerdict? ForcedVerdict { get; set; }   // null: Accepted exactly for TicketFor(steamId)
    public bool Hang { get; set; }                        // never answers until cancelled
    public int Calls { get; }
    public IReadOnlyCollection<ulong> Ended { get; }
}
public sealed class TestServer : IAsyncDisposable
{
    public static Task<TestServer> StartAsync(FakeIdentityVerifier? verifier = null, Action<RankedServerOptions>? configure = null);  // 127.0.0.1, port 0
    public int Port { get; }
    public X509Certificate2 Certificate { get; }
    public FakeIdentityVerifier Verifier { get; }
    public InMemoryRoundStore Store { get; }
}
public sealed class RawRankedClient : IAsyncDisposable   // accepts any certificate: these tests are about the server
{
    public static Task<RawRankedClient> ConnectAsync(int port);
    public bool AutoPong { get; set; }                     // default true: answers and skips pings
    public Task SendAsync(RankedClientMessage message);
    public Task SendRawAsync(string text);
    public Task SendBinaryAsync(byte[] bytes);
    public Task<T> ReceiveAsync<T>(TimeSpan timeout) where T : RankedServerMessage;   // fails on any other type
    public Task<WelcomeMessage> SignInAsync(ulong steamId);
    public Task<WebSocketCloseStatus?> WaitForCloseAsync(TimeSpan timeout);
    public long LastReceiptUs { get; }
}
```

**Connection rules:**
- **Kestrel:**
  - `Listen(IPAddress.Parse(ListenAddress), Port, o => { o.Protocols = HttpProtocols.Http1; o.UseHttps(certificate, h => h.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13); })`.
  - `UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero })`.
  - Only `RankedProtocol.Path` accepts WebSocket upgrades. Anything else gets 404, and a plain HTTP request on that path gets 400.
- **Receiving:**
  - Read into a 4096-byte buffer.
  - A binary frame, or a frame that hasn't ended within 4096 bytes, is a protocol violation.
  - The arrival time is `ServerClock.NowUs`, taken when `ReceiveAsync` returns the frame's last segment and before decoding.
  - A decode error is a protocol violation.
- **Closing on an error:**
  - Post `ServerErrorMessage(code, message)`, complete the outbox, and give the send loop up to 1 s to drain.
  - Then close with 1008 (PolicyViolation), or 1001 (EndpointUnavailable) for `serverShutdown`.
  - A pong timeout or outbox overflow closes without an error message.
- **States:** AwaitingHello → Verifying → Ready → Closed.
  - **AwaitingHello:**
    - No frame within `HelloTimeoutMs` closes with `protocolViolation`.
    - A first message other than hello closes with `protocolViolation`.
    - A hello whose `ProtocolVersion ≠ RankedProtocol.Version` closes with `versionMismatch`.
  - **Verifying:**
    - The server decodes the ticket with `Convert.FromHexString` and calls `VerifyAsync` with a `VerifyTimeoutMs` cancellation.
    - Rejected, Unavailable, a timeout or an exception all close with `authFailed`.
    - Any message that arrives meanwhile closes with `protocolViolation`.
  - **Accepted, which moves the connection to Ready:**
    - Post a welcome: `SteamId`, `ServerVersion` (the assembly's informational version), `BoardId = RankedBoard.CurrentId`, `Timing` (V1 as a DTO) and `Best = null`.
    - Set `lastPongUs = now` and schedule the first ping at `now + PingIntervalMs`.
  - **Ready:**
    - A second hello closes with `protocolViolation`.
    - A pong whose id was never sent or was already answered closes with `protocolViolation`.
    - A valid pong adds the sample `(sentUs, arrivalUs)` to the connection's `RttEstimator(8)`.
- **`OnTick(now)`:**
  - Post a ping when one is due. Ids count from 0, and `RttMs = EstimateUs / 1000`.
  - If `now − lastPongUs > PongTimeoutMs × 1000`, close as connection lost.
  - If `TryPost` failed, close as connection lost.
  - An exception closes with `internalError`.
- **On close:** call `verifier.End(steamId)` once if the player was accepted, then `scheduler.Unregister`.
- **Logging:** the log names the Steam ID and the close reason, and never the ticket.
- **`Program.cs`:**
  - Options come from the `"Ranked"` section of `appsettings.json` and from environment variables (`Ranked__Port`).
  - An empty or missing `CertificatePath` stops startup with "Ranked:CertificatePath must point to a PFX file".
  - It loads the PFX with `X509CertificateLoader.LoadPkcs12FromFile`. The certificate constructor is obsolete and fails the build.
  - It uses `UnavailableIdentityVerifier` and `InMemoryRoundStore`.

- [ ] **Step 1: Scaffold the four projects, build, restore and commit**

Run: `dotnet build PrecisionArena.sln`
Expected: the build succeeds, and Server.Tests and Ranked.IntegrationTests each have a `packages.lock.json`.

```bash
git add server/PrecisionArena.Server tests/Server.Tests tests/Ranked.TestSupport tests/Ranked.IntegrationTests PrecisionArena.sln tools/test.ps1
git commit -m "build: add the ranked server and its test projects"
```

- [ ] **Step 2: Write the failing Server.Tests**

```csharp
[Fact]
public void Outbox_refuses_frames_past_its_capacity()   // Review Focus 4
{
    var outbox = new Outbox(2);
    Assert.True(outbox.TryPost(new byte[1]));
    Assert.True(outbox.TryPost(new byte[1]));
    Assert.False(outbox.TryPost(new byte[1]));
    Assert.True(outbox.Overflowed);
}

[Fact]
public async Task Scheduler_wakes_at_least_every_four_milliseconds()   // Review Focus 1
{
    var recorder = new TickRecorder();
    var scheduler = new RoundScheduler(NullLogger<RoundScheduler>.Instance);
    await scheduler.StartAsync(default);
    scheduler.Register(recorder);
    await Task.Delay(1000);
    await scheduler.StopAsync(default);
    Assert.True(recorder.GapPercentileUs(95) <= 4_000, $"p95 gap {recorder.GapPercentileUs(95)} µs");
}
```

Then:
- `Scheduler_keeps_ticking_others_when_one_throws`.
- `ServerClock_never_goes_backwards`.
- `Server_references_neither_ClientCore_nor_test_assemblies`: no referenced name is `PrecisionArena.ClientCore`, contains `Test`, or starts with `GodotSharp`.
- `Shared_and_client_projects_reference_no_server_project`: no `*.csproj` under `shared/` or `client/` contains `server/` or `server\`.
- `The_only_identity_verifier_in_the_server_fails_closed`: the server assembly's only implementation of `IIdentityVerifier` is `UnavailableIdentityVerifier`, and its `VerifyAsync` returns `Unavailable`.

- [ ] **Step 3: Write the failing handshake integration tests**

```csharp
[Fact]
public async Task A_valid_ticket_gets_a_welcome()
{
    await using var server = await TestServer.StartAsync();
    await using var client = await RawRankedClient.ConnectAsync(server.Port);
    var welcome = await client.SignInAsync(76561198000000001);
    Assert.Equal(76561198000000001UL, welcome.SteamId);
    Assert.Equal(RankedBoard.CurrentId, welcome.BoardId);
    Assert.Equal((1, 2, 2, 18, 60, 250, 8), (welcome.Timing.Version, welcome.Timing.RenderMarginTicks, welcome.Timing.JitterTicks,
        welcome.Timing.CapTicks, welcome.Timing.MaxAgeTicks, welcome.Timing.PingIntervalMs, welcome.Timing.PingWindow));
    Assert.Null(welcome.Best);
}
```

Then:
- `A_rejected_ticket_closes_with_authFailed`: a ticket made for another Steam ID gives `ServerErrorMessage.Code == "authFailed"` and close status 1008.
- `An_unavailable_login_service_closes_with_authFailed`: with `ForcedVerdict = Unavailable`. This is the fail-closed case.
- `A_login_service_that_never_answers_closes_with_authFailed`: with `Hang = true` and `VerifyTimeoutMs = 300`, the close comes within 2 s.
- `A_protocol_version_mismatch_closes_with_versionMismatch`: `ProtocolVersion = 2`.
- `No_hello_in_time_closes_with_protocolViolation`: `HelloTimeoutMs = 300`.
- `A_message_before_hello_closes_with_protocolViolation`: a pong sent first.
- `Bad_frames_close_with_protocolViolation`, a Theory over: the text `"{"`, a binary frame, and a 4097-byte text frame.
- `Pings_arrive_four_times_a_second`: in the 1.1 s after the welcome, 4 or 5 pings arrive with ids 0, 1, 2 and so on.
- `A_client_that_stops_answering_pings_is_closed`: with `AutoPong = false` and `PongTimeoutMs = 700`, the server closes within 2 s.
- `A_pong_for_a_ping_never_sent_closes_with_protocolViolation`.
- `Closing_ends_the_login_session`: after the client disposes, `Verifier.Ended` contains the Steam ID within 1 s.

- [ ] **Step 4: Run them to see them fail**

Run: `dotnet test tests/Server.Tests/PrecisionArena.Server.Tests.csproj` and `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj`
Expected: build errors for the server types.

- [ ] **Step 5: Implement the scheduler, clock, outbox, verifier and store types, then run Server.Tests**

Expected: PASS.

```bash
git add server/PrecisionArena.Server tests/Server.Tests
git commit -m "feat: add the ranked server scheduler and outbox"
```

- [ ] **Step 6: Implement `RankedServerHost`, `PlayerConnection` (sign-in and pings), `Program.cs` and the TestSupport types, then run the integration tests**

Expected: PASS.

- [ ] **Step 7: Commit**

```bash
git add server/PrecisionArena.Server tests/Ranked.TestSupport tests/Ranked.IntegrationTests
git commit -m "feat: sign players in to the ranked server over secure websockets"
```

---

### Task 9: Rounds on the server

**Files:**
- Create: `server/PrecisionArena.Server/Rounds/RoundMessages.cs`
- Modify: `server/PrecisionArena.Server/Connections/PlayerConnection.cs`
- Create: `tests/Ranked.TestSupport/RawTargetFollower.cs`, which follows one target from its spawned and changed states.
- Create: `tests/Ranked.TestSupport/StoredRounds.cs`, providing `IReadOnlyList<string> AuditFailures(InMemoryRoundStore store)`.
- Test: `tests/Server.Tests/RoundMessagesTests.cs`, `tests/Ranked.IntegrationTests/RoundWiringTests.cs`

**Interfaces:**
- Consumes: from Tasks 4 and 5, `RankedRound` (`Advance`, `Shot`, `Abort`, `NotePing`, `Record`, `Phase`) and the events. From Task 8, `PlayerConnection`, `Outbox` and `IRoundStore`.
- Produces:

```csharp
public static class RoundMessages
{
    public static RankedServerMessage ToMessage(long roundId, RankedEvent e);   // TargetSpawned/Changed/ShotDecided/RoundEnded → their messages
    public static ChaosStateDto ToDto(ChaosState s);                             // X = XQ8 … Dy = DyQ8; Timer dropped
    public static RoundStartingMessage Starting(long roundId);                   // CountdownMs 3000, RulesHash = RankedRound.RulesHash
}
public sealed class RawTargetFollower   // TestSupport
{
    public void OnSpawned(TargetSpawnedMessage m, long receiptUs);   // anchor = receipt + ToMicroseconds(2)
    public void OnChanged(TargetChangedMessage m);
    public (int TargetId, int Tick, int X, int Y) AimNow(long nowUs);  // displayed clock and centre, via ChaosMotion.Follower
}
```

**Rules:**
- **`startRound`:**
  - In Ready with no active round, it creates `new RankedRound(new RankedRoundSetup(…), now)`:
    - `RoundId` is a random value in [0, 2⁶³) from `RandomNumberGenerator`.
    - `RoundKey` is `RankedTargetSource.NewRoundKey()`.
    - The setup also takes the player's Steam ID, `RankedBoard.CurrentId`, `TimingRules.V1`, the claims from the hello, and `estimator.Recent`.
  - Then it posts `RoundMessages.Starting(roundId)`.
  - With a round already active, it posts `ServerErrorMessage(busy)` and the connection stays open.
- **`shot`:** with no active round, the server posts `ShotDecidedMessage` (rejected, `notRunning`) using the claim's round id. Otherwise it calls `round.Shot(arrivalUs, claim)`.
- **`stopRound`:** if the round id matches the active round, call `round.Abort(reason, now)`, where restart, menu, focusLoss and displayChange map to the RankedAbortReason with the same name. Otherwise the message is ignored, because an honest client can race the round's end.
- **`pong`:** also calls `round?.NotePing(sample)`.
- **`OnTick`:** also calls `round?.Advance(now)`.
- **Events:** each event list is mapped with `RoundMessages.ToMessage` and posted in order.
- **Round end:** when the phase becomes Completed or Aborted, call `store.Save(round.Record)` exactly once and clear the active round.
  - `RoundEndedMessage` takes `AbortReason` from `RoundEndedEvent.AbortReason`, with `NewBest = false` and `Rank = null`. Plan 3 fills those in.
- **Closing with an active round aborts it first:**
  - A dropped socket, pong timeout or outbox overflow aborts with `ConnectionLost`.
  - A protocol violation aborts with `ProtocolViolation`.
  - The host stopping (`IHostApplicationLifetime.ApplicationStopping`) aborts with `ServerShutdown`. The client gets the `serverShutdown` error and a 1001 close.
- **Locking:** every `RankedRound` call and every `Save` happens inside the connection's lock. Posting to the outbox is non-blocking, so it's allowed inside the lock.

- [ ] **Step 1: Write the failing mapping tests**

```csharp
[Fact]
public void Target_spawned_maps_every_field()
{
    var s = new ChaosState(1_000_000, 9_000_000, 100, -200, 300, -400, 17);
    Assert.Equal(new TargetSpawnedMessage { RoundId = 9, TargetId = 3, RoundTick = 120, StartTick = 4,
            State = new ChaosStateDto { X = 1_000_000, Y = 9_000_000, Vx = 100, Vy = -200, Dx = 300, Dy = -400 } },
        RoundMessages.ToMessage(9, new TargetSpawnedEvent(3, 120, 4, s)));
}
```

Then:
- `Shot_decisions_use_camelCase_statuses_and_reasons`: `(Hit, null)` maps to `"hit"` and null, and `(Rejected, "late")` to `"rejected"` and `"late"`.
- `Round_end_maps_the_result_and_the_exact_abort_reason`: an aborted result with Failure and `"connectionLost"` gives `Terminal "aborted"`, `AbortReason "connectionLost"` and every count, with `NewBest false` and `Rank null`.
- `Every_mapped_message_passes_the_payload_limits`: `RankedPayloadLimits.Validate(...) == null` for every message the cases above produce.

- [ ] **Step 2: Write the failing round integration tests**

Each test ends with `Assert.Empty(StoredRounds.AuditFailures(server.Store))`.

- `StartRound_gets_roundStarting_then_target_0_three_seconds_later`:
  - The gap between the two receipts is between 2.9 s and 3.3 s.
  - `TargetSpawned` has `(TargetId 0, RoundTick 0, StartTick 0)`.
  - `RulesHash == RankedRound.RulesHash`.
- `A_shot_at_the_shown_target_hits_and_the_next_target_spawns`:
  - The client aims with `RawTargetFollower.AimNow`.
  - The decision is `hit` with `Hits == 1`.
  - The next `TargetSpawned` has `TargetId 1` and `RoundTick == tick + 1`.
- `A_second_startRound_during_a_round_is_refused_with_busy`: the error code is `busy`, and a later ping still arrives.
- `A_shot_naming_another_round_is_rejected_wrongRound`.
- `A_shot_with_no_round_is_rejected_notRunning`.
- `Future_late_and_stale_shots_are_rejected_over_the_wire`, for target 0, all with `Hits` unchanged:
  - A shot whose `TargetTick` is 30 ticks ahead of the shown clock gets `future`.
  - A shot whose `TargetTick` is 70 ticks behind the server clock gets `late`. Send it once the target has been up at least 1 s.
  - A shot naming target 5 gets `stale`.
- `Stop_aborts_the_round_and_stores_it`:
  - `stopRound` with `restart` gives `RoundEnded` with `Terminal "aborted"` and `AbortReason "restart"`.
  - The store holds one record, and `End.AbortReason == "restart"`.
- `Disconnecting_mid_round_stores_an_aborted_round`: within 2 s the stored record has `End.AbortReason == "connectionLost"`.
- `A_protocol_violation_mid_round_stores_the_round_as_protocolViolation`: send the text `"{"` mid-round.
- `Stopping_the_server_aborts_rounds_with_serverShutdown`: dispose the `TestServer` mid-round. The client gets the `serverShutdown` error, and the stored record's abort reason is `serverShutdown`.
- `Messages_after_the_round_ended_leave_the_stored_round_unchanged` (Review Focus 3):
  - After a stop, send a shot, a `stopRound` and a pong.
  - The shot gets rejected with `notRunning`.
  - `RankedRecordSerializer.Serialize` of the stored record is the same text before and after.
- `A_busy_round_still_audits` (Review Focus 2):
  - For 5 s, send 15 shots a second, mixing shots at the shown target, at stale target ids, and at off-target points.
  - Then stop. The audit passes, and no shot decision is missing.

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet test tests/Server.Tests/PrecisionArena.Server.Tests.csproj` and `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~RoundWiringTests"`
Expected: build errors for `RoundMessages` and `RawTargetFollower`. Once those exist, the round tests fail with timeouts.

- [ ] **Step 4: Implement `RoundMessages` and commit**

Run: `dotnet test tests/Server.Tests/PrecisionArena.Server.Tests.csproj`
Expected: PASS.

```bash
git add server/PrecisionArena.Server/Rounds tests/Server.Tests
git commit -m "feat: map ranked round events to protocol messages"
```

- [ ] **Step 5: Wire rounds into `PlayerConnection`, add the TestSupport helpers, and run the integration suite**

Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj`
Expected: PASS.

- [ ] **Step 6: Commit**

```bash
git add server/PrecisionArena.Server tests/Ranked.TestSupport tests/Ranked.IntegrationTests
git commit -m "feat: run, abort and store ranked rounds on the server"
```

---

### Task 10: Game core: certificate pin, transport and sign-in

**Files:**
- Create: `shared/ClientCore/Ranked/CertificatePin.cs`, `RankedServerEndpoint.cs`, `ISteamIdentity.cs`, `IRankedTransport.cs`, `WebSocketRankedTransport.cs`, `RankedConnection.cs`, `RankedSignInException.cs`
- Test: `tests/ClientCore.Tests/FakeRankedTransport.cs`, `CertificatePinTests.cs`, `RankedConnectionTests.cs`. These make their certificates inline with `CertificateRequest`, because ClientCore.Tests doesn't reference TestSupport.
- Modify: `tests/Ranked.TestSupport/TestServer.cs` to add `Pin` and an `Endpoint` property. Add `tests/Ranked.TestSupport/FakeSteamIdentity.cs`.
- Test: `tests/Ranked.IntegrationTests/TransportTests.cs`

**Interfaces:**
- Consumes: Task 7's codec and messages, and the existing `ISessionClock`.
- Produces (namespace `PrecisionArena.ClientCore`):

```csharp
public static class CertificatePin
{
    public static string Compute(X509Certificate2 certificate);                  // lowercase hex SHA-256 of the SubjectPublicKeyInfo
    public static bool Matches(X509Certificate? presented, string expectedPin);  // CryptographicOperations.FixedTimeEquals; false for null
}
public sealed record RankedServerEndpoint(string Host, int Port, string CertificatePin) { public Uri Uri { get; } }   // wss://{Host}:{Port}/ranked/v1
public interface ISteamIdentity { ulong SteamId { get; } byte[] GetTicket(); void CancelTicket(); }
public interface IRankedTransport : IDisposable
{
    event Action<RankedServerMessage, long>? Received;   // raised on the network task with the receipt time from the session clock
    event Action<string>? Closed;                         // raised once
    Task ConnectAsync(RankedServerEndpoint endpoint, CancellationToken cancellationToken);
    Task SendAsync(RankedClientMessage message, CancellationToken cancellationToken);
}
public sealed class WebSocketRankedTransport : IRankedTransport { public WebSocketRankedTransport(ISessionClock clock); }
public enum RankedConnectionState { Disconnected, Connecting, SigningIn, Ready, Closed }
public sealed class RankedSignInException(string code, string message) : Exception(message)
{
    public const string ConnectionFailed = "connectionFailed";
    public const string TimedOut = "timedOut";
    public string Code { get; } = code;    // a RankedErrorCodes value or one of the two above
}
public sealed class RankedConnection : IDisposable
{
    public static readonly TimeSpan SignInTimeout = TimeSpan.FromSeconds(15);
    public RankedConnection(IRankedTransport transport, ISessionClock clock);
    public RankedConnectionState State { get; }
    public WelcomeMessage? Welcome { get; }
    public int LastRttMs { get; }
    public string? CloseReason { get; }
    public Task<WelcomeMessage> SignInAsync(RankedServerEndpoint endpoint, ISteamIdentity identity, string buildId, string protectionStatus, CancellationToken cancellationToken);
    public void Post(RankedClientMessage message);        // never blocks; a background loop sends in order
    public bool TryDequeue(out RankedServerMessage message, out long receiptUs);
}
// TestSupport: public string Pin { get; } and public RankedServerEndpoint Endpoint { get; } on TestServer; FakeSteamIdentity(ulong steamId) : ISteamIdentity
//              (ticket = FakeIdentityVerifier.TicketFor; counts CancelTicket calls)
```

**Rules:**
- **`WebSocketRankedTransport`:**
  - Sets `Options.RemoteCertificateValidationCallback = (_, cert, _, _) => CertificatePin.Matches(cert, endpoint.CertificatePin)`. Chain and name errors are ignored on purpose: the pin is the trust anchor.
  - Sets `KeepAliveInterval = TimeSpan.Zero`.
  - Frames are at most 4096 bytes and must be text. A larger frame, a binary frame or an undecodable one closes with `Closed("protocol: …")`.
  - Each frame's receipt time is the session clock's value when the frame completes.
  - Sends happen one at a time.
- **`RankedConnection`:**
  - A `PingMessage` is answered on the network task: `Post(new PongMessage { PingId })` and set `LastRttMs`. Pings are never queued.
  - Every other message is queued with its receipt time.
  - During `SignInAsync`:
    - The hello carries the protocol version, the build id, the protection status, the Steam ID and the ticket as lowercase hex.
    - A welcome completes the call.
    - A `ServerErrorMessage` gives a `RankedSignInException` with that code.
    - A failed connect or a close gives `ConnectionFailed`, and passing `SignInTimeout` gives `TimedOut`.
  - On a sign-in failure or a close, `identity.CancelTicket()` runs exactly once and the state becomes Closed.

- [ ] **Step 1: Write the failing unit tests**

```csharp
[Fact]
public async Task SignIn_sends_hello_with_the_identity_and_claims()
{
    var (transport, connection) = Fakes.Connection();
    var signIn = connection.SignInAsync(Fakes.Endpoint, new StubIdentity(76561198000000001, new byte[] { 0x0a, 0x0b }), "b1", "none", default);
    var hello = Assert.IsType<HelloMessage>(await transport.NextSentAsync());
    Assert.Equal((1, "b1", "none", 76561198000000001UL, "0a0b"), (hello.ProtocolVersion, hello.BuildId, hello.ProtectionStatus, hello.SteamId, hello.Ticket));
    transport.Deliver(Fakes.Welcome, receiptUs: 5);
    Assert.Same(Fakes.Welcome, await signIn);
    Assert.Equal(RankedConnectionState.Ready, connection.State);
}
```

Then:
- `SignIn_fails_with_the_server_error_code`: delivering an `authFailed` error gives `Code == "authFailed"`, the state is Closed and `CancelTicket` ran once.
- `SignIn_fails_when_the_transport_cannot_connect`: `Code == "connectionFailed"`.
- `Pings_are_answered_on_the_network_task_without_a_pump`:
  - `Deliver(new PingMessage { PingId = 7, RttMs = 42 })` is called from `Task.Run`.
  - Within 1 s, `Sent` contains `PongMessage { PingId = 7 }`.
  - `TryDequeue` returns false and `LastRttMs == 42`.
- `Other_messages_queue_in_order_with_their_receipt_time`.
- `A_server_close_marks_the_connection_closed_and_cancels_the_ticket`.
- `CertificatePinTests`:
  - `The_pin_is_the_sha256_of_the_public_key_info`: it equals `Convert.ToHexStringLower(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()))`.
  - `Certificates_with_the_same_key_share_a_pin_and_other_keys_differ`.
  - `Matches_refuses_null_and_other_pins`.

- [ ] **Step 2: Write the failing transport integration tests**

- `Signing_in_over_TLS_with_the_right_pin_reaches_Ready`.
- `A_wrong_pin_never_reaches_the_server`: an endpoint carrying another certificate's pin gives `connectionFailed`, and `Verifier.Calls == 0`.
- `Pings_are_answered_while_nobody_pumps`: sign in, then wait 4 s without calling `TryDequeue`. The state is still Ready, because the server's pong timeout is 3 s.

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet test tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj --filter "FullyQualifiedName~Ranked|FullyQualifiedName~CertificatePin"`
Expected: build errors for the new ClientCore types.

- [ ] **Step 4: Implement the pin, endpoint and identity types, run the pin tests, and commit**

Run: `dotnet test tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj --filter "FullyQualifiedName~CertificatePin"`
Expected: PASS.

```bash
git add shared/ClientCore/Ranked/CertificatePin.cs shared/ClientCore/Ranked/RankedServerEndpoint.cs shared/ClientCore/Ranked/ISteamIdentity.cs tests/ClientCore.Tests/CertificatePinTests.cs
git commit -m "feat: pin the ranked server certificate"
```

- [ ] **Step 5: Implement the transport and `RankedConnection`, then run the ClientCore suite and the transport tests**

Run: `dotnet test tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj` and `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~TransportTests"`
Expected: PASS. The existing `ClientCore_references_only_system_Simulation_and_Protocol` test still passes.

- [ ] **Step 6: Commit**

```bash
git add shared/ClientCore/Ranked tests/ClientCore.Tests tests/Ranked.TestSupport tests/Ranked.IntegrationTests
git commit -m "feat: sign in to the ranked server from the game core"
```

---

### Task 11: Ranked session client

**Files:**
- Create: `shared/ClientCore/Ranked/RankedSessionClient.cs`, `RankedDisplayStats.cs`, `DisplayedTarget.cs`
  - `DisplayedTarget` is internal. It holds the follower, the anchor, the stepped clock, the centre for each clock and the pending changes.
- Modify: `shared/ClientCore/Session/SessionContracts.cs` to add `SessionErrorCodes.ConnectionLost = "connectionLost"`, `SessionErrorCodes.NotSignedIn = "notSignedIn"` and `ShotReasons.NoTarget = "noTarget"`.
- Test: `tests/ClientCore.Tests/RankedSessionDriver.cs`, `tests/ClientCore.Tests/RankedSessionTests.cs`

**Interfaces:**
- Consumes:
  - From Task 10: `RankedConnection` (`State`, `Welcome`, `Post`, `TryDequeue`, `CloseReason`).
  - From Task 1: `ChaosMotion.Follower`.
  - Existing code: `ISessionClient`, `ISessionClock`, `TickMath`, `CircleHitTest`, `SessionStates`, and Protocol's `PayloadLimits.RankedOrigin`.
- Produces:

```csharp
public sealed record RankedDisplayStats(int LateChanges, int LateChangeTicks, int ChargedTicks, int ProvisionalMismatches, int DroppedShots);
public sealed class RankedSessionClient : ISessionClient
{
    public RankedSessionClient(RankedConnection connection, ISessionClock clock);
    public SessionPhase Phase { get; }
    public long RoundId { get; }                 // −1 until roundStarting
    public RankedDisplayStats Stats { get; }
}
```

**Rules:**
- **When events fire:** every event fires from inside `Pump` or `Stop`, as the `ISessionClient` contract requires. Commands only queue work.
- **`Start(request)`:** the request must pass `PayloadLimits.Validate` and name `"chaos_click_v1"`, or it fails with `invalidRequest`. Otherwise:
  - If the connection isn't Ready, it fails with `notSignedIn`.
  - If a round is already in progress, it fails with `busy`.
  - Otherwise the phase becomes Preparing and the client posts `StartRoundMessage`.
- **Each `Pump`, in this order:**
  1. Drain the connection queue in order, applying each message at its receipt time.
  2. Process the queued shots.
  3. Step the displayed target to now.
  4. Raise `StateChanged` if the snapshot changed (`SnapshotId` goes up by one), then `ShotResolved`, `Completed` and `Failed` in the order they arose.
- **`roundStarting`** sets `RoundId` and `RulesHash`, and the phase becomes Countdown.
- **`targetSpawned`:**
  - The target is shown from `anchorUs = receiptUs + ceil(Welcome.Timing.RenderMarginTicks × 1_000_000 / 120)`.
  - Its displayed clock is `StartTick + TickMath.ToTick(now − anchorUs, 120)`, and it isn't shown before the anchor.
  - The follower is `ChaosMotion.Follower(Ruleset.ChaosClickV1, new ChaosState(X, Y, Vx, Vy, Dx, Dy, 0))`, starting at `StartTick`.
  - `ChargedTicks += StartTick`, and the phase becomes Running.
- **`targetChanged` for the shown target:**
  - If its tick is at or after the stepped clock, the change is kept and replaces the state when stepping reaches that tick.
  - If its tick is before the stepped clock, the change is late:
    - `LateChanges++` and `LateChangeTicks += stepped clock − TargetTick`.
    - The state is replaced at `TargetTick` and stepped forward again, recomputing the centres from that tick on.
  - Changes for any other target are ignored.
- **Stepping and the local end:**
  - Stepping stops at `E − 1`, where `E = 7200 − B`.
  - Once `B + displayed clock ≥ 7200`, the phase becomes Finalizing and the target is hidden.
  - A later `targetSpawned` puts the phase back to Running.
- **Queued shots are checked in this order:**
  - `PayloadLimits.Validate(r)` fails → `invalidPayload`.
  - `r.RoundId ≠ RoundId` → `wrongRound`.
  - Phase not Running → `notRunning`.
  - `r.CallbackTimestampUs > now` → `futureTimestamp`.
  - No target shown at the callback time (none, hidden, or the callback was before the anchor) → `noTarget`, `DroppedShots++`, and nothing is sent.
  - Otherwise `t = StartTick + ToTick(callback − anchor)`. If `t ≥ E`, the shot is rejected as `notRunning`.
- **Sending a shot:**
  - Post `ShotMessage { RoundId, Sequence = r.Sequence, TargetId, TargetTick = t, X, Y }` and remember `B + t` for that sequence.
  - If `CircleHitTest.Contains(centre at t, 32, (X, Y))`, the hit is provisional and the target is hidden.
- **`shotDecided`:**
  - Raise `ShotResolved(ShotOutcomeDto { RoundId, Sequence, AcceptedTick = the remembered B + t, Status, Reason, TargetId, Hits, Misses })`.
  - The counts shown are always the server's.
  - Reconcile the provisional view:
    - A provisional hit that isn't a hit shows the target again.
    - A hit that wasn't provisional hides it.
    - Both cases count `ProvisionalMismatches++`.
- **`roundEnded`:**
  - Raise `Completed(SessionResultDto { RoundId, Origin = PayloadLimits.RankedOrigin, … })`.
  - Every result field comes from the message, `RulesHash` comes from `roundStarting`, and `RulesetVersion` and `SimulationVersion` come from `SimulationVersions`.
  - `ProtocolVersion = RankedProtocol.Version`.
  - The phase becomes Completed or Aborted, matching the message.
- **Failures:**
  - A `ServerErrorMessage` during a round raises `Failed(Code, Message)` and the phase becomes Aborted.
  - A closed connection during a round raises `Failed(connectionLost)` and the phase becomes Aborted.
- **`Stop(reason)`:**
  - Post `StopRoundMessage { RoundId, Reason = camelCase }`, set the phase to Aborted and raise `StateChanged` from `Stop`.
  - The later `roundEnded` is consumed without raising `Completed`, because ranked rounds don't go into local history.
- **The snapshot:**
  - `State` is the `SessionStates` name.
  - `Tick = B + displayed clock`. It holds its last value through gaps and hidden periods.
  - `Targets` holds the shown target as `VisibleTargetDto { Id, Cx, Cy, Radius = 32 }`, or is empty.
  - `Hits` and `Misses` are the server's counts, and `Expired` is 0.

- [ ] **Step 1: Write the failing tests**

The driver uses `FakeClock`, a `FakeRankedTransport`, and a `RankedConnection` already signed in with a delivered welcome. Its helpers are `Deliver(message, atUs)` and `PumpAt(us)`, and reference states come from a real `ChaosMotion` of a fixed spawn.

```csharp
[Fact]
public void A_spawned_target_appears_after_the_render_margin()
{
    var d = RankedSessionDriver.InRound();
    d.Deliver(d.Spawned(targetId: 0, roundTick: 0, startTick: 0), atUs: 1_000_000);
    d.PumpAt(1_016_666);
    Assert.Empty(d.LastSnapshot.Targets);
    d.PumpAt(1_016_667);
    Assert.Equal(d.ReferenceCentre(clock: 0), d.ShownCentre());
}

[Fact]
public void A_late_change_jumps_to_the_right_state_and_is_counted()
{
    var d = RankedSessionDriver.InRound().WithShownTarget(0);
    d.PumpAtClock(45);
    d.Deliver(d.ChangedAt(tick: 40), atUs: d.UsAtClock(45));
    d.PumpAtClock(45);
    Assert.Equal((1, 5), (d.Session.Stats.LateChanges, d.Session.Stats.LateChangeTicks));
    Assert.Equal(d.ReferenceCentre(clock: 45), d.ShownCentre());
}
```

Then:
- `Start_requires_chaos_click_v1`: any other ruleset gives `Failed` with `invalidRequest`.
- `Start_without_a_signed_in_connection_fails_notSignedIn`.
- `Start_sends_startRound`.
- `The_displayed_target_follows_the_shared_chaos_motion`: the centre at clock 50 matches the reference.
- `A_change_on_time_is_applied_at_its_tick`.
- `A_shot_names_the_shown_target_and_its_clock`: a callback at `anchor + ToMicroseconds(100)` posts `ShotMessage` with `TargetId 0` and `TargetTick 100`.
- `Clicks_with_no_target_shown_are_not_sent`: rejected with `noTarget`, nothing posted, and `DroppedShots == 1`.
- `A_provisional_hit_hides_the_target_until_the_next_spawn`.
- `A_server_miss_after_a_provisional_hit_shows_the_target_again`: `ProvisionalMismatches == 1`.
- `Round_time_holds_during_the_gap`: after a provisional hit at t = 100 with B = 0, `Tick` stays 100 until target 1 shows with `B = 101`, and then reads `101 + clock`.
- `A_charged_target_starts_at_its_start_tick`: with `StartTick 4`, the first shown clock is 4, the centre is the given state's, and `ChargedTicks == 4`.
- `Reaching_the_end_locally_waits_for_the_official_result`: the phase is Finalizing, and a later `targetSpawned` makes it Running again.
- `RoundEnded_completes_with_only_server_values`:
  - `Origin == "Ranked"`, and every count equals the message's.
  - `PayloadLimits.Validate(result) == null`.
- `Stop_posts_stopRound_and_aborts_locally`: the later `roundEnded` raises no `Completed`.
- `A_dropped_connection_fails_the_round_with_connectionLost`.
- `SubmitShot_raises_nothing_until_Pump`.

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj --filter "FullyQualifiedName~RankedSessionTests"`
Expected: build errors for `RankedSessionClient`.

- [ ] **Step 3: Implement the display half (spawn, changes, stepping, snapshot, end), run the tests, and commit**

Expected: the display tests pass, while the shot and result tests still fail.

```bash
git add shared/ClientCore tests/ClientCore.Tests
git commit -m "feat: show ranked targets from server-sent states"
```

- [ ] **Step 4: Implement shots, decisions, results, stop and failures, then run the whole ClientCore suite with coverage**

Run: `pwsh tools/test.ps1`
Expected: PASS, with ClientCore still at 80% line coverage or more.

- [ ] **Step 5: Commit**

```bash
git add shared/ClientCore tests/ClientCore.Tests
git commit -m "feat: play ranked rounds through the session client"
```

---

### Task 12: Bot, full ranked rounds and the Linux CI job

**Files:**
- Create: `tests/Ranked.TestSupport/RankedBot.cs`, `StopwatchClock.cs`
- Test: `tests/Ranked.IntegrationTests/FullRoundTests.cs`
- Modify: `.github/workflows/ci.yml` to add a `test-linux` job.

**Interfaces:**
- Consumes: `RankedConnection`, `WebSocketRankedTransport` and `RankedSessionClient` (Tasks 10–11), plus `TestServer`, `FakeSteamIdentity` and `StoredRounds` (Tasks 8–10).
- Produces:

```csharp
public sealed record BotOptions(int AcquisitionMinMs = 250, int AcquisitionMaxMs = 600, int FrameHz = 240, int Seed = 1);
public sealed record BotRoundReport(SessionResultDto Result, int ShotsFired, int ShotsHit, IReadOnlyDictionary<string, int> Rejections,
    RankedDisplayStats Display, TimeSpan WallTime);
public sealed class StopwatchClock : ISessionClock;
public sealed class RankedBot
{
    public RankedBot(RankedServerEndpoint endpoint, ulong steamId, BotOptions options);
    public Task<BotRoundReport> PlayRoundAsync(CancellationToken cancellationToken);   // throws when the round fails
}
```

**The bot:**
- It runs on a dedicated thread that pumps at `FrameHz`, as close as the OS sleep allows.
- It signs in with `FakeSteamIdentity` and starts with `SessionStartRequest { SchemaVersion 1, RulesetId "chaos_click_v1", InputCategory "bot", CustomRules null }`.
- The first time a target id is shown, it draws an acquisition time uniformly from [Min, Max] ms using `new Random(Seed)`.
- Once that time has passed since the target first showed, it submits a shot at the snapshot's centre, with `CallbackTimestampUs = now` and `LastSnapshotId` from the snapshot.
- It tallies `ShotResolved` by status and reason, and returns the report at `Completed`.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact(Timeout = 150_000)]
public async Task Two_bots_play_full_ranked_rounds_at_once_and_get_official_results()
{
    await using var server = await TestServer.StartAsync();
    var reports = await Task.WhenAll(
        new RankedBot(server.Endpoint, 76561198000000001, new BotOptions(Seed: 1)).PlayRoundAsync(default),
        new RankedBot(server.Endpoint, 76561198000000002, new BotOptions(Seed: 2)).PlayRoundAsync(default));
    foreach (var r in reports)
    {
        Assert.Equal(("Ranked", "completed"), (r.Result.Origin, r.Result.Terminal));
        Assert.Equal(100 * r.Result.Hits, r.Result.Score);
        Assert.True(r.Result.Hits >= 60, $"hits {r.Result.Hits}");
        Assert.Equal(r.ShotsFired, r.ShotsHit);          // loopback: every shot at the shown target is accepted
        Assert.Empty(r.Rejections);
        Assert.Equal(0, r.Display.LateChanges);
    }
    Assert.Equal(2, server.Store.Snapshot().Count);
    Assert.Empty(StoredRounds.AuditFailures(server.Store));
    Assert.Equal(reports.Select(r => r.Result.Score).Order(), server.Store.Snapshot().Select(x => x.Replay.Result.Score).Order());
}
```

- [ ] **Step 2: Run it to see it fail**

Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~FullRoundTests"`
Expected: build error for `RankedBot`.

- [ ] **Step 3: Implement `StopwatchClock` and `RankedBot`, then run the test**

Same command. Expected: PASS in about 65–75 s.

- [ ] **Step 4: Commit**

```bash
git add tests/Ranked.TestSupport tests/Ranked.IntegrationTests
git commit -m "test: play full ranked rounds with a bot"
```

- [ ] **Step 5: Add the Linux job**

```yaml
  test-linux:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json
      - name: Engine-free and server tests
        shell: bash
        run: |
          set -euo pipefail
          for p in tests/Simulation.Tests tests/Protocol.Tests tests/ClientCore.Tests tests/Ranked.Tests tests/Server.Tests tests/Ranked.IntegrationTests; do
            dotnet restore "$p" --locked-mode
            dotnet test "$p" --no-restore --logger "trx" --results-directory artifacts/logs
          done
      - name: Upload logs
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: logs-linux
          path: artifacts/logs
```

If a ClientCore test turns out to be Windows-only by design, skip it on Linux with a reason and record the ruling. Never weaken it.

- [ ] **Step 6: Commit and check the job when the branch is pushed**

```bash
git add .github/workflows/ci.yml
git commit -m "ci: run the engine-free and server tests on linux"
```

Expected: when the owner pushes the branch, `test-linux` passes. That proves the replay gate holds on Linux, as spec "Replay gate" requires.

---

### Task 13: Network gate harness

**Files:**
- Create: `tests/Ranked.NetworkGate/PrecisionArena.Ranked.NetworkGate.csproj` (`Exe`, `InvariantGlobalization true`, referencing TestSupport) and `Program.cs`.
- Create: `tests/Ranked.TestSupport/GateProfile.cs`, `GateScoring.cs`
- Test: `tests/Ranked.IntegrationTests/GateScoringTests.cs`
- Create: `tools/network_gate.ps1`, `tools/network_gate.sh`
- Modify: `PrecisionArena.sln`

**Interfaces:**
- Consumes: `RankedBot` and `BotRoundReport` (Task 12), `TestServer`, `RankedAudit` and `RankedRoundRecord`.
- Produces:

```csharp
public sealed record GateProfile(string Name, int RttMs, double LossPercent, int JitterMs, double MinAcceptedPercent, double MaxLostSecondsPerRound)
{
    public static IReadOnlyList<GateProfile> All { get; }   // A(30, 0, 5, 99.9, 0.1)  B(100, 1, 10, 99.5, 0.5)  C(150, 2, 15, 99.0, 1.0)
    public string NetemArguments { get; }                   // per direction on lo, invariant culture: $"delay {RttMs/2}ms {JitterMs/2.0}ms distribution normal loss {LossPercent}%"
}
public sealed record GateReport(string Profile, int Rounds, int ShotsFired, int ShotsAccepted, double AcceptedPercent,
    double MeanLostSecondsPerRound, double MaxLostSecondsPerRound, double MeanChargedSecondsPerRound,
    IReadOnlyDictionary<string, int> Rejections, int RttP50Ms, int RttP95Ms, int AuditFailures, bool EmulatorApplied, bool Passed);
public static class GateScoring
{
    public static GateReport Score(GateProfile profile, IReadOnlyList<BotRoundReport> rounds, IReadOnlyList<RankedRoundRecord> records);
}
```

**Scoring rules:**
- `accepted = Σ ShotsHit / Σ ShotsFired`. The bot always aims at the shown centre, so every shot is a bot hit.
- Lost time per round is `Display.LateChangeTicks / 120` seconds. That is the spec's round time lost. It excludes charges, which are reported separately as `ChargedTicks / 120` and never fail the gate.
- The RTT percentiles cover every envelope ping in the records.
- `EmulatorApplied` holds when the p50 is between `0.7 × RttMs` and `1.5 × RttMs`.
- `Passed = EmulatorApplied && AuditFailures == 0 && AcceptedPercent ≥ Min && MeanLostSecondsPerRound ≤ Max`. The spec's "per round" is read as the mean over the profile's rounds, and the report also gives the max.

**Program:**
- `--profile A|B|C --rounds 20 --parallel 4 --out <file>`:
  - Starts a `TestServer` in-process, and runs `rounds` bots with at most `parallel` at once, each with its own Steam ID and seed.
  - Writes the indented `GateReport` JSON and prints a one-line summary.
  - Exits 0 when the gate passed, 1 when it didn't, and 2 on bad arguments.
- `--netem <A|B|C>` prints the profile's `NetemArguments`, so the shell script has a single source of truth.

**`tools/network_gate.ps1`:**
- It runs `dotnet publish tests/Ranked.NetworkGate -c Release -r linux-x64 --self-contained -o artifacts/gate/linux-x64`.
- Then it prints the command to run, and doesn't run it:

  ```
  wsl -d Ubuntu -u root -- bash /mnt/<repo>/tools/network_gate.sh all /mnt/<repo>/artifacts/gate/linux-x64 /mnt/<repo>/artifacts/gate/reports
  ```

  `<repo>` is computed from the repo root.

**`tools/network_gate.sh`:**
- `set -euo pipefail`.
- It requires root and `tc`. If either is missing, it exits with "iproute2 (tc) is needed; install it with the owner's go-ahead". It never installs anything.
- `trap 'tc qdisc del dev lo root 2>/dev/null || true' EXIT`.
- For each profile it runs `tc qdisc replace dev lo root netem $(binary --netem P)`, then runs the binary with `--profile P --rounds 20 --parallel 4 --out reports/P.json`.
- It prints a pass/fail line for each profile, and exits non-zero if any profile failed.

- [ ] **Step 1: Write the failing scoring tests**

```csharp
[Fact]
public void Profiles_match_the_spec_table() => Assert.Equal(
    new[] { ("A", 30, 0.0, 5, 99.9, 0.1), ("B", 100, 1.0, 10, 99.5, 0.5), ("C", 150, 2.0, 15, 99.0, 1.0) },
    GateProfile.All.Select(p => (p.Name, p.RttMs, p.LossPercent, p.JitterMs, p.MinAcceptedPercent, p.MaxLostSecondsPerRound)));

[Theory]
[InlineData("A", "delay 15ms 2.5ms distribution normal loss 0%")]
[InlineData("B", "delay 50ms 5ms distribution normal loss 1%")]
[InlineData("C", "delay 75ms 7.5ms distribution normal loss 2%")]
public void Netem_arguments_split_rtt_and_jitter_across_both_directions(string name, string args) =>
    Assert.Equal(args, GateProfile.All.Single(p => p.Name == name).NetemArguments);
```

Then these, each built from small synthetic `BotRoundReport` and record sets:
- `A_round_set_inside_the_budget_passes`.
- `Lost_time_over_the_budget_fails`.
- `Acceptance_under_the_budget_fails`.
- `An_audit_failure_fails`.
- `Pings_far_from_the_profile_mean_the_emulator_was_not_applied`: profile B with a p50 of 10 ms gives `EmulatorApplied false` and `Passed false`.
- `Charges_are_reported_but_never_fail_the_gate`.

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~GateScoringTests"`
Expected: build errors for `GateProfile` and `GateScoring`.

- [ ] **Step 3: Implement the profile and scoring types, run the tests, and commit**

Same command. Expected: PASS.

```bash
git add tests/Ranked.TestSupport tests/Ranked.IntegrationTests
git commit -m "test: score the ranked network gate"
```

- [ ] **Step 4: Implement the gate program and scripts, then smoke-test without an emulator**

Run: `dotnet run --project tests/Ranked.NetworkGate -c Release -- --profile A --rounds 2 --parallel 2 --out artifacts/gate/local.json`
Expected:
- Exit 1, because loopback RTT is about 0 ms and the report says `"emulatorApplied": false`.
- `shotsAccepted == shotsFired` and `auditFailures == 0`.

Then run `pwsh tools/network_gate.ps1`.
Expected: `artifacts/gate/linux-x64/PrecisionArena.Ranked.NetworkGate` exists and the WSL command is printed.

- [ ] **Step 5: Commit**

```bash
git add tests/Ranked.NetworkGate tools/network_gate.ps1 tools/network_gate.sh PrecisionArena.sln
git commit -m "test: add the ranked network gate runner and wsl scripts"
```

---

### Task 14: Run the gate (stop point) and record the decision

**Files:**
- Create: `docs/ranked-network-gate.md`, `docs/decisions/0003-ranked-server-dotnet-wss.md`
- Modify: `GLOSSARY.md`, `docs/toolchain-manifest.md`

- [ ] **Step 1: Ask the owner before touching WSL**

The gate runs as root inside the `Ubuntu` WSL distribution and needs `tc` from iproute2. It changes only WSL's loopback, and only for the length of the run.
- Check with `wsl -d Ubuntu -- which tc` (read-only).
- If `tc` is missing, ask before installing it.
- Don't run the gate until the owner says go.

- [ ] **Step 2: Run the gate**

Run: the command `tools/network_gate.ps1` printed.
Expected: about 20 minutes. It writes `artifacts/gate/reports/A.json`, `B.json` and `C.json`, and prints one summary line per profile.

- [ ] **Step 3: Read the reports and stop if profile B failed**

If B's `passed` is false:
- Stop.
- Report every number to the owner: accepted percentage, mean and max lost, charged time, RTT p50 and p95, and rejections by reason.
- Name approach B, the headless Godot server, as the fallback, and wait.
- Don't write the ADR as accepted, and don't start plan 2.

If only A or C failed, report them too, and let the owner decide.

- [ ] **Step 4: Write `docs/ranked-network-gate.md`**

It contains:
- The date, the machine and WSL kernel (`uname -r`), and the commit.
- The netem arguments for each profile.
- One row per profile with the report's numbers and its pass/fail.
- The verdict.
- A note that charges come from the Cap, not from the transport.

- [ ] **Step 5: Write ADR-0003**

`docs/decisions/0003-ranked-server-dotnet-wss.md`, with Status Accepted:
- **Context:** the roadmap §5.1 default was a headless Godot server over ENet with DTLS.
- **Decision:** a plain .NET Kestrel server over WSS, with:
  - a pinned self-signed certificate;
  - JSON frames;
  - an engine-free round core running the unchanged `RoundSimulation`;
  - SQLite storage in plan 3;
  - Steamworks.NET login, with its pinned version recorded by plan 2.
- **Consequences:**
  - The TCP head-of-line cost, with the measured gate numbers linked.
  - Approach B stays the fallback.
  - Tests run in-process.
- **Links:** the spec and the gate report.

- [ ] **Step 6: Update the glossary and toolchain manifest**

`GLOSSARY.md`:
- Update **Ranked** to say it is server-owned play over WSS, built in P2.
- Add these terms in the existing entry format:
  - **Ranked round**
  - **Round time**: distinct from wall time.
  - **Target clock**
  - **Compensation window**
  - **Start tick**: the charge.
  - **Uncounted gap**: wall time, not the **Gap tick**.
  - **Round key**
  - **Official result**

`docs/toolchain-manifest.md`: add the ASP.NET Core shared framework (part of the pinned SDK), the self-contained `linux-x64` publish, and the gate's WSL2 Ubuntu with iproute2 `tc netem`.

- [ ] **Step 7: Run the full suite**

Run: `pwsh tools/test.ps1`
Expected: PASS.

- [ ] **Step 8: Commit**

```bash
git add docs/ranked-network-gate.md
git commit -m "docs: record the ranked network gate result"
git add docs/decisions/0003-ranked-server-dotnet-wss.md
git commit -m "docs: add adr 0003 for the ranked server"
git add GLOSSARY.md docs/toolchain-manifest.md
git commit -m "docs: add the ranked round terms to the glossary"
```

This is the stop point. Plan 2 is written only after the owner has seen the gate numbers.
