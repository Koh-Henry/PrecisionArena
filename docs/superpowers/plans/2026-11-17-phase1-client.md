# Phase 1 Piece B — Godot Practice Loop and Persistence (M4–M5) Implementation Plan

> **For agentic workers:** execute with superpowers:subagent-driven-development (recommended) or superpowers:executing-plans, task by task, in a worktree. Steps use `- [ ]` checkboxes for tracking.

**Spec:** docs/superpowers/specs/2026-11-17-phase1-client-spec.md
**Goal:** A playable Static/Moving Click practice loop in the Godot client, with all decision, mapping, validation and persistence logic in an engine-free `shared/ClientCore` library under xUnit, the coverage gate and Windows CI.
**Architecture:** `client` (Godot.NET.Sdk) → `ClientCore` → `Simulation` and `Protocol`. Godot nodes read input, draw DTOs, play audio, resolve `user://` and route screens; `LocalPracticeSession` maps the clock to ticks and owns the `RoundSimulation`; stores and the recorder live in ClientCore behind an injectable file API.
**Tech stack:** .NET SDK 10.0.403, C#, Godot 4.7.2 .NET (Compatibility renderer), xUnit v2 + coverlet.msbuild, PowerShell 7, GitHub Actions `windows-latest`.

## Context
- **Merged:** piece A (M1–M3) and the piece B spec (PR #5) are on `main`. The client is still the M2 probe scene (`Main.cs` prints the ruleset hash and honours `--m0-smoke`).
- **Delivers:** M4 (Branch 1) and M5 (Branch 2) per the spec.
- **Out of scope:** piece C (exports beyond one optional sanity check, clean-machine runs, performance, protection and diagnostics seams), networking, ranked play.
- **Environment:** Windows 11 x64 dev machine. .NET SDK 10.0.403 (`global.json`), pwsh 7.7, `PRECISION_ARENA_GODOT` set at user level to `Godot_v4.7.2-stable_mono_win64_console.exe`. All commands below are PowerShell, run from the repository root.
- **Model routing (user):** Opus lead coordinates; Fable for very important decisions; Sonnet subagents implement and review.
- **Verified before writing:** every code block below was compiled and run on the dev machine on 2026-11-17 in a scratch clone of `main`. Results: 156 ClientCore tests at 96.3% line coverage; Simulation 295 passed (1 skipped) and Protocol 69 unchanged; smoke S1–S9 pass headless; `--m0-smoke` exits 0; 0 warnings; the release configuration builds with the harness compiled out; a debug export packages `PrecisionArena.ClientCore.dll`.

## Refinements to the spec
Found while verifying this plan. Each keeps the spec's intent; where the spec and this list differ, this list wins.
1. **InputMap actions are registered in code** (`client/input/InputActions.cs`) rather than hand-written into `project.godot`, so no serialized Godot event objects are typed by hand. `project.godot` gains only the display settings.
2. **Screens are built in code.** Only `app/main.tscn` and `diagnostics/smoke_test.tscn` are scenes; screens are `new`-ed C# nodes with an `Init(...)` call before `AddChild`. Each Godot node class lives in a file of the same name (Godot binds scripts by file name).
3. **`PracticeMode` (ClientCore) replaces `TargetMode` in `PracticeSettings` and start requests**, and ClientCore adds `ArenaLayout`, `ShotStatuses`, `SessionStates` and `DisplayFormat`, so `client/features/**` and `client/input/**` never reference `PrecisionArena.Simulation` (enforced by a source-scan test).
4. **`futureTimestamp` is checked as `CallbackTimestampUs > now`** before computing a tick. For real input it is equivalent to the spec's `t > raw`, and it removes an overflow path for hostile timestamps.
5. **When a pump raises both, `Failed` comes before `Completed`**, so whoever routes on `Completed` (and may dispose the session) has already seen the error.
6. **`CompletedRound` carries `AbortDetail`**, and the recorder is `Record(CompletedRound, DateTimeOffset at, bool saveReplay)`. `RecordOutcome` also carries the new `Summary`.
7. **Corrupt copies are named `.corrupt-yyyyMMddTHHmmssfffZ`** (milliseconds, so two loads in one second don't collide). Writes are also disabled when the `.bak` is a newer schema, when the corrupt file can't be copied aside, and when reading fails with an I/O error.
8. **`ArenaQuantizer` drops the separate `|v| ≥ 1e6` check**: the range check runs before multiplying, which subsumes it.
9. **The custom-practice `RulesetValidator` call is dropped**: a preset with radius 16–64 and lifetime 60–360 always passes it, and `RoundSimulation` validates again.
10. **`SessionController` only pumps and disposes**; screens subscribe to the session's events directly instead of having them re-raised.
11. **Smoke S9 runs headless.** Godot 4.7.2 headless honours `Window.Size`, so window-pixel mapping at five sizes and the resize abort are automated. The manual checklist still covers DPI scaling, real monitors and mouse hardware.
12. **`tools/smoke.ps1` has no external 120 s timeout.** The harness quits itself through a 40,000-frame watchdog, and calling Godot with the call operator keeps its exit code and output intact. The full run takes a few seconds.

## Execution order
1. **Branch 1 → 2, strictly sequential.** `feature/m4-practice-loop` is cut from `main`; `feature/m5-persistence-hardening` is cut from `main` after Branch 1 merges. Each leaves `main` green: `pwsh tools/test.ps1`, client build, `--m0-smoke`, `pwsh tools/smoke.ps1`.
2. Within a branch, tasks are sequential (one implementer per checkout).
3. Review once per branch after its last task, then open the PR; Windows CI must be green before merge. CI has no Godot, so the PR description states the local `tools/smoke.ps1` result.

## Verification (all of piece B)
- `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → `exit=0`, with line coverage ≥ 80 for Simulation, Protocol and ClientCore (ClientCore ≈ 96%).
- `dotnet build PrecisionArena.sln -warnaserror` → `0 Warning(s)`, `0 Error(s)`.
- `& $env:PRECISION_ARENA_GODOT --headless --path client -- --m0-smoke; "exit=$LASTEXITCODE"` → `exit=0`.
- `pwsh tools/smoke.ps1; "exit=$LASTEXITCODE"` → `SMOKE PASS`, `exit=0`.
- `git diff main -- shared/Simulation shared/Protocol tests/fixtures` → empty (piece B changes no Simulation or Protocol behaviour or fixtures).
- Spec coverage: M4 units → Branch 1; M5 units, Persistence and Focus rules → Branch 2; Testing list → the tests in each task and the smoke scenarios.

## Branch 1 — feature/m4-practice-loop

**Base:** `main` at or after the spec merge (`f89835b`).
**Delivers:** spec "M4: practice loop": the ClientCore library and its tests, the Godot shell (composition root, router, menu, practice screen, HUD, feedback, audio, results), input routing and quantization, and the headless smoke harness with `tools/smoke.ps1`.
**Out of scope:** settings, history, bests, storage, focus/resize handling (Branch 2).

### File map
| File | Responsibility |
|---|---|
| `shared/ClientCore/PrecisionArena.ClientCore.csproj` | Engine-free library: references Simulation and Protocol, no packages |
| `shared/ClientCore/Session/SessionContracts.cs` | `ISessionClient`, `ISessionClock`, `ISessionEntropy` + `CryptoSessionEntropy`, `SessionLimits`, `SessionPhase`, `StopReason`, state/error/reason string constants |
| `shared/ClientCore/Session/TickMath.cs` | Floor division and clock → tick |
| `shared/ClientCore/Session/RulesetCatalog.cs` | `PracticeMode`, `RulesetCatalog`, `PracticeRequests` |
| `shared/ClientCore/Input/ArenaInput.cs` | `ArenaLayout`, `ShotStatuses`, `ArenaQuantizer`, `ShotRequestFactory` |
| `shared/ClientCore/Session/HudStats.cs` | `HudStats`, `DisplayFormat` |
| `shared/ClientCore/Session/SessionMapper.cs` | Simulation → Protocol DTOs |
| `shared/ClientCore/Session/LocalPracticeSession.cs` | `CompletedRound` and the adapter |
| `tests/ClientCore.Tests/*` | xUnit project, architecture tests, unit and scheduling tests |
| `PrecisionArena.sln`, `client/PrecisionArena.Client.sln`, `tools/test.ps1`, `tests/*/ArchitectureTests.cs` | Wiring and boundary checks |
| `client/project.godot`, `client/PrecisionArena.Client.csproj`, `client/export_presets.cfg` | Display settings, ClientCore reference, release exclusion of the harness |
| `client/app/*`, `client/input/*`, `client/session/*`, `client/features/**` | Godot shell, routing, input, screens and views |
| `client/diagnostics/*`, `tools/smoke.ps1` | Development-only headless harness and its runner |

### Task 1: ClientCore and ClientCore.Tests projects

**Files:** Create `shared/ClientCore/PrecisionArena.ClientCore.csproj`, `shared/ClientCore/Session/SessionContracts.cs`, `tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj`, `tests/ClientCore.Tests/ArchitectureTests.cs` · Modify `PrecisionArena.sln`, `client/PrecisionArena.Client.sln`, `client/PrecisionArena.Client.csproj`, `tools/test.ps1`, `tests/Simulation.Tests/ArchitectureTests.cs`, `tests/Protocol.Tests/ArchitectureTests.cs`

- [ ] **Step 1: Create the library project**
`shared/ClientCore/PrecisionArena.ClientCore.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <RootNamespace>PrecisionArena.ClientCore</RootNamespace>
  </PropertyGroup>
  <!-- Engine-free practice client logic. No Godot package, so the compiler enforces the boundary. The future server must not reference this project. -->
  <ItemGroup>
    <ProjectReference Include="../Simulation/PrecisionArena.Simulation.csproj" />
    <ProjectReference Include="../Protocol/PrecisionArena.Protocol.csproj" />
  </ItemGroup>
</Project>
```

- [ ] **Step 2: Create the session contracts** (interfaces, limits, enums and the string constants every later task uses)
`shared/ClientCore/Session/SessionContracts.cs`:
```csharp
using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Nonblocking session boundary. Commands only change state; every event is raised from inside <see cref="Pump"/> or <see cref="Stop"/>.</summary>
public interface ISessionClient : IDisposable
{
    event Action<SessionSnapshot>? StateChanged;

    event Action<ShotOutcomeDto>? ShotResolved;

    event Action<SessionResultDto>? Completed;

    event Action<SessionError>? Failed;

    void Start(SessionStartRequest request);

    void SubmitShot(ShotRequest request);

    void Stop(StopReason reason);

    void Pump();
}

/// <summary>Monotonic microsecond clock. Never decreases.</summary>
public interface ISessionClock
{
    long NowMicroseconds { get; }
}

/// <summary>Source of round IDs and practice seeds.</summary>
public interface ISessionEntropy
{
    /// <summary>Uniform in [0, 2^63).</summary>
    long NextRoundId();

    ulong NextSeed();
}

public sealed class CryptoSessionEntropy : ISessionEntropy
{
    public long NextRoundId() => (long)(NextUInt64() >> 1);

    public ulong NextSeed() => NextUInt64();

    private static ulong NextUInt64()
    {
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }
}

public sealed record SessionLimits(
    long CountdownMicroseconds,
    int MaxCatchUpTicksPerPump,
    long MaxBacklogMicroseconds,
    int ShotQueueCapacity)
{
    public static SessionLimits Default { get; } = new(3_000_000, 32, 250_000, 256);
}

public enum SessionPhase { Idle, Preparing, Countdown, Running, Finalizing, Completed, Aborted }

public enum StopReason { Restart, Menu, FocusLoss, DisplayChange }

/// <summary><see cref="SessionSnapshot.State"/> values.</summary>
public static class SessionStates
{
    public const string Idle = "idle";
    public const string Preparing = "preparing";
    public const string Countdown = "countdown";
    public const string Running = "running";
    public const string Finalizing = "finalizing";
    public const string Completed = "completed";
    public const string Aborted = "aborted";
}

/// <summary><see cref="SessionError.Code"/> values.</summary>
public static class SessionErrorCodes
{
    public const string InvalidRequest = "invalidRequest";
    public const string InvalidRules = "invalidRules";
    public const string Busy = "busy";
    public const string DisplayChanged = "displayChanged";
    public const string InternalError = "internalError";
}

/// <summary>Adapter-level <see cref="ShotOutcomeDto.Reason"/> values. Simulation reasons are camelCase <c>RejectReason</c> names.</summary>
public static class ShotReasons
{
    public const string InvalidPayload = "invalidPayload";
    public const string WrongRound = "wrongRound";
    public const string NotRunning = "notRunning";
    public const string QueueOverflow = "queueOverflow";
    public const string BeforeStart = "beforeStart";
    public const string FutureTimestamp = "futureTimestamp";
    public const string RoundNotActive = "roundNotActive";
}
```

- [ ] **Step 3: Create the test project.** It copies the golden fixtures so adapter replays can be compared with piece A's hand-authored rounds (Task 3).
`tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <!-- Only the test projects consume packages, so only they lock (see the Simulation.Tests csproj). -->
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
    <RootNamespace>PrecisionArena.ClientCore.Tests</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../shared/ClientCore/PrecisionArena.ClientCore.csproj" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="coverlet.msbuild" Version="[10.1.1]">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="[18.12.0]" />
    <PackageReference Include="xunit" Version="[2.9.3]" />
    <PackageReference Include="xunit.runner.visualstudio" Version="[4.0.1]">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
  </ItemGroup>
  <ItemGroup>
    <None Include="../fixtures/golden_rounds/*.json" LinkBase="fixtures/golden_rounds" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
```

- [ ] **Step 4: Write the architecture tests.** The source scan is vacuous until Task 5 creates `client/features` and `client/input`.
`tests/ClientCore.Tests/ArchitectureTests.cs`:
```csharp
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class ArchitectureTests
{
    [Fact]
    public void ClientCore_references_only_system_Simulation_and_Protocol()
    {
        var referenced = typeof(ISessionClient).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        // "netstandard" appears only in the coverlet-instrumented build (its hit tracker).
        Assert.All(referenced, n => Assert.True(
            n is "PrecisionArena.Simulation" or "PrecisionArena.Protocol" or "System" or "netstandard" || n.StartsWith("System.", StringComparison.Ordinal),
            $"unexpected reference {n}"));
        Assert.DoesNotContain(referenced, n => n.StartsWith("GodotSharp", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("client/features")]
    [InlineData("client/input")]
    public void Views_do_not_use_Simulation_types(string folder)
    {
        string dir = Path.Combine(RepoRoot(), folder);
        string[] files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories) : Array.Empty<string>();

        foreach (string file in files)
        {
            Assert.DoesNotContain("PrecisionArena.Simulation", File.ReadAllText(file), StringComparison.Ordinal);
        }
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PrecisionArena.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("PrecisionArena.sln not found above the test output directory");
    }
}
```

- [ ] **Step 5: Extend the existing architecture tests.** In `tests/Simulation.Tests/ArchitectureTests.cs`, after the `PrecisionArena.Protocol` assertion, add:
```csharp
        Assert.DoesNotContain(referenced, n => n == "PrecisionArena.ClientCore");
```
In `tests/Protocol.Tests/ArchitectureTests.cs`, after the `PrecisionArena.Simulation` assertion, add the same line.

- [ ] **Step 6: Wire the solutions, the client and the test script**
```powershell
dotnet sln PrecisionArena.sln add shared/ClientCore/PrecisionArena.ClientCore.csproj tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj
dotnet sln client/PrecisionArena.Client.sln add shared/ClientCore/PrecisionArena.ClientCore.csproj
```
In `client/PrecisionArena.Client.csproj`, add `<ProjectReference Include="../shared/ClientCore/PrecisionArena.ClientCore.csproj" />` after the Protocol reference. In `tools/test.ps1`, replace the Protocol target line with:
```powershell
    @{ Name = 'Protocol';   Project = 'tests/Protocol.Tests/PrecisionArena.Protocol.Tests.csproj';     Include = '[PrecisionArena.Protocol]*' },
    @{ Name = 'ClientCore'; Project = 'tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj'; Include = '[PrecisionArena.ClientCore]*' }
```

- [ ] **Step 7: Create the lock file, then run** — `dotnet restore tests/ClientCore.Tests` writes `tests/ClientCore.Tests/packages.lock.json`. Then `dotnet test tests/ClientCore.Tests` → `Passed!  - Failed: 0, Passed: 3`. Then `dotnet restore PrecisionArena.sln --locked-mode` → exit 0, and `dotnet build client/PrecisionArena.Client.csproj` → `Build succeeded.`, 0 warnings.
- [ ] **Step 8: Commit** — `build: add ClientCore library and test project`

### Task 2: Tick mapping, ruleset catalog, quantizer and HUD stats (TDD)

**Files:** Create `tests/ClientCore.Tests/CatalogAndInputTests.cs`, `shared/ClientCore/Session/TickMath.cs`, `shared/ClientCore/Session/RulesetCatalog.cs`, `shared/ClientCore/Input/ArenaInput.cs`, `shared/ClientCore/Session/HudStats.cs`

Rules covered: spec "Ruleset resolution", the `ToTick` floor (negative ticks during countdown), and "Input and coordinates" (rejected before and after nearest-subunit rounding, so `1919.999` and `−0.001` never clamp onto an edge).

- [ ] **Step 1: Write the failing tests**
`tests/ClientCore.Tests/CatalogAndInputTests.cs`:
```csharp
using System;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class TickMathTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, -1)]
    [InlineData(8_333, 0)]
    [InlineData(8_334, 1)]
    [InlineData(-3_000_000, -360)]
    [InlineData(-2_999_999, -360)]
    [InlineData(60_000_000, 7_200)]
    public void ToTick_floors_at_120_Hz(long elapsedUs, long expected) =>
        Assert.Equal(expected, TickMath.ToTick(elapsedUs, 120));

    [Fact]
    public void FloorDiv_rounds_toward_negative_infinity() =>
        Assert.Equal((-4L, -3L, 3L), (TickMath.FloorDiv(-7, 2), TickMath.FloorDiv(-6, 2), TickMath.FloorDiv(7, 2)));

    [Fact]
    public void FloorDiv_rejects_a_non_positive_divisor() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => TickMath.FloorDiv(1, 0));

    [Fact]
    public void ToTick_throws_instead_of_overflowing() =>
        Assert.Throws<OverflowException>(() => TickMath.ToTick(long.MaxValue / 2, 120));
}

public class RulesetCatalogTests
{
    [Theory]
    [InlineData(PracticeMode.Static, "static_click_v1")]
    [InlineData(PracticeMode.Moving, "moving_click_v1")]
    public void Default_settings_use_the_preset(PracticeMode mode, string id)
    {
        SessionStartRequest request = PracticeRequests.For(mode);

        Assert.Equal(id, request.RulesetId);
        Assert.Null(request.CustomRules);
        Assert.True(RulesetCatalog.TryResolve(request, out Ruleset? rules, out _));
        Assert.Equal(RulesetCatalog.PresetFor(mode), rules);
    }

    [Fact]
    public void Defaults_match_the_presets() =>
        Assert.Equal(
            (PracticeRequests.DefaultRadius, PracticeRequests.DefaultLifetimeTicks),
            (Ruleset.StaticClickV1.TargetRadius, Ruleset.StaticClickV1.LifetimeTicks));

    [Fact]
    public void Custom_radius_and_lifetime_resolve_to_a_distinct_ruleset()
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.Moving, 40, 180);

        Assert.Equal("custom_practice", request.RulesetId);
        Assert.True(RulesetCatalog.TryResolve(request, out Ruleset? rules, out _));
        Assert.Equal(Ruleset.MovingClickV1 with { TargetRadius = 40, LifetimeTicks = 180 }, rules);
        Assert.NotEqual(RulesetHash.Compute(Ruleset.MovingClickV1), RulesetHash.Compute(rules));
        Assert.Equal(40, RulesetCatalog.Describe(request)!.TargetRadius);
    }

    [Fact]
    public void Custom_practice_may_not_change_other_fields()
    {
        SessionStartRequest request = WithCustom(c => c with { TickRate = 60 });

        Assert.False(RulesetCatalog.TryResolve(request, out _, out SessionError? error));
        Assert.Equal("invalidRules", error.Code);
    }

    [Theory]
    [InlineData(32, 59)]
    [InlineData(32, 361)]
    public void Custom_lifetime_outside_half_to_three_seconds_is_invalid_rules(int radius, int lifetime)
    {
        Assert.False(RulesetCatalog.TryResolve(PracticeRequests.For(PracticeMode.Static, radius, lifetime), out _, out SessionError? error));
        Assert.Equal("invalidRules", error.Code);
    }

    [Fact]
    public void Structurally_invalid_custom_radius_is_invalid_request()
    {
        Assert.False(RulesetCatalog.TryResolve(PracticeRequests.For(PracticeMode.Static, 70, 120), out _, out SessionError? error));
        Assert.Equal("invalidRequest", error.Code);
        Assert.Null(RulesetCatalog.Describe(PracticeRequests.For(PracticeMode.Static, 70, 120)));
    }

    [Fact]
    public void Wrong_schema_or_input_category_is_invalid_request()
    {
        Assert.False(RulesetCatalog.TryResolve(PracticeRequests.For(PracticeMode.Static) with { SchemaVersion = 99 }, out _, out SessionError? schema));
        Assert.False(RulesetCatalog.TryResolve(PracticeRequests.For(PracticeMode.Static) with { InputCategory = "pen" }, out _, out SessionError? category));
        Assert.Equal(("invalidRequest", "invalidRequest"), (schema.Code, category.Code));
    }

    [Fact]
    public void Static_custom_rules_with_a_move_speed_are_invalid_rules()
    {
        SessionStartRequest request = WithCustom(c => c with { Mode = 0, MoveSpeed = 240 });

        Assert.False(RulesetCatalog.TryResolve(request, out _, out SessionError? error));
        Assert.Equal("invalidRules", error.Code);
    }

    private static SessionStartRequest WithCustom(Func<PublicRulesetDto, PublicRulesetDto> change)
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.Moving, 40, 180);
        return request with { CustomRules = change(request.CustomRules!) };
    }
}

public class InputTests
{
    [Theory]
    [InlineData(0.0, 96.0, 0, 24_576)]
    [InlineData(1919.99, 1079.99, 491_517, 276_477)]
    [InlineData(960.25, 540.5, 245_824, 138_368)]
    [InlineData(10.001, 200.0019, 2_560, 51_200)]
    public void Points_inside_the_arena_round_to_the_nearest_subunit(double lx, double ly, int x, int y)
    {
        Assert.True(ArenaQuantizer.TryQuantize(lx, ly, out int qx, out int qy));
        Assert.Equal((x, y), (qx, qy));
    }

    [Theory]
    [InlineData(-0.001, 500.0)]
    [InlineData(1920.0, 500.0)]
    [InlineData(1919.999, 500.0)]
    [InlineData(500.0, 95.999)]
    [InlineData(500.0, 1079.999)]
    [InlineData(500.0, 1080.0)]
    [InlineData(double.NaN, 500.0)]
    [InlineData(500.0, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, 500.0)]
    [InlineData(1e300, 500.0)]
    public void Points_outside_the_arena_or_rounding_onto_its_far_edge_are_rejected(double lx, double ly) =>
        Assert.False(ArenaQuantizer.TryQuantize(lx, ly, out _, out _));

    [Fact]
    public void Shot_sequences_restart_at_zero_for_each_round()
    {
        var factory = new ShotRequestFactory();
        factory.Reset(7);
        ShotRequest first = factory.Next(10, 1, 24_576, 3);
        ShotRequest second = factory.Next(20, 2, 24_576, 4);
        factory.Reset(8);
        ShotRequest third = factory.Next(30, 3, 24_576, 5);

        Assert.Equal((7L, 0, 10L, 3L), (first.RoundId, first.Sequence, first.CallbackTimestampUs, first.LastSnapshotId));
        Assert.Equal(1, second.Sequence);
        Assert.Equal((8L, 0), (third.RoundId, third.Sequence));
    }

    [Fact]
    public void Hud_stats_follow_the_simulation_formulas()
    {
        PublicRulesetDto rules = RulesetCatalog.ToDto(Ruleset.StaticClickV1);
        SessionSnapshot running = Snapshot(SessionStates.Running, 600, hits: 2, misses: 1);
        SessionSnapshot countdown = Snapshot(SessionStates.Countdown, -121, hits: 0, misses: 0);

        Assert.Equal(new HudStats(200, 6_666, null, 6_600), HudStats.From(running, rules));
        Assert.Equal(new HudStats(0, 0, 2, 7_200), HudStats.From(countdown, rules));
        Assert.Equal(1, HudStats.From(Snapshot(SessionStates.Countdown, -1, 0, 0), rules).CountdownSeconds);
        Assert.Equal(3, HudStats.From(Snapshot(SessionStates.Countdown, -360, 0, 0), rules).CountdownSeconds);
    }

    [Fact]
    public void Display_formats_are_invariant()
    {
        Assert.Equal("66.66%", DisplayFormat.Accuracy(6_666));
        Assert.Equal("0.00%", DisplayFormat.Accuracy(0));
        Assert.Equal("55.00", DisplayFormat.Seconds(6_600, 120));
        Assert.Equal("25 ms", DisplayFormat.Milliseconds(3, 120));
        Assert.Equal("—", DisplayFormat.Milliseconds(null, 120));
        Assert.Equal("54 ms", DisplayFormat.MeanMilliseconds(6_500, 120));
        Assert.Equal("—", DisplayFormat.MeanMilliseconds(null, 120));
    }

    [Theory]
    [InlineData(null, null, "completed")]
    [InlineData("restart", null, "restarted")]
    [InlineData("menu", null, "left for the menu")]
    [InlineData("focusLoss", null, "focus lost")]
    [InlineData("timingDiscontinuity", null, "the game stalled for more than 250 ms")]
    [InlineData("queueOverflow", null, "too many clicks were queued")]
    [InlineData("failure", null, "an internal error")]
    [InlineData("failure", "displayChanged", "the window changed size")]
    public void Abort_reasons_have_player_facing_text(string? reason, string? detail, string text) =>
        Assert.Equal(text, DisplayFormat.AbortReason(reason, detail));

    private static SessionSnapshot Snapshot(string state, int tick, int hits, int misses) => new()
    {
        RoundId = 1,
        State = state,
        Tick = tick,
        SnapshotId = 1,
        RulesHash = string.Empty,
        Targets = Array.Empty<VisibleTargetDto>(),
        Hits = hits,
        Misses = misses,
        Expired = 0,
    };
}
```

- [ ] **Step 2: Run, confirm it fails** — `dotnet test tests/ClientCore.Tests` → build FAIL (`CS0103`/`CS0246`: `TickMath`, `RulesetCatalog`, `PracticeRequests`, `ArenaQuantizer`, `HudStats`, `DisplayFormat` don't exist).
- [ ] **Step 3: Implement**
`shared/ClientCore/Session/TickMath.cs`:
```csharp
using System;

namespace PrecisionArena.ClientCore;

public static class TickMath
{
    public const long MicrosecondsPerSecond = 1_000_000;

    /// <summary>Floor division for a positive divisor (C# <c>/</c> truncates toward zero).</summary>
    public static long FloorDiv(long dividend, long divisor)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(divisor);
        long quotient = dividend / divisor;
        return dividend % divisor < 0 ? quotient - 1 : quotient;
    }

    /// <summary><c>floor(elapsedUs × tickRate / 1_000_000)</c>; negative elapsed time gives a negative tick. Overflow throws.</summary>
    public static long ToTick(long elapsedUs, int tickRate) =>
        FloorDiv(checked(elapsedUs * tickRate), MicrosecondsPerSecond);
}
```
`shared/ClientCore/Session/RulesetCatalog.cs`:
```csharp
using System.Diagnostics.CodeAnalysis;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

public enum PracticeMode { Static = 0, Moving = 1 }

/// <summary>Maps start requests to rules: the two presets, or custom practice that changes only radius and lifetime.</summary>
public static class RulesetCatalog
{
    public const string StaticClickV1Id = "static_click_v1";
    public const string MovingClickV1Id = "moving_click_v1";
    public const string MouseInputCategory = "mouse";
    public const int MinCustomRadius = 16;
    public const int MaxCustomRadius = 64;
    public const int MinCustomLifetimeTicks = 60;
    public const int MaxCustomLifetimeTicks = 360;

    public static Ruleset PresetFor(PracticeMode mode) =>
        mode == PracticeMode.Moving ? Ruleset.MovingClickV1 : Ruleset.StaticClickV1;

    public static string PresetIdFor(PracticeMode mode) =>
        mode == PracticeMode.Moving ? MovingClickV1Id : StaticClickV1Id;

    public static bool TryResolve(
        SessionStartRequest request,
        [NotNullWhen(true)] out Ruleset? rules,
        [NotNullWhen(false)] out SessionError? error)
    {
        rules = null;
        string? invalid = PayloadLimits.Validate(request);
        if (invalid is not null)
        {
            error = Error(SessionErrorCodes.InvalidRequest, invalid);
            return false;
        }

        if (request.InputCategory != MouseInputCategory)
        {
            error = Error(SessionErrorCodes.InvalidRequest, "InputCategory must be mouse");
            return false;
        }

        switch (request.RulesetId)
        {
            case StaticClickV1Id:
                rules = Ruleset.StaticClickV1;
                error = null;
                return true;
            case MovingClickV1Id:
                rules = Ruleset.MovingClickV1;
                error = null;
                return true;
            default:
                return TryCustom(request.CustomRules!, out rules, out error);
        }
    }

    /// <summary>The public rules a valid request resolves to, or null. Views use this for timing and labels.</summary>
    public static PublicRulesetDto? Describe(SessionStartRequest request) =>
        TryResolve(request, out Ruleset? rules, out _) ? ToDto(rules) : null;

    public static PublicRulesetDto ToDto(Ruleset rules) => new()
    {
        RulesetVersion = rules.RulesetVersion,
        Mode = (int)rules.Mode,
        TickRate = rules.TickRate,
        DurationTicks = rules.DurationTicks,
        TargetRadius = rules.TargetRadius,
        LifetimeTicks = rules.LifetimeTicks,
        MoveSpeed = rules.MoveSpeed,
    };

    private static bool TryCustom(PublicRulesetDto dto, [NotNullWhen(true)] out Ruleset? rules, [NotNullWhen(false)] out SessionError? error)
    {
        rules = null;
        var mode = (PracticeMode)dto.Mode;
        Ruleset preset = PresetFor(mode);
        var candidate = new Ruleset(dto.RulesetVersion, (TargetMode)dto.Mode, dto.TickRate, dto.DurationTicks, dto.TargetRadius, dto.LifetimeTicks, dto.MoveSpeed);
        if (candidate with { TargetRadius = preset.TargetRadius, LifetimeTicks = preset.LifetimeTicks } != preset)
        {
            error = Error(SessionErrorCodes.InvalidRules, "custom practice may change only targetRadius and lifetimeTicks");
            return false;
        }

        if (candidate.TargetRadius is < MinCustomRadius or > MaxCustomRadius)
        {
            error = Error(SessionErrorCodes.InvalidRules, "targetRadius must be 16-64");
            return false;
        }

        if (candidate.LifetimeTicks is < MinCustomLifetimeTicks or > MaxCustomLifetimeTicks)
        {
            error = Error(SessionErrorCodes.InvalidRules, "lifetimeTicks must be 60-360");
            return false;
        }

        // A preset with radius in [16, 64] and lifetime in [60, 360] always passes RulesetValidator,
        // and RoundSimulation validates again on construction.
        rules = candidate;
        error = null;
        return true;
    }

    private static SessionError Error(string code, string message) => new() { Code = code, Message = message };
}

/// <summary>Builds start requests for the menu and settings: a preset when radius and lifetime are the defaults, otherwise custom practice.</summary>
public static class PracticeRequests
{
    public const int DefaultRadius = 32;
    public const int DefaultLifetimeTicks = 120;

    public static SessionStartRequest For(PracticeMode mode, int targetRadius = DefaultRadius, int lifetimeTicks = DefaultLifetimeTicks)
    {
        bool preset = targetRadius == DefaultRadius && lifetimeTicks == DefaultLifetimeTicks;
        Ruleset basis = RulesetCatalog.PresetFor(mode);
        return new SessionStartRequest
        {
            SchemaVersion = ProtocolVersion.Current,
            RulesetId = preset ? RulesetCatalog.PresetIdFor(mode) : PayloadLimits.CustomPracticeRulesetId,
            InputCategory = RulesetCatalog.MouseInputCategory,
            CustomRules = preset ? null : RulesetCatalog.ToDto(basis with { TargetRadius = targetRadius, LifetimeTicks = lifetimeTicks }),
        };
    }
}
```
`shared/ClientCore/Input/ArenaInput.cs`:
```csharp
using System;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>Arena geometry for views, which must not reference Simulation types.</summary>
public static class ArenaLayout
{
    public const int Width = ArenaConstants.Width;
    public const int Height = ArenaConstants.Height;
    public const int HudHeight = ArenaConstants.HudHeight;
    public const float SubunitsPerUnit = ArenaConstants.SubunitsPerUnit;
}

/// <summary><see cref="ShotOutcomeDto.Status"/> values.</summary>
public static class ShotStatuses
{
    public const string Hit = "hit";
    public const string Miss = "miss";
    public const string Rejected = "rejected";
}

public static class ArenaQuantizer
{
    /// <summary>
    /// Arena-local logical units → subunits. Rejects non-finite values and anything outside the half-open playable
    /// rectangle, both before and after nearest-subunit rounding, so an edge or letterbox click never clamps inward.
    /// </summary>
    public static bool TryQuantize(double localX, double localY, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (!double.IsFinite(localX) || !double.IsFinite(localY)
            || localX < 0 || localX >= ArenaConstants.Width
            || localY < ArenaConstants.HudHeight || localY >= ArenaConstants.Height)
        {
            return false;
        }

        int qx = (int)Math.Floor(localX * ArenaConstants.SubunitsPerUnit + 0.5);
        int qy = (int)Math.Floor(localY * ArenaConstants.SubunitsPerUnit + 0.5);
        if (qx < PayloadLimits.MinX || qx >= PayloadLimits.MaxXExclusive || qy < PayloadLimits.MinY || qy >= PayloadLimits.MaxYExclusive)
        {
            return false;
        }

        x = qx;
        y = qy;
        return true;
    }
}

/// <summary>Per-round shot sequence numbers, starting at 0.</summary>
public sealed class ShotRequestFactory
{
    private int _next;

    public long RoundId { get; private set; } = -1;

    public void Reset(long roundId)
    {
        RoundId = roundId;
        _next = 0;
    }

    public ShotRequest Next(long timestampUs, int x, int y, long lastSnapshotId) => new()
    {
        RoundId = RoundId,
        Sequence = _next++,
        CallbackTimestampUs = timestampUs,
        X = x,
        Y = y,
        LastSnapshotId = lastSnapshotId,
    };
}
```
`shared/ClientCore/Session/HudStats.cs`:
```csharp
using System;
using System.Globalization;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Display-only live figures from a snapshot. Uses the Simulation formulas; the authoritative values are in <see cref="SessionResultDto"/>.</summary>
public readonly record struct HudStats(int Score, int AccuracyBasisPoints, int? CountdownSeconds, int RemainingTicks)
{
    public static HudStats From(SessionSnapshot snapshot, PublicRulesetDto rules)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(rules);
        int attempts = snapshot.Hits + snapshot.Misses;
        int accuracy = attempts == 0 ? 0 : (int)((long)snapshot.Hits * 10_000 / attempts);
        int score = (int)Math.Min(100L * snapshot.Hits, int.MaxValue);
        int? countdown = snapshot.State == SessionStates.Countdown && snapshot.Tick < 0
            ? (int)((-(long)snapshot.Tick + rules.TickRate - 1) / rules.TickRate)
            : null;
        int remaining = Math.Clamp(rules.DurationTicks - Math.Max(snapshot.Tick, 0), 0, rules.DurationTicks);
        return new HudStats(score, accuracy, countdown, remaining);
    }
}

public static class DisplayFormat
{
    public static string Accuracy(int basisPoints) =>
        string.Create(CultureInfo.InvariantCulture, $"{basisPoints / 100}.{basisPoints % 100:00}%");

    public static string Seconds(int ticks, int tickRate) =>
        (ticks / (double)tickRate).ToString("0.00", CultureInfo.InvariantCulture);

    public static string Milliseconds(int? ticks, int tickRate) =>
        ticks is { } t ? string.Create(CultureInfo.InvariantCulture, $"{(long)t * 1000 / tickRate} ms") : "—";

    public static string MeanMilliseconds(long? ticksX1000, int tickRate) =>
        ticksX1000 is { } t ? string.Create(CultureInfo.InvariantCulture, $"{t / tickRate} ms") : "—";

    /// <summary>Human text for a camelCase <see cref="SessionResultDto.AbortReason"/>, refined by an abort detail code when present.</summary>
    public static string AbortReason(string? reason, string? detail = null) => (detail ?? reason) switch
    {
        null => "completed",
        SessionErrorCodes.DisplayChanged => "the window changed size",
        "restart" => "restarted",
        "menu" => "left for the menu",
        "focusLoss" => "focus lost",
        "timingDiscontinuity" => "the game stalled for more than 250 ms",
        "queueOverflow" => "too many clicks were queued",
        _ => "an internal error",
    };
}
```

- [ ] **Step 4: Run, confirm it passes** — `dotnet test tests/ClientCore.Tests` → `Failed: 0`.
- [ ] **Step 5: Commit** — `feat: add tick mapping, ruleset catalog, arena quantizer and HUD stats`

### Task 3: LocalPracticeSession (TDD)

**Files:** Create `tests/ClientCore.Tests/TestSupport.cs`, `tests/ClientCore.Tests/SessionLifecycleTests.cs`, `tests/ClientCore.Tests/SessionShotTests.cs`, `shared/ClientCore/Session/SessionMapper.cs`, `shared/ClientCore/Session/LocalPracticeSession.cs`

Rules covered: spec "Lifecycle" (start/busy/invalid start, countdown with negative ticks, the running step, SubmitShot checks in order, one `ShotResolved` per `SubmitShot`, finalize with the replay self-check, stop, exceptions, dispose) and "Projection". Two tests replay the adapter's own record against piece A's hand-authored fixtures `static_zero_shots` and `moving_three_shots`, so the adapter is pinned to the golden corpus end to end.

- [ ] **Step 1: Write the test support** (fake clock, sequence entropy, event log and a driver whose `Start` at clock 0 puts the epoch at 3 s)
`tests/ClientCore.Tests/TestSupport.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore.Tests;

internal sealed class FakeClock : ISessionClock
{
    public long NowMicroseconds { get; set; }
}

internal sealed class ThrowingClock : ISessionClock
{
    public long Value { get; set; }

    public bool Throw { get; set; }

    public long NowMicroseconds => Throw ? throw new InvalidOperationException("clock failure") : Value;
}

/// <summary>Round IDs 100, 101, …; seeds 0, 1, ….</summary>
internal sealed class SequenceEntropy : ISessionEntropy
{
    private long _nextId = 100;
    private ulong _nextSeed;

    public long NextRoundId() => _nextId++;

    public ulong NextSeed() => _nextSeed++;
}

/// <summary>Records every event in order as (kind, payload).</summary>
internal sealed class EventLog
{
    public EventLog(ISessionClient session)
    {
        session.StateChanged += s => All.Add(("state", s));
        session.ShotResolved += o => All.Add(("shot", o));
        session.Completed += r => All.Add(("completed", r));
        session.Failed += e => All.Add(("failed", e));
    }

    public List<(string Kind, object Payload)> All { get; } = new();

    public IEnumerable<SessionSnapshot> Snapshots => All.Where(e => e.Kind == "state").Select(e => (SessionSnapshot)e.Payload);

    public IEnumerable<ShotOutcomeDto> Shots => All.Where(e => e.Kind == "shot").Select(e => (ShotOutcomeDto)e.Payload);

    public IEnumerable<SessionResultDto> Results => All.Where(e => e.Kind == "completed").Select(e => (SessionResultDto)e.Payload);

    public IEnumerable<SessionError> Errors => All.Where(e => e.Kind == "failed").Select(e => (SessionError)e.Payload);

    public SessionSnapshot LastSnapshot => Snapshots.Last();

    public void Clear() => All.Clear();
}

/// <summary>Drives a session with a fake clock. Start at clock 0 makes the epoch 3 s.</summary>
internal sealed class Driver
{
    public const long Epoch = 3_000_000;
    public const int TickRate = 120;

    public Driver(SessionLimits? limits = null)
    {
        Session = new LocalPracticeSession(Clock, new SequenceEntropy(), limits);
        Log = new EventLog(Session);
    }

    public FakeClock Clock { get; } = new();

    public LocalPracticeSession Session { get; }

    public EventLog Log { get; }

    public ShotRequestFactory Shots { get; } = new();

    /// <summary>Smallest timestamp that maps to <paramref name="tick"/>: epoch + ceil(tick × 1e6 / 120).</summary>
    public static long TimestampFor(int tick) => Epoch + ((tick * 1_000_000L) + TickRate - 1) / TickRate;

    public void Start(PracticeMode mode = PracticeMode.Static)
    {
        Session.Start(PracticeRequests.For(mode));
        Session.Pump();
    }

    /// <summary>Starts, then pumps at the epoch so the round is Running at tick 0.</summary>
    public void StartRunning(PracticeMode mode = PracticeMode.Static)
    {
        Start(mode);
        PumpAt(TimestampFor(0));
        Shots.Reset(Session.RoundId);
    }

    public void PumpAt(long nowUs)
    {
        Clock.NowMicroseconds = nowUs;
        Session.Pump();
    }

    /// <summary>Pumps every <paramref name="stepTicks"/> ticks up to <paramref name="tick"/>, staying inside the backlog limit.</summary>
    public void RunTo(int tick, int stepTicks = 10)
    {
        int current = Session.Phase == SessionPhase.Running ? Log.LastSnapshot.Tick : 0;
        while (current < tick && Session.Phase == SessionPhase.Running)
        {
            current = Math.Min(tick, current + stepTicks);
            PumpAt(TimestampFor(current));
        }
    }

    /// <summary>Submits a click stamped at <paramref name="tick"/> (it resolves on the next pump at or after that time).</summary>
    public ShotRequest Click(int tick, int x, int y)
    {
        ShotRequest request = Shots.Next(TimestampFor(tick), x, y, Log.Snapshots.LastOrDefault()?.SnapshotId ?? 0);
        Session.SubmitShot(request);
        return request;
    }

    public VisibleTargetDto ActiveTarget => Log.LastSnapshot.Targets.Single();
}
```

- [ ] **Step 2: Write the failing tests**
`tests/ClientCore.Tests/SessionLifecycleTests.cs`:
```csharp
using System;
using System.IO;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class SessionLifecycleTests
{
    [Fact]
    public void Start_enters_countdown_with_negative_ticks_and_no_targets()
    {
        var d = new Driver();
        d.Start();

        SessionSnapshot s = d.Log.LastSnapshot;
        Assert.Equal((SessionStates.Countdown, -360, 100L), (s.State, s.Tick, s.RoundId));
        Assert.Equal(RulesetHash.Compute(Ruleset.StaticClickV1), s.RulesHash);
        Assert.Empty(s.Targets);

        d.PumpAt(1_500_000);
        Assert.Equal(-180, d.Log.LastSnapshot.Tick);
        d.PumpAt(Driver.Epoch - 1);
        Assert.Equal((SessionStates.Countdown, -1), (d.Log.LastSnapshot.State, d.Log.LastSnapshot.Tick));
    }

    [Fact]
    public void Running_begins_exactly_at_the_epoch_with_target_zero()
    {
        var d = new Driver();
        d.Start();
        d.PumpAt(Driver.Epoch);

        SessionSnapshot s = d.Log.LastSnapshot;
        Assert.Equal((SessionStates.Running, 0), (s.State, s.Tick));
        VisibleTargetDto target = Assert.Single(s.Targets);
        Assert.Equal((0, 424_745, 134_962, 32 * 256), (target.Id, target.Cx, target.Cy, target.Radius));
    }

    [Fact]
    public void A_second_start_while_a_round_is_active_is_busy()
    {
        var d = new Driver();
        d.StartRunning();
        d.Session.Start(PracticeRequests.For(PracticeMode.Moving));
        d.PumpAt(Driver.TimestampFor(5));

        Assert.Equal("busy", Assert.Single(d.Log.Errors).Code);
        Assert.Equal((100L, SessionPhase.Running), (d.Session.RoundId, d.Session.Phase));
    }

    [Fact]
    public void A_second_start_before_the_first_is_prepared_is_busy()
    {
        var d = new Driver();
        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.Session.Start(PracticeRequests.For(PracticeMode.Moving));
        d.Session.Pump();

        Assert.Equal("busy", Assert.Single(d.Log.Errors).Code);
        Assert.Equal(SessionPhase.Countdown, d.Session.Phase);
        Assert.Equal(RulesetHash.Compute(Ruleset.StaticClickV1), d.Log.LastSnapshot.RulesHash);
    }

    [Theory]
    [InlineData("schema", "invalidRequest")]
    [InlineData("custom", "invalidRules")]
    public void An_invalid_start_creates_no_round(string kind, string code)
    {
        var d = new Driver();
        SessionStartRequest request = kind == "schema"
            ? PracticeRequests.For(PracticeMode.Static) with { SchemaVersion = 2 }
            : PracticeRequests.For(PracticeMode.Static, 32, 30);
        d.Session.Start(request);
        d.Session.Pump();

        Assert.Equal(code, Assert.Single(d.Log.Errors).Code);
        Assert.Equal((SessionPhase.Idle, LocalPracticeSession.NoRound), (d.Session.Phase, d.Session.RoundId));
        Assert.DoesNotContain(d.Log.Snapshots, s => s.State == SessionStates.Countdown);
    }

    [Fact]
    public void A_completed_round_raises_one_result_and_a_replay_equal_to_the_golden_fixture()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(7_200);
        d.PumpAt(Driver.TimestampFor(7_300));

        SessionResultDto result = Assert.Single(d.Log.Results);
        Assert.Equal(("completed", (string?)null, "LocalPractice", 59), (result.Terminal, result.AbortReason, result.Origin, result.Expired));
        Assert.Equal((SessionStates.Completed, 7_200), (d.Log.LastSnapshot.State, d.Log.LastSnapshot.Tick));
        CompletedRound round = d.Session.LastRound!;
        Assert.True(round.SelfCheck.Passed);
        Assert.Equal(("static_click_v1", "mouse"), (round.RulesetId, round.InputCategory));
        Assert.Equal(Canonical("static_zero_shots"), ReplaySerializer.Serialize(round.Replay));
    }

    [Fact]
    public void The_hand_computed_moving_round_reproduces_through_the_adapter()
    {
        var d = new Driver();
        d.StartRunning(PracticeMode.Moving);
        d.Click(10, 419_625, 134_962);
        d.Click(14, 464_100, 61_039);
        d.Click(20, 0, 24_576);
        d.PumpAt(Driver.TimestampFor(20));
        d.RunTo(7_200);

        Assert.Equal(new[] { "hit", "hit", "miss" }, d.Log.Shots.Select(o => o.Status));
        Assert.Equal(new int?[] { 0, 1, null }, d.Log.Shots.Select(o => o.TargetId));
        SessionResultDto result = Assert.Single(d.Log.Results);
        Assert.Equal((200, 6_666, 3, 6_500L), (result.Score, result.AccuracyBasisPoints, result.MedianAcquisitionTicks!.Value, result.MeanAcquisitionTicksX1000!.Value));
        Assert.Equal(Canonical("moving_three_shots"), ReplaySerializer.Serialize(d.Session.LastRound!.Replay));
    }

    [Fact]
    public void Retry_from_a_completed_handler_starts_a_new_round()
    {
        var d = new Driver();
        d.Session.Completed += _ => d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.StartRunning();
        d.RunTo(7_200);
        d.Session.Pump();

        Assert.Equal((SessionPhase.Countdown, 101L), (d.Session.Phase, d.Session.RoundId));
        Assert.Null(d.Session.LastRound);
    }

    [Fact]
    public void Snapshot_ids_increase_across_rounds_and_each_pump_raises_at_most_one()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(50);
        d.Session.Stop(StopReason.Restart);
        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.PumpAt(Driver.TimestampFor(60));
        d.PumpAt(Driver.TimestampFor(60));

        long[] ids = d.Log.Snapshots.Select(s => s.SnapshotId).ToArray();
        Assert.Equal(Enumerable.Range(1, ids.Length).Select(i => (long)i), ids);
        Assert.Equal(101L, d.Log.LastSnapshot.RoundId);
    }

    [Fact]
    public void Moving_snapshots_draw_the_closed_form_centre()
    {
        var d = new Driver();
        d.StartRunning(PracticeMode.Moving);
        d.RunTo(600, stepTicks: 7);
        d.Session.Stop(StopReason.Menu);

        ReplayRecord replay = d.Session.LastRound!.Replay;
        foreach (SessionSnapshot s in d.Log.Snapshots.Where(s => s.State == SessionStates.Running && s.Targets.Count == 1))
        {
            VisibleTargetDto t = s.Targets[0];
            ReplayTarget spawn = replay.Targets[t.Id];
            int expected = TargetMotion.CenterX(new TargetSpawn(spawn.Id, spawn.SpawnTick, spawn.Cx, spawn.Cy, spawn.Dir), Ruleset.MovingClickV1, s.Tick);
            Assert.Equal(expected, t.Cx);
        }
    }

    [Fact]
    public void Derived_expired_count_matches_the_final_result()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(7_190);
        int running = d.Log.LastSnapshot.Expired;
        d.RunTo(7_200);

        Assert.Equal(Assert.Single(d.Log.Results).Expired, running);
    }

    [Fact]
    public void Every_outbound_dto_passes_payload_limits_and_hud_stats_match_the_result()
    {
        var d = new Driver();
        d.StartRunning();
        VisibleTargetDto target = d.ActiveTarget;
        d.Click(3, target.Cx, target.Cy);
        d.Click(3, target.Cx, target.Cy);
        d.Click(9, 25_600, 128_000);
        d.PumpAt(Driver.TimestampFor(9));
        d.RunTo(7_190);
        SessionSnapshot lastRunning = d.Log.LastSnapshot;
        d.RunTo(7_200);

        foreach ((string kind, object payload) in d.Log.All)
        {
            string? problem = payload switch
            {
                SessionSnapshot s => PayloadLimits.Validate(s),
                ShotOutcomeDto o => PayloadLimits.Validate(o),
                SessionResultDto r => PayloadLimits.Validate(r),
                SessionError e => PayloadLimits.Validate(e),
                _ => $"unexpected {kind}",
            };
            Assert.Null(problem);
        }

        SessionResultDto result = Assert.Single(d.Log.Results);
        HudStats hud = HudStats.From(lastRunning, RulesetCatalog.ToDto(Ruleset.StaticClickV1));
        Assert.Equal((result.Score, result.AccuracyBasisPoints), (hud.Score, hud.AccuracyBasisPoints));
        Assert.Equal((1, 1, 1), (result.Hits, result.Misses, result.Rejected));
    }

    private static string Canonical(string fixture)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "golden_rounds", fixture + ".json");
        return ReplaySerializer.Serialize(ReplaySerializer.Deserialize(File.ReadAllBytes(path)));
    }
}
```
`tests/ClientCore.Tests/SessionShotTests.cs`:
```csharp
using System.Linq;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class SessionShotTests
{
    private const int MissX = 25_600;
    private const int MissY = 128_000;

    [Fact]
    public void A_centre_click_is_a_hit_on_the_next_pump_not_synchronously()
    {
        var d = new Driver();
        d.StartRunning();
        VisibleTargetDto target = d.ActiveTarget;
        d.Click(5, target.Cx, target.Cy);
        Assert.Empty(d.Log.Shots);

        d.PumpAt(Driver.TimestampFor(10));

        ShotOutcomeDto outcome = Assert.Single(d.Log.Shots);
        Assert.Equal(("hit", 5, (int?)0, 1, 0), (outcome.Status, outcome.AcceptedTick, outcome.TargetId, outcome.Hits, outcome.Misses));
        Assert.Equal((1, 10), (d.Log.LastSnapshot.Hits, d.Log.LastSnapshot.Tick));
        Assert.Equal(1, d.ActiveTarget.Id);
    }

    [Fact]
    public void Outcomes_come_before_the_snapshot_of_the_same_pump()
    {
        var d = new Driver();
        d.StartRunning();
        d.Log.Clear();
        d.Click(2, MissX, MissY);
        d.PumpAt(Driver.TimestampFor(4));

        Assert.Equal(new[] { "shot", "state" }, d.Log.All.Select(e => e.Kind));
        Assert.Equal("miss", d.Log.Shots.Single().Status);
    }

    [Fact]
    public void Same_tick_duplicates_and_reused_sequences_are_rejected_by_the_simulation()
    {
        var d = new Driver();
        d.StartRunning();
        d.Click(4, MissX, MissY);
        d.Click(4, MissX, MissY);
        ShotRequest reused = d.Shots.Next(Driver.TimestampFor(6), MissX, MissY, 0) with { Sequence = 0 };
        d.Session.SubmitShot(reused);
        d.PumpAt(Driver.TimestampFor(8));

        Assert.Equal(new string?[] { null, "tickAlreadyUsed", "sequenceNotIncreasing" }, d.Log.Shots.Select(o => o.Reason));
    }

    [Fact]
    public void Adapter_rejections_each_carry_their_reason()
    {
        var d = new Driver();
        d.Start();
        d.Session.SubmitShot(d.Shots.Next(1, MissX, MissY, 0) with { RoundId = 100 });
        d.PumpAt(Driver.Epoch);
        d.Shots.Reset(100);
        d.Session.SubmitShot(d.Shots.Next(Driver.Epoch, -1, MissY, 0));
        d.Session.SubmitShot(d.Shots.Next(Driver.Epoch, MissX, MissY, 0) with { RoundId = 999 });
        d.Session.SubmitShot(d.Shots.Next(Driver.Epoch - 1, MissX, MissY, 0));
        d.Session.SubmitShot(d.Shots.Next(Driver.TimestampFor(50), MissX, MissY, 0));
        d.PumpAt(Driver.TimestampFor(10));

        Assert.Equal(
            new string?[] { "notRunning", "invalidPayload", "wrongRound", "beforeStart", "futureTimestamp" },
            d.Log.Shots.Select(o => o.Reason));
        Assert.Equal(999L, d.Log.Shots.ElementAt(2).RoundId);
    }

    [Fact]
    public void A_shot_stamped_after_the_deadline_is_rejected_when_the_round_ends()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(7_190);
        d.Click(7_205, MissX, MissY);
        d.PumpAt(Driver.TimestampFor(7_205));

        Assert.Equal("roundNotActive", Assert.Single(d.Log.Shots).Reason);
        Assert.Equal("completed", Assert.Single(d.Log.Results).Terminal);
    }

    [Fact]
    public void Queue_overflow_aborts_and_every_submit_still_gets_one_outcome()
    {
        var d = new Driver(SessionLimits.Default with { ShotQueueCapacity = 2 });
        d.StartRunning();
        for (int i = 0; i < 3; i++)
        {
            d.Click(1, MissX, MissY);
        }

        d.PumpAt(Driver.TimestampFor(2));

        Assert.Equal(new string?[] { "queueOverflow", "roundNotActive", "roundNotActive" }, d.Log.Shots.Select(o => o.Reason));
        Assert.Equal("queueOverflow", Assert.Single(d.Log.Results).AbortReason);
        Assert.True(d.Session.LastRound!.SelfCheck.Passed);
    }

    [Fact]
    public void A_retroactive_shot_is_recorded_and_the_self_check_flags_it()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(20);
        d.Click(10, MissX, MissY);
        d.PumpAt(Driver.TimestampFor(22));
        d.Session.Stop(StopReason.Menu);

        Assert.Equal("retroactive", Assert.Single(d.Log.Shots).Reason);
        Assert.False(d.Session.LastRound!.SelfCheck.Passed);
    }
}
```

- [ ] **Step 3: Run, confirm it fails** — `dotnet test tests/ClientCore.Tests` → build FAIL (`LocalPracticeSession`, `CompletedRound`, `SessionMapper` don't exist).
- [ ] **Step 4: Implement the mapper and the adapter**
`shared/ClientCore/Session/SessionMapper.cs`:
```csharp
using System;
using System.Text.Json;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>Simulation state → Protocol DTOs. Enum names are camelCase, matching the replay format.</summary>
public static class SessionMapper
{
    public static string Name(SessionPhase phase) => Camel(phase.ToString());

    public static string Name(ShotStatus status) => Camel(status.ToString());

    public static string Name(RejectReason reason) => Camel(reason.ToString());

    public static string Name(AbortReason reason) => Camel(reason.ToString());

    public static string Name(RoundState state) => Camel(state.ToString());

    public static ShotOutcomeDto Outcome(long roundId, ShotDecision decision, int hits, int misses)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return new ShotOutcomeDto
        {
            RoundId = roundId,
            Sequence = decision.Sequence,
            AcceptedTick = decision.Tick,
            Status = Name(decision.Status),
            Reason = decision.Reason is { } reason ? Name(reason) : null,
            TargetId = decision.TargetId,
            Hits = hits,
            Misses = misses,
        };
    }

    public static ShotOutcomeDto Rejected(ShotRequest request, string reason, int tick, int hits, int misses)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new ShotOutcomeDto
        {
            RoundId = request.RoundId,
            Sequence = request.Sequence,
            AcceptedTick = tick,
            Status = Name(ShotStatus.Rejected),
            Reason = reason,
            TargetId = null,
            Hits = hits,
            Misses = misses,
        };
    }

    public static SessionResultDto Result(long roundId, Ruleset rules, string rulesHash, RoundResult result)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(result);
        return new SessionResultDto
        {
            RoundId = roundId,
            Origin = PayloadLimits.LocalPracticeOrigin,
            Terminal = Name(result.Terminal),
            AbortReason = result.AbortReason is { } abort ? Name(abort) : null,
            RulesHash = rulesHash,
            RulesetVersion = rules.RulesetVersion,
            SimulationVersion = SimulationVersions.SimulationVersion,
            ProtocolVersion = Protocol.ProtocolVersion.Current,
            Hits = result.Hits,
            Misses = result.Misses,
            Expired = result.Expired,
            Rejected = result.Rejected,
            Score = result.Score,
            AccuracyBasisPoints = result.AccuracyBasisPoints,
            MedianAcquisitionTicks = result.MedianAcquisitionTicks,
            MeanAcquisitionTicksX1000 = result.MeanAcquisitionTicksX1000,
        };
    }

    private static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
}
```
`shared/ClientCore/Session/LocalPracticeSession.cs`:
```csharp
using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>A finished round as the composition root sees it. Views never receive this type.</summary>
public sealed record CompletedRound(
    SessionResultDto Result,
    string RulesetId,
    Ruleset Rules,
    string InputCategory,
    ReplayRecord Replay,
    ReplayReport SelfCheck,
    string? AbortDetail);

/// <summary>
/// Local practice adapter: maps a monotonic clock to ticks, orders queued shots before advancing,
/// and projects <see cref="RoundSimulation"/> state to Protocol DTOs. Single-threaded (Godot main thread).
/// </summary>
public sealed class LocalPracticeSession : ISessionClient
{
    public const long NoRound = -1;

    private readonly ISessionClock _clock;
    private readonly ISessionEntropy _entropy;
    private readonly SessionLimits _limits;
    private readonly Queue<ShotRequest> _shots = new();
    private readonly List<ShotOutcomeDto> _pendingOutcomes = new();
    private readonly List<SessionError> _pendingErrors = new();
    private SessionSnapshot? _pendingSnapshot;
    private SessionResultDto? _pendingResult;
    private SessionStartRequest? _pendingStart;
    private SnapshotKey? _lastSnapshotKey;
    private string _rulesetId = string.Empty;
    private string _inputCategory = string.Empty;
    private string _rulesHash = string.Empty;
    private Ruleset? _rules;
    private RoundSimulation? _sim;
    private ulong _seed;
    private long _epochUs;
    private long _now;
    private long _snapshotId;
    private int _maxBacklogTicks;
    private int _hits;
    private int _misses;
    private bool _overflowed;
    private bool _flushing;
    private bool _disposed;

    public LocalPracticeSession(ISessionClock clock, ISessionEntropy entropy, SessionLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(entropy);
        _clock = clock;
        _entropy = entropy;
        _limits = limits ?? SessionLimits.Default;
        _lastSnapshotKey = new SnapshotKey(SessionPhase.Idle, NoRound, 0, 0, 0, 0, -1, 0);
    }

    public event Action<SessionSnapshot>? StateChanged;

    public event Action<ShotOutcomeDto>? ShotResolved;

    public event Action<SessionResultDto>? Completed;

    public event Action<SessionError>? Failed;

    public SessionPhase Phase { get; private set; } = SessionPhase.Idle;

    public long RoundId { get; private set; } = NoRound;

    /// <summary>The most recent round that reached Running and then ended; null until then and after the next Start is prepared.</summary>
    public CompletedRound? LastRound { get; private set; }

    public void Start(SessionStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed)
        {
            return;
        }

        if (_pendingStart is not null || Phase is SessionPhase.Preparing or SessionPhase.Countdown or SessionPhase.Running or SessionPhase.Finalizing)
        {
            _pendingErrors.Add(Error(SessionErrorCodes.Busy, "A round is already starting or running."));
            return;
        }

        _pendingStart = request;
    }

    public void SubmitShot(ShotRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed)
        {
            return;
        }

        string? reason = PayloadLimits.Validate(request) is not null ? ShotReasons.InvalidPayload
            : request.RoundId != RoundId ? ShotReasons.WrongRound
            : Phase != SessionPhase.Running ? ShotReasons.NotRunning
            : _shots.Count >= _limits.ShotQueueCapacity ? ShotReasons.QueueOverflow
            : null;
        if (reason is null)
        {
            _shots.Enqueue(request);
            return;
        }

        if (reason == ShotReasons.QueueOverflow)
        {
            _overflowed = true;
        }

        RejectShot(request, reason);
    }

    public void Pump()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _now = _clock.NowMicroseconds;
            if (_pendingStart is { } start)
            {
                _pendingStart = null;
                Prepare(start);
            }

            if (Phase == SessionPhase.Countdown && _now >= _epochUs)
            {
                _sim = new RoundSimulation(_rules!, new PracticeTargetSource(_seed, _rules!));
                Phase = SessionPhase.Running;
            }

            if (Phase == SessionPhase.Running)
            {
                if (_overflowed)
                {
                    AbortRound(AbortReason.QueueOverflow, null);
                }
                else
                {
                    Step();
                }
            }

            StageSnapshot();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }

        Flush();
    }

    public void Stop(StopReason reason)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _now = _clock.NowMicroseconds;
            _pendingStart = null;
            if (Phase == SessionPhase.Countdown)
            {
                Phase = SessionPhase.Aborted;
            }
            else if (Phase == SessionPhase.Running)
            {
                if (_overflowed)
                {
                    AbortRound(AbortReason.QueueOverflow, null);
                }
                else
                {
                    Step();
                }

                if (Phase == SessionPhase.Running)
                {
                    bool display = reason == StopReason.DisplayChange;
                    AbortRound(ToAbortReason(reason), display ? SessionErrorCodes.DisplayChanged : null);
                    if (display)
                    {
                        _pendingErrors.Add(Error(SessionErrorCodes.DisplayChanged, "The window changed size during the round."));
                    }
                }
            }

            StageSnapshot();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }

        Flush();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StateChanged = null;
        ShotResolved = null;
        Completed = null;
        Failed = null;
        _shots.Clear();
        _pendingOutcomes.Clear();
        _pendingErrors.Clear();
        _pendingSnapshot = null;
        _pendingResult = null;
        _pendingStart = null;
    }

    private static AbortReason ToAbortReason(StopReason reason) => reason switch
    {
        StopReason.Restart => AbortReason.Restart,
        StopReason.Menu => AbortReason.Menu,
        StopReason.FocusLoss => AbortReason.FocusLoss,
        _ => AbortReason.Failure,
    };

    private static SessionError Error(string code, string message) => new()
    {
        Code = code,
        Message = message.Length <= PayloadLimits.MaxMessageLength ? message : message[..PayloadLimits.MaxMessageLength],
    };

    private static T Checked<T>(T dto, string? problem) =>
        problem is null ? dto : throw new InvalidOperationException($"outbound {typeof(T).Name}: {problem}");

    private void Prepare(SessionStartRequest start)
    {
        SessionPhase previous = Phase;
        Phase = SessionPhase.Preparing;
        if (!RulesetCatalog.TryResolve(start, out Ruleset? rules, out SessionError? error))
        {
            Phase = previous;
            _pendingErrors.Add(error);
            return;
        }

        RoundId = _entropy.NextRoundId();
        _seed = _entropy.NextSeed();
        _rules = rules;
        _rulesHash = RulesetHash.Compute(rules);
        _rulesetId = start.RulesetId;
        _inputCategory = start.InputCategory;
        _maxBacklogTicks = (int)TickMath.FloorDiv(checked(_limits.MaxBacklogMicroseconds * rules.TickRate), TickMath.MicrosecondsPerSecond);
        _epochUs = checked(_now + _limits.CountdownMicroseconds);
        _sim = null;
        _hits = 0;
        _misses = 0;
        _overflowed = false;
        LastRound = null;
        Phase = SessionPhase.Countdown;
    }

    private void Step()
    {
        RoundSimulation sim = _sim!;
        Ruleset rules = _rules!;
        long raw = TickMath.ToTick(_now - _epochUs, rules.TickRate);
        int horizon = (int)Math.Min(raw, rules.DurationTicks);
        if (horizon - sim.CurrentTick > _maxBacklogTicks)
        {
            AbortRound(AbortReason.TimingDiscontinuity, null);
            return;
        }

        int target = Math.Min(horizon, sim.CurrentTick + _limits.MaxCatchUpTicksPerPump);
        while (_shots.Count > 0 && sim.State == RoundState.Running)
        {
            ShotRequest shot = _shots.Peek();
            if (shot.CallbackTimestampUs < _epochUs)
            {
                RejectShot(_shots.Dequeue(), ShotReasons.BeforeStart);
                continue;
            }

            if (shot.CallbackTimestampUs > _now)
            {
                RejectShot(_shots.Dequeue(), ShotReasons.FutureTimestamp);
                continue;
            }

            long tick = TickMath.ToTick(shot.CallbackTimestampUs - _epochUs, rules.TickRate);
            if (tick > target)
            {
                break;
            }

            _shots.Dequeue();
            ShotDecision decision = sim.Submit(new AcceptedShot(shot.Sequence, (int)tick, shot.X, shot.Y));
            if (decision.Status == ShotStatus.Hit)
            {
                _hits++;
            }
            else if (decision.Status == ShotStatus.Miss)
            {
                _misses++;
            }

            ShotOutcomeDto outcome = SessionMapper.Outcome(RoundId, decision, _hits, _misses);
            _pendingOutcomes.Add(Checked(outcome, PayloadLimits.Validate(outcome)));
        }

        if (sim.State == RoundState.Running)
        {
            sim.AdvanceTo(target);
        }

        if (sim.State != RoundState.Running)
        {
            FinalizeRound(null);
        }
    }

    private void AbortRound(AbortReason reason, string? abortDetail)
    {
        if (Phase == SessionPhase.Countdown)
        {
            Phase = SessionPhase.Aborted;
            return;
        }

        if (Phase != SessionPhase.Running)
        {
            return;
        }

        _sim!.Abort(reason);
        FinalizeRound(abortDetail);
    }

    private void FinalizeRound(string? abortDetail)
    {
        RoundSimulation sim = _sim!;
        Ruleset rules = _rules!;
        Phase = SessionPhase.Finalizing;
        while (_shots.Count > 0)
        {
            RejectShot(_shots.Dequeue(), ShotReasons.RoundNotActive);
        }

        RoundResult result = sim.Result;
        ReplayRecord replay = ReplayRecorder.From(sim, rules, _seed);
        ReplayReport selfCheck = ReplayRunner.Run(replay);
        SessionResultDto dto = SessionMapper.Result(RoundId, rules, _rulesHash, result);
        dto = Checked(dto, PayloadLimits.Validate(dto));
        LastRound = new CompletedRound(dto, _rulesetId, rules, _inputCategory, replay, selfCheck, abortDetail);
        Phase = result.Terminal == RoundState.Completed ? SessionPhase.Completed : SessionPhase.Aborted;
        _pendingResult = dto;
    }

    private void RejectShot(ShotRequest request, string reason)
    {
        int tick = _sim?.CurrentTick ?? 0;
        ShotOutcomeDto outcome = SessionMapper.Rejected(request, reason, tick, _hits, _misses);
        _pendingOutcomes.Add(Checked(outcome, PayloadLimits.Validate(outcome)));
    }

    private void Fail(Exception ex)
    {
        _pendingErrors.Add(Error(SessionErrorCodes.InternalError, ex.GetType().Name));
        try
        {
            if (Phase == SessionPhase.Running && _sim is { State: RoundState.Running } sim)
            {
                sim.Abort(AbortReason.Failure);
                FinalizeRound(null);
            }
        }
        catch (Exception nested) when (nested is not OutOfMemoryException)
        {
            _pendingResult = null;
        }

        if (Phase is SessionPhase.Preparing or SessionPhase.Countdown or SessionPhase.Running or SessionPhase.Finalizing)
        {
            Phase = SessionPhase.Aborted;
        }

        try
        {
            StageSnapshot();
        }
        catch (InvalidOperationException)
        {
            _pendingSnapshot = null;
        }
    }

    private void StageSnapshot()
    {
        int tick = 0;
        int hits = 0;
        int misses = 0;
        int expired = 0;
        VisibleTargetDto? target = null;
        if (Phase == SessionPhase.Countdown)
        {
            tick = (int)TickMath.ToTick(_now - _epochUs, _rules!.TickRate);
        }
        else if (_sim is { } sim && Phase == SessionPhase.Running)
        {
            tick = sim.CurrentTick;
            hits = _hits;
            misses = _misses;
            expired = sim.TargetEvents.Count - _hits - (sim.ActiveTarget is null ? 0 : 1);
            if (sim.ActiveTarget is { } active)
            {
                target = new VisibleTargetDto
                {
                    Id = active.Id,
                    Cx = sim.CenterXOf(active, sim.CurrentTick),
                    Cy = active.Cy,
                    Radius = _rules!.TargetRadius * ArenaConstants.SubunitsPerUnit,
                };
            }
        }
        else if (_sim is { State: not RoundState.Running } finished && Phase is SessionPhase.Completed or SessionPhase.Aborted)
        {
            RoundResult result = finished.Result;
            tick = result.TerminalTick;
            hits = result.Hits;
            misses = result.Misses;
            expired = result.Expired;
        }

        var key = new SnapshotKey(Phase, RoundId, tick, hits, misses, expired, target?.Id ?? -1, target?.Cx ?? 0);
        if (_lastSnapshotKey == key)
        {
            return;
        }

        _lastSnapshotKey = key;
        var snapshot = new SessionSnapshot
        {
            RoundId = RoundId,
            State = SessionMapper.Name(Phase),
            Tick = tick,
            SnapshotId = ++_snapshotId,
            RulesHash = _rulesHash,
            Targets = target is null ? Array.Empty<VisibleTargetDto>() : new[] { target },
            Hits = hits,
            Misses = misses,
            Expired = expired,
        };
        _pendingSnapshot = Checked(snapshot, PayloadLimits.Validate(snapshot));
    }

    /// <summary>Raises staged events: outcomes, then one snapshot, then errors, then the result. Commands issued by handlers are flushed by the same loop.</summary>
    private void Flush()
    {
        if (_flushing)
        {
            return;
        }

        _flushing = true;
        try
        {
            while (!_disposed && (_pendingOutcomes.Count > 0 || _pendingSnapshot is not null || _pendingErrors.Count > 0 || _pendingResult is not null))
            {
                ShotOutcomeDto[] outcomes = _pendingOutcomes.ToArray();
                _pendingOutcomes.Clear();
                SessionSnapshot? snapshot = _pendingSnapshot;
                _pendingSnapshot = null;
                SessionError[] errors = _pendingErrors.ToArray();
                _pendingErrors.Clear();
                SessionResultDto? result = _pendingResult;
                _pendingResult = null;

                foreach (ShotOutcomeDto outcome in outcomes)
                {
                    ShotResolved?.Invoke(outcome);
                }

                if (snapshot is not null)
                {
                    StateChanged?.Invoke(snapshot);
                }

                foreach (SessionError error in errors)
                {
                    Failed?.Invoke(error);
                }

                if (result is not null)
                {
                    Completed?.Invoke(result);
                }
            }
        }
        finally
        {
            _flushing = false;
        }
    }

    private readonly record struct SnapshotKey(SessionPhase Phase, long RoundId, int Tick, int Hits, int Misses, int Expired, int TargetId, int TargetCx);
}
```

- [ ] **Step 5: Run, confirm it passes** — `dotnet test tests/ClientCore.Tests` → `Failed: 0`. The two fixture tests must pass: if `A_completed_round_raises_one_result_and_a_replay_equal_to_the_golden_fixture` or `The_hand_computed_moving_round_reproduces_through_the_adapter` fails, the adapter's tick mapping or ordering is wrong. Fix the adapter, never the fixtures.
- [ ] **Step 6: Commit** — `feat: add LocalPracticeSession adapter with replay self-check`

### Task 4: Timing, stop semantics and scheduling independence

**Files:** Create `tests/ClientCore.Tests/SessionTimingAndStopTests.cs`, `tests/ClientCore.Tests/SessionSchedulingTests.cs`

These pin behaviour Task 3 implemented, so they pass on the first run. A failure here is a Task 3 bug. Every abort reason (menu, focus loss, restart, display change, timing discontinuity, queue overflow, failure) is shown to replay with zero self-check mismatches. Tests advance at most 30 ticks per pump unless they are testing the backlog rule itself. The scheduling test plans a click corpus against a reference `RoundSimulation` (hits at varied delays, misses, same-tick repeats), then delivers it the way Godot does: each frame's clicks are stamped in `(previous frame, this frame]` and submitted before that frame's pump. Pumping at 30, 60, 144 and 240 FPS and with seeded jitter up to 200 ms must give identical outcomes, results and **byte-identical replay JSON**.

- [ ] **Step 1: Write the tests**
`tests/ClientCore.Tests/SessionTimingAndStopTests.cs`:
```csharp
using System.Linq;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class SessionTimingTests
{
    [Fact]
    public void A_30_tick_lag_is_absorbed_and_31_aborts_with_timing_discontinuity()
    {
        var d = new Driver();
        d.StartRunning();
        d.PumpAt(Driver.TimestampFor(30));
        Assert.Equal((SessionPhase.Running, 30), (d.Session.Phase, d.Log.LastSnapshot.Tick));

        d.PumpAt(Driver.TimestampFor(61));

        SessionResultDto result = Assert.Single(d.Log.Results);
        Assert.Equal(("aborted", "timingDiscontinuity"), (result.Terminal, result.AbortReason));
        Assert.Equal(30, d.Log.LastSnapshot.Tick);
        Assert.True(d.Session.LastRound!.SelfCheck.Passed);
    }

    [Fact]
    public void A_stall_that_only_crosses_the_deadline_completes_the_round()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(7_190);
        d.PumpAt(Driver.TimestampFor(7_400));

        Assert.Equal("completed", Assert.Single(d.Log.Results).Terminal);
    }

    [Fact]
    public void A_countdown_stall_does_not_abort()
    {
        var d = new Driver();
        d.Start();
        d.PumpAt(2_900_000);
        d.PumpAt(Driver.TimestampFor(20));

        Assert.Equal((SessionStates.Running, 20), (d.Log.LastSnapshot.State, d.Log.LastSnapshot.Tick));
    }

    [Fact]
    public void The_catch_up_cap_leaves_later_shots_queued_until_their_tick_is_reached()
    {
        var d = new Driver(SessionLimits.Default with { MaxCatchUpTicksPerPump = 4, MaxBacklogMicroseconds = 1_000_000 });
        d.StartRunning();
        d.Click(10, 25_600, 128_000);
        long now = Driver.TimestampFor(20);

        d.PumpAt(now);
        d.PumpAt(now);
        Assert.Empty(d.Log.Shots);
        Assert.Equal(8, d.Log.LastSnapshot.Tick);

        d.PumpAt(now);
        Assert.Equal(10, Assert.Single(d.Log.Shots).AcceptedTick);
        Assert.Equal(12, d.Log.LastSnapshot.Tick);
    }
}

public class SessionStopTests
{
    [Fact]
    public void Stop_during_countdown_aborts_without_a_result()
    {
        var d = new Driver();
        d.Start();
        d.Session.Stop(StopReason.FocusLoss);

        Assert.Equal(SessionStates.Aborted, d.Log.LastSnapshot.State);
        Assert.Empty(d.Log.Results);
        Assert.Null(d.Session.LastRound);

        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.Session.Pump();
        Assert.Equal((SessionPhase.Countdown, 101L), (d.Session.Phase, d.Session.RoundId));
    }

    [Fact]
    public void Stop_drains_due_shots_before_aborting()
    {
        var d = new Driver();
        d.StartRunning();
        VisibleTargetDto target = d.ActiveTarget;
        d.Click(5, target.Cx, target.Cy);
        d.Clock.NowMicroseconds = Driver.TimestampFor(8);
        d.Session.Stop(StopReason.Restart);

        Assert.Equal("hit", Assert.Single(d.Log.Shots).Status);
        SessionResultDto result = Assert.Single(d.Log.Results);
        Assert.Equal(("aborted", "restart", 1), (result.Terminal, result.AbortReason, result.Hits));
        Assert.Equal(8, d.Session.LastRound!.Replay.Terminal.Tick);
        Assert.True(d.Session.LastRound.SelfCheck.Passed);
    }

    [Theory]
    [InlineData(StopReason.Menu, "menu")]
    [InlineData(StopReason.FocusLoss, "focusLoss")]
    [InlineData(StopReason.Restart, "restart")]
    public void Stop_reasons_map_to_abort_reasons(StopReason reason, string expected)
    {
        var d = new Driver();
        d.StartRunning();
        d.Session.Stop(reason);

        Assert.Equal(expected, Assert.Single(d.Log.Results).AbortReason);
        Assert.Empty(d.Log.Errors);
    }

    [Theory]
    [InlineData(StopReason.Menu)]
    [InlineData(StopReason.FocusLoss)]
    [InlineData(StopReason.Restart)]
    [InlineData(StopReason.DisplayChange)]
    public void Every_stopped_round_replays_without_mismatches(StopReason reason)
    {
        var d = new Driver();
        d.StartRunning(PracticeMode.Moving);
        VisibleTargetDto target = d.ActiveTarget;
        d.Click(4, target.Cx, target.Cy);
        d.Click(9, 25_600, 128_000);
        d.RunTo(40);
        d.Session.Stop(reason);

        Assert.True(d.Session.LastRound!.SelfCheck.Passed, string.Join("; ", d.Session.LastRound.SelfCheck.Mismatches));
        Assert.Equal(40, d.Session.LastRound.Replay.Terminal.Tick);
    }

    [Fact]
    public void A_display_change_aborts_with_failure_and_reports_before_the_result()
    {
        var d = new Driver();
        d.StartRunning();
        d.Log.Clear();
        d.Session.Stop(StopReason.DisplayChange);

        Assert.Equal(new[] { "state", "failed", "completed" }, d.Log.All.Select(e => e.Kind));
        Assert.Equal("displayChanged", d.Log.Errors.Single().Code);
        Assert.Equal("failure", d.Log.Results.Single().AbortReason);
        Assert.Equal("displayChanged", d.Session.LastRound!.AbortDetail);
    }

    [Fact]
    public void Stop_is_a_no_op_when_idle_after_completion_or_twice()
    {
        var d = new Driver();
        d.Session.Stop(StopReason.Menu);
        Assert.Empty(d.Log.All);

        d.StartRunning();
        d.Session.Stop(StopReason.Menu);
        int events = d.Log.All.Count;
        d.Session.Stop(StopReason.Restart);

        Assert.Equal(events, d.Log.All.Count);
        Assert.Single(d.Log.Results);
    }

    [Fact]
    public void After_restart_an_old_round_shot_is_wrong_round_and_leaves_the_new_round_alone()
    {
        var d = new Driver();
        d.StartRunning();
        ShotRequest stale = d.Shots.Next(Driver.TimestampFor(1), 25_600, 128_000, 0);
        d.Session.Stop(StopReason.Restart);
        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.PumpAt(Driver.TimestampFor(1));
        d.Session.SubmitShot(stale);
        d.PumpAt(Driver.TimestampFor(2));

        ShotOutcomeDto outcome = Assert.Single(d.Log.Shots);
        Assert.Equal(("wrongRound", 100L), (outcome.Reason, outcome.RoundId));
        Assert.Equal((101L, SessionPhase.Countdown, 0), (d.Session.RoundId, d.Session.Phase, d.Log.LastSnapshot.Hits));
    }

    [Fact]
    public void Nothing_is_raised_after_dispose()
    {
        var d = new Driver();
        d.StartRunning();
        d.Click(1, 25_600, 128_000);
        d.Session.Dispose();
        d.Log.Clear();

        d.Session.Pump();
        d.Session.Stop(StopReason.Menu);
        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.Session.SubmitShot(d.Shots.Next(Driver.TimestampFor(2), 25_600, 128_000, 0));
        d.Session.Dispose();

        Assert.Empty(d.Log.All);
    }

    [Fact]
    public void A_handler_that_disposes_the_session_stops_later_events()
    {
        var d = new Driver();
        d.StartRunning();
        d.Session.StateChanged += _ => d.Session.Dispose();
        d.Log.Clear();
        d.Session.Stop(StopReason.Menu);

        Assert.Equal(new[] { "state" }, d.Log.All.Select(e => e.Kind));
    }

    [Fact]
    public void An_exception_while_running_aborts_with_failure_and_reports_internal_error()
    {
        var clock = new ThrowingClock();
        using var session = new LocalPracticeSession(clock, new SequenceEntropy());
        var log = new EventLog(session);
        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        clock.Value = Driver.Epoch;
        session.Pump();
        clock.Throw = true;
        session.Pump();

        Assert.Equal(("internalError", "InvalidOperationException"), (log.Errors.Single().Code, log.Errors.Single().Message));
        Assert.Equal("failure", log.Results.Single().AbortReason);
        Assert.Equal(SessionPhase.Aborted, session.Phase);
        Assert.True(session.LastRound!.SelfCheck.Passed);
    }

    [Fact]
    public void An_exception_during_countdown_aborts_without_a_result()
    {
        var clock = new ThrowingClock();
        using var session = new LocalPracticeSession(clock, new SequenceEntropy());
        var log = new EventLog(session);
        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        clock.Throw = true;
        session.Stop(StopReason.Menu);

        Assert.Equal("internalError", log.Errors.Single().Code);
        Assert.Empty(log.Results);
        Assert.Equal((SessionPhase.Aborted, SessionStates.Aborted), (session.Phase, log.LastSnapshot.State));
    }
}
```
`tests/ClientCore.Tests/SessionSchedulingTests.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

/// <summary>The same timestamped clicks, pumped at different frame rates, must give identical outcomes, results and replay bytes.</summary>
public class SessionSchedulingTests
{
    private static readonly Corpus Clicks = Corpus.Build();

    public static TheoryData<string, long[]> Schedules()
    {
        var data = new TheoryData<string, long[]>();
        foreach (int fps in new[] { 30, 60, 144, 240 })
        {
            data.Add($"{fps} fps", Frames(_ => 1_000_000L / fps));
        }

        var random = new Random(1234);
        data.Add("jitter", Frames(_ => random.Next(500, 200_001)));
        return data;
    }

    [Theory]
    [MemberData(nameof(Schedules))]
    public void Outcomes_results_and_replay_bytes_do_not_depend_on_frame_timing(string name, long[] frames)
    {
        (List<string> outcomes, SessionResultDto result, string replay, bool selfCheck) = Play(frames);
        (List<string> reference, SessionResultDto referenceResult, string referenceReplay, _) = Play(Frames(_ => 1_000_000L / 120));

        Assert.True(selfCheck, name);
        Assert.Equal(Clicks.Expected, outcomes);
        Assert.Equal(reference, outcomes);
        Assert.Equal(referenceResult, result);
        Assert.Equal(referenceReplay, replay);
        Assert.True(result.Hits > 20, $"corpus should hit regularly, got {result.Hits}");
    }

    private static long[] Frames(Func<int, long> interval)
    {
        var frames = new List<long>();
        long t = 0;
        for (int i = 0; t < 64_000_000; i++)
        {
            t += interval(i);
            frames.Add(t);
        }

        return frames.ToArray();
    }

    private static (List<string>, SessionResultDto, string, bool) Play(long[] frames)
    {
        var d = new Driver();
        d.Session.Start(PracticeRequests.For(PracticeMode.Moving));
        d.Session.Pump();
        var factory = new ShotRequestFactory();
        factory.Reset(d.Session.RoundId);
        int next = 0;
        long previous = 0;
        foreach (long frame in frames)
        {
            // Input callbacks of this frame arrive before its pump, stamped (previous, frame].
            while (next < Clicks.Shots.Count && Clicks.Shots[next].TimestampUs <= frame)
            {
                (long ts, int x, int y) = Clicks.Shots[next++];
                Assert.True(ts > previous);
                d.Session.SubmitShot(factory.Next(ts, x, y, 0));
            }

            d.PumpAt(frame);
            previous = frame;
            if (d.Session.Phase == SessionPhase.Completed)
            {
                break;
            }
        }

        List<string> outcomes = d.Log.Shots.Select(o => $"{o.Sequence}:{o.Status}:{o.Reason}:{o.AcceptedTick}:{o.TargetId}").ToList();
        CompletedRound round = d.Session.LastRound!;
        return (outcomes, Assert.Single(d.Log.Results), ReplaySerializer.Serialize(round.Replay), round.SelfCheck.Passed);
    }

    /// <summary>Clicks planned against a reference simulation (seed 0, moving): mostly hits at varied delays, some misses and same-tick repeats.</summary>
    private sealed record Corpus(List<(long TimestampUs, int X, int Y)> Shots, List<string> Expected)
    {
        public static Corpus Build()
        {
            Ruleset rules = Ruleset.MovingClickV1;
            var sim = new RoundSimulation(rules, new PracticeTargetSource(0, rules));
            int[] delays = { 7, 33, 61, 150, 12 };
            var shots = new List<(long, int, int)>();
            var expected = new List<string>();
            int sequence = 0;
            int planned = -1;
            int lastId = -1;
            int count = 0;
            for (int tick = 0; tick < rules.DurationTicks; tick++)
            {
                sim.AdvanceTo(tick);
                if (sim.ActiveTarget is { } spawn && spawn.Id != lastId)
                {
                    lastId = spawn.Id;
                    planned = tick + delays[count++ % delays.Length];
                }

                if (tick != planned)
                {
                    continue;
                }

                int x = sim.ActiveTarget is { } active ? sim.CenterXOf(active, tick) : 100 * 256;
                int y = sim.ActiveTarget?.Cy ?? 500 * 256;
                if (count % 4 == 0)
                {
                    x = Math.Clamp(x + (3 * 32 * 256), 0, PayloadLimits.MaxXExclusive - 1);
                }

                // Offsets stay inside the tick (≥ 8,333 µs long) and increase across same-tick repeats, like real callbacks.
                int repeats = count % 6 == 0 ? 2 : 1;
                long offset = (count * 997L) % 7_000;
                for (int r = 0; r < repeats; r++)
                {
                    long ts = Driver.TimestampFor(tick) + offset + (r * 500);
                    ShotDecision decision = sim.Submit(new AcceptedShot(sequence, tick, x, y));
                    expected.Add($"{sequence}:{SessionMapper.Name(decision.Status)}:{(decision.Reason is { } reason ? SessionMapper.Name(reason) : null)}:{decision.Tick}:{decision.TargetId}");
                    shots.Add((ts, x, y));
                    sequence++;
                }
            }

            return new Corpus(shots, expected);
        }
    }
}
```

- [ ] **Step 2: Run** — `dotnet test tests/ClientCore.Tests` → `Failed: 0`.
- [ ] **Step 3: Coverage gate** — `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → three `Passed!` lines, ClientCore line coverage ≈ 94%, `exit=0`.
- [ ] **Step 4: Commit** — `test: pin adapter timing, stop semantics and scheduling independence`

### Task 5: Godot shell, screens and views

**Files:** Modify `client/project.godot`, `client/app/Main.cs`, `client/app/main.tscn` · Create `client/app/AppServices.cs`, `client/app/SceneRouter.cs`, `client/app/Ui.cs`, `client/input/InputActions.cs`, `client/input/InputRouter.cs`, `client/input/CoordinateMapper.cs`, `client/session/MonotonicSessionClock.cs`, `client/session/SessionController.cs`, `client/features/menu/MainMenu.cs`, `client/features/practice/PracticeScreen.cs`, `client/features/practice/ArenaView.cs`, `client/features/practice/target/TargetView.cs`, `client/features/practice/FeedbackLayer.cs`, `client/features/practice/FeedbackAudio.cs`, `client/features/hud/Hud.cs`, `client/features/results/ResultsScreen.cs`

Notes:
- Every Godot node class is `partial` and lives in a file with its own name. Screens are created with `new`, given dependencies through `Init(...)`, then added.
- `SceneRouter` defers each switch with `CallDeferred`, so a screen is never removed while it is handling a button signal or a session event.
- `SessionController` has `ProcessPriority = -10`, so the pump runs before other `_Process` work. Input callbacks run before `_Process`, which is why a click is resolved in the same frame.
- `InputRouter` reads the injected `ISessionClock` first, so the smoke harness's manual clock stamps clicks exactly like `Time.GetTicksUsec()` does in a real run.
- `PracticeScreen` stops without routing for Restart and Menu; any other end of a round routes to results.

- [ ] **Step 1: Display settings** — append to `client/project.godot`:
```ini

[display]

window/size/viewport_width=1920
window/size/viewport_height=1080
window/size/window_width_override=1280
window/size/window_height_override=720
window/stretch/mode="canvas_items"
window/stretch/aspect="keep"
```
- [ ] **Step 2: Composition root, router and helpers** (`Main` keeps the probe and `--m0-smoke` exactly as before)
`client/app/main.tscn`:
```ini
[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://app/Main.cs" id="1"]

[node name="Main" type="Node"]
script = ExtResource("1")

[node name="ScreenRoot" type="Node" parent="."]

[node name="OverlayLayer" type="CanvasLayer" parent="."]
layer = 10
```
`client/app/Main.cs`:
```csharp
using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Simulation;

namespace PrecisionArena.Client;

/// <summary>Composition root. Keeps the M0/M2 probe (<c>--m0-smoke</c>), then builds services and shows the menu.</summary>
public partial class Main : Node
{
    /// <summary>Pinned hash of <see cref="Ruleset.StaticClickV1"/>; see RulesetHashTests.</summary>
    public const string PinnedStaticHash = "ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c";

    [Signal]
    public delegate void ProbeCompletedEventHandler(string hash);

    [Export]
    public string ExpectedHash { get; set; } = PinnedStaticHash;

    /// <summary>Set by the smoke harness before the node enters the tree.</summary>
    public ISessionClock? ClockOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree.</summary>
    public ISessionEntropy? EntropyOverride { get; set; }

    public AppServices Services { get; private set; } = null!;

    public SceneRouter Router { get; private set; } = null!;

    public override void _Ready()
    {
        var hash = RulesetHash.Compute(Ruleset.StaticClickV1);
        var ok = hash == ExpectedHash;
        ProbeCompleted += h => GD.Print($"M2 signal received: hash={h}");
        EmitSignal(SignalName.ProbeCompleted, hash);
        GD.Print($"M2 {(ok ? "OK" : "FAIL")}: ruleset hash={hash}, runtime={System.Environment.Version}, os={OS.GetName()}");

        // --m0-smoke exits with an explicit code so scripts can gate on it.
        if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--m0-smoke") >= 0)
        {
            GetTree().Quit(ok ? 0 : 1);
            return;
        }

        InputActions.EnsureRegistered();
        Services = new AppServices(ClockOverride ?? new MonotonicSessionClock(), EntropyOverride ?? new CryptoSessionEntropy());
        Router = new SceneRouter(GetNode<Node>("ScreenRoot"), Services);
        Router.ShowMenu();
    }
}
```
`client/app/AppServices.cs`:
```csharp
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Long-lived services owned by <see cref="Main"/>. Screens get sessions from here and never see the concrete session type.</summary>
public sealed class AppServices
{
    private readonly ISessionEntropy _entropy;

    public AppServices(ISessionClock clock, ISessionEntropy entropy)
    {
        Clock = clock;
        _entropy = entropy;
    }

    public ISessionClock Clock { get; }

    /// <summary>The last round that reached Running and ended, for diagnostics and the smoke harness.</summary>
    public CompletedRound? LastRound { get; private set; }

    public int RoundsEnded { get; private set; }

    /// <summary>Creates a session and subscribes first, so round bookkeeping runs before any screen handler.</summary>
    public ISessionClient CreateSession()
    {
        var session = new LocalPracticeSession(Clock, _entropy);
        session.Completed += _ => OnRoundEnded(session);
        return session;
    }

    private void OnRoundEnded(LocalPracticeSession session)
    {
        if (session.LastRound is not { } round)
        {
            return;
        }

        RoundsEnded++;
        LastRound = round;
        if (!round.SelfCheck.Passed)
        {
            GD.PushError($"Replay self-check failed for round {round.Result.RoundId}: {string.Join("; ", round.SelfCheck.Mismatches.Take(5))}");
        }
    }
}
```
`client/app/SceneRouter.cs`:
```csharp
using Godot;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Keeps one screen under ScreenRoot. Switches are deferred to the end of the frame, so a screen is never removed while it is handling input or a session event.</summary>
public sealed class SceneRouter
{
    private readonly Node _root;
    private readonly AppServices _services;

    public SceneRouter(Node root, AppServices services)
    {
        _root = root;
        _services = services;
    }

    public Node? Current { get; private set; }

    public void ShowMenu(string? message = null)
    {
        var menu = new MainMenu();
        menu.Init(this, message);
        Show(menu);
    }

    public void ShowPractice(SessionStartRequest request)
    {
        var practice = new PracticeScreen();
        practice.Init(this, _services, request);
        Show(practice);
    }

    public void ShowResults(ResultsModel model)
    {
        var results = new ResultsScreen();
        results.Init(this, model);
        Show(results);
    }

    private void Show(Node screen) => Callable.From(() => Replace(screen)).CallDeferred();

    private void Replace(Node screen)
    {
        if (Current is { } old)
        {
            _root.RemoveChild(old);
            old.QueueFree();
        }

        Current = screen;
        _root.AddChild(screen);
    }
}
```
`client/app/Ui.cs`:
```csharp
using System;
using Godot;

namespace PrecisionArena.Client;

/// <summary>Small builders so screens can be assembled in code without per-screen .tscn layouts.</summary>
public static class Ui
{
    public static Label Label(string text, int fontSize, Vector2? position = null)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        if (position is { } p)
        {
            label.Position = p;
        }

        return label;
    }

    public static Button Button(string text, Action pressed)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(220, 56) };
        button.AddThemeFontSizeOverride("font_size", 28);
        button.Pressed += pressed;
        return button;
    }

    public static Button Toggle(string text, ButtonGroup group, Action pressed)
    {
        Button button = Button(text, pressed);
        button.ToggleMode = true;
        button.ButtonGroup = group;
        return button;
    }

    /// <summary>Global centre of a control, in viewport coordinates.</summary>
    public static Vector2 Centre(Control control) => control.GetGlobalRect().GetCenter();
}
```

- [ ] **Step 3: Input and session nodes**
`client/input/InputActions.cs`:
```csharp
using Godot;

namespace PrecisionArena.Client;

/// <summary>Registers the InputMap actions in code, so no hand-written serialized events live in project.godot.</summary>
public static class InputActions
{
    public const string Shoot = "shoot";
    public const string Restart = "restart";
    public const string Menu = "menu";
    public const string ToggleFullscreen = "toggle_fullscreen";

    public static void EnsureRegistered()
    {
        Add(Shoot, new InputEventMouseButton { ButtonIndex = MouseButton.Left });
        Add(Restart, new InputEventKey { PhysicalKeycode = Key.R });
        Add(Menu, new InputEventKey { PhysicalKeycode = Key.Escape });
        Add(ToggleFullscreen, new InputEventKey { PhysicalKeycode = Key.F11 });
    }

    private static void Add(string action, InputEvent binding)
    {
        if (InputMap.HasAction(action))
        {
            return;
        }

        InputMap.AddAction(action);
        InputMap.ActionAddEvent(action, binding);
    }
}
```
`client/input/InputRouter.cs`:
```csharp
using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Turns left-button presses during Running into shot requests. Reads the session clock first; does no I/O.</summary>
public partial class InputRouter : Node
{
    private readonly ShotRequestFactory _factory = new();
    private ISessionClient _session = null!;
    private ISessionClock _clock = null!;
    private ArenaView _arena = null!;
    private Func<SessionSnapshot?> _presented = null!;

    public int Submitted { get; private set; }

    public int IgnoredOutsideArena { get; private set; }

    public ShotRequest? LastRequest { get; private set; }

    public void Init(ISessionClient session, ISessionClock clock, ArenaView arena, Func<SessionSnapshot?> presented)
    {
        _session = session;
        _clock = clock;
        _arena = arena;
        _presented = presented;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } button)
        {
            return;
        }

        long timestamp = _clock.NowMicroseconds;
        if (!button.IsActionPressed(InputActions.Shoot, false, true))
        {
            return;
        }

        SessionSnapshot? presented = _presented();
        if (presented is null || presented.State != SessionStates.Running)
        {
            return;
        }

        GetViewport().SetInputAsHandled();
        if (_factory.RoundId != presented.RoundId)
        {
            _factory.Reset(presented.RoundId);
        }

        if (!CoordinateMapper.TryMap(_arena, button, out int x, out int y))
        {
            IgnoredOutsideArena++;
            return;
        }

        ShotRequest request = _factory.Next(timestamp, x, y, presented.SnapshotId);
        LastRequest = request;
        Submitted++;
        _arena.Feedback.Flash(request.Sequence, x, y);
        _session.SubmitShot(request);
    }
}
```
`client/input/CoordinateMapper.cs`:
```csharp
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

public static class CoordinateMapper
{
    /// <summary>Viewport event → arena-local logical units (MakeInputLocal applies the canvas transform) → quantized subunits.</summary>
    public static bool TryMap(CanvasItem arena, InputEventMouse @event, out int x, out int y)
    {
        var local = (InputEventMouse)arena.MakeInputLocal(@event);
        return ArenaQuantizer.TryQuantize(local.Position.X, local.Position.Y, out x, out y);
    }
}
```
`client/session/MonotonicSessionClock.cs`:
```csharp
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Godot's monotonic microsecond clock behind the engine-free interface.</summary>
public sealed class MonotonicSessionClock : ISessionClock
{
    public long NowMicroseconds => (long)Time.GetTicksUsec();
}
```
`client/session/SessionController.cs`:
```csharp
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Pumps one session per frame, before other _Process work, and disposes it when the screen leaves the tree.</summary>
public partial class SessionController : Node
{
    public ISessionClient Session { get; private set; } = null!;

    public void Init(ISessionClient session) => Session = session;

    public override void _Ready() => ProcessPriority = -10;

    public override void _Process(double delta) => Session.Pump();

    public override void _ExitTree() => Session.Dispose();
}
```

- [ ] **Step 4: Screens and views**
`client/features/menu/MainMenu.cs`:
```csharp
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

public partial class MainMenu : Control
{
    private SceneRouter _router = null!;
    private string? _message;
    private PracticeMode _mode = PracticeMode.Static;

    public Button StaticButton { get; private set; } = null!;

    public Button MovingButton { get; private set; } = null!;

    public Button StartButton { get; private set; } = null!;

    public void Init(SceneRouter router, string? message)
    {
        _router = router;
        _message = message;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 20);
        center.AddChild(box);

        box.AddChild(Ui.Label("Precision Arena", 64));
        var modes = new HBoxContainer();
        modes.AddThemeConstantOverride("separation", 12);
        box.AddChild(modes);
        var group = new ButtonGroup();
        StaticButton = Ui.Toggle("Static Click", group, () => _mode = PracticeMode.Static);
        MovingButton = Ui.Toggle("Moving Click", group, () => _mode = PracticeMode.Moving);
        StaticButton.ButtonPressed = true;
        modes.AddChild(StaticButton);
        modes.AddChild(MovingButton);

        StartButton = Ui.Button("Start", () => _router.ShowPractice(PracticeRequests.For(_mode)));
        box.AddChild(StartButton);
        if (_message is not null)
        {
            box.AddChild(Ui.Label(_message, 24));
        }
    }
}
```
`client/features/practice/PracticeScreen.cs`:
```csharp
using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>One practice screen: owns the session controller, input router and views. Presents DTOs only.</summary>
public partial class PracticeScreen : Node
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private SessionStartRequest _request = null!;
    private PublicRulesetDto _rules = null!;
    private ArenaView _arena = null!;
    private FeedbackAudio _audio = null!;
    private bool _suppressRouting;
    private int? _lastCountdown;

    public ISessionClient Session { get; private set; } = null!;

    public InputRouter Router { get; private set; } = null!;

    public Hud Hud { get; private set; } = null!;

    public SessionSnapshot? LastSnapshot { get; private set; }

    public ShotOutcomeDto? LastOutcome { get; private set; }

    public int ResolvedShots { get; private set; }

    public long RoundId => LastSnapshot?.RoundId ?? LocalPracticeSession.NoRound;

    public bool IsRoundActive => LastSnapshot is null || LastSnapshot.State is SessionStates.Countdown or SessionStates.Running;

    public void Init(SceneRouter router, AppServices services, SessionStartRequest request)
    {
        _router = router;
        _services = services;
        _request = request;
    }

    public override void _Ready()
    {
        _rules = RulesetCatalog.Describe(_request) ?? throw new InvalidOperationException("The practice request is invalid.");
        _arena = new ArenaView();
        AddChild(_arena);
        var hudLayer = new CanvasLayer { Layer = 1 };
        AddChild(hudLayer);
        Hud = new Hud();
        hudLayer.AddChild(Hud);
        _audio = new FeedbackAudio();
        AddChild(_audio);

        Session = _services.CreateSession();
        Session.StateChanged += OnStateChanged;
        Session.ShotResolved += OnShotResolved;
        Session.Completed += OnCompleted;
        Session.Failed += OnFailed;
        var controller = new SessionController();
        controller.Init(Session);
        AddChild(controller);
        Router = new InputRouter();
        Router.Init(Session, _services.Clock, _arena, () => LastSnapshot);
        AddChild(Router);
        Session.Start(_request);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Restart))
        {
            GetViewport().SetInputAsHandled();
            Restart();
        }
        else if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            StopQuietly(StopReason.Menu);
            _router.ShowMenu();
        }
    }

    private void Restart()
    {
        StopQuietly(StopReason.Restart);
        Session.Start(_request);
    }

    /// <summary>Stops without routing to results: the caller decides where to go next.</summary>
    private void StopQuietly(StopReason reason)
    {
        _suppressRouting = true;
        try
        {
            Session.Stop(reason);
        }
        finally
        {
            _suppressRouting = false;
        }
    }

    private void OnStateChanged(SessionSnapshot snapshot)
    {
        if (snapshot.RoundId != RoundId)
        {
            _arena.Feedback.Clear();
            ResolvedShots = 0;
        }

        LastSnapshot = snapshot;
        _arena.Target.Apply(snapshot.Targets.Count > 0 ? snapshot.Targets[0] : null);
        Hud.Apply(snapshot, _rules);

        int? countdown = HudStats.From(snapshot, _rules).CountdownSeconds;
        if (countdown != _lastCountdown)
        {
            if (countdown is not null)
            {
                _audio.Tick();
            }
            else if (snapshot.State == SessionStates.Running)
            {
                _audio.Go();
            }

            _lastCountdown = countdown;
        }
    }

    private void OnShotResolved(ShotOutcomeDto outcome)
    {
        if (outcome.RoundId != RoundId)
        {
            return;
        }

        ResolvedShots++;
        LastOutcome = outcome;
        _arena.Feedback.Resolve(outcome.Sequence, outcome.Status);
        if (outcome.Status == ShotStatuses.Hit)
        {
            _audio.Hit();
        }
        else if (outcome.Status == ShotStatuses.Miss)
        {
            _audio.Miss();
        }
    }

    private void OnCompleted(SessionResultDto result)
    {
        if (_suppressRouting || result.RoundId != RoundId)
        {
            return;
        }

        _router.ShowResults(new ResultsModel(result, _request, _rules));
    }

    private void OnFailed(SessionError error)
    {
        if (error.Code == SessionErrorCodes.InternalError)
        {
            GD.PushError($"Session error: {error.Code}: {error.Message}");
        }
        else
        {
            GD.PushWarning($"Session error: {error.Code}: {error.Message}");
        }
    }
}
```
`client/features/practice/ArenaView.cs`:
```csharp
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>The arena in logical units (1920 × 1080, HUD band on top). Holds the one target view and the feedback layer.</summary>
public partial class ArenaView : Node2D
{
    private static readonly Color Background = new(0.06f, 0.07f, 0.09f);
    private static readonly Color HudBand = new(0.10f, 0.11f, 0.14f);
    private static readonly Color Border = new(0.25f, 0.27f, 0.32f);

    public TargetView Target { get; private set; } = null!;

    public FeedbackLayer Feedback { get; private set; } = null!;

    public override void _Ready()
    {
        Target = new TargetView();
        AddChild(Target);
        Feedback = new FeedbackLayer();
        AddChild(Feedback);
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(0, 0, ArenaLayout.Width, ArenaLayout.Height), Background);
        DrawRect(new Rect2(0, 0, ArenaLayout.Width, ArenaLayout.HudHeight), HudBand);
        DrawRect(new Rect2(0, ArenaLayout.HudHeight, ArenaLayout.Width, ArenaLayout.Height - ArenaLayout.HudHeight), Border, false, 2);
    }
}
```
`client/features/practice/target/TargetView.cs`:
```csharp
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Draws the active target at its snapshot position and mathematical radius. No physics, no hit logic.</summary>
public partial class TargetView : Node2D
{
    private static readonly Color Fill = new(0.95f, 0.55f, 0.20f);
    private float _radius;

    public int? TargetId { get; private set; }

    public void Apply(VisibleTargetDto? target)
    {
        if (target is null)
        {
            Visible = false;
            TargetId = null;
            return;
        }

        Visible = true;
        TargetId = target.Id;
        Position = new Vector2(target.Cx / ArenaLayout.SubunitsPerUnit, target.Cy / ArenaLayout.SubunitsPerUnit);
        float radius = target.Radius / ArenaLayout.SubunitsPerUnit;
        if (radius != _radius)
        {
            _radius = radius;
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        DrawCircle(Vector2.Zero, _radius, Fill);
        DrawArc(Vector2.Zero, _radius, 0, Mathf.Tau, 64, Colors.White, 2);
    }
}
```
`client/features/practice/FeedbackLayer.cs`:
```csharp
using System.Collections.Generic;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>A neutral ring at click time, recoloured when the outcome arrives. Bounded and short-lived; never affects scoring.</summary>
public partial class FeedbackLayer : Node2D
{
    private const int MaxMarkers = 32;
    private const double LifetimeSeconds = 0.35;
    private static readonly Color Pending = Colors.White;
    private static readonly Color HitColor = new(0.30f, 0.90f, 0.45f);
    private static readonly Color MissColor = new(0.95f, 0.30f, 0.30f);
    private static readonly Color RejectedColor = new(0.55f, 0.55f, 0.55f);
    private readonly List<Marker> _markers = new();

    public int Count => _markers.Count;

    public void Flash(int sequence, int x, int y)
    {
        if (_markers.Count >= MaxMarkers)
        {
            _markers.RemoveAt(0);
        }

        _markers.Add(new Marker { Sequence = sequence, Position = new Vector2(x / ArenaLayout.SubunitsPerUnit, y / ArenaLayout.SubunitsPerUnit), Color = Pending });
        QueueRedraw();
    }

    public void Resolve(int sequence, string status)
    {
        foreach (Marker marker in _markers)
        {
            if (marker.Sequence == sequence)
            {
                marker.Color = status == ShotStatuses.Hit ? HitColor : status == ShotStatuses.Miss ? MissColor : RejectedColor;
                marker.Age = 0;
            }
        }

        QueueRedraw();
    }

    public void Clear()
    {
        _markers.Clear();
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (_markers.Count == 0)
        {
            return;
        }

        foreach (Marker marker in _markers)
        {
            marker.Age += delta;
        }

        _markers.RemoveAll(static m => m.Age > LifetimeSeconds);
        QueueRedraw();
    }

    public override void _Draw()
    {
        foreach (Marker marker in _markers)
        {
            float alpha = 1f - (float)(marker.Age / LifetimeSeconds);
            DrawArc(marker.Position, 10, 0, Mathf.Tau, 24, new Color(marker.Color, alpha), 2);
        }
    }

    private sealed class Marker
    {
        public int Sequence { get; init; }

        public Vector2 Position { get; init; }

        public Color Color { get; set; }

        public double Age { get; set; }
    }
}
```
`client/features/practice/FeedbackAudio.cs`:
```csharp
using System;
using Godot;

namespace PrecisionArena.Client;

/// <summary>Short feedback tones generated as 16-bit PCM in code, so the project ships no binary audio assets.</summary>
public partial class FeedbackAudio : Node
{
    private const int MixRate = 44_100;
    private readonly AudioStreamPlayer[] _players = new AudioStreamPlayer[4];
    private AudioStreamWav _hit = null!;
    private AudioStreamWav _miss = null!;
    private AudioStreamWav _tick = null!;
    private AudioStreamWav _go = null!;
    private int _next;

    public override void _Ready()
    {
        for (int i = 0; i < _players.Length; i++)
        {
            _players[i] = new AudioStreamPlayer();
            AddChild(_players[i]);
        }

        _hit = Tone(880, 0.06);
        _miss = Tone(220, 0.08);
        _tick = Tone(440, 0.08);
        _go = Tone(660, 0.15);
    }

    public void Hit() => Play(_hit);

    public void Miss() => Play(_miss);

    public void Tick() => Play(_tick);

    public void Go() => Play(_go);

    private static AudioStreamWav Tone(double hz, double seconds)
    {
        int samples = (int)(MixRate * seconds);
        var data = new byte[samples * 2];
        for (int i = 0; i < samples; i++)
        {
            double envelope = 1.0 - ((double)i / samples);
            var value = (short)(Math.Sin(2 * Math.PI * hz * i / MixRate) * envelope * 0.4 * short.MaxValue);
            data[2 * i] = (byte)(value & 0xFF);
            data[(2 * i) + 1] = (byte)((value >> 8) & 0xFF);
        }

        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = MixRate, Stereo = false, Data = data };
    }

    private void Play(AudioStream stream)
    {
        AudioStreamPlayer player = _players[_next];
        _next = (_next + 1) % _players.Length;
        player.Stream = stream;
        player.Play();
    }
}
```
`client/features/hud/Hud.cs`:
```csharp
using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Live HUD. Every control ignores the mouse, so clicks reach the input router; values are display-only.</summary>
public partial class Hud : Control
{
    private Label _time = null!;
    private Label _score = null!;
    private Label _counts = null!;
    private Label _accuracy = null!;
    private Label _countdown = null!;

    public string ScoreText => _score.Text;

    public string CountdownText => _countdown.Visible ? _countdown.Text : string.Empty;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        AddChild(Ui.Label("PRACTICE", 28, new Vector2(24, 28)));
        _time = Add(Ui.Label("60.00", 40, new Vector2(900, 20)));
        _score = Add(Ui.Label("Score 0", 28, new Vector2(1180, 28)));
        _accuracy = Add(Ui.Label("0.00%", 28, new Vector2(1420, 28)));
        _counts = Add(Ui.Label("Hits 0  Misses 0", 28, new Vector2(1600, 28)));
        _countdown = Add(Ui.Label(string.Empty, 160, new Vector2(900, 420)));
    }

    public void Apply(SessionSnapshot snapshot, PublicRulesetDto rules)
    {
        HudStats stats = HudStats.From(snapshot, rules);
        _time.Text = DisplayFormat.Seconds(stats.RemainingTicks, rules.TickRate);
        _score.Text = string.Create(CultureInfo.InvariantCulture, $"Score {stats.Score}");
        _accuracy.Text = DisplayFormat.Accuracy(stats.AccuracyBasisPoints);
        _counts.Text = string.Create(CultureInfo.InvariantCulture, $"Hits {snapshot.Hits}  Misses {snapshot.Misses}");
        _countdown.Visible = stats.CountdownSeconds is not null;
        _countdown.Text = stats.CountdownSeconds?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private Label Add(Label label)
    {
        AddChild(label);
        return label;
    }
}
```
`client/features/results/ResultsScreen.cs`:
```csharp
using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

public sealed record ResultsModel(SessionResultDto Result, SessionStartRequest Request, PublicRulesetDto Rules);

/// <summary>Shows one result DTO. Labelled as unverified local practice.</summary>
public partial class ResultsScreen : Control
{
    private SceneRouter _router = null!;

    public ResultsModel Model { get; private set; } = null!;

    public Button RetryButton { get; private set; } = null!;

    public Button MenuButton { get; private set; } = null!;

    public void Init(SceneRouter router, ResultsModel model)
    {
        _router = router;
        Model = model;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 14);
        center.AddChild(box);

        SessionResultDto r = Model.Result;
        int rate = Model.Rules.TickRate;
        string title = r.Terminal == SessionStates.Completed ? "Round complete" : "Round aborted: " + DisplayFormat.AbortReason(r.AbortReason);
        box.AddChild(Ui.Label(title, 48));
        box.AddChild(Ui.Label(string.Create(CultureInfo.InvariantCulture, $"Score {r.Score}"), 40));
        box.AddChild(Ui.Label(string.Create(CultureInfo.InvariantCulture, $"Hits {r.Hits}   Misses {r.Misses}   Expired {r.Expired}   Accuracy {DisplayFormat.Accuracy(r.AccuracyBasisPoints)}"), 28));
        box.AddChild(Ui.Label($"Median acquisition {DisplayFormat.Milliseconds(r.MedianAcquisitionTicks, rate)}   Mean {DisplayFormat.MeanMilliseconds(r.MeanAcquisitionTicksX1000, rate)}", 28));
        box.AddChild(Ui.Label("Local Practice — unverified", 20));

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 12);
        box.AddChild(buttons);
        RetryButton = Ui.Button("Retry", () => _router.ShowPractice(Model.Request));
        MenuButton = Ui.Button("Menu", () => _router.ShowMenu());
        buttons.AddChild(RetryButton);
        buttons.AddChild(MenuButton);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            _router.ShowMenu();
        }
    }
}
```

- [ ] **Step 5: Build and probe**
  - `dotnet build client/PrecisionArena.Client.csproj` → `Build succeeded.`, 0 warnings.
  - `& $env:PRECISION_ARENA_GODOT --headless --path client --import` → exit 0. Then `git status --short client` lists a `*.cs.uid` sidecar beside each new script; commit them (spec Assumptions).
  - `& $env:PRECISION_ARENA_GODOT --headless --path client -- --m0-smoke; "exit=$LASTEXITCODE"` → prints `M2 OK: ruleset hash=ec6769ea…056c` and `exit=0`.
  - `dotnet test tests/ClientCore.Tests --filter "FullyQualifiedName~ArchitectureTests"` → `Failed: 0` (the source scan now covers `client/features` and `client/input`).
- [ ] **Step 6: Visible check (not a gate)** — `& $env:PRECISION_ARENA_GODOT --path client` opens the menu. Start Static Click, wait for 3-2-1, click the orange target (green ring, rising tone, score 100), let the round finish, check the results, Retry, press R, press Escape.
- [ ] **Step 7: Commit** — `feat: add Godot practice loop: menu, practice screen, HUD and results`

### Task 6: Headless smoke harness

**Files:** Create `client/diagnostics/ManualSessionClock.cs`, `client/diagnostics/SmokeTest.cs`, `client/diagnostics/smoke_test.tscn`, `tools/smoke.ps1` · Modify `client/PrecisionArena.Client.csproj`, `client/export_presets.cfg`

The harness runs `Main` with a manual clock and fixed entropy. Its `_Process` has priority −100, so clock changes and pushed input land before the session pumps. A C# iterator yields once per frame. `PushInput(event, true)` injects viewport-coordinate input through GUI picking and `_UnhandledInput`, which verifies the spec's headless-input assumption. Scenarios: **S1** static round (centre click hits, HUD shows 100, results equal the session result, self-check passes); **S3** the Start click is not a shot; **S2** moving round completes; **S4** three restarts give distinct rounds, one result each, one target view and no orphan nodes afterwards; **S5** a stale old-round callback is ignored.

- [ ] **Step 1: Clock and entropy for development runs**
`client/diagnostics/ManualSessionClock.cs`:
```csharp
using System;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Development-only clock the smoke harness advances by hand.</summary>
public sealed class ManualSessionClock : ISessionClock
{
    public long NowMicroseconds { get; private set; } = 1_000_000;

    public void Advance(long microseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(microseconds);
        NowMicroseconds += microseconds;
    }
}

/// <summary>Development-only entropy: round IDs 1000, 1001, …; seeds 0, 1, ….</summary>
public sealed class FixedSessionEntropy : ISessionEntropy
{
    private long _nextId = 1000;
    private ulong _nextSeed;

    public long NextRoundId() => _nextId++;

    public ulong NextSeed() => _nextSeed++;
}
```

- [ ] **Step 2: The harness**
`client/diagnostics/SmokeTest.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>
/// Development-only headless harness. Runs Main with a manual clock and injected input, one scripted step per frame
/// (an iterator yields once per frame), and exits 0 with "SMOKE PASS" or 1 with "SMOKE FAIL &lt;scenario&gt;: &lt;reason&gt;".
/// Its _Process runs before every other node, so clock changes and pushed input land before the session pumps.
/// </summary>
public partial class SmokeTest : Node
{
    private const int MaxFrames = 40_000;
    private const long FrameStepUs = 200_000;
    private readonly ManualSessionClock _clock = new();
    private IEnumerator<bool>? _script;
    private Main _main = null!;
    private string _scenario = "setup";
    private int _frames;

    private SceneRouter Router => _main.Router;

    public override void _Ready()
    {
        ProcessPriority = -100;
        _main = GD.Load<PackedScene>("res://app/main.tscn").Instantiate<Main>();
        _main.ClockOverride = _clock;
        _main.EntropyOverride = new FixedSessionEntropy();
        AddChild(_main);
        _script = Script().GetEnumerator();
    }

    public override void _Process(double delta)
    {
        if (_script is null)
        {
            return;
        }

        try
        {
            if (++_frames > MaxFrames)
            {
                throw new SmokeFailure("watchdog: frame limit reached");
            }

            if (!_script.MoveNext())
            {
                _script = null;
                GD.Print("SMOKE PASS");
                GetTree().Quit(0);
            }
        }
        catch (Exception ex)
        {
            _script = null;
            GD.PrintErr($"SMOKE FAIL {_scenario}: {(ex is SmokeFailure ? ex.Message : ex.ToString())}");
            GetTree().Quit(1);
        }
    }

    private IEnumerable<bool> Script()
    {
        foreach (bool step in Scenarios())
        {
            yield return step;
        }
    }

    private IEnumerable<bool> Scenarios()
    {
        // S1 + S3: static round from the menu; the Start click is not a shot; a centre click hits; results match the session.
        _scenario = "S1";
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        MainMenu menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running"))
        {
            yield return s;
        }

        _scenario = "S3";
        Check(practice.Router.Submitted == 0 && practice.ResolvedShots == 0, $"the Start click produced a shot ({practice.Router.Submitted})");

        _scenario = "S1";
        VisibleTargetDto target = practice.LastSnapshot!.Targets.Single();
        Click(new Vector2(target.Cx / ArenaLayout.SubunitsPerUnit, target.Cy / ArenaLayout.SubunitsPerUnit));
        yield return true;
        Check(practice.LastOutcome?.Status == ShotStatuses.Hit, $"centre click was {practice.LastOutcome?.Status ?? "unresolved"}");
        Check(practice.Hud.ScoreText == "Score 100", $"HUD shows '{practice.Hud.ScoreText}'");
        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results"))
        {
            yield return s;
        }

        ResultsScreen results = Screen<ResultsScreen>();
        CompletedRound round = _main.Services.LastRound!;
        Check(results.Model.Result == round.Result, "results screen differs from the session result");
        Check(results.Model.Result.Terminal == SessionStates.Completed && results.Model.Result.Score == 100, "unexpected static result");
        Check(round.SelfCheck.Passed, "replay self-check failed");

        // S2: moving round completes.
        _scenario = "S2";
        Click(Ui.Centre(results.MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.MovingButton));
        Click(Ui.Centre(menu.StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "moving results"))
        {
            yield return s;
        }

        Check(_main.Services.LastRound!.Rules.Mode == Simulation.TargetMode.Moving, "second round was not moving");
        Check(Screen<ResultsScreen>().Model.Result.Terminal == SessionStates.Completed, "moving round did not complete");
        long previousRound = Screen<ResultsScreen>().Model.Result.RoundId;

        // S4: three restarts while running; distinct rounds, one result each, one target node, no orphans afterwards.
        _scenario = "S4";
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        double orphansBefore = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        int endedBefore = _main.Services.RoundsEnded;
        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        practice = Screen<PracticeScreen>();
        var roundIds = new HashSet<long>();
        for (int i = 0; i < 3; i++)
        {
            foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running before restart"))
            {
                yield return s;
            }

            roundIds.Add(practice.RoundId);
            Key(Godot.Key.R);
            yield return true;
        }

        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running after restarts"))
        {
            yield return s;
        }

        roundIds.Add(practice.RoundId);
        Check(roundIds.Count == 4, $"expected 4 distinct rounds, saw {roundIds.Count}");
        Check(_main.Services.RoundsEnded - endedBefore == 3, $"expected 3 restart results, saw {_main.Services.RoundsEnded - endedBefore}");
        int targetViews = CountDescendants<TargetView>(practice);
        Check(targetViews == 1, $"expected one target view, found {targetViews}");

        // S5: a stale callback from an earlier round is ignored by the screen.
        _scenario = "S5";
        int resolved = practice.ResolvedShots;
        practice.Session.SubmitShot(new ShotRequest { RoundId = previousRound, Sequence = 0, CallbackTimestampUs = _clock.NowMicroseconds, X = 1000, Y = 30_000, LastSnapshotId = 0 });
        yield return true;
        Check(practice.ResolvedShots == resolved, "a stale outcome reached the screen");

        _scenario = "S4";
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        yield return true;
        double orphansAfter = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        Check(orphansAfter <= orphansBefore, $"orphan nodes grew from {orphansBefore} to {orphansAfter}");
    }

    private T Screen<T>()
        where T : Node =>
        Router.Current as T ?? throw new SmokeFailure($"expected {typeof(T).Name}, current is {Router.Current?.GetType().Name ?? "none"}");

    private IEnumerable<bool> WaitFor<T>()
        where T : Node
    {
        for (int i = 0; i < 10 && Router?.Current is not T; i++)
        {
            yield return true;
        }

        _ = Screen<T>();
    }

    private IEnumerable<bool> AdvanceUntil(Func<bool> condition, string what)
    {
        for (int i = 0; !condition(); i++)
        {
            if (i > 2_000)
            {
                throw new SmokeFailure($"timed out waiting for {what}");
            }

            _clock.Advance(FrameStepUs);
            yield return true;
        }
    }

    private void Click(Vector2 viewportPosition)
    {
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = viewportPosition, GlobalPosition = viewportPosition }, true);
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = viewportPosition, GlobalPosition = viewportPosition }, true);
    }

    private void Key(Key key)
    {
        GetViewport().PushInput(new InputEventKey { PhysicalKeycode = key, Pressed = true }, true);
        GetViewport().PushInput(new InputEventKey { PhysicalKeycode = key, Pressed = false }, true);
    }

    private static int CountDescendants<T>(Node node)
        where T : Node
    {
        int count = 0;
        foreach (Node child in node.GetChildren())
        {
            count += (child is T ? 1 : 0) + CountDescendants<T>(child);
        }

        return count;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new SmokeFailure(message);
        }
    }

    private sealed class SmokeFailure(string message) : Exception(message);
}
```
`client/diagnostics/smoke_test.tscn`:
```ini
[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://diagnostics/SmokeTest.cs" id="1"]

[node name="SmokeTest" type="Node"]
script = ExtResource("1")
```

- [ ] **Step 3: Keep the harness out of releases** — `client/PrecisionArena.Client.csproj` becomes:
`client/PrecisionArena.Client.csproj`:
```xml
<Project Sdk="Godot.NET.Sdk/4.7.2">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <EnableDynamicLoading>true</EnableDynamicLoading>
    <Nullable>enable</Nullable>
    <RootNamespace>PrecisionArena.Client</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../shared/Simulation/PrecisionArena.Simulation.csproj" />
    <ProjectReference Include="../shared/Protocol/PrecisionArena.Protocol.csproj" />
    <ProjectReference Include="../shared/ClientCore/PrecisionArena.ClientCore.csproj" />
  </ItemGroup>
  <!-- The development smoke harness never ships: excluded from release compilation here and from the pack by export_presets.cfg. -->
  <ItemGroup Condition="'$(Configuration)' == 'ExportRelease'">
    <Compile Remove="diagnostics/**" />
  </ItemGroup>
</Project>
```
In `client/export_presets.cfg`, set `exclude_filter="diagnostics/*"`.

- [ ] **Step 4: The runner**
`tools/smoke.ps1`:
```powershell
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'artifacts/logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$client = Join-Path $root 'client'

$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot -or -not (Test-Path -LiteralPath $godot -PathType Leaf)) {
    [Console]::Error.WriteLine('Set PRECISION_ARENA_GODOT to the Godot 4.7.2 .NET console executable.')
    exit 2
}

dotnet build (Join-Path $client 'PrecisionArena.Client.csproj') --configuration Debug 2>&1 | Tee-Object -FilePath (Join-Path $logs 'smoke-build.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("client build failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

& $godot --headless --path $client --import 2>&1 | Tee-Object -FilePath (Join-Path $logs 'smoke-import.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("import failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

# The harness has its own frame watchdog, so the run always ends.
$log = Join-Path $logs 'smoke.log'
& $godot --headless --path $client res://diagnostics/smoke_test.tscn 2>&1 | Tee-Object -FilePath $log
$code = $LASTEXITCODE
$text = Get-Content -LiteralPath $log -Raw
if ($code -ne 0 -or $text -notmatch 'SMOKE PASS') {
    [Console]::Error.WriteLine("smoke failed (exit $code)")
    exit 1
}
```

- [ ] **Step 5: Run** — `pwsh tools/smoke.ps1; "exit=$LASTEXITCODE"` → the log ends with `SMOKE PASS`, `exit=0`, and `artifacts/logs/smoke.log` has no `ERROR` lines. A failure prints `SMOKE FAIL <scenario>: <reason>`.
- [ ] **Step 6: Release build compiles the harness out** — `dotnet build client/PrecisionArena.Client.sln -c Release` → `Build succeeded.`, 0 warnings. Commit the harness's `*.cs.uid` sidecars.
- [ ] **Step 7: Commit** — `test: add headless smoke harness and tools/smoke.ps1`

### Task 7: Final verification (Branch 1)

**Files:** none (fix any failure in the task that owns the file)

- [ ] **Step 1:** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → Simulation `Passed: 295, Skipped: 1`, Protocol `Passed: 69`, ClientCore `Passed: 93`, ClientCore line coverage ≈ 94.6%, `exit=0`.
- [ ] **Step 2:** `dotnet build PrecisionArena.sln -warnaserror` → `0 Warning(s)`, `0 Error(s)`.
- [ ] **Step 3:** `& $env:PRECISION_ARENA_GODOT --headless --path client -- --m0-smoke; "exit=$LASTEXITCODE"` → `exit=0`.
- [ ] **Step 4:** `pwsh tools/smoke.ps1; "exit=$LASTEXITCODE"` → `SMOKE PASS`, `exit=0`.
- [ ] **Step 5:** `git diff main -- shared/Simulation shared/Protocol tests/fixtures` → empty. `git status --short` → clean.
- [ ] **Step 6 (optional, not a gate):** `& $env:PRECISION_ARENA_GODOT --headless --path client --export-debug "Windows Desktop" ../artifacts/windows-x64-debug/PrecisionArena.exe` → exit 0, and `artifacts/windows-x64-debug/data_PrecisionArena.Client_windows_x86_64/` contains `PrecisionArena.ClientCore.dll`. Then `dotnet restore PrecisionArena.sln --locked-mode` → exit 0.

### Branch 1 done when
- [ ] Tasks 1–7 are checked, each task is its own conventional commit on `feature/m4-practice-loop`
- [ ] Both modes play from menu to results; views take DTOs only (source scan); the adapter is covered by fake-clock tests, including scheduling independence; S3 and S5 show that UI clicks and stale callbacks don't reach gameplay
- [ ] The PR states the local `tools/smoke.ps1` result, and Windows CI is green

## Branch 2 — feature/m5-persistence-hardening

**Base:** `main` after Branch 1 merges.
**Delivers:** spec "M5": `PracticeSettings`, practice history with personal bests, the strict history format, `HistoryStore` recovery, opt-in replays, the recorder, settings and history screens, focus and display handling, F11 rules, smoke S6–S9 and the manual checklist.

### Task 1: Settings, history, storage and recorder (ClientCore, TDD)

**Files:** Create `tests/ClientCore.Tests/PersistenceSupport.cs`, `tests/ClientCore.Tests/SettingsAndHistoryTests.cs`, `tests/ClientCore.Tests/HistoryStoreTests.cs`, `shared/ClientCore/Settings/PracticeSettings.cs`, `shared/ClientCore/Persistence/PracticeHistory.cs`, `shared/ClientCore/Persistence/HistoryJson.cs`, `shared/ClientCore/Persistence/FileStore.cs`, `shared/ClientCore/Persistence/HistoryStore.cs`, `shared/ClientCore/Persistence/PracticeRecorder.cs` · Modify `tests/ClientCore.Tests/TestSupport.cs`, `shared/ClientCore/Session/HudStats.cs`

Rules covered: spec "Persistence (M5)": format, whole-file validation, the five load cases, the first save after corruption using `Move` (so `.bak` survives), save failures, eviction, bests, and replays. `MemoryFileStore` injects faults by (operation, path). One test runs `PhysicalFileStore` against a real temp directory to exercise `File.Replace`.

- [ ] **Step 1: Replace the test support** (adds `SequenceEntropy(firstId)` and `Driver.Play`, which produces real `CompletedRound`s)
`tests/ClientCore.Tests/TestSupport.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore.Tests;

internal sealed class FakeClock : ISessionClock
{
    public long NowMicroseconds { get; set; }
}

internal sealed class ThrowingClock : ISessionClock
{
    public long Value { get; set; }

    public bool Throw { get; set; }

    public long NowMicroseconds => Throw ? throw new InvalidOperationException("clock failure") : Value;
}

/// <summary>Round IDs 100, 101, … (or from <c>firstId</c>); seeds 0, 1, ….</summary>
internal sealed class SequenceEntropy(long firstId = 100) : ISessionEntropy
{
    private long _nextId = firstId;
    private ulong _nextSeed;

    public long NextRoundId() => _nextId++;

    public ulong NextSeed() => _nextSeed++;
}

/// <summary>Records every event in order as (kind, payload).</summary>
internal sealed class EventLog
{
    public EventLog(ISessionClient session)
    {
        session.StateChanged += s => All.Add(("state", s));
        session.ShotResolved += o => All.Add(("shot", o));
        session.Completed += r => All.Add(("completed", r));
        session.Failed += e => All.Add(("failed", e));
    }

    public List<(string Kind, object Payload)> All { get; } = new();

    public IEnumerable<SessionSnapshot> Snapshots => All.Where(e => e.Kind == "state").Select(e => (SessionSnapshot)e.Payload);

    public IEnumerable<ShotOutcomeDto> Shots => All.Where(e => e.Kind == "shot").Select(e => (ShotOutcomeDto)e.Payload);

    public IEnumerable<SessionResultDto> Results => All.Where(e => e.Kind == "completed").Select(e => (SessionResultDto)e.Payload);

    public IEnumerable<SessionError> Errors => All.Where(e => e.Kind == "failed").Select(e => (SessionError)e.Payload);

    public SessionSnapshot LastSnapshot => Snapshots.Last();

    public void Clear() => All.Clear();
}

/// <summary>Drives a session with a fake clock. Start at clock 0 makes the epoch 3 s.</summary>
internal sealed class Driver
{
    public const long Epoch = 3_000_000;
    public const int TickRate = 120;

    public Driver(SessionLimits? limits = null, long firstRoundId = 100)
    {
        Session = new LocalPracticeSession(Clock, new SequenceEntropy(firstRoundId), limits);
        Log = new EventLog(Session);
    }

    /// <summary>Plays one round with <paramref name="hits"/> centre clicks and <paramref name="misses"/> far clicks, then completes or stops it.</summary>
    public static CompletedRound Play(long roundId, PracticeMode mode = PracticeMode.Static, int hits = 1, int misses = 0, StopReason? stop = null, int radius = 32, int lifetimeTicks = 120)
    {
        var d = new Driver(firstRoundId: roundId);
        d.Session.Start(PracticeRequests.For(mode, radius, lifetimeTicks));
        d.Session.Pump();
        d.PumpAt(TimestampFor(0));
        d.Shots.Reset(d.Session.RoundId);
        int tick = 0;
        for (int i = 0; i < hits + misses; i++)
        {
            d.RunTo(tick += 10);
            VisibleTargetDto target = d.ActiveTarget;
            if (i < hits)
            {
                d.Click(tick, target.Cx, target.Cy);
            }
            else
            {
                d.Click(tick, target.Cx > 245_760 ? 2_560 : 488_960, target.Cy);
            }

            d.PumpAt(TimestampFor(tick));
        }

        if (stop is { } reason)
        {
            d.Session.Stop(reason);
        }
        else
        {
            d.RunTo(7_200, stepTicks: 30);
        }

        return d.Session.LastRound!;
    }

    public FakeClock Clock { get; } = new();

    public LocalPracticeSession Session { get; }

    public EventLog Log { get; }

    public ShotRequestFactory Shots { get; } = new();

    /// <summary>Smallest timestamp that maps to <paramref name="tick"/>: epoch + ceil(tick × 1e6 / 120).</summary>
    public static long TimestampFor(int tick) => Epoch + ((tick * 1_000_000L) + TickRate - 1) / TickRate;

    public void Start(PracticeMode mode = PracticeMode.Static)
    {
        Session.Start(PracticeRequests.For(mode));
        Session.Pump();
    }

    /// <summary>Starts, then pumps at the epoch so the round is Running at tick 0.</summary>
    public void StartRunning(PracticeMode mode = PracticeMode.Static)
    {
        Start(mode);
        PumpAt(TimestampFor(0));
        Shots.Reset(Session.RoundId);
    }

    public void PumpAt(long nowUs)
    {
        Clock.NowMicroseconds = nowUs;
        Session.Pump();
    }

    /// <summary>Pumps every <paramref name="stepTicks"/> ticks up to <paramref name="tick"/>, staying inside the backlog limit.</summary>
    public void RunTo(int tick, int stepTicks = 10)
    {
        int current = Session.Phase == SessionPhase.Running ? Log.LastSnapshot.Tick : 0;
        while (current < tick && Session.Phase == SessionPhase.Running)
        {
            current = Math.Min(tick, current + stepTicks);
            PumpAt(TimestampFor(current));
        }
    }

    /// <summary>Submits a click stamped at <paramref name="tick"/> (it resolves on the next pump at or after that time).</summary>
    public ShotRequest Click(int tick, int x, int y)
    {
        ShotRequest request = Shots.Next(TimestampFor(tick), x, y, Log.Snapshots.LastOrDefault()?.SnapshotId ?? 0);
        Session.SubmitShot(request);
        return request;
    }

    public VisibleTargetDto ActiveTarget => Log.LastSnapshot.Targets.Single();
}
```
`tests/ClientCore.Tests/PersistenceSupport.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore.Tests;

/// <summary>In-memory <see cref="IFileStore"/> with fault injection: <see cref="Fault"/> gets (operation, path) and may return an exception to throw.</summary>
internal sealed class MemoryFileStore : IFileStore
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public List<string> Operations { get; } = new();

    public Func<string, string, Exception?>? Fault { get; set; }

    public bool Exists(string path) => Files.ContainsKey(path);

    public long Length(string path) => Files[path].Length;

    public byte[] ReadAllBytes(string path)
    {
        Hit("read", path);
        return Files[path].ToArray();
    }

    public void WriteFlushed(string path, byte[] bytes)
    {
        Hit("write", path);
        Files[path] = bytes.ToArray();
    }

    public void Replace(string source, string destination, string backup)
    {
        Hit("replace", destination);
        if (!Files.ContainsKey(destination))
        {
            throw new FileNotFoundException(destination);
        }

        Files[backup] = Files[destination];
        Files[destination] = Files[source];
        Files.Remove(source);
    }

    public void Move(string source, string destination, bool overwrite)
    {
        Hit("move", destination);
        if (!overwrite && Files.ContainsKey(destination))
        {
            throw new IOException("exists");
        }

        Files[destination] = Files[source];
        Files.Remove(source);
    }

    public void Copy(string source, string destination)
    {
        Hit("copy", destination);
        Files[destination] = Files[source].ToArray();
    }

    public void Delete(string path)
    {
        Hit("delete", path);
        Files.Remove(path);
    }

    public IReadOnlyList<string> List(string directory, string pattern) =>
        Files.Keys
            .Where(k => Path.GetDirectoryName(k) == directory && FileSystemName.MatchesSimpleExpression(pattern, Path.GetFileName(k)))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

    public void CreateDirectory(string path) => Hit("mkdir", path);

    private void Hit(string operation, string path)
    {
        Operations.Add($"{operation} {Path.GetFileName(path)}");
        if (Fault?.Invoke(operation, path) is { } exception)
        {
            throw exception;
        }
    }
}

internal static class Summaries
{
    public static readonly string StaticHash = RulesetHash.Compute(Ruleset.StaticClickV1);
    public static readonly string MovingHash = RulesetHash.Compute(Ruleset.MovingClickV1);

    /// <summary>A valid summary; <paramref name="hits"/> sets score, accuracy and acquisition consistently.</summary>
    public static PracticeSummary Make(long roundId, int hits = 1, int misses = 0, string terminal = "completed", string mode = "static", string? hash = null) => new(
        roundId,
        new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero).AddMinutes(roundId).UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        "LocalPractice",
        terminal,
        terminal == "completed" ? null : "menu",
        null,
        mode == "moving" ? "moving_click_v1" : "static_click_v1",
        mode,
        hash ?? (mode == "moving" ? MovingHash : StaticHash),
        1,
        1,
        "mouse",
        32,
        120,
        hits,
        misses,
        3,
        0,
        hits * 100,
        hits + misses == 0 ? 0 : hits * 10_000 / (hits + misses),
        hits == 0 ? null : 10,
        hits == 0 ? null : 10_000L);
}
```

- [ ] **Step 2: Write the failing tests**
`tests/ClientCore.Tests/SettingsAndHistoryTests.cs`:
```csharp
using System;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class SettingsTests
{
    [Fact]
    public void Defaults_are_valid_and_use_the_presets()
    {
        (PracticeSettings settings, var reset) = PracticeSettings.Defaults.Normalize();

        Assert.Same(PracticeSettings.Defaults, settings);
        Assert.Empty(reset);
        Assert.False(settings.IsCustom);
        Assert.Equal("moving_click_v1", settings.ToStartRequest(PracticeMode.Moving).RulesetId);
    }

    [Fact]
    public void Out_of_range_fields_are_reset_and_named()
    {
        var raw = new PracticeSettings((PracticeMode)7, 70, 30, true, 101, true);

        (PracticeSettings settings, var reset) = raw.Normalize();

        Assert.Equal(PracticeSettings.Defaults with { Fullscreen = true, SaveReplays = true }, settings);
        Assert.Equal(new[] { "DefaultMode", "TargetRadius", "LifetimeTicks", "MasterVolumePercent" }, reset);
    }

    [Fact]
    public void A_custom_radius_or_lifetime_starts_custom_practice()
    {
        PracticeSettings settings = PracticeSettings.Defaults with { LifetimeTicks = 180 };

        Assert.True(settings.IsCustom);
        Assert.Equal("custom_practice", settings.ToStartRequest(PracticeMode.Static).RulesetId);
        Assert.Equal(180, settings.ToStartRequest(PracticeMode.Static).CustomRules!.LifetimeTicks);
    }
}

public class HistoryTests
{
    [Fact]
    public void A_summary_copies_the_round_and_is_valid()
    {
        CompletedRound round = Driver.Play(500, PracticeMode.Moving, hits: 2, misses: 1, radius: 40, lifetimeTicks: 180);

        PracticeSummary s = PracticeSummary.From(round, new DateTimeOffset(2026, 11, 17, 18, 30, 0, TimeSpan.FromHours(-5)));

        Assert.Equal((500L, "2026-11-17T23:30:00.0000000Z", "completed", "custom_practice", "moving"), (s.RoundId, s.RecordedAtUtc, s.Terminal, s.RulesetId, s.Mode));
        Assert.Equal((40, 180, 2, 1, 200), (s.TargetRadius, s.LifetimeTicks, s.Hits, s.Misses, s.Score));
        Assert.Equal(round.Result.RulesHash, s.RulesHash);
        Assert.Null(HistoryJson.Validate(new[] { s }));
    }

    [Fact]
    public void Add_deduplicates_by_round_id()
    {
        var history = new PracticeHistory();

        Assert.True(history.Add(Summaries.Make(1)));
        Assert.False(history.Add(Summaries.Make(1, hits: 9)));
        Assert.Single(history.Entries);
    }

    [Fact]
    public void Best_is_higher_score_then_fewer_misses_then_earlier()
    {
        var history = new PracticeHistory(new[]
        {
            Summaries.Make(1, hits: 5, misses: 3),
            Summaries.Make(2, hits: 6, misses: 9),
            Summaries.Make(3, hits: 6, misses: 2),
            Summaries.Make(4, hits: 6, misses: 2),
            Summaries.Make(5, hits: 9, terminal: "aborted"),
        });

        Assert.Equal(3L, history.BestFor(new BestKey("static", Summaries.StaticHash, "mouse"))!.RoundId);
    }

    [Fact]
    public void Bests_are_separate_per_mode_and_rules_hash()
    {
        string customHash = RulesetHash.Compute(Ruleset.StaticClickV1 with { TargetRadius = 40 });
        var history = new PracticeHistory(new[]
        {
            Summaries.Make(1, hits: 3),
            Summaries.Make(2, hits: 9, mode: "moving"),
            Summaries.Make(3, hits: 7, hash: customHash),
            Summaries.Make(4, hits: 1, terminal: "aborted", mode: "moving", hash: customHash),
        });

        Assert.Equal(new long[] { 1, 2, 3 }, history.Bests().Select(b => b.RoundId));
        Assert.Null(history.BestFor(new BestKey("moving", customHash, "mouse")));
    }

    [Fact]
    public void Eviction_drops_the_oldest_non_best_entry()
    {
        var history = new PracticeHistory();
        history.Add(Summaries.Make(0, hits: 50));
        for (int i = 1; i < PracticeHistory.MaxEntries; i++)
        {
            history.Add(Summaries.Make(i, hits: 1));
        }

        history.Add(Summaries.Make(PracticeHistory.MaxEntries, hits: 1));

        Assert.Equal(PracticeHistory.MaxEntries, history.Entries.Count);
        Assert.Equal(new long[] { 0, 2 }, history.Entries.Take(2).Select(e => e.RoundId));
    }

    [Fact]
    public void Eviction_drops_the_oldest_when_every_entry_is_a_best()
    {
        var history = new PracticeHistory();
        for (int i = 0; i <= PracticeHistory.MaxEntries; i++)
        {
            history.Add(Summaries.Make(i, hits: 1, hash: i.ToString("x64", System.Globalization.CultureInfo.InvariantCulture)));
        }

        Assert.Equal(1L, history.Entries[0].RoundId);
    }

    [Fact]
    public void Record_lines_describe_saving_and_bests()
    {
        PracticeSummary summary = Summaries.Make(9, hits: 4);
        PracticeSummary previous = Summaries.Make(3, hits: 2);

        Assert.Equal("Not recorded", DisplayFormat.RecordLine(null));
        Assert.Equal("Saved  ·  New personal best", DisplayFormat.RecordLine(new RecordOutcome(true, null, true, null, summary)));
        Assert.Equal("Saved  ·  New personal best (previous 200)", DisplayFormat.RecordLine(new RecordOutcome(true, null, true, previous, summary)));
        Assert.Equal("Personal best 200  ·  Not saved: disk full", DisplayFormat.RecordLine(new RecordOutcome(false, "Not saved: disk full", false, previous, summary)));
    }

    [Fact]
    public void History_lines_and_configuration_labels_are_readable()
    {
        PracticeSummary custom = Summaries.Make(1, hits: 2, misses: 1, mode: "moving") with { RulesetId = "custom_practice", TargetRadius = 40, LifetimeTicks = 180 };
        PracticeSummary aborted = Summaries.Make(2, hits: 0, terminal: "aborted") with { AbortReason = "failure", AbortDetail = "displayChanged" };

        Assert.Equal("Moving · r=40, 1.50 s", DisplayFormat.Configuration(custom));
        Assert.Equal("2026-11-17 12:01  Moving · r=40, 1.50 s  completed  Score 200  66.66%  2/1", DisplayFormat.HistoryLine(custom, TimeZoneInfo.Utc));
        Assert.Equal("2026-11-17 12:02  Static  aborted: the window changed size  Score 0  0.00%  0/0", DisplayFormat.HistoryLine(aborted, TimeZoneInfo.Utc));
    }
}
```
`tests/ClientCore.Tests/HistoryStoreTests.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class HistoryJsonTests
{
    public static IEnumerable<object[]> InvalidSummaries() => new (string, Func<PracticeSummary, PracticeSummary>)[]
    {
        ("negative roundId", s => s with { RoundId = -1 }),
        ("bad timestamp", s => s with { RecordedAtUtc = "yesterday" }),
        ("origin", s => s with { Origin = "Ranked" }),
        ("terminal", s => s with { Terminal = "running" }),
        ("abort on completed", s => s with { AbortReason = "menu" }),
        ("unknown abort", s => s with { Terminal = "aborted", AbortReason = "rageQuit" }),
        ("ruleset id", s => s with { RulesetId = "ranked_v1" }),
        ("mode", s => s with { Mode = "tracking" }),
        ("hash", s => s with { RulesHash = s.RulesHash.ToUpperInvariant() }),
        ("ruleset version", s => s with { RulesetVersion = 2 }),
        ("simulation version", s => s with { SimulationVersion = 0 }),
        ("input category", s => s with { InputCategory = string.Empty }),
        ("radius", s => s with { TargetRadius = 15 }),
        ("lifetime", s => s with { LifetimeTicks = 361 }),
        ("count", s => s with { Expired = -1 }),
        ("score", s => s with { Score = 999 }),
        ("accuracy", s => s with { AccuracyBasisPoints = 10_001 }),
        ("acquisition", s => s with { MedianAcquisitionTicks = null }),
        ("negative acquisition", s => s with { MeanAcquisitionTicksX1000 = -1 }),
        ("long string", s => s with { AbortDetail = new string('x', 65) }),
    }.Select(c => new object[] { c.Item1, c.Item2 });

    [Fact]
    public void Serialize_then_parse_round_trips()
    {
        var summaries = new[] { Summaries.Make(1, hits: 3, misses: 1), Summaries.Make(2, hits: 0, terminal: "aborted", mode: "moving") };

        HistoryParse parsed = HistoryJson.Parse(HistoryJson.Serialize(summaries));

        Assert.Equal(HistoryParseKind.Valid, parsed.Kind);
        Assert.Equal(summaries, parsed.Summaries);
    }

    [Fact]
    public void A_newer_schema_is_recognised_without_reading_its_shape() =>
        Assert.Equal(HistoryParseKind.NewerSchema, HistoryJson.Parse(Encoding.UTF8.GetBytes("""{"schemaVersion": 2, "future": [1, 2]}""")).Kind);

    [Theory]
    [InlineData("""{"schemaVersion": 1, "summaries": [""")]
    [InlineData("""{"schemaVersion": 1, "summaries": [], "extra": 1}""")]
    [InlineData("""{"schemaVersion": 1}""")]
    [InlineData("""{"schemaVersion": 0, "summaries": []}""")]
    [InlineData("""{"schemaVersion": "1", "summaries": []}""")]
    [InlineData("""{"schemaVersion": 1, "summaries": [null]}""")]
    [InlineData("null")]
    public void Malformed_documents_are_invalid(string json) =>
        Assert.Equal(HistoryParseKind.Invalid, HistoryJson.Parse(Encoding.UTF8.GetBytes(json)).Kind);

    [Fact]
    public void Oversized_files_are_invalid_before_parsing() =>
        Assert.Equal(HistoryParseKind.Invalid, HistoryJson.Parse(new byte[HistoryJson.MaxBytes + 1]).Kind);

    [Theory]
    [MemberData(nameof(InvalidSummaries))]
    public void Each_field_rule_invalidates_the_file(string rule, Func<PracticeSummary, PracticeSummary> change)
    {
        byte[] json = HistoryJson.Serialize(new[] { Summaries.Make(1, hits: 2), change(Summaries.Make(2, hits: 2)) });

        HistoryParse parsed = HistoryJson.Parse(json);

        Assert.True(parsed.Kind == HistoryParseKind.Invalid, rule);
        Assert.StartsWith("summaries[1]", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_ids_and_too_many_entries_are_invalid()
    {
        Assert.Contains("duplicate", HistoryJson.Validate(new[] { Summaries.Make(1), Summaries.Make(1) }), StringComparison.Ordinal);
        Assert.Contains("limit", HistoryJson.Validate(Enumerable.Range(0, 501).Select(i => Summaries.Make(i)).ToList()), StringComparison.Ordinal);
    }
}

public class HistoryStoreTests
{
    private const string Dir = "data";
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 20, 0, 0, TimeSpan.Zero);
    private readonly MemoryFileStore _files = new();

    private string Main => Path.Combine(Dir, HistoryStore.FileName);

    [Fact]
    public void A_fresh_install_loads_empty_then_saves_main_and_later_a_backup()
    {
        HistoryStore store = Store();
        HistoryLoadResult loaded = store.Load();
        Assert.Equal((HistoryLoadStatus.Missing, 0, (string?)null), (loaded.Status, loaded.History.Entries.Count, loaded.Message));

        loaded.History.Add(Summaries.Make(1));
        Assert.True(store.Save(loaded.History).Saved);
        Assert.False(_files.Exists(store.BackupPath));
        loaded.History.Add(Summaries.Make(2));
        Assert.True(store.Save(loaded.History).Saved);

        Assert.Single(HistoryJson.Parse(_files.Files[store.BackupPath]).Summaries);
        Assert.Equal(2, HistoryJson.Parse(_files.Files[Main]).Summaries.Count);
        Assert.False(_files.Exists(store.TempPath));
    }

    [Fact]
    public void A_valid_file_loads()
    {
        Put(Main, Summaries.Make(1), Summaries.Make(2));

        HistoryLoadResult loaded = Store().Load();

        Assert.Equal((HistoryLoadStatus.Loaded, 2), (loaded.Status, loaded.History.Entries.Count));
    }

    [Fact]
    public void A_corrupt_file_is_kept_the_backup_restored_and_the_first_save_spares_the_backup()
    {
        byte[] garbage = Encoding.UTF8.GetBytes("{ not json");
        _files.Files[Main] = garbage;
        Put(Main + ".bak", Summaries.Make(1));
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();

        Assert.Equal((HistoryLoadStatus.RecoveredFromBackup, 1L), (loaded.Status, loaded.History.Entries.Single().RoundId));
        Assert.Contains("restored", loaded.Message, StringComparison.Ordinal);
        Assert.Equal(garbage, _files.Files[Main + ".corrupt-20261117T200000000Z"]);

        loaded.History.Add(Summaries.Make(2));
        Assert.True(store.Save(loaded.History).Saved);
        Assert.Single(HistoryJson.Parse(_files.Files[store.BackupPath]).Summaries);
        loaded.History.Add(Summaries.Make(3));
        Assert.True(store.Save(loaded.History).Saved);
        Assert.Equal(2, HistoryJson.Parse(_files.Files[store.BackupPath]).Summaries.Count);
    }

    [Fact]
    public void A_corrupt_file_without_a_good_backup_starts_a_new_history()
    {
        _files.Files[Main] = Encoding.UTF8.GetBytes("[]");
        _files.Files[Main + ".bak"] = Encoding.UTF8.GetBytes("also bad");
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();

        Assert.Equal((HistoryLoadStatus.Corrupt, 0), (loaded.Status, loaded.History.Entries.Count));
        Assert.True(store.WritesEnabled);
        Assert.Single(_files.List(Dir, HistoryStore.FileName + ".corrupt-*"));
    }

    [Fact]
    public void A_missing_main_with_a_good_backup_is_recovered()
    {
        Put(Main + ".bak", Summaries.Make(4));
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();
        Assert.True(store.Save(loaded.History).Saved);

        Assert.Equal(HistoryLoadStatus.RecoveredFromBackup, loaded.Status);
        Assert.Contains("move practice_history_v1.json", _files.Operations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_newer_schema_disables_writes_and_touches_nothing(bool inBackup)
    {
        byte[] newer = Encoding.UTF8.GetBytes("""{"schemaVersion": 3}""");
        _files.Files[inBackup ? Main + ".bak" : Main] = newer;
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();
        SaveResult saved = store.Save(new PracticeHistory(new[] { Summaries.Make(1) }));

        Assert.Equal(HistoryLoadStatus.NewerSchema, loaded.Status);
        Assert.False(saved.Saved);
        Assert.Single(_files.Files);
        Assert.Equal(newer, _files.Files.Values.Single());
    }

    [Fact]
    public void Only_the_newest_three_corrupt_copies_are_kept()
    {
        var times = new Queue<DateTimeOffset>(Enumerable.Range(0, 5).Select(i => Now.AddSeconds(i)));
        for (int i = 0; i < 5; i++)
        {
            _files.Files[Main] = Encoding.UTF8.GetBytes("bad " + i);
            new HistoryStore(_files, Dir, times.Dequeue).Load();
        }

        IReadOnlyList<string> copies = _files.List(Dir, HistoryStore.FileName + ".corrupt-*");
        Assert.Equal(3, copies.Count);
        Assert.EndsWith("20261117T200002000Z", copies[0], StringComparison.Ordinal);
    }

    [Fact]
    public void If_a_corrupt_file_cannot_be_copied_aside_writes_are_disabled()
    {
        _files.Files[Main] = Encoding.UTF8.GetBytes("bad");
        _files.Fault = (op, _) => op == "copy" ? new IOException("disk full") : null;
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();

        Assert.Equal(HistoryLoadStatus.Corrupt, loaded.Status);
        Assert.False(store.WritesEnabled);
        Assert.False(store.Save(loaded.History).Saved);
        Assert.Equal(Encoding.UTF8.GetBytes("bad"), _files.Files[Main]);
    }

    [Fact]
    public void A_read_failure_disables_writes()
    {
        Put(Main, Summaries.Make(1));
        _files.Fault = (op, _) => op == "read" ? new UnauthorizedAccessException("denied") : null;
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();

        Assert.Equal(HistoryLoadStatus.Corrupt, loaded.Status);
        Assert.Contains("denied", loaded.Message, StringComparison.Ordinal);
        Assert.False(store.WritesEnabled);
    }

    [Theory]
    [InlineData("write")]
    [InlineData("replace")]
    [InlineData("mkdir")]
    public void Save_failures_are_reported_not_thrown_and_leave_no_temp_file(string failing)
    {
        Put(Main, Summaries.Make(1));
        HistoryStore store = Store();
        HistoryLoadResult loaded = store.Load();
        _files.Fault = (op, _) => op == failing ? (failing == "write" ? new UnauthorizedAccessException("read-only") : new IOException("disk full")) : null;

        SaveResult saved = store.Save(loaded.History);

        Assert.False(saved.Saved);
        Assert.False(_files.Exists(store.TempPath));
        Assert.True(store.WritesEnabled);
    }

    [Fact]
    public void An_oversized_main_file_is_treated_as_corrupt()
    {
        _files.Files[Main] = new byte[HistoryJson.MaxBytes + 1];

        Assert.Equal(HistoryLoadStatus.Corrupt, Store().Load().Status);
    }

    [Fact]
    public void The_physical_store_replaces_atomically_and_recovers_on_disk()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pa-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = new PhysicalFileStore();
            var store = new HistoryStore(files, dir, () => Now);
            HistoryLoadResult first = store.Load();
            first.History.Add(Summaries.Make(1));
            Assert.True(store.Save(first.History).Saved);
            first.History.Add(Summaries.Make(2));
            Assert.True(store.Save(first.History).Saved);
            File.WriteAllText(store.MainPath, "corrupted on disk");

            HistoryLoadResult second = new HistoryStore(files, dir, () => Now).Load();

            Assert.Equal((HistoryLoadStatus.RecoveredFromBackup, 1), (second.Status, second.History.Entries.Count));
            Assert.Equal("corrupted on disk", File.ReadAllText(store.MainPath + ".corrupt-20261117T200000000Z"));
            Assert.Single(files.List(dir, HistoryStore.FileName + ".corrupt-*"));
            Assert.Empty(files.List(Path.Combine(dir, "missing"), "*"));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private HistoryStore Store() => new(_files, Dir, () => Now);

    private void Put(string path, params PracticeSummary[] summaries) => _files.Files[path] = HistoryJson.Serialize(summaries);
}

public class RecorderTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 17, 21, 0, 0, TimeSpan.Zero);
    private readonly MemoryFileStore _files = new();

    [Fact]
    public void Recording_saves_and_tracks_personal_bests()
    {
        PracticeRecorder recorder = Recorder();

        RecordOutcome first = recorder.Record(Driver.Play(1, hits: 2), At, saveReplay: false);
        RecordOutcome worse = recorder.Record(Driver.Play(2, hits: 1), At.AddMinutes(1), saveReplay: false);
        RecordOutcome aborted = recorder.Record(Driver.Play(3, hits: 5, stop: StopReason.Menu), At.AddMinutes(2), saveReplay: false);

        Assert.Equal((true, true, (PracticeSummary?)null), (first.Saved, first.NewPersonalBest, first.PreviousBest));
        Assert.Equal((false, 1L), (worse.NewPersonalBest, worse.PreviousBest!.RoundId));
        Assert.Equal(("aborted", "menu", false), (aborted.Summary.Terminal, aborted.Summary.AbortReason, aborted.NewPersonalBest));
        Assert.Equal(3, HistoryJson.Parse(_files.Files[Path.Combine("data", HistoryStore.FileName)]).Summaries.Count);
        Assert.Null(first.Message);
    }

    [Fact]
    public void Recording_the_same_round_twice_is_a_no_op()
    {
        PracticeRecorder recorder = Recorder();
        CompletedRound round = Driver.Play(1);
        recorder.Record(round, At, saveReplay: false);
        int operations = _files.Operations.Count;

        RecordOutcome again = recorder.Record(round, At, saveReplay: false);

        Assert.True(again.Saved);
        Assert.Equal(operations, _files.Operations.Count);
        Assert.Single(recorder.History.Entries);
    }

    [Fact]
    public void A_failed_save_keeps_the_entry_and_says_so()
    {
        PracticeRecorder recorder = Recorder();
        _files.Fault = (op, _) => op == "write" ? new IOException("disk full") : null;

        RecordOutcome outcome = recorder.Record(Driver.Play(1), At, saveReplay: false);

        Assert.False(outcome.Saved);
        Assert.Equal("Not saved: disk full", outcome.Message);
        Assert.Single(recorder.History.Entries);
    }

    [Fact]
    public void Replays_are_saved_when_enabled_and_pruned_to_twenty()
    {
        var archive = new ReplayArchive(_files, "data");
        CompletedRound round = Driver.Play(7, PracticeMode.Moving, hits: 1);
        for (int i = 0; i < 22; i++)
        {
            Assert.True(archive.Save(round.Replay, 7 + i, At.AddSeconds(i)).Saved);
        }

        IReadOnlyList<string> saved = _files.List(Path.Combine("data", "replays"), "*.json");
        Assert.Equal(20, saved.Count);
        Assert.EndsWith("20261117T210002000Z-9.json", saved[0], StringComparison.Ordinal);
        Assert.Equal(ReplaySerializer.Serialize(round.Replay), Encoding.UTF8.GetString(_files.Files[saved[^1]]));
    }

    [Fact]
    public void A_replay_failure_is_reported_alongside_a_good_history_save()
    {
        PracticeRecorder recorder = Recorder();
        _files.Fault = (op, path) => op == "write" && path.Contains("replays", StringComparison.Ordinal) ? new IOException("no space") : null;

        RecordOutcome outcome = recorder.Record(Driver.Play(1), At, saveReplay: true);

        Assert.True(outcome.Saved);
        Assert.Equal("Replay not saved: no space", outcome.Message);
    }

    [Fact]
    public void An_enabled_replay_is_written_next_to_the_history()
    {
        PracticeRecorder recorder = Recorder();

        recorder.Record(Driver.Play(11), At, saveReplay: true);

        Assert.Single(_files.List(Path.Combine("data", "replays"), "*.json"));
    }

    private PracticeRecorder Recorder() =>
        new(new PracticeHistory(), new HistoryStore(_files, "data", () => At), new ReplayArchive(_files, "data"));
}
```

- [ ] **Step 3: Run, confirm it fails** — `dotnet test tests/ClientCore.Tests` → build FAIL (`PracticeSettings`, `PracticeSummary`, `PracticeHistory`, `HistoryJson`, `HistoryStore`, `ReplayArchive`, `PracticeRecorder`, `RecordOutcome`, `IFileStore` don't exist).
- [ ] **Step 4: Implement**
`shared/ClientCore/Settings/PracticeSettings.cs`:
```csharp
using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Player settings. Radius and lifetime other than the defaults make a custom-practice configuration with its own bests.</summary>
public sealed record PracticeSettings(
    PracticeMode DefaultMode,
    int TargetRadius,
    int LifetimeTicks,
    bool Fullscreen,
    int MasterVolumePercent,
    bool SaveReplays)
{
    public const int LifetimeStepTicks = 6;

    public static PracticeSettings Defaults { get; } =
        new(PracticeMode.Static, PracticeRequests.DefaultRadius, PracticeRequests.DefaultLifetimeTicks, false, 80, false);

    /// <summary>A valid copy, plus the names of the fields that were out of range and reset to their defaults.</summary>
    public (PracticeSettings Settings, IReadOnlyList<string> Reset) Normalize()
    {
        var reset = new List<string>();
        PracticeSettings s = this;
        if (!Enum.IsDefined(DefaultMode))
        {
            s = s with { DefaultMode = Defaults.DefaultMode };
            reset.Add(nameof(DefaultMode));
        }

        if (TargetRadius is < RulesetCatalog.MinCustomRadius or > RulesetCatalog.MaxCustomRadius)
        {
            s = s with { TargetRadius = Defaults.TargetRadius };
            reset.Add(nameof(TargetRadius));
        }

        if (LifetimeTicks is < RulesetCatalog.MinCustomLifetimeTicks or > RulesetCatalog.MaxCustomLifetimeTicks)
        {
            s = s with { LifetimeTicks = Defaults.LifetimeTicks };
            reset.Add(nameof(LifetimeTicks));
        }

        if (MasterVolumePercent is < 0 or > 100)
        {
            s = s with { MasterVolumePercent = Defaults.MasterVolumePercent };
            reset.Add(nameof(MasterVolumePercent));
        }

        return (s, reset);
    }

    public bool IsCustom => TargetRadius != PracticeRequests.DefaultRadius || LifetimeTicks != PracticeRequests.DefaultLifetimeTicks;

    public SessionStartRequest ToStartRequest(PracticeMode mode) => PracticeRequests.For(mode, TargetRadius, LifetimeTicks);
}
```
`shared/ClientCore/Persistence/PracticeHistory.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>One history entry. Editable practice data: never evidence of a verified result.</summary>
public sealed record PracticeSummary(
    long RoundId,
    string RecordedAtUtc,
    string Origin,
    string Terminal,
    string? AbortReason,
    string? AbortDetail,
    string RulesetId,
    string Mode,
    string RulesHash,
    int RulesetVersion,
    int SimulationVersion,
    string InputCategory,
    int TargetRadius,
    int LifetimeTicks,
    int Hits,
    int Misses,
    int Expired,
    int Rejected,
    int Score,
    int AccuracyBasisPoints,
    int? MedianAcquisitionTicks,
    long? MeanAcquisitionTicksX1000)
{
    public const string Completed = "completed";
    public const string Aborted = "aborted";
    public const string StaticMode = "static";
    public const string MovingMode = "moving";

    public static PracticeSummary From(CompletedRound round, DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(round);
        SessionResultDto r = round.Result;
        return new PracticeSummary(
            r.RoundId,
            recordedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            r.Origin,
            r.Terminal,
            r.AbortReason,
            round.AbortDetail,
            round.RulesetId,
            round.Rules.Mode == TargetMode.Moving ? MovingMode : StaticMode,
            r.RulesHash,
            r.RulesetVersion,
            r.SimulationVersion,
            round.InputCategory,
            round.Rules.TargetRadius,
            round.Rules.LifetimeTicks,
            r.Hits,
            r.Misses,
            r.Expired,
            r.Rejected,
            r.Score,
            r.AccuracyBasisPoints,
            r.MedianAcquisitionTicks,
            r.MeanAcquisitionTicksX1000);
    }
}

/// <summary>Bests are compared only within the exact configuration and input category.</summary>
public readonly record struct BestKey(string Mode, string RulesHash, string InputCategory)
{
    public static BestKey Of(PracticeSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return new BestKey(summary.Mode, summary.RulesHash, summary.InputCategory);
    }
}

/// <summary>In-memory history in recording order: deduplicated by round ID, capped at 500, and never evicting a current best.</summary>
public sealed class PracticeHistory
{
    public const int MaxEntries = 500;
    private readonly List<PracticeSummary> _entries;

    public PracticeHistory(IEnumerable<PracticeSummary>? entries = null) => _entries = entries?.ToList() ?? new List<PracticeSummary>();

    public IReadOnlyList<PracticeSummary> Entries => _entries;

    /// <summary>Higher score wins, then fewer misses; a full tie keeps the earlier entry.</summary>
    public static bool IsBetter(PracticeSummary candidate, PracticeSummary current)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(current);
        return candidate.Score != current.Score ? candidate.Score > current.Score : candidate.Misses < current.Misses;
    }

    public bool Add(PracticeSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (_entries.Exists(e => e.RoundId == summary.RoundId))
        {
            return false;
        }

        _entries.Add(summary);
        while (_entries.Count > MaxEntries)
        {
            _entries.RemoveAt(EvictionIndex());
        }

        return true;
    }

    public PracticeSummary? BestFor(BestKey key)
    {
        PracticeSummary? best = null;
        foreach (PracticeSummary entry in _entries)
        {
            if (entry.Terminal == PracticeSummary.Completed && BestKey.Of(entry) == key && (best is null || IsBetter(entry, best)))
            {
                best = entry;
            }
        }

        return best;
    }

    /// <summary>The best entry of every configuration that has a completed round, in first-recorded order.</summary>
    public IReadOnlyList<PracticeSummary> Bests() =>
        _entries.Select(BestKey.Of).Distinct().Select(BestFor).OfType<PracticeSummary>().ToList();

    private int EvictionIndex()
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            if (!ReferenceEquals(BestFor(BestKey.Of(_entries[i])), _entries[i]))
            {
                return i;
            }
        }

        return 0;
    }
}
```
`shared/ClientCore/Persistence/HistoryJson.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

public sealed record HistoryDocument(int SchemaVersion, IReadOnlyList<PracticeSummary> Summaries);

public enum HistoryParseKind { Valid, NewerSchema, Invalid }

public sealed record HistoryParse(HistoryParseKind Kind, IReadOnlyList<PracticeSummary> Summaries, string? Error)
{
    public static HistoryParse Invalid(string error) => new(HistoryParseKind.Invalid, Array.Empty<PracticeSummary>(), error);
}

/// <summary>Strict history file format. The file is user-editable and untrusted: size-limited, strictly parsed and validated as a whole.</summary>
public static class HistoryJson
{
    public const int SchemaVersion = 1;
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxCount = 3_601_024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8,
        AllowDuplicateProperties = false,
    };

    private static readonly HashSet<string> AbortReasons = new(StringComparer.Ordinal)
    {
        "restart", "focusLoss", "menu", "timingDiscontinuity", "queueOverflow", "failure",
    };

    private static readonly HashSet<string> RulesetIds = new(StringComparer.Ordinal)
    {
        RulesetCatalog.StaticClickV1Id, RulesetCatalog.MovingClickV1Id, PayloadLimits.CustomPracticeRulesetId,
    };

    public static byte[] Serialize(IReadOnlyList<PracticeSummary> summaries) =>
        JsonSerializer.SerializeToUtf8Bytes(new HistoryDocument(SchemaVersion, summaries), Options);

    public static HistoryParse Parse(byte[] utf8)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        if (utf8.Length > MaxBytes)
        {
            return HistoryParse.Invalid("the file is larger than 2 MiB");
        }

        HistoryDocument? document;
        try
        {
            if (PeekSchemaVersion(utf8) > SchemaVersion)
            {
                return new HistoryParse(HistoryParseKind.NewerSchema, Array.Empty<PracticeSummary>(), null);
            }

            document = JsonSerializer.Deserialize<HistoryDocument>(utf8, Options);
        }
        catch (JsonException ex)
        {
            return HistoryParse.Invalid(ex.Message);
        }

        if (document is null)
        {
            return HistoryParse.Invalid("the document is null");
        }

        if (document.SchemaVersion != SchemaVersion)
        {
            return HistoryParse.Invalid($"schemaVersion {document.SchemaVersion} is not supported");
        }

        string? problem = Validate(document.Summaries);
        return problem is null ? new HistoryParse(HistoryParseKind.Valid, document.Summaries, null) : HistoryParse.Invalid(problem);
    }

    /// <summary>First violation, or null. Any violation invalidates the whole file.</summary>
    public static string? Validate(IReadOnlyList<PracticeSummary> summaries)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        if (summaries.Count > PracticeHistory.MaxEntries)
        {
            return $"summaries: {summaries.Count} entries, the limit is {PracticeHistory.MaxEntries}";
        }

        var ids = new HashSet<long>();
        for (int i = 0; i < summaries.Count; i++)
        {
            PracticeSummary? s = summaries[i];
            string? problem = s is null ? "null entry" : Check(s, ids);
            if (problem is not null)
            {
                return $"summaries[{i}]: {problem}";
            }
        }

        return null;
    }

    private static string? Check(PracticeSummary s, HashSet<long> ids)
    {
        foreach (string? text in new[] { s.RecordedAtUtc, s.Origin, s.Terminal, s.AbortReason, s.AbortDetail, s.RulesetId, s.Mode, s.RulesHash, s.InputCategory })
        {
            if (text is { Length: > PayloadLimits.MaxStringLength })
            {
                return "a string is longer than 64 characters";
            }
        }

        bool completed = s.Terminal == PracticeSummary.Completed;
        return s.RoundId < 0 ? "roundId must be >= 0"
            : !ids.Add(s.RoundId) ? "duplicate roundId"
            : !DateTimeOffset.TryParse(s.RecordedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _) ? "recordedAtUtc is not a timestamp"
            : s.Origin != PayloadLimits.LocalPracticeOrigin ? "origin must be LocalPractice"
            : s.Terminal is not (PracticeSummary.Completed or PracticeSummary.Aborted) ? "terminal must be completed or aborted"
            : completed != (s.AbortReason is null) ? "abortReason must be null exactly when completed"
            : s.AbortReason is not null && !AbortReasons.Contains(s.AbortReason) ? "abortReason is unknown"
            : !RulesetIds.Contains(s.RulesetId) ? "rulesetId is unknown"
            : s.Mode is not (PracticeSummary.StaticMode or PracticeSummary.MovingMode) ? "mode must be static or moving"
            : !IsLowerHex64(s.RulesHash) ? "rulesHash must be 64 lowercase hex characters"
            : s.RulesetVersion != 1 ? "rulesetVersion must be 1"
            : s.SimulationVersion < 1 ? "simulationVersion must be >= 1"
            : s.InputCategory.Length is < 1 or > PayloadLimits.MaxInputCategoryLength ? "inputCategory must be 1-32 characters"
            : s.TargetRadius is < RulesetCatalog.MinCustomRadius or > RulesetCatalog.MaxCustomRadius ? "targetRadius must be 16-64"
            : s.LifetimeTicks is < RulesetCatalog.MinCustomLifetimeTicks or > RulesetCatalog.MaxCustomLifetimeTicks ? "lifetimeTicks must be 60-360"
            : !InCount(s.Hits) || !InCount(s.Misses) || !InCount(s.Expired) || !InCount(s.Rejected) ? "counts must be 0-3601024"
            : s.Score != 100L * s.Hits ? "score must be 100 x hits"
            : s.AccuracyBasisPoints is < 0 or > 10_000 ? "accuracyBasisPoints must be 0-10000"
            : (s.Hits == 0) != (s.MedianAcquisitionTicks is null) || (s.Hits == 0) != (s.MeanAcquisitionTicksX1000 is null) ? "acquisition values must be null exactly when hits is 0"
            : s.MedianAcquisitionTicks < 0 || s.MeanAcquisitionTicksX1000 < 0 ? "acquisition values must be >= 0"
            : null;
    }

    private static bool InCount(int value) => value is >= 0 and <= MaxCount;

    private static bool IsLowerHex64(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    private static int? PeekSchemaVersion(byte[] utf8)
    {
        using JsonDocument document = JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = 8 });
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("schemaVersion", out JsonElement version)
            && version.ValueKind == JsonValueKind.Number
            && version.TryGetInt32(out int value)
            ? value
            : null;
    }
}
```
`shared/ClientCore/Persistence/FileStore.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;

namespace PrecisionArena.ClientCore;

/// <summary>The file operations persistence needs, so tests can inject faults. Paths are OS paths, never <c>user://</c>.</summary>
public interface IFileStore
{
    bool Exists(string path);

    long Length(string path);

    byte[] ReadAllBytes(string path);

    /// <summary>Creates or truncates, writes, and flushes to disk.</summary>
    void WriteFlushed(string path, byte[] bytes);

    /// <summary>Replaces <paramref name="destination"/> with <paramref name="source"/>, moving the old destination to <paramref name="backup"/>.</summary>
    void Replace(string source, string destination, string backup);

    void Move(string source, string destination, bool overwrite);

    void Copy(string source, string destination);

    void Delete(string path);

    /// <summary>Matching files in ordinal name order; empty when the directory is missing.</summary>
    IReadOnlyList<string> List(string directory, string pattern);

    void CreateDirectory(string path);
}

public sealed class PhysicalFileStore : IFileStore
{
    public bool Exists(string path) => File.Exists(path);

    public long Length(string path) => new FileInfo(path).Length;

    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

    public void WriteFlushed(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    public void Replace(string source, string destination, string backup) =>
        File.Replace(source, destination, backup, ignoreMetadataErrors: true);

    public void Move(string source, string destination, bool overwrite) => File.Move(source, destination, overwrite);

    public void Copy(string source, string destination) => File.Copy(source, destination, overwrite: true);

    public void Delete(string path) => File.Delete(path);

    public IReadOnlyList<string> List(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return Array.Empty<string>();
        }

        string[] files = Directory.GetFiles(directory, pattern);
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
}
```
`shared/ClientCore/Persistence/HistoryStore.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace PrecisionArena.ClientCore;

public enum HistoryLoadStatus { Missing, Loaded, RecoveredFromBackup, Corrupt, NewerSchema }

public sealed record HistoryLoadResult(HistoryLoadStatus Status, PracticeHistory History, string? Message);

public sealed record SaveResult(bool Saved, string? Error)
{
    public static SaveResult Ok { get; } = new(true, null);

    public static SaveResult Failed(string error) => new(false, error);
}

/// <summary>
/// practice_history_v1.json with a .bak of the last good save. Saves write a flushed temp file and then replace.
/// Unreadable files are copied aside, never overwritten; a newer schema disables writes for the session.
/// </summary>
public sealed class HistoryStore
{
    public const string FileName = "practice_history_v1.json";
    public const int MaxCorruptCopies = 3;

    private readonly IFileStore _files;
    private readonly string _directory;
    private readonly Func<DateTimeOffset> _utcNow;
    private bool _mainTrusted = true;

    public HistoryStore(IFileStore files, string dataDirectory, Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        _files = files;
        _directory = dataDirectory;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        MainPath = Path.Combine(dataDirectory, FileName);
    }

    public string MainPath { get; }

    public string BackupPath => MainPath + ".bak";

    public string TempPath => MainPath + ".tmp";

    public bool WritesEnabled { get; private set; } = true;

    public HistoryLoadResult Load()
    {
        try
        {
            return LoadCore();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WritesEnabled = false;
            return new HistoryLoadResult(HistoryLoadStatus.Corrupt, new PracticeHistory(), $"History could not be read ({ex.Message}). New results will not be saved.");
        }
    }

    public SaveResult Save(PracticeHistory history)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (!WritesEnabled)
        {
            return SaveResult.Failed("history writes are disabled for this session");
        }

        try
        {
            byte[] bytes = HistoryJson.Serialize(history.Entries);
            _files.CreateDirectory(_directory);
            _files.WriteFlushed(TempPath, bytes);
            if (_mainTrusted && _files.Exists(MainPath))
            {
                _files.Replace(TempPath, MainPath, BackupPath);
            }
            else
            {
                // An untrusted main file was already copied aside; replacing it would push it into .bak over the good copy.
                _files.Move(TempPath, MainPath, overwrite: true);
                _mainTrusted = true;
            }

            return SaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(TempPath);
            return SaveResult.Failed(ex.Message);
        }
    }

    private HistoryLoadResult LoadCore()
    {
        bool mainExists = _files.Exists(MainPath);
        HistoryParse? main = mainExists ? Read(MainPath) : null;
        HistoryParse? backup = _files.Exists(BackupPath) ? Read(BackupPath) : null;
        if (main?.Kind == HistoryParseKind.NewerSchema || backup?.Kind == HistoryParseKind.NewerSchema)
        {
            WritesEnabled = false;
            return new HistoryLoadResult(HistoryLoadStatus.NewerSchema, new PracticeHistory(), "History was written by a newer version of the game. It is kept unchanged, and new results will not be saved.");
        }

        if (main is { Kind: HistoryParseKind.Valid })
        {
            return new HistoryLoadResult(HistoryLoadStatus.Loaded, new PracticeHistory(main.Summaries), null);
        }

        if (mainExists && !TryPreserveCorrupt())
        {
            WritesEnabled = false;
            return new HistoryLoadResult(HistoryLoadStatus.Corrupt, new PracticeHistory(), "History is unreadable and could not be copied aside. New results will not be saved.");
        }

        _mainTrusted = false;
        if (backup is { Kind: HistoryParseKind.Valid })
        {
            string message = mainExists ? $"History was unreadable ({main!.Error}); the last good copy was restored." : "History was missing; the last good copy was restored.";
            return new HistoryLoadResult(HistoryLoadStatus.RecoveredFromBackup, new PracticeHistory(backup.Summaries), message);
        }

        return mainExists
            ? new HistoryLoadResult(HistoryLoadStatus.Corrupt, new PracticeHistory(), $"History was unreadable ({main!.Error}) and no good copy exists. The file was kept and a new history was started.")
            : new HistoryLoadResult(HistoryLoadStatus.Missing, new PracticeHistory(), null);
    }

    private HistoryParse Read(string path) =>
        _files.Length(path) > HistoryJson.MaxBytes ? HistoryParse.Invalid("the file is larger than 2 MiB") : HistoryJson.Parse(_files.ReadAllBytes(path));

    private bool TryPreserveCorrupt()
    {
        try
        {
            string stamp = _utcNow().UtcDateTime.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
            _files.Copy(MainPath, $"{MainPath}.corrupt-{stamp}");
            IReadOnlyList<string> copies = _files.List(_directory, FileName + ".corrupt-*");
            for (int i = 0; i < copies.Count - MaxCorruptCopies; i++)
            {
                _files.Delete(copies[i]);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            if (_files.Exists(path))
            {
                _files.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover temp file is overwritten by the next save.
        }
    }
}
```
`shared/ClientCore/Persistence/PracticeRecorder.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>Opt-in replay files: replays/&lt;utc&gt;-&lt;roundId&gt;.json, newest 20 kept. Names hold only formatted numbers.</summary>
public sealed class ReplayArchive
{
    public const string DirectoryName = "replays";
    public const int MaxFiles = 20;

    private readonly IFileStore _files;
    private readonly string _directory;

    public ReplayArchive(IFileStore files, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        _files = files;
        _directory = Path.Combine(dataDirectory, DirectoryName);
    }

    public SaveResult Save(ReplayRecord replay, long roundId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(replay);
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(ReplaySerializer.Serialize(replay));
            if (bytes.Length > ReplaySerializer.MaxBytes)
            {
                return SaveResult.Failed("the replay is larger than 4 MiB");
            }

            _files.CreateDirectory(_directory);
            string path = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"{at.UtcDateTime:yyyyMMddTHHmmssfffZ}-{roundId}.json"));
            _files.WriteFlushed(path + ".tmp", bytes);
            _files.Move(path + ".tmp", path, overwrite: true);
            IReadOnlyList<string> saved = _files.List(_directory, "*.json");
            for (int i = 0; i < saved.Count - MaxFiles; i++)
            {
                _files.Delete(saved[i]);
            }

            return SaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SaveResult.Failed(ex.Message);
        }
    }
}

public sealed record RecordOutcome(bool Saved, string? Message, bool NewPersonalBest, PracticeSummary? PreviousBest, PracticeSummary Summary);

/// <summary>Finished round → summary → history → save → optional replay. Runs at round end, never in the input path.</summary>
public sealed class PracticeRecorder
{
    private readonly HistoryStore _store;
    private readonly ReplayArchive _replays;

    public PracticeRecorder(PracticeHistory history, HistoryStore store, ReplayArchive replays)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(replays);
        History = history;
        _store = store;
        _replays = replays;
    }

    public PracticeHistory History { get; }

    public RecordOutcome Record(CompletedRound round, DateTimeOffset at, bool saveReplay)
    {
        PracticeSummary summary = PracticeSummary.From(round, at);
        BestKey key = BestKey.Of(summary);
        PracticeSummary? previous = History.BestFor(key);
        if (!History.Add(summary))
        {
            return new RecordOutcome(true, null, false, previous, summary);
        }

        bool newBest = summary.Terminal == PracticeSummary.Completed && ReferenceEquals(History.BestFor(key), summary);
        SaveResult saved = _store.Save(History);
        string? message = saved.Saved ? null : "Not saved: " + saved.Error;
        if (saveReplay)
        {
            SaveResult replay = _replays.Save(round.Replay, summary.RoundId, at);
            if (!replay.Saved)
            {
                message = (message is null ? string.Empty : message + " ") + "Replay not saved: " + replay.Error;
            }
        }

        return new RecordOutcome(saved.Saved, message, newBest, previous, summary);
    }
}
```

Replace `shared/ClientCore/Session/HudStats.cs` (adds `Configuration`, `HistoryLine` and `RecordLine`):
`shared/ClientCore/Session/HudStats.cs`:
```csharp
using System;
using System.Globalization;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Display-only live figures from a snapshot. Uses the Simulation formulas; the authoritative values are in <see cref="SessionResultDto"/>.</summary>
public readonly record struct HudStats(int Score, int AccuracyBasisPoints, int? CountdownSeconds, int RemainingTicks)
{
    public static HudStats From(SessionSnapshot snapshot, PublicRulesetDto rules)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(rules);
        int attempts = snapshot.Hits + snapshot.Misses;
        int accuracy = attempts == 0 ? 0 : (int)((long)snapshot.Hits * 10_000 / attempts);
        int score = (int)Math.Min(100L * snapshot.Hits, int.MaxValue);
        int? countdown = snapshot.State == SessionStates.Countdown && snapshot.Tick < 0
            ? (int)((-(long)snapshot.Tick + rules.TickRate - 1) / rules.TickRate)
            : null;
        int remaining = Math.Clamp(rules.DurationTicks - Math.Max(snapshot.Tick, 0), 0, rules.DurationTicks);
        return new HudStats(score, accuracy, countdown, remaining);
    }
}

public static class DisplayFormat
{
    public static string Accuracy(int basisPoints) =>
        string.Create(CultureInfo.InvariantCulture, $"{basisPoints / 100}.{basisPoints % 100:00}%");

    public static string Seconds(int ticks, int tickRate) =>
        (ticks / (double)tickRate).ToString("0.00", CultureInfo.InvariantCulture);

    public static string Milliseconds(int? ticks, int tickRate) =>
        ticks is { } t ? string.Create(CultureInfo.InvariantCulture, $"{(long)t * 1000 / tickRate} ms") : "—";

    public static string MeanMilliseconds(long? ticksX1000, int tickRate) =>
        ticksX1000 is { } t ? string.Create(CultureInfo.InvariantCulture, $"{t / tickRate} ms") : "—";

    /// <summary>Human text for a camelCase <see cref="SessionResultDto.AbortReason"/>, refined by an abort detail code when present.</summary>
    public static string AbortReason(string? reason, string? detail = null) => (detail ?? reason) switch
    {
        null => "completed",
        SessionErrorCodes.DisplayChanged => "the window changed size",
        "restart" => "restarted",
        "menu" => "left for the menu",
        "focusLoss" => "focus lost",
        "timingDiscontinuity" => "the game stalled for more than 250 ms",
        "queueOverflow" => "too many clicks were queued",
        _ => "an internal error",
    };

    /// <summary>"Static", or "Moving · r=40, 1.50 s" for custom practice.</summary>
    public static string Configuration(PracticeSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        string mode = summary.Mode == PracticeSummary.MovingMode ? "Moving" : "Static";
        return summary.RulesetId == PayloadLimits.CustomPracticeRulesetId
            ? string.Create(CultureInfo.InvariantCulture, $"{mode} · r={summary.TargetRadius}, {Seconds(summary.LifetimeTicks, PracticeTickRate)} s")
            : mode;
    }

    /// <summary>One history row, with the recording time shown in <paramref name="zone"/>.</summary>
    public static string HistoryLine(PracticeSummary summary, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(summary);
        ArgumentNullException.ThrowIfNull(zone);
        DateTimeOffset at = TimeZoneInfo.ConvertTime(DateTimeOffset.Parse(summary.RecordedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), zone);
        string outcome = summary.Terminal == PracticeSummary.Completed ? "completed" : "aborted: " + AbortReason(summary.AbortReason, summary.AbortDetail);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{at:yyyy-MM-dd HH:mm}  {Configuration(summary)}  {outcome}  Score {summary.Score}  {Accuracy(summary.AccuracyBasisPoints)}  {summary.Hits}/{summary.Misses}");
    }

    /// <summary>Results-screen line: saved state, personal best and any save message.</summary>
    public static string RecordLine(RecordOutcome? record)
    {
        if (record is null)
        {
            return "Not recorded";
        }

        string best = record.NewPersonalBest
            ? record.PreviousBest is { } previous ? string.Create(CultureInfo.InvariantCulture, $"New personal best (previous {previous.Score})") : "New personal best"
            : record.PreviousBest is { } current ? string.Create(CultureInfo.InvariantCulture, $"Personal best {current.Score}") : string.Empty;
        var parts = new[] { record.Saved ? "Saved" : string.Empty, best, record.Message ?? string.Empty };
        return string.Join("  ·  ", Array.FindAll(parts, p => p.Length > 0));
    }

    private const int PracticeTickRate = 120;
}
```

- [ ] **Step 5: Run, confirm it passes** — `dotnet test tests/ClientCore.Tests` → `Passed: 156`, `Failed: 0`. Then `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → ClientCore line coverage ≈ 96%, `exit=0`.
- [ ] **Step 6: Commit** — `feat: add settings model, practice history, storage recovery and recorder`

### Task 2: Settings and history screens, focus and display handling

**Files:** Create `client/persistence/UserPaths.cs`, `client/persistence/SettingsStore.cs`, `client/features/settings/SettingsScreen.cs`, `client/features/history/HistoryScreen.cs` · Replace `client/app/AppServices.cs`, `client/app/Main.cs`, `client/app/SceneRouter.cs`, `client/features/menu/MainMenu.cs`, `client/features/practice/PracticeScreen.cs`, `client/features/results/ResultsScreen.cs`

Notes:
- `AppServices` subscribes to each session's `Completed` before the screen does, so the recorder has saved the round before results are shown (`RecordFor(roundId)`).
- `Main._Notification` forwards application and window focus loss to the practice screen. `PracticeScreen` listens to the root window's `SizeChanged`. Both go through `Interrupt`: a running round goes to results, and a countdown (which has no result) returns to the menu with "Round cancelled: …".
- F11 is handled in `Main._UnhandledInput` and ignored while a practice screen reports `IsRoundActive`.
- `UserPaths.DataDirectory()` is the only `user://` conversion. The smoke harness overrides the data directory with a temp folder.

- [ ] **Step 1: Settings storage**
`client/persistence/UserPaths.cs`:
```csharp
using Godot;

namespace PrecisionArena.Client;

/// <summary>The only place <c>user://</c> becomes an OS path for .NET I/O.</summary>
public static class UserPaths
{
    public static string DataDirectory() => ProjectSettings.GlobalizePath("user://");
}
```
`client/persistence/SettingsStore.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Godot ConfigFile at &lt;data&gt;/settings.cfg, validated by <see cref="PracticeSettings.Normalize"/>. An unreadable file is copied aside and defaults are used.</summary>
public sealed class SettingsStore
{
    public const string FileName = "settings.cfg";
    private readonly string _path;

    public SettingsStore(string dataDirectory) => _path = Path.Combine(dataDirectory, FileName);

    public (PracticeSettings Settings, string? Message) Load()
    {
        if (!File.Exists(_path))
        {
            return (PracticeSettings.Defaults, null);
        }

        var config = new ConfigFile();
        Error error = config.Load(_path);
        if (error != Error.Ok)
        {
            Preserve();
            return (PracticeSettings.Defaults, $"Settings could not be read ({error}); defaults are used.");
        }

        PracticeSettings defaults = PracticeSettings.Defaults;
        var raw = new PracticeSettings(
            (PracticeMode)config.GetValue("practice", "default_mode", (int)defaults.DefaultMode).AsInt32(),
            config.GetValue("practice", "target_radius", defaults.TargetRadius).AsInt32(),
            config.GetValue("practice", "lifetime_ticks", defaults.LifetimeTicks).AsInt32(),
            config.GetValue("display", "fullscreen", defaults.Fullscreen).AsBool(),
            config.GetValue("audio", "master_volume_percent", defaults.MasterVolumePercent).AsInt32(),
            config.GetValue("practice", "save_replays", defaults.SaveReplays).AsBool());
        (PracticeSettings settings, IReadOnlyList<string> reset) = raw.Normalize();
        return (settings, reset.Count == 0 ? null : $"Some settings were out of range and were reset: {string.Join(", ", reset)}.");
    }

    /// <summary>Null on success, otherwise a message. Called when settings change, never in the input path.</summary>
    public string? Save(PracticeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var config = new ConfigFile();
        config.SetValue("practice", "default_mode", (int)settings.DefaultMode);
        config.SetValue("practice", "target_radius", settings.TargetRadius);
        config.SetValue("practice", "lifetime_ticks", settings.LifetimeTicks);
        config.SetValue("practice", "save_replays", settings.SaveReplays);
        config.SetValue("display", "fullscreen", settings.Fullscreen);
        config.SetValue("audio", "master_volume_percent", settings.MasterVolumePercent);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        Error error = config.Save(_path);
        return error == Error.Ok ? null : $"Settings were not saved ({error}).";
    }

    private void Preserve()
    {
        try
        {
            File.Copy(_path, $"{_path}.corrupt-{DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture)}", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Could not keep a copy of the unreadable settings file: {ex.Message}");
        }
    }
}
```

- [ ] **Step 2: Services, root and router**
`client/app/AppServices.cs`:
```csharp
using System;
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Long-lived services owned by <see cref="Main"/>. Screens get sessions from here and never see the concrete session type, the stores or replays.</summary>
public sealed class AppServices
{
    private readonly ISessionEntropy _entropy;
    private readonly SettingsStore _settings;
    private readonly Func<DateTimeOffset> _utcNow;

    public AppServices(ISessionClock clock, ISessionEntropy entropy, string dataDirectory, Func<DateTimeOffset>? utcNow = null)
    {
        Clock = clock;
        _entropy = entropy;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        DataDirectory = dataDirectory;
        var files = new PhysicalFileStore();
        _settings = new SettingsStore(dataDirectory);
        (Settings, string? settingsMessage) = _settings.Load();
        HistoryStore = new HistoryStore(files, dataDirectory, _utcNow);
        HistoryLoadResult loaded = HistoryStore.Load();
        Recorder = new PracticeRecorder(loaded.History, HistoryStore, new ReplayArchive(files, dataDirectory));
        StartupMessage = settingsMessage is null ? loaded.Message : loaded.Message is null ? settingsMessage : settingsMessage + " " + loaded.Message;
    }

    public ISessionClock Clock { get; }

    public string DataDirectory { get; }

    public HistoryStore HistoryStore { get; }

    public PracticeRecorder Recorder { get; }

    public PracticeSettings Settings { get; private set; }

    public string? StartupMessage { get; }

    /// <summary>The last round that reached Running and ended, for diagnostics and the smoke harness.</summary>
    public CompletedRound? LastRound { get; private set; }

    public RecordOutcome? LastRecord { get; private set; }

    public int RoundsEnded { get; private set; }

    public static void Apply(PracticeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AudioServer.SetBusMute(0, settings.MasterVolumePercent == 0);
        AudioServer.SetBusVolumeDb(0, Mathf.LinearToDb(Math.Max(settings.MasterVolumePercent, 1) / 100f));
        DisplayServer.WindowMode mode = settings.Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed;
        if (DisplayServer.WindowGetMode() != mode)
        {
            DisplayServer.WindowSetMode(mode);
        }
    }

    /// <summary>Creates a session and subscribes first, so recording runs before any screen handler sees the result.</summary>
    public ISessionClient CreateSession()
    {
        var session = new LocalPracticeSession(Clock, _entropy);
        session.Completed += _ => OnRoundEnded(session);
        return session;
    }

    public RecordOutcome? RecordFor(long roundId) => LastRecord?.Summary.RoundId == roundId ? LastRecord : null;

    /// <summary>Applies and saves settings; null on success, otherwise a message.</summary>
    public string? UpdateSettings(PracticeSettings settings)
    {
        Settings = settings;
        Apply(settings);
        return _settings.Save(settings);
    }

    private void OnRoundEnded(LocalPracticeSession session)
    {
        if (session.LastRound is not { } round)
        {
            return;
        }

        RoundsEnded++;
        LastRound = round;
        if (!round.SelfCheck.Passed)
        {
            GD.PushError($"Replay self-check failed for round {round.Result.RoundId}: {string.Join("; ", round.SelfCheck.Mismatches.Take(5))}");
        }

        LastRecord = Recorder.Record(round, _utcNow(), Settings.SaveReplays);
        if (LastRecord.Message is { } message)
        {
            GD.PushWarning(message);
        }
    }
}
```
`client/app/Main.cs`:
```csharp
using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Simulation;

namespace PrecisionArena.Client;

/// <summary>Composition root. Keeps the M0/M2 probe (<c>--m0-smoke</c>), then builds services and shows the menu.</summary>
public partial class Main : Node
{
    /// <summary>Pinned hash of <see cref="Ruleset.StaticClickV1"/>; see RulesetHashTests.</summary>
    public const string PinnedStaticHash = "ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c";

    [Signal]
    public delegate void ProbeCompletedEventHandler(string hash);

    [Export]
    public string ExpectedHash { get; set; } = PinnedStaticHash;

    /// <summary>Set by the smoke harness before the node enters the tree.</summary>
    public ISessionClock? ClockOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree.</summary>
    public ISessionEntropy? EntropyOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree; otherwise the globalized <c>user://</c>.</summary>
    public string? DataDirectoryOverride { get; set; }

    public AppServices Services { get; private set; } = null!;

    public SceneRouter Router { get; private set; } = null!;

    public override void _Ready()
    {
        var hash = RulesetHash.Compute(Ruleset.StaticClickV1);
        var ok = hash == ExpectedHash;
        ProbeCompleted += h => GD.Print($"M2 signal received: hash={h}");
        EmitSignal(SignalName.ProbeCompleted, hash);
        GD.Print($"M2 {(ok ? "OK" : "FAIL")}: ruleset hash={hash}, runtime={System.Environment.Version}, os={OS.GetName()}");

        // --m0-smoke exits with an explicit code so scripts can gate on it.
        if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--m0-smoke") >= 0)
        {
            GetTree().Quit(ok ? 0 : 1);
            return;
        }

        InputActions.EnsureRegistered();
        Services = new AppServices(
            ClockOverride ?? new MonotonicSessionClock(),
            EntropyOverride ?? new CryptoSessionEntropy(),
            DataDirectoryOverride ?? UserPaths.DataDirectory());
        AppServices.Apply(Services.Settings);
        Router = new SceneRouter(GetNode<Node>("ScreenRoot"), Services);
        Router.ShowMenu(Services.StartupMessage);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut || what == NotificationWMWindowFocusOut)
        {
            (Router?.Current as PracticeScreen)?.OnFocusLost();
        }
    }

    /// <summary>F11 toggles fullscreen between rounds and is ignored during a countdown or round.</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (Services is null || !@event.IsActionPressed(InputActions.ToggleFullscreen))
        {
            return;
        }

        GetViewport().SetInputAsHandled();
        if (Router.Current is PracticeScreen { IsRoundActive: true })
        {
            return;
        }

        if (Services.UpdateSettings(Services.Settings with { Fullscreen = !Services.Settings.Fullscreen }) is { } error)
        {
            GD.PushWarning(error);
        }
    }
}
```
`client/app/SceneRouter.cs`:
```csharp
using Godot;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Keeps one screen under ScreenRoot. Switches are deferred to the end of the frame, so a screen is never removed while it is handling input or a session event.</summary>
public sealed class SceneRouter
{
    private readonly Node _root;
    private readonly AppServices _services;

    public SceneRouter(Node root, AppServices services)
    {
        _root = root;
        _services = services;
    }

    public Node? Current { get; private set; }

    public void ShowMenu(string? message = null)
    {
        var menu = new MainMenu();
        menu.Init(this, _services, message);
        Show(menu);
    }

    public void ShowPractice(SessionStartRequest request)
    {
        var practice = new PracticeScreen();
        practice.Init(this, _services, request);
        Show(practice);
    }

    public void ShowResults(ResultsModel model)
    {
        var results = new ResultsScreen();
        results.Init(this, model);
        Show(results);
    }

    public void ShowHistory()
    {
        var history = new HistoryScreen();
        history.Init(this, _services);
        Show(history);
    }

    public void ShowSettings()
    {
        var settings = new SettingsScreen();
        settings.Init(this, _services);
        Show(settings);
    }

    private void Show(Node screen) => Callable.From(() => Replace(screen)).CallDeferred();

    private void Replace(Node screen)
    {
        if (Current is { } old)
        {
            _root.RemoveChild(old);
            old.QueueFree();
        }

        Current = screen;
        _root.AddChild(screen);
    }
}
```

- [ ] **Step 3: Screens**
`client/features/menu/MainMenu.cs`:
```csharp
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

public partial class MainMenu : Control
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private PracticeMode _mode;

    public string? Message { get; private set; }

    public Button StaticButton { get; private set; } = null!;

    public Button MovingButton { get; private set; } = null!;

    public Button StartButton { get; private set; } = null!;

    public Button HistoryButton { get; private set; } = null!;

    public Button SettingsButton { get; private set; } = null!;

    public void Init(SceneRouter router, AppServices services, string? message)
    {
        _router = router;
        _services = services;
        Message = message;
    }

    public override void _Ready()
    {
        PracticeSettings settings = _services.Settings;
        _mode = settings.DefaultMode;
        SetAnchorsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 20);
        center.AddChild(box);

        box.AddChild(Ui.Label("Precision Arena", 64));
        var modes = new HBoxContainer();
        modes.AddThemeConstantOverride("separation", 12);
        box.AddChild(modes);
        var group = new ButtonGroup();
        StaticButton = Ui.Toggle("Static Click", group, () => _mode = PracticeMode.Static);
        MovingButton = Ui.Toggle("Moving Click", group, () => _mode = PracticeMode.Moving);
        (_mode == PracticeMode.Moving ? MovingButton : StaticButton).ButtonPressed = true;
        modes.AddChild(StaticButton);
        modes.AddChild(MovingButton);
        string rules = settings.IsCustom
            ? $"Custom practice: radius {settings.TargetRadius}, lifetime {DisplayFormat.Seconds(settings.LifetimeTicks, 120)} s"
            : "Preset rules";
        box.AddChild(Ui.Label(rules, 22));

        StartButton = Ui.Button("Start", () => _router.ShowPractice(_services.Settings.ToStartRequest(_mode)));
        box.AddChild(StartButton);
        var more = new HBoxContainer();
        more.AddThemeConstantOverride("separation", 12);
        box.AddChild(more);
        HistoryButton = Ui.Button("History", () => _router.ShowHistory());
        SettingsButton = Ui.Button("Settings", () => _router.ShowSettings());
        more.AddChild(HistoryButton);
        more.AddChild(SettingsButton);
        more.AddChild(Ui.Button("Quit", () => GetTree().Quit()));
        if (Message is not null)
        {
            Label message = Ui.Label(Message, 22);
            message.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            message.CustomMinimumSize = new Vector2(900, 0);
            box.AddChild(message);
        }
    }
}
```
`client/features/practice/PracticeScreen.cs`:
```csharp
using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>One practice screen: owns the session controller, input router and views. Presents DTOs only.</summary>
public partial class PracticeScreen : Node
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private SessionStartRequest _request = null!;
    private PublicRulesetDto _rules = null!;
    private ArenaView _arena = null!;
    private FeedbackAudio _audio = null!;
    private bool _suppressRouting;
    private bool _resultRouted;
    private int? _lastCountdown;

    public ISessionClient Session { get; private set; } = null!;

    public InputRouter Router { get; private set; } = null!;

    public Hud Hud { get; private set; } = null!;

    public SessionSnapshot? LastSnapshot { get; private set; }

    public ShotOutcomeDto? LastOutcome { get; private set; }

    public int ResolvedShots { get; private set; }

    public long RoundId => LastSnapshot?.RoundId ?? LocalPracticeSession.NoRound;

    public bool IsRoundActive => LastSnapshot is null || LastSnapshot.State is SessionStates.Countdown or SessionStates.Running;

    public void Init(SceneRouter router, AppServices services, SessionStartRequest request)
    {
        _router = router;
        _services = services;
        _request = request;
    }

    public override void _Ready()
    {
        _rules = RulesetCatalog.Describe(_request) ?? throw new InvalidOperationException("The practice request is invalid.");
        _arena = new ArenaView();
        AddChild(_arena);
        var hudLayer = new CanvasLayer { Layer = 1 };
        AddChild(hudLayer);
        Hud = new Hud();
        hudLayer.AddChild(Hud);
        _audio = new FeedbackAudio();
        AddChild(_audio);

        Session = _services.CreateSession();
        Session.StateChanged += OnStateChanged;
        Session.ShotResolved += OnShotResolved;
        Session.Completed += OnCompleted;
        Session.Failed += OnFailed;
        var controller = new SessionController();
        controller.Init(Session);
        AddChild(controller);
        Router = new InputRouter();
        Router.Init(Session, _services.Clock, _arena, () => LastSnapshot);
        AddChild(Router);
        GetTree().Root.SizeChanged += OnSizeChanged;
        Session.Start(_request);
    }

    public override void _ExitTree() => GetTree().Root.SizeChanged -= OnSizeChanged;

    /// <summary>Called by Main on application or window focus loss.</summary>
    public void OnFocusLost() => Interrupt(StopReason.FocusLoss);

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Restart))
        {
            GetViewport().SetInputAsHandled();
            Restart();
        }
        else if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            StopQuietly(StopReason.Menu);
            _router.ShowMenu();
        }
    }

    private void Restart()
    {
        StopQuietly(StopReason.Restart);
        Session.Start(_request);
    }

    private void OnSizeChanged() => Interrupt(StopReason.DisplayChange);

    /// <summary>Focus loss or a display change: a running round goes to results; a countdown has no result, so return to the menu.</summary>
    private void Interrupt(StopReason reason)
    {
        if (!IsRoundActive)
        {
            return;
        }

        _resultRouted = false;
        Session.Stop(reason);
        if (!_resultRouted)
        {
            string why = reason == StopReason.FocusLoss ? DisplayFormat.AbortReason("focusLoss") : DisplayFormat.AbortReason(null, SessionErrorCodes.DisplayChanged);
            _router.ShowMenu("Round cancelled: " + why + ".");
        }
    }

    /// <summary>Stops without routing to results: the caller decides where to go next.</summary>
    private void StopQuietly(StopReason reason)
    {
        _suppressRouting = true;
        try
        {
            Session.Stop(reason);
        }
        finally
        {
            _suppressRouting = false;
        }
    }

    private void OnStateChanged(SessionSnapshot snapshot)
    {
        if (snapshot.RoundId != RoundId)
        {
            _arena.Feedback.Clear();
            ResolvedShots = 0;
        }

        LastSnapshot = snapshot;
        _arena.Target.Apply(snapshot.Targets.Count > 0 ? snapshot.Targets[0] : null);
        Hud.Apply(snapshot, _rules);

        int? countdown = HudStats.From(snapshot, _rules).CountdownSeconds;
        if (countdown != _lastCountdown)
        {
            if (countdown is not null)
            {
                _audio.Tick();
            }
            else if (snapshot.State == SessionStates.Running)
            {
                _audio.Go();
            }

            _lastCountdown = countdown;
        }
    }

    private void OnShotResolved(ShotOutcomeDto outcome)
    {
        if (outcome.RoundId != RoundId)
        {
            return;
        }

        ResolvedShots++;
        LastOutcome = outcome;
        _arena.Feedback.Resolve(outcome.Sequence, outcome.Status);
        if (outcome.Status == ShotStatuses.Hit)
        {
            _audio.Hit();
        }
        else if (outcome.Status == ShotStatuses.Miss)
        {
            _audio.Miss();
        }
    }

    private void OnCompleted(SessionResultDto result)
    {
        if (_suppressRouting || result.RoundId != RoundId)
        {
            return;
        }

        _resultRouted = true;
        _router.ShowResults(new ResultsModel(result, _request, _rules, _services.RecordFor(result.RoundId)));
    }

    private void OnFailed(SessionError error)
    {
        if (error.Code == SessionErrorCodes.InternalError)
        {
            GD.PushError($"Session error: {error.Code}: {error.Message}");
        }
        else
        {
            GD.PushWarning($"Session error: {error.Code}: {error.Message}");
        }
    }
}
```
`client/features/results/ResultsScreen.cs`:
```csharp
using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

public sealed record ResultsModel(SessionResultDto Result, SessionStartRequest Request, PublicRulesetDto Rules, RecordOutcome? Record);

/// <summary>Shows one result DTO. Labelled as unverified local practice.</summary>
public partial class ResultsScreen : Control
{
    private SceneRouter _router = null!;

    public ResultsModel Model { get; private set; } = null!;

    public Button RetryButton { get; private set; } = null!;

    public Button MenuButton { get; private set; } = null!;

    public string RecordText { get; private set; } = string.Empty;

    public void Init(SceneRouter router, ResultsModel model)
    {
        _router = router;
        Model = model;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 14);
        center.AddChild(box);

        SessionResultDto r = Model.Result;
        int rate = Model.Rules.TickRate;
        string title = r.Terminal == SessionStates.Completed ? "Round complete" : "Round aborted: " + DisplayFormat.AbortReason(r.AbortReason, Model.Record?.Summary.AbortDetail);
        box.AddChild(Ui.Label(title, 48));
        box.AddChild(Ui.Label(string.Create(CultureInfo.InvariantCulture, $"Score {r.Score}"), 40));
        box.AddChild(Ui.Label(string.Create(CultureInfo.InvariantCulture, $"Hits {r.Hits}   Misses {r.Misses}   Expired {r.Expired}   Accuracy {DisplayFormat.Accuracy(r.AccuracyBasisPoints)}"), 28));
        box.AddChild(Ui.Label($"Median acquisition {DisplayFormat.Milliseconds(r.MedianAcquisitionTicks, rate)}   Mean {DisplayFormat.MeanMilliseconds(r.MeanAcquisitionTicksX1000, rate)}", 28));
        box.AddChild(Ui.Label("Local Practice — unverified", 20));
        RecordText = DisplayFormat.RecordLine(Model.Record);
        box.AddChild(Ui.Label(RecordText, 24));

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 12);
        box.AddChild(buttons);
        RetryButton = Ui.Button("Retry", () => _router.ShowPractice(Model.Request));
        MenuButton = Ui.Button("Menu", () => _router.ShowMenu());
        buttons.AddChild(RetryButton);
        buttons.AddChild(MenuButton);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            _router.ShowMenu();
        }
    }
}
```
`client/features/settings/SettingsScreen.cs`:
```csharp
using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Edits a draft of the settings; leaving the screen applies and saves it (never in the input path).</summary>
public partial class SettingsScreen : Control
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private PracticeSettings _draft = null!;
    private Label _radiusValue = null!;
    private Label _lifetimeValue = null!;
    private Label _volumeValue = null!;

    public OptionButton Mode { get; private set; } = null!;

    public HSlider Radius { get; private set; } = null!;

    public HSlider Lifetime { get; private set; } = null!;

    public CheckBox Fullscreen { get; private set; } = null!;

    public HSlider Volume { get; private set; } = null!;

    public CheckBox SaveReplays { get; private set; } = null!;

    public Button BackButton { get; private set; } = null!;

    public void Init(SceneRouter router, AppServices services)
    {
        _router = router;
        _services = services;
        _draft = services.Settings;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 16);
        center.AddChild(box);
        box.AddChild(Ui.Label("Settings", 56));
        var grid = new GridContainer { Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 24);
        grid.AddThemeConstantOverride("v_separation", 14);
        box.AddChild(grid);

        Mode = new OptionButton();
        Mode.AddItem("Static Click", (int)PracticeMode.Static);
        Mode.AddItem("Moving Click", (int)PracticeMode.Moving);
        Mode.Selected = (int)_draft.DefaultMode;
        Mode.ItemSelected += index => _draft = _draft with { DefaultMode = (PracticeMode)Mode.GetItemId((int)index) };
        Row(grid, "Default mode", Mode, null);

        Radius = Slider(RulesetCatalog.MinCustomRadius, RulesetCatalog.MaxCustomRadius, 1, _draft.TargetRadius);
        _radiusValue = Ui.Label(string.Empty, 24);
        Radius.ValueChanged += v => { _draft = _draft with { TargetRadius = (int)v }; Refresh(); };
        Row(grid, "Target radius", Radius, _radiusValue);

        Lifetime = Slider(RulesetCatalog.MinCustomLifetimeTicks, RulesetCatalog.MaxCustomLifetimeTicks, PracticeSettings.LifetimeStepTicks, _draft.LifetimeTicks);
        _lifetimeValue = Ui.Label(string.Empty, 24);
        Lifetime.ValueChanged += v => { _draft = _draft with { LifetimeTicks = (int)v }; Refresh(); };
        Row(grid, "Target lifetime", Lifetime, _lifetimeValue);

        Fullscreen = new CheckBox { ButtonPressed = _draft.Fullscreen };
        Fullscreen.Toggled += on => _draft = _draft with { Fullscreen = on };
        Row(grid, "Fullscreen", Fullscreen, null);

        Volume = Slider(0, 100, 5, _draft.MasterVolumePercent);
        _volumeValue = Ui.Label(string.Empty, 24);
        Volume.ValueChanged += v => { _draft = _draft with { MasterVolumePercent = (int)v }; Refresh(); };
        Row(grid, "Volume", Volume, _volumeValue);

        SaveReplays = new CheckBox { ButtonPressed = _draft.SaveReplays };
        SaveReplays.Toggled += on => _draft = _draft with { SaveReplays = on };
        Row(grid, "Save replays (last 20)", SaveReplays, null);

        box.AddChild(Ui.Label("Changing radius or lifetime makes a custom configuration with its own personal bests.", 20));
        BackButton = Ui.Button("Back", Leave);
        box.AddChild(BackButton);
        Refresh();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            Leave();
        }
    }

    private static HSlider Slider(int min, int max, int step, int value) =>
        new() { MinValue = min, MaxValue = max, Step = step, Value = value, CustomMinimumSize = new Vector2(420, 32) };

    private static void Row(GridContainer grid, string name, Control control, Label? value)
    {
        grid.AddChild(Ui.Label(name, 26));
        grid.AddChild(control);
        grid.AddChild(value ?? new Label());
    }

    private void Refresh()
    {
        _radiusValue.Text = _draft.TargetRadius.ToString(CultureInfo.InvariantCulture);
        _lifetimeValue.Text = DisplayFormat.Seconds(_draft.LifetimeTicks, 120) + " s";
        _volumeValue.Text = _draft.MasterVolumePercent.ToString(CultureInfo.InvariantCulture) + "%";
    }

    private void Leave()
    {
        (PracticeSettings settings, _) = _draft.Normalize();
        _router.ShowMenu(_services.UpdateSettings(settings));
    }
}
```
`client/features/history/HistoryScreen.cs`:
```csharp
using System;
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Read-only history, newest first, with one personal best per configuration. All of it is editable local practice data.</summary>
public partial class HistoryScreen : Control
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private VBoxContainer _bests = null!;

    public ItemList Entries { get; private set; } = null!;

    public OptionButton Filter { get; private set; } = null!;

    public Button BackButton { get; private set; } = null!;

    public void Init(SceneRouter router, AppServices services)
    {
        _router = router;
        _services = services;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "right", "top", "bottom" })
        {
            margin.AddThemeConstantOverride("margin_" + side, 48);
        }

        AddChild(margin);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 14);
        margin.AddChild(box);
        box.AddChild(Ui.Label("History — Local Practice", 48));

        Filter = new OptionButton();
        Filter.AddItem("All modes");
        Filter.AddItem("Static Click");
        Filter.AddItem("Moving Click");
        Filter.ItemSelected += _ => Populate();
        box.AddChild(Filter);
        box.AddChild(Ui.Label("Personal bests", 30));
        _bests = new VBoxContainer();
        box.AddChild(_bests);
        Entries = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        Entries.AddThemeFontSizeOverride("font_size", 22);
        box.AddChild(Entries);
        BackButton = Ui.Button("Back", () => _router.ShowMenu());
        box.AddChild(BackButton);
        Populate();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            _router.ShowMenu();
        }
    }

    private void Populate()
    {
        string? mode = Filter.Selected switch
        {
            1 => PracticeSummary.StaticMode,
            2 => PracticeSummary.MovingMode,
            _ => null,
        };
        PracticeHistory history = _services.Recorder.History;

        foreach (Node child in _bests.GetChildren())
        {
            child.QueueFree();
        }

        foreach (PracticeSummary best in history.Bests().Where(b => mode is null || b.Mode == mode))
        {
            _bests.AddChild(Ui.Label($"{DisplayFormat.Configuration(best)}: {best.Score} ({best.Misses} misses)", 22));
        }

        Entries.Clear();
        foreach (PracticeSummary entry in history.Entries.Reverse().Where(e => mode is null || e.Mode == mode))
        {
            Entries.AddItem(DisplayFormat.HistoryLine(entry, TimeZoneInfo.Local));
        }
    }
}
```

- [ ] **Step 4: Build** — `dotnet build client/PrecisionArena.Client.csproj` → `Build succeeded.`, 0 warnings. **Don't run `tools/smoke.ps1` until Task 3:** the M4 harness doesn't set `DataDirectoryOverride`, so against this code it would write history into the real `user://` folder.
- [ ] **Step 5: Commit** — `feat: add settings and history screens, focus and resize handling` (include the new `*.cs.uid` sidecars)

### Task 3: Smoke scenarios S6–S9

**Files:** Replace `client/diagnostics/SmokeTest.cs`

Adds a temp data directory, deleted in `_ExitTree`, and `Launch()` to relaunch `Main` on the same clock, entropy and data. **S1** additionally checks that the first round is saved as a personal best. **S6**: Escape persists an aborted `menu` summary to disk. **S7**: focus loss sends a running round to results (`focusLoss`) and cancels a countdown to the menu. **S8**: a relaunch lists every saved round; a corrupted main file is recovered from `.bak` with a "restored" message. **S9**: for 1280×720, 1920×1080, 2560×1440, 3840×2160 and 2560×1080, clicks pushed in **window pixels** (`PushInput(event)` without local coordinates, so the stretch transform applies) land within one subunit of the expected logical points; HUD-band and letterbox clicks are ignored; resizing during a round aborts it with `failure`/`displayChanged`. If a future headless build ignores `Window.Size`, S9 prints `SMOKE NOTE S9` and the display rows stay manual.

- [ ] **Step 1: Replace the harness**
`client/diagnostics/SmokeTest.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>
/// Development-only headless harness. Runs Main with a manual clock and injected input, one scripted step per frame
/// (an iterator yields once per frame), and exits 0 with "SMOKE PASS" or 1 with "SMOKE FAIL &lt;scenario&gt;: &lt;reason&gt;".
/// Its _Process runs before every other node, so clock changes and pushed input land before the session pumps.
/// </summary>
public partial class SmokeTest : Node
{
    private const int MaxFrames = 40_000;
    private const long FrameStepUs = 200_000;
    private readonly ManualSessionClock _clock = new();
    private readonly FixedSessionEntropy _entropy = new();
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "precision-arena-smoke-" + Guid.NewGuid().ToString("N"));
    private IEnumerator<bool>? _script;
    private Main _main = null!;
    private string _scenario = "setup";
    private int _frames;

    private SceneRouter Router => _main.Router;

    public override void _Ready()
    {
        ProcessPriority = -100;
        Launch();
        _script = Script().GetEnumerator();
    }

    public override void _ExitTree()
    {
        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }

    /// <summary>A fresh Main on the same clock, entropy and data directory, like relaunching the game.</summary>
    private void Launch()
    {
        if (_main is not null)
        {
            RemoveChild(_main);
            _main.QueueFree();
        }

        _main = GD.Load<PackedScene>("res://app/main.tscn").Instantiate<Main>();
        _main.ClockOverride = _clock;
        _main.EntropyOverride = _entropy;
        _main.DataDirectoryOverride = _dataDirectory;
        AddChild(_main);
    }

    public override void _Process(double delta)
    {
        if (_script is null)
        {
            return;
        }

        try
        {
            if (++_frames > MaxFrames)
            {
                throw new SmokeFailure("watchdog: frame limit reached");
            }

            if (!_script.MoveNext())
            {
                _script = null;
                GD.Print("SMOKE PASS");
                GetTree().Quit(0);
            }
        }
        catch (Exception ex)
        {
            _script = null;
            GD.PrintErr($"SMOKE FAIL {_scenario}: {(ex is SmokeFailure ? ex.Message : ex.ToString())}");
            GetTree().Quit(1);
        }
    }

    private IEnumerable<bool> Script()
    {
        foreach (bool step in Scenarios())
        {
            yield return step;
        }
    }

    private IEnumerable<bool> Scenarios()
    {
        // S1 + S3: static round from the menu; the Start click is not a shot; a centre click hits; results match the session.
        _scenario = "S1";
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        MainMenu menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running"))
        {
            yield return s;
        }

        _scenario = "S3";
        Check(practice.Router.Submitted == 0 && practice.ResolvedShots == 0, $"the Start click produced a shot ({practice.Router.Submitted})");

        _scenario = "S1";
        VisibleTargetDto target = practice.LastSnapshot!.Targets.Single();
        Click(new Vector2(target.Cx / ArenaLayout.SubunitsPerUnit, target.Cy / ArenaLayout.SubunitsPerUnit));
        yield return true;
        Check(practice.LastOutcome?.Status == ShotStatuses.Hit, $"centre click was {practice.LastOutcome?.Status ?? "unresolved"}");
        Check(practice.Hud.ScoreText == "Score 100", $"HUD shows '{practice.Hud.ScoreText}'");
        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results"))
        {
            yield return s;
        }

        ResultsScreen results = Screen<ResultsScreen>();
        CompletedRound round = _main.Services.LastRound!;
        Check(results.Model.Result == round.Result, "results screen differs from the session result");
        Check(results.Model.Result.Terminal == SessionStates.Completed && results.Model.Result.Score == 100, "unexpected static result");
        Check(round.SelfCheck.Passed, "replay self-check failed");
        Check(results.Model.Record is { Saved: true, NewPersonalBest: true }, $"first round not saved as a best: {results.RecordText}");

        // S2: moving round completes.
        _scenario = "S2";
        Click(Ui.Centre(results.MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.MovingButton));
        Click(Ui.Centre(menu.StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "moving results"))
        {
            yield return s;
        }

        Check(_main.Services.LastRound!.Rules.Mode == Simulation.TargetMode.Moving, "second round was not moving");
        Check(Screen<ResultsScreen>().Model.Result.Terminal == SessionStates.Completed, "moving round did not complete");
        long previousRound = Screen<ResultsScreen>().Model.Result.RoundId;

        // S4: three restarts while running; distinct rounds, one result each, one target node, no orphans afterwards.
        _scenario = "S4";
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        double orphansBefore = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        int endedBefore = _main.Services.RoundsEnded;
        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        practice = Screen<PracticeScreen>();
        var roundIds = new HashSet<long>();
        for (int i = 0; i < 3; i++)
        {
            foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running before restart"))
            {
                yield return s;
            }

            roundIds.Add(practice.RoundId);
            Key(Godot.Key.R);
            yield return true;
        }

        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running after restarts"))
        {
            yield return s;
        }

        roundIds.Add(practice.RoundId);
        Check(roundIds.Count == 4, $"expected 4 distinct rounds, saw {roundIds.Count}");
        Check(_main.Services.RoundsEnded - endedBefore == 3, $"expected 3 restart results, saw {_main.Services.RoundsEnded - endedBefore}");
        int targetViews = CountDescendants<TargetView>(practice);
        Check(targetViews == 1, $"expected one target view, found {targetViews}");

        // S5: a stale callback from an earlier round is ignored by the screen.
        _scenario = "S5";
        int resolved = practice.ResolvedShots;
        practice.Session.SubmitShot(new ShotRequest { RoundId = previousRound, Sequence = 0, CallbackTimestampUs = _clock.NowMicroseconds, X = 1000, Y = 30_000, LastSnapshotId = 0 });
        yield return true;
        Check(practice.ResolvedShots == resolved, "a stale outcome reached the screen");

        _scenario = "S4";
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        yield return true;
        double orphansAfter = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        Check(orphansAfter <= orphansBefore, $"orphan nodes grew from {orphansBefore} to {orphansAfter}");

        // S6: Escape aborted the round with "menu", and the summary is on disk.
        _scenario = "S6";
        PracticeSummary last = _main.Services.Recorder.History.Entries[^1];
        Check(last is { Terminal: PracticeSummary.Aborted, AbortReason: "menu" }, $"last summary is {last.Terminal}/{last.AbortReason}");
        Check(File.Exists(_main.Services.HistoryStore.MainPath), "history file was not written");

        // S7: focus loss aborts a running round to results, and cancels a countdown back to the menu.
        _scenario = "S7";
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        _main.Notification((int)NotificationApplicationFocusOut);
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        Check(Screen<ResultsScreen>().Model.Result.AbortReason == "focusLoss", "focus loss did not abort with focusLoss");
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        yield return true;
        _main.Notification((int)NotificationWMWindowFocusOut);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(Screen<MainMenu>().Message?.Contains("focus lost", StringComparison.Ordinal) == true, $"countdown cancel message was '{Screen<MainMenu>().Message}'");

        // S8: a relaunch lists the saved history; a corrupted file is recovered from the backup with a message.
        _scenario = "S8";
        int saved = _main.Services.Recorder.History.Entries.Count;
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(_main.Services.StartupMessage is null, $"clean relaunch reported '{_main.Services.StartupMessage}'");
        Click(Ui.Centre(Screen<MainMenu>().HistoryButton));
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        Check(Screen<HistoryScreen>().Entries.ItemCount == saved, $"history lists {Screen<HistoryScreen>().Entries.ItemCount} of {saved}");
        File.WriteAllText(_main.Services.HistoryStore.MainPath, "{ corrupted");
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(Screen<MainMenu>().Message?.Contains("restored", StringComparison.Ordinal) == true, $"recovery message was '{Screen<MainMenu>().Message}'");
        Check(_main.Services.Recorder.History.Entries.Count == saved - 1, $"backup held {_main.Services.Recorder.History.Entries.Count}, expected {saved - 1}");

        // S9: window-pixel clicks map to the same logical points at several window sizes; a resize during a round aborts it.
        _scenario = "S9";
        Window root = GetTree().Root;
        Vector2I original = root.Size;
        root.Size = new Vector2I(1280, 720);
        yield return true;
        if (root.Size != new Vector2I(1280, 720))
        {
            GD.Print("SMOKE NOTE S9: headless Godot ignores window size; the display matrix stays on the manual checklist.");
            yield break;
        }

        foreach (Vector2I size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080), new Vector2I(2560, 1440), new Vector2I(3840, 2160), new Vector2I(2560, 1080) })
        {
            root.Size = size;
            yield return true;
            foreach (bool s in StartRound())
            {
                yield return s;
            }

            InputRouter input = Screen<PracticeScreen>().Router;
            float scale = Math.Min(size.X / 1920f, size.Y / 1080f);
            var offset = new Vector2((size.X - (1920 * scale)) / 2, (size.Y - (1080 * scale)) / 2);
            foreach (Vector2 logical in new[] { new Vector2(0.5f, 96.5f), new Vector2(1919.5f, 1079.5f), new Vector2(960.25f, 540.75f) })
            {
                int before = input.Submitted;
                ClickWindow(offset + (logical * scale));
                Check(input.Submitted == before + 1, $"{size}: click at logical {logical} was not submitted");
                ShotRequest request = input.LastRequest!;
                Check(Math.Abs(request.X - (logical.X * 256)) <= 1 && Math.Abs(request.Y - (logical.Y * 256)) <= 1, $"{size}: logical {logical} became ({request.X}, {request.Y})");
            }

            int ignored = input.IgnoredOutsideArena;
            ClickWindow(offset + (new Vector2(500, 40) * scale));
            Check(input.IgnoredOutsideArena == ignored + 1, $"{size}: a HUD-band click was not ignored");
            if (offset.X >= 2)
            {
                ClickWindow(new Vector2(offset.X / 2, size.Y / 2f));
                Check(input.IgnoredOutsideArena == ignored + 2, $"{size}: a letterbox click was not ignored");
            }

            Key(Godot.Key.Escape);
            foreach (bool s in WaitFor<MainMenu>())
            {
                yield return s;
            }
        }

        foreach (bool s in StartRound())
        {
            yield return s;
        }

        root.Size = new Vector2I(1600, 900);
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        ResultsScreen resized = Screen<ResultsScreen>();
        Check(resized.Model.Result.AbortReason == "failure" && resized.Model.Record?.Summary.AbortDetail == SessionErrorCodes.DisplayChanged, "a resize did not abort with displayChanged");
        root.Size = original;
    }

    /// <summary>From the menu: Start, then advance to Running.</summary>
    private IEnumerable<bool> StartRound()
    {
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running"))
        {
            yield return s;
        }
    }

    /// <summary>A click in window pixels, transformed by the stretch like real OS input.</summary>
    private void ClickWindow(Vector2 windowPosition)
    {
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = windowPosition, GlobalPosition = windowPosition });
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = windowPosition, GlobalPosition = windowPosition });
    }

    private T Screen<T>()
        where T : Node =>
        Router.Current as T ?? throw new SmokeFailure($"expected {typeof(T).Name}, current is {Router.Current?.GetType().Name ?? "none"}");

    private IEnumerable<bool> WaitFor<T>()
        where T : Node
    {
        for (int i = 0; i < 10 && Router?.Current is not T; i++)
        {
            yield return true;
        }

        _ = Screen<T>();
    }

    private IEnumerable<bool> AdvanceUntil(Func<bool> condition, string what)
    {
        for (int i = 0; !condition(); i++)
        {
            if (i > 2_000)
            {
                throw new SmokeFailure($"timed out waiting for {what}");
            }

            _clock.Advance(FrameStepUs);
            yield return true;
        }
    }

    private void Click(Vector2 viewportPosition)
    {
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = viewportPosition, GlobalPosition = viewportPosition }, true);
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = viewportPosition, GlobalPosition = viewportPosition }, true);
    }

    private void Key(Key key)
    {
        GetViewport().PushInput(new InputEventKey { PhysicalKeycode = key, Pressed = true }, true);
        GetViewport().PushInput(new InputEventKey { PhysicalKeycode = key, Pressed = false }, true);
    }

    private static int CountDescendants<T>(Node node)
        where T : Node
    {
        int count = 0;
        foreach (Node child in node.GetChildren())
        {
            count += (child is T ? 1 : 0) + CountDescendants<T>(child);
        }

        return count;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new SmokeFailure(message);
        }
    }

    private sealed class SmokeFailure(string message) : Exception(message);
}
```

- [ ] **Step 2: Run** — `pwsh tools/smoke.ps1; "exit=$LASTEXITCODE"` → `SMOKE PASS`, `exit=0`, no `SMOKE NOTE`. The log contains one expected `WARNING: Session error: displayChanged …` from S9. No `precision-arena-smoke-*` folder remains under `$env:TEMP`.
- [ ] **Step 3: Commit** — `test: extend smoke harness with persistence, focus and display scenarios`

### Task 4: Manual checklist

**Files:** Create `docs/phase_1_test_checklist.md` · Modify `README.md`

- [ ] **Step 1: Write the checklist**
`docs/phase_1_test_checklist.md`:
````markdown
# Phase 1 manual test checklist (M5)

Manual checks from `Phase_1_Development_Plan.md` §7.1 that the automated suites can't cover. `pwsh tools/test.ps1` covers engine-free logic. `pwsh tools/smoke.ps1` covers scene flow, focus, persistence, and window-pixel mapping at five window sizes (S1–S9). The rows below need a person, a real window and real hardware.

Record the hardware for every run. A row the available hardware can't exercise is marked **not tested**, never passed.

## Run record

| Field | Value |
|---|---|
| Date | |
| Commit | |
| Build | editor run (`Godot --path client`) / debug export |
| Machine | CPU, GPU, driver, RAM |
| OS | Windows edition and build |
| Monitors | resolution, refresh rate, Windows scaling, arrangement |
| Mouse | model, polling rate |

## Play

| ID | Check | Expected | Result |
|---|---|---|---|
| P1 | Play Static Click from menu to results | Countdown 3-2-1 with ticks and a "go" tone; target visible; hit and miss feedback and sounds; results show score, accuracy and acquisition | |
| P2 | Play Moving Click from menu to results | Target moves smoothly and reflects at the walls; it never leaves the arena | |
| P3 | Hold the left button down | One shot per press; holding does not autofire | |
| P4 | Click the HUD band and outside the arena | No shot, no feedback ring | |
| P5 | Press R during countdown and during a round | A new countdown starts; no results screen | |
| P6 | Press Escape during a round | Back to the menu; History lists the round as aborted (left for the menu) | |
| P7 | Retry from results, and Menu → Start | The initiating click is never a shot | |

## Focus, display and input

| ID | Check | Expected | Result |
|---|---|---|---|
| D1 | Alt-Tab during a round | Results: "Round aborted: focus lost" | |
| D2 | Alt-Tab during the countdown | Menu: "Round cancelled: focus lost." | |
| D3 | F11 during a round | Ignored; the round continues | |
| D4 | F11 in the menu, then relaunch | Toggles fullscreen; the setting persists | |
| D5 | Drag the window title bar during a round | Round aborts (stall over 250 ms, or the window changed size) | |
| D6 | Win+Arrow snap or maximise during a round | Results: "the window changed size" | |
| D7 | Resize the window between rounds, then play | Arena letterboxes at 16:9; clicks hit where the cursor is | |
| D8 | Windows scaling 100% / 150% / 200% | Same as D7 at each scale; note which scales were tested | |
| D9 | 720p, 1080p, 1440p, 4K, ultrawide (or the nearest available) | Same as D7; letterbox bars never fire shots | |
| D10 | Multi-monitor: move the window to the other monitor between rounds | Plays normally; moving it during a round aborts | |
| D11 | Mouse polling rates 125 / 500 / 1000 Hz where available | Every press produces exactly one outcome (feedback ring recolours) | |

## Persistence

| ID | Check | Expected | Result |
|---|---|---|---|
| S1 | Change radius and lifetime, play, then check History | Shown as custom practice with its own personal best | |
| S2 | Make `%APPDATA%\Godot\app_userdata\Precision Arena\` read-only, then finish a round | Results show "Not saved: …"; the game keeps running | |
| S3 | Corrupt `practice_history_v1.json` by hand, then relaunch | Menu says the last good copy was restored; a `.corrupt-*` copy exists | |
| S4 | Turn on Save replays and finish a round | A file appears under `replays\`; at most 20 are kept | |
````

- [ ] **Step 2: Link it** — add to `README.md`, after the piece B spec line: `- [Phase 1 test checklist](docs/phase_1_test_checklist.md) — manual play, focus, display, input and persistence checks with the hardware used.`
- [ ] **Step 3: Run it once** on the dev machine with `& $env:PRECISION_ARENA_GODOT --path client`. Fill in the run record and every row, marking rows the hardware can't exercise as **not tested**. Commit the filled copy.
- [ ] **Step 4: Commit** — `docs: add Phase 1 manual test checklist`

### Task 5: Final verification (Branch 2)

**Files:** none (fix any failure in the task that owns the file)

- [ ] **Step 1:** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → Simulation `Passed: 295, Skipped: 1`, Protocol `Passed: 69`, ClientCore `Passed: 156`, ClientCore line coverage ≈ 96.3%, `exit=0`.
- [ ] **Step 2:** `dotnet build PrecisionArena.sln -warnaserror` and `dotnet build client/PrecisionArena.Client.sln -c Release` → both `0 Warning(s)`, `0 Error(s)`.
- [ ] **Step 3:** `& $env:PRECISION_ARENA_GODOT --headless --path client -- --m0-smoke; "exit=$LASTEXITCODE"` → `exit=0`.
- [ ] **Step 4:** `pwsh tools/smoke.ps1; "exit=$LASTEXITCODE"` → `SMOKE PASS`, `exit=0`.
- [ ] **Step 5:** `git diff main -- shared/Simulation shared/Protocol tests/fixtures` → empty. `git status --short` → clean.
- [ ] **Step 6:** The checklist run record is filled in and every row has a result or **not tested**.

### Verification (piece B)

| Spec requirement | Branch / task |
|---|---|
| ClientCore library, test project, coverage gate, architecture and source-scan tests | 1 / 1 |
| Ruleset resolution, custom-practice rules, `ToTick` floor, quantizer double check, HUD stats | 1 / 2 |
| Lifecycle, running step, SubmitShot order, one outcome per submit, finalize and self-check, projection, golden-fixture equality | 1 / 3 |
| Backlog 30/31, deadline stall, countdown stall, catch-up cap, stop and dispose semantics, exceptions, scheduling independence | 1 / 4 |
| Composition root, deferred router, menu, practice screen, HUD, feedback, audio, results, input routing, `--m0-smoke` kept | 1 / 5 |
| Smoke S1–S5, `tools/smoke.ps1`, harness excluded from release | 1 / 6 |
| Settings normalize and custom requests, summaries, bests, eviction, strict history format, five load cases, save failures, replays, recorder | 2 / 1 |
| Settings and history screens, record line on results, focus and display interrupts, F11 rule, `user://` boundary | 2 / 2 |
| Smoke S6–S9 (persistence, focus, relaunch and recovery, window-pixel mapping, resize abort) | 2 / 3 |
| Manual display/input/persistence checklist | 2 / 4 |

### Branch 2 done when
- [ ] Tasks 1–5 are checked, each task is its own conventional commit on `feature/m5-persistence-hardening`
- [ ] Bests are separated by configuration; malformed saves recover without losing the original; the display/input checklist has results; no shot is silently lost (one outcome per submit, tested)
- [ ] The PR states the local `tools/smoke.ps1` result and the checklist run, and Windows CI is green
