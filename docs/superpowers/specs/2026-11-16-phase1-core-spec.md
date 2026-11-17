# Phase 1 Piece A — Engine-free Core (M1–M3) Spec
2026-11-16 · PrecisionArena · Status: draft

Parent: `Phase_1_Development_Plan.md` (§2.2, §3, §4, §5.2, §6, §7.1). Where this spec is more specific, it wins for piece A.

## Problem & Goal
Phase 1 needs deterministic, engine-free rules that a Godot client (piece B) and a future server (P2) can share. Piece A delivers:
- **M1:** solution, build settings, lock files, test projects, PowerShell scripts, and a Windows CI job.
- **M2:** rules v1 with validation and a hash, version identifiers, the PRNG with pinned vectors, and Protocol DTOs with payload limits.
- **M3:** geometry, target generation and motion, `RoundSimulation`, the replay record and runner, and golden fixtures.

All of it can be built and tested on macOS. Golden fixtures must produce the same results on Windows x64, and CI checks this.

## Non-goals
- No Godot integration: `LocalPracticeSession`, `InputRouter`, `CoordinateMapper`, scenes, HUD, persistence, settings and history are piece B (M4–M5).
- No exports, performance work or protection research spikes: those are piece C (M6–M7).
- No networking, server, accounts, ranked play, wire encoding or Godot RPC.
- No central package management, `Directory.Packages.props`, analyzer packages, NativeAOT or trimming.
- No round-ID handling, clock mapping, catch-up caps or queue capacities. Those belong to the piece B adapter.
- No player-facing replay browser.

## Design
The `Simulation` and `Protocol` libraries are ordinary `net10.0` libraries. Neither references the other, and neither references Godot. `RoundSimulation` is a sealed class with mutable internal state. It advances only on ticks it is given and never reads a clock. Target positions come from closed-form integer formulas, and the PRNG uses explicit integer algorithms with pinned test vectors. Replays are versioned JSON.

Rejected alternatives:
- **Immutable per-tick snapshots:** an allocation every tick, and nothing needs the history.
- **xoshiro256\*\*:** it needs SplitMix64 for seeding anyway, so it adds nothing here.
- **Per-tick velocity stepping:** it is stateful and harder to verify in replay.
- **Binary hash canonical form:** fixtures can't be read, and it is no more stable.
- **Microsoft.Testing.Platform coverage:** gating on a threshold needs extra tooling.
- **A single root solution only:** Godot export needs `client/PrecisionArena.Client.sln`, as M0 proved.

## Units

### M1: build and test setup
| Unit | Purpose |
|---|---|
| `PrecisionArena.sln` (root) | Simulation, Protocol, both test projects and the Client. Used by `dotnet restore --locked-mode`. |
| `client/PrecisionArena.Client.sln` | Kept for the Godot editor and export. Gains Protocol. In both solutions the client's `Release` maps to Godot's `ExportRelease`. Godot.NET.Sdk has no `Release`; the M0 review fixed the client solution. |
| `Directory.Build.props` (root) | `Nullable=enable`, `ImplicitUsings=disable`, `TreatWarningsAsErrors=true`, `EnableNETAnalyzers=true`, `Deterministic=true`. Lock files are enabled only in the two test projects, the only ones with packages. A Godot export restores the client and libraries with a `win-x64` RID, and the editor build adds `GodotSharpEditor`, so their lock files fail `--locked-mode` (NU1004). Found during M1, Task 4. No TFM, RID, AOT, trimming or dynamic-loading settings. The client may override `TreatWarningsAsErrors` only if `Godot.NET.Sdk` emits warnings it can't fix. |
| `.editorconfig`, `.gitattributes` | LF for text, CRLF for `*.ps1`, `*.json` LF; binary for `*.png`, `*.ogg`, `*.wav`. |
| `tests/Simulation.Tests`, `tests/Protocol.Tests` | xUnit + `Microsoft.NET.Test.Sdk` + `xunit.runner.visualstudio` + `coverlet.msbuild`. Exact versions resolved from nuget.org at implementation time and pinned directly in each csproj. |
| `tools/build.ps1` | Locked restore, then a Debug build of the root solution. Exits non-zero on failure. |
| `tools/test.ps1` | Locked restore, then `dotnet test` per test project with coverlet: `Threshold=80`, `ThresholdType=line`, include only `[PrecisionArena.Simulation]*` and `[PrecisionArena.Protocol]*`. Writes logs to `artifacts/logs/`. |
| `.github/workflows/ci.yml` | `windows-latest`, `actions/setup-dotnet` with `global-json-file: global.json`, `pwsh tools/test.ps1`. Triggers on `pull_request` and pushes to `main`. No Godot. |
| `M0Probe` | Deleted in M2. `Main.cs` instead prints `RulesetHash.Compute(Ruleset.StaticClickV1)`, still uses its exported property and signal, and keeps the `--m0-smoke` behaviour: it compares the hash to the pinned literal and calls `GetTree().Quit(ok ? 0 : 1)`. The headless smoke check therefore still exits on its own. |

### M2: rules and contracts (`shared/Simulation/Rules`, `shared/Protocol`)
| Unit | Interface |
|---|---|
| `ArenaConstants` | `SubunitsPerUnit=256, Width=1920, Height=1080, HudHeight=96, Padding=16` (all `int`). Playable area in subunits: x ∈ [0, 491520), y ∈ [24576, 276480). |
| `TargetMode` | `enum { Static = 0, Moving = 1 }` |
| `Ruleset` | `sealed record Ruleset(int RulesetVersion, TargetMode Mode, int TickRate, int DurationTicks, int TargetRadius, int LifetimeTicks, int MoveSpeed)`, plus `static Ruleset StaticClickV1` = (1, Static, 120, 7200, 32, 120, 0) and `MovingClickV1` = (1, Moving, 120, 7200, 32, 120, 240). |
| `RulesetValidator` | `static IReadOnlyList<string> Validate(Ruleset r)`: an empty list means valid (rules below). |
| `RulesetHash` | `static string Compute(Ruleset r)`: lowercase hex SHA-256 (canonical form below). |
| `SimulationVersions` | `const int RulesetVersion = 1, SimulationVersion = 1, GeneratorVersion = 1, ArithmeticVersion = 1, ReplaySchemaVersion = 1` |
| `PracticeRngV1` | `PracticeRngV1(ulong seed)`, `ulong NextUInt64()`, `int NextInt32(int minInclusive, int maxExclusive)` |
| Protocol DTOs | `sealed record` types with `required init` scalar properties only: `SessionStartRequest`, `PublicRulesetDto`, `ShotRequest`, `ShotOutcomeDto`, `SessionSnapshot` (+ `VisibleTargetDto`), `SessionResultDto`, `SessionError`. `ProtocolVersion.Current = 1`. |
| `PayloadLimits` | Constants and `static string? Validate(ShotRequest)`, `Validate(SessionStartRequest)`: `null` means OK, otherwise a reason. |

### M3: simulation (`shared/Simulation/{Geometry,Targets,Round,Replay}`)
| Unit | Interface |
|---|---|
| `LogicalPoint` | `readonly record struct LogicalPoint(int X, int Y)`, in subunits |
| `TargetBounds` | `static (int MinCx, int MaxCx, int MinCy, int MaxCy) For(int radius)` |
| `CircleHitTest` | `static bool Contains(LogicalPoint center, int radius, LogicalPoint p)` |
| `TargetSpawn` | `readonly record struct TargetSpawn(int Id, int SpawnTick, int Cx, int Cy, int Dir)` |
| `ITargetSource` | `TargetSpawn Next(int id, int spawnTick)` |
| `PracticeTargetSource` | `(ulong seed, Ruleset rules)`; three draws per target |
| `ReplayTargetSource` | `(IReadOnlyList<TargetSpawn>)`; throws `InvalidOperationException` when it runs out |
| `TargetMotion` | `static int CenterX(TargetSpawn s, Ruleset r, int tick)` (closed form). Static mode returns `Cx`. |
| `AcceptedShot` | `readonly record struct AcceptedShot(int Sequence, int Tick, int X, int Y)` |
| `ShotStatus`, `RejectReason`, `AbortReason`, `RoundState` | enums (values below) |
| `ShotDecision` | `sealed record ShotDecision(int Sequence, int Tick, int X, int Y, ShotStatus Status, RejectReason? Reason, int? TargetId)` |
| `RoundResult` | `sealed record RoundResult(RoundState Terminal, AbortReason? AbortReason, int TerminalTick, int Hits, int Misses, int Expired, int Rejected, int Score, int AccuracyBasisPoints, int? MedianAcquisitionTicks, long? MeanAcquisitionTicksX1000)` |
| `RoundSimulation` | API below |
| `ReplayRecord` (+ `ReplayTarget`, `ReplayShot`, `ReplayTerminal`, `ReplayResult`) | JSON-mapped records |
| `ReplaySerializer` | `static string Serialize(ReplayRecord)`, `static ReplayRecord Deserialize(ReadOnlySpan<byte> utf8)`, `static ReplayRecord Deserialize(string json)` |
| `ReplayValidator` | `static void Validate(ReplayRecord r)`; throws `InvalidReplayException` |
| `ReplayRecorder` | `static ReplayRecord From(RoundSimulation sim, Ruleset rules, ulong? seed)` |
| `ReplayRunner` | `static ReplayReport Run(ReplayRecord r)`, returning `ReplayReport(IReadOnlyList<string> Mismatches)` with `bool Passed => Mismatches.Count == 0`. Unsupported versions throw `UnsupportedReplayException`. |

## Rules (normative)

### Ruleset validation
- `RulesetVersion == 1`
- `Mode` must be a defined value
- `TickRate` ∈ [1, 1000]
- `DurationTicks` ∈ [1, 3_600_000]
- `TargetRadius` ∈ [16, 64]
- `LifetimeTicks` ∈ [1, DurationTicks]
- Static mode: `MoveSpeed == 0`
- Moving mode: `MoveSpeed` ∈ [1, 4096], and `MoveSpeed*256 % TickRate == 0`. The divisibility check runs only when `TickRate` is already valid, so the validator never divides by zero and never throws.

Each violation adds one message naming the field. Building a `RoundSimulation` with an invalid ruleset throws `ArgumentException` with the joined messages.

### Rules hash
The canonical form is UTF-8 with no BOM and `\n` line endings. Each line is `key=value` with the value as an invariant decimal integer, in this order: `rulesetVersion`, `mode` (integer), `tickRate`, `durationTicks`, `targetRadius`, `lifetimeTicks`, `moveSpeed`. Every line, including the last, ends with `\n`. The hash is `SHA256.HashData` as lowercase hex. Both preset hashes are pinned as literals in tests on first implementation, after a review. The hash identifies a configuration; it does not detect tampering.

### PracticeRngV1 (SplitMix64)
```
NextUInt64: s += 0x9E3779B97F4A7C15; z = s;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return z ^ (z >> 31);
NextInt32(min, max): requires min < max, (long)max - min <= int.MaxValue
  uint n = (uint)(max - min); uint t = (uint)(0u - n) % n;
  loop { uint r = (uint)(NextUInt64() >> 32); ulong m = (ulong)r * n;
         if ((uint)m >= t) return min + (int)(m >> 32); }
```
The seed is the initial state. All arithmetic is `unchecked` `ulong`. Pinned vectors were verified independently with a Python port on 2026-11-16:
- seed 0: `0xE220A8397B1DCDAF, 0x6E789E6AA1B965F4, 0x06C45D188009454F`
- seed 1: `0x910A2DEC89025CC1, 0xBEEB8DA1658EEC67, 0xF893A2EEFB32555E`
- seed 0, `NextInt32(0,10)` ×3 → `8, 4, 0`
- seed 0, `(12288,479233)` ×3 → `424745, 213787, 24631`
- seed 0, `(0,2)` ×3 → `1, 0, 0`
- seed 0, `(0,1431655766)` ×5 → `1264597011, 617799544, 37844061, 1389968781, 468617817`. Here `t = 1431655764`, so the 5th raw draw is rejected and the 5th value comes from the 6th raw draw. This vector exercises the rejection loop.

### Geometry
For radius `r` in logical units, `R = r*256`. Legal centres are inclusive: `MinCx=(r+16)*256`, `MaxCx=(1920-r-16)*256`, `MinCy=(96+r+16)*256`, `MaxCy=(1080-r-16)*256`. For r=32: x ∈ [12288, 479232], y ∈ [36864, 264192].

Hit test: `dx=(long)p.X-c.X; dy=(long)p.Y-c.Y; dx*dx+dy*dy <= (long)R*R`, which counts a point exactly on the edge as inside.

A shot outside the playable rectangle is rejected with `OutOfBounds` before the hit test.

### Spawn
For each target, in a fixed order: `cx = NextInt32(MinCx, MaxCx+1)`, `cy = NextInt32(MinCy, MaxCy+1)`, `dir = NextInt32(0,2) == 0 ? -1 : +1`. Both modes always make all three draws. Target IDs start at 0 and increase by 1 for each spawn.

### Moving motion
```
v = MoveSpeed*256/TickRate (512 for v1); S = MaxCx - MinCx; P = 2S;
s0 = cx0 - MinCx; t = tick - spawnTick;
long u = s0 + (long)dir*v*t; long m = ((u % P) + P) % P;
cx(t) = MinCx + (int)(m <= S ? m : P - m); cy is constant.
```
If `S == 0`, the target is pinned at `MinCx`. This can't happen for r ≤ 64, but the guard prevents division by zero. For r=32 starting at `s0=0` with `dir=+1`, tick 912 lands exactly on the wall (`cx=MaxCx`) and tick 913 is `MaxCx-512`.

### RoundSimulation
```
RoundSimulation(Ruleset rules, ITargetSource targets)  // validates; spawns target 0 at tick 0; CurrentTick = 0
int CurrentTick { get; }
RoundState State { get; }                  // Running | Completed | Aborted
void AdvanceTo(int tick)                   // tick < CurrentTick → ArgumentOutOfRangeException; no-op when not Running
ShotDecision Submit(AcceptedShot shot)
void Abort(AbortReason reason)             // Running → Aborted at CurrentTick; otherwise no-op
RoundResult Result { get; }                // InvalidOperationException while Running
IReadOnlyList<TargetSpawn> TargetEvents { get; }
IReadOnlyList<ShotDecision> Decisions { get; }
TargetSpawn? ActiveTarget { get; }         // for presentation (piece B)
int CenterXOf(TargetSpawn s, int tick)     // = TargetMotion.CenterX(s, rules, tick)
```
`AdvanceTo(tick)` processes each boundary `b` from `CurrentTick+1` to `tick` in order:
1. If `b >= DurationTicks`, the round is Completed with `TerminalTick = DurationTicks`. Stop.
2. If a target is active and `b >= spawnTick + LifetimeTicks`, the target expires (`Expired++`) and the next spawn is scheduled for `b+1`.
3. If `b == scheduledSpawn`, the next target is spawned from the source.

`lastSequence` starts at `-1`, so the first legal sequence is `0`. A shot that passes rule 2 sets `lastSequence = shot.Sequence`, even if a later rule rejects it. Each sequence number can therefore be used only once.

**Terminal state is final:** once `State != Running`, `Submit` returns Rejected / `RoundNotActive`. That decision is not appended to `Decisions` and does not change any counter, so `Result` never changes after the round ends.

`Submit(shot)` returns the first matching outcome in this order:
1. `State != Running` → Rejected / `RoundNotActive` (not recorded, as described above)
2. `shot.Sequence <= lastSequence` → Rejected / `SequenceNotIncreasing`
3. `shot.Tick < CurrentTick` → Rejected / `Retroactive`
4. `shot.Tick >= DurationTicks` → advance to `DurationTicks`, which completes the round, then Rejected / `RoundNotActive`. This decision is not recorded either, because the round is already terminal.
5. Otherwise advance to `shot.Tick`, then:
   - A Hit or Miss was already recorded at this tick → Rejected / `TickAlreadyUsed`
   - The shot is outside the playable rectangle → Rejected / `OutOfBounds`
   - An active target contains the point → **Hit**: consume the target and schedule the spawn for `tick+1`
   - Otherwise → **Miss**

A shot whose sequence is not increasing does not update `lastSequence`. Every decision made while Running, including rejections, is appended to `Decisions` and counted in `Rejected`. Only a Hit or Miss uses up a tick's one-shot slot.

**`Retroactive` is a defensive check.** The piece B adapter must drain queued shots in `(tick, sequence)` order *before* it calls `AdvanceTo(clockHorizon)`. Because callback times are monotonic, a correct adapter never produces a `Retroactive` rejection. A replay re-submits only the recorded shots, not the adapter's `AdvanceTo` calls, so a `Retroactive` rejection caused by an external advance does not reproduce. The runner would show that as a decision mismatch, which is the intended signal of an adapter bug.

**Hit-test guard:** `CircleHitTest` returns `false` early when `|dx|` or `|dy|` exceeds `R`, so extreme `int` inputs can't overflow `long`. Results are unchanged for every input inside the playable area.

Gap ticks:
- A hit at tick t leaves no target at t; the replacement spawns at t+1.
- A target expires at `t_e = spawn + Lifetime`, so there is no target during `t_e`; the replacement spawns at `t_e+1`.
- A shot during a gap tick is a Miss.

Results:
- `AccuracyBasisPoints = Hits+Misses == 0 ? 0 : (int)((long)Hits*10000/(Hits+Misses))` (floored). Every product is widened to `long` before multiplying, so nothing overflows up to `DurationTicks = 3_600_000`. A checked `int` multiply is not allowed.
- `Score = (int)checked(100L*Hits)`: at most 360,000,000, which fits in an `int`.
- Acquisition time for each hit is `hitTick - spawnTick`
- Median is the lower median; null when there are no hits
- Mean is `sum*1000/hits` (floored); null when there are no hits

Enum values:
- `ShotStatus { Hit, Miss, Rejected }`
- `RejectReason { RoundNotActive, SequenceNotIncreasing, Retroactive, TickAlreadyUsed, OutOfBounds }`
- `AbortReason { Restart, FocusLoss, Menu, TimingDiscontinuity, QueueOverflow, Failure }`
- `RoundState { Running, Completed, Aborted }`

### Replay format
System.Text.Json options:
- `JsonNamingPolicy.CamelCase`
- `WriteIndented = true`
- `JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false)`, so numeric or undefined enum values are rejected
- `UnmappedMemberHandling = Disallow`
- `NumberHandling = Strict`
- `RespectNullableAnnotations = true` and `RespectRequiredConstructorParameters = true`. Every record property is a positional constructor parameter, so a missing field or an explicit `null` on a non-nullable field throws `JsonException`.
- `MaxDepth = 16`
- `NewLine = "\n"`, so indented output is byte-identical on Windows and macOS
- `seed` is written as a decimal string, or `null` for an event-based replay. It is formatted with `ulong.ToString(CultureInfo.InvariantCulture)` and parsed with `ulong.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture)` through a custom converter. A leading sign, whitespace or exponent is rejected.

**Size limit:** `ReplaySerializer.Deserialize(ReadOnlySpan<byte> utf8)` is the primary API. It rejects input over 4 MiB (4,194,304 bytes) before parsing. The `string` overload checks `Encoding.UTF8.GetByteCount` against the same limit.

**Structural validation (`ReplayValidator.Validate(ReplayRecord)`):** this runs after deserialization and before any simulation. Any violation throws `InvalidReplayException` with the path and the reason.
- The ruleset passes `RulesetValidator`.
- `targets.Count ≤ DurationTicks + 1`, and the ids run 0..n-1 in order.
- Each target has `spawnTick` ∈ [0, DurationTicks), and `cx`/`cy` within `TargetBounds.For(radius)`.
- `dir` ∈ {-1, +1}.
- `shots.Count ≤ DurationTicks + 1024`, and every shot `tick` ≥ 0.
- `x`/`y` are any `int`; out-of-bounds coordinates become `OutOfBounds` decisions.
- Terminal: `completed` requires `abortReason == null` and `tick == DurationTicks`. `aborted` requires `abortReason != null` and `tick` ∈ [0, DurationTicks). `running` is invalid.
- Event-based (`seed == null`) requires at least 1 target. When a `ReplayTargetSource` runs out during replay, the runner catches it and reports the mismatch `targets: source exhausted at id N`. It does not crash.

Fields: `replaySchemaVersion, rulesetVersion, simulationVersion, generatorVersion, arithmeticVersion, rulesetHash, ruleset{…7 fields}, seed, targets[{id, spawnTick, cx, cy, dir}], shots[{sequence, tick, x, y, status, reason, targetId}], terminal{state, abortReason, tick}, result{hits, misses, expired, rejected, score, accuracyBasisPoints, medianAcquisitionTicks, meanAcquisitionTicksX1000}`.

A recorded replay holds only the decisions made while the round was Running, as described under RoundSimulation. Every recorded shot therefore comes before the terminal event.

`ReplayRunner.Run` works in this order:
1. Check all five versions. A failure throws `UnsupportedReplayException`, naming the field, the value found and the value supported.
2. Run `ReplayValidator`. A failure throws `InvalidReplayException`.
3. Check `rulesetHash == RulesetHash.Compute(ruleset)`. A mismatch is reported, and the run continues.
4. Build the source: `PracticeTargetSource(seed, rules)` when `seed` is set, otherwise `ReplayTargetSource(targets)`.
5. Replay each shot, in recorded order, as `AcceptedShot(sequence, tick, x, y)`. If the simulation stops being Running before every recorded shot has been submitted, report `shots[i]: round ended early` and stop replaying shots.
6. Apply the terminal state. For Completed, call `AdvanceTo(DurationTicks)`. For Aborted, call `AdvanceTo(terminal.tick)` and then `Abort(abortReason)`.
7. Compare, in order:
   - `terminal.state`, `abortReason` and `tick` against `Result`
   - the spawned targets (count and every field)
   - the decisions (count and every field)
   - every result field

   Each difference adds one human-readable mismatch, such as `shots[3].status: expected hit, got miss`.

### Golden fixtures (`tests/fixtures/golden_rounds/`, `tests/fixtures/invalid_payloads/`)
1. **Hand-authored and independent of the code:**
   - `static_zero_shots.json`: seed 0, a completed round with no shots.
   - `moving_three_shots.json`: seed 0. Positions and outcomes are computed by hand or by script from the pinned vectors and formulas above. The computation is recorded in `tests/fixtures/README.md`.
2. **Generated:** `static_all_miss`, `static_mixed`, `moving_mixed`, `moving_wall_reflection`, `aborted_restart` and `event_based_static`. These are written by a test only when `PA_WRITE_FIXTURES=1`, committed and reviewed as a diff. Otherwise that test is skipped, and the replay tests fail if a fixture is missing. CI never sets the variable.
3. **Must fail:**
   - `unsupported_schema.json` (`replaySchemaVersion: 99`) must throw `UnsupportedReplayException`.
   - `invalid_payloads/*.json` are malformed DTO payloads that the Protocol tests must reject.

## Data & API
Everything is pure in-memory C#. There is no disk or network I/O except fixture files read by tests and `ReplaySerializer` working on strings.

Protocol DTOs are all `sealed record` types with `required init` properties. Coordinates are `int` subunits, and strings are non-null unless marked `?`.
- `PublicRulesetDto { int RulesetVersion; int Mode; int TickRate; int DurationTicks; int TargetRadius; int LifetimeTicks; int MoveSpeed; }`
- `SessionStartRequest { int SchemaVersion; string RulesetId; string InputCategory; PublicRulesetDto? CustomRules; }`. `RulesetId` ∈ {`static_click_v1`, `moving_click_v1`, `custom_practice`}. `CustomRules` must be non-null exactly when `RulesetId == "custom_practice"`; this is how the parent §4.1 custom radius and lifetime reach the session.
- `ShotRequest { long RoundId; int Sequence; long CallbackTimestampUs; int X; int Y; long LastSnapshotId; }`
- `VisibleTargetDto { int Id; int Cx; int Cy; int Radius; }`
- `SessionSnapshot { long RoundId; string State; int Tick; long SnapshotId; string RulesHash; IReadOnlyList<VisibleTargetDto> Targets; int Hits; int Misses; int Expired; }`. There is no seed field and no schedule.
- `ShotOutcomeDto { long RoundId; int Sequence; int AcceptedTick; string Status; string? Reason; int? TargetId; int Hits; int Misses; }`
- `SessionResultDto { long RoundId; string Origin; string Terminal; string? AbortReason; string RulesHash; int RulesetVersion; int SimulationVersion; int ProtocolVersion; int Hits; int Misses; int Expired; int Rejected; int Score; int AccuracyBasisPoints; int? MedianAcquisitionTicks; long? MeanAcquisitionTicksX1000; }`
- `SessionError { string Code; string Message; }`

`PayloadLimits` constants: `MaxStringLength = 64`, `MaxMessageLength = 256`, `MaxVisibleTargets = 4`, and the coordinate bounds below. Each `static string? Validate(T dto)` takes a nullable argument, returns `"null payload"` for null, never throws, and returns the first failing rule:
- **`ShotRequest`:** `RoundId ≥ 0`, `Sequence ≥ 0`, `CallbackTimestampUs ≥ 0`, `LastSnapshotId ≥ 0`, `X` ∈ [0, 491520), `Y` ∈ [24576, 276480)
- **`SessionStartRequest`:**
  - `SchemaVersion == ProtocolVersion.Current`
  - `RulesetId` is in the set above
  - `InputCategory` is 1–32 printable ASCII characters
  - the `CustomRules` presence rule above
  - when `CustomRules` is present, structural ranges only: `RulesetVersion == 1`, `Mode` ∈ {0, 1}, `TickRate` ∈ [1, 1000], `TargetRadius` ∈ [16, 64], `LifetimeTicks ≥ 1`, `DurationTicks` ∈ [1, 3_600_000], `MoveSpeed` ∈ [0, 4096]

  Full semantic validation stays with `RulesetValidator` in Simulation, which the piece B adapter calls after mapping.
- **`SessionSnapshot`, `ShotOutcomeDto`, `SessionResultDto`, `SessionError`:** every string is non-null and within its length limit, `Targets.Count ≤ MaxVisibleTargets`, and every count is ≥ 0. `SessionResultDto.Origin == "LocalPractice"`. `Targets` may not contain a null entry. These four types are produced by the session, not by clients, and the client only displays them. Numeric range checks on their ticks, IDs, coordinates and statistics are left to P2, which will validate server-to-client data if it ever crosses an untrusted boundary (M2 security review, 2026-11-16).

Neither the DTOs nor `PayloadLimits` reference Simulation.

## Security
Practice is offline, so there is no authentication, ownership check, rate limiting or write chain. Trust-boundary rules for piece A:
- Validate every external input at its boundary: `RulesetValidator`, `PayloadLimits`, and replay deserialization with strict options and version checks.
- Use only checked or `long` arithmetic in score and geometry, so overflow is impossible.
- No DTO carries a seed, a score claim or a hit claim. `SessionResultDto.Origin` is fixed to `LocalPractice` and grants no trust.
- Replays are untrusted input:
  - `Deserialize` throws `JsonException` on malformed input, or on missing or null required fields.
  - Input over 4 MiB in UTF-8 bytes throws `InvalidReplayException` before parsing.
  - `ReplayValidator` bounds every count, tick, coordinate and enum before any simulation runs.
  - Running out of event targets is reported as a mismatch, not a crash.
- **P2 handoff (M3 security review, 2026-11-17).** A replay that passes `ReplayRunner` is only *consistent with its own ruleset and targets*. It is not evidence of a legitimate round. Before a server verifies uploaded replays, P2 must:
  - pin the expected `Ruleset` and require a server-issued seed, rejecting `seed: null` from clients;
  - cap the length of the mismatch list and add per-upload duration and concurrency limits, because the work is O(duration);
  - re-serialize a replay before hashing or deduplicating its bytes. The serializer accepts some non-canonical spellings (enum-name case, comma-combined enum names, leading zeros in seeds), and the validator still gates the resulting values.

## Testing
- **Unit tests (xUnit):**
  - geometry: centre, exact radius, one subunit outside, playable-area edges
  - RNG vectors
  - bounds for r = 16, 32, 64
  - motion: wall ticks, negative direction, large t
  - ruleset validation and the pinned hashes
  - every `Submit` rejection path
  - tick semantics: tick 7199 scores and tick 7200 is rejected; exact expiry tick; same-tick duplicate; hit then the gap tick
  - result statistics: zero shots gives 0 basis points; lower median; a maximum-duration statistics test with `DurationTicks = 3_600_000` and hits on every other tick, which must not overflow
  - sequences: 0 is accepted first; a sequence rejected for `OutOfBounds` or `Retroactive` cannot be reused
  - `Submit` after `Abort` or after completion: the decision isn't recorded and `Result` doesn't change
  - DTO limits, null payloads, `CustomRules` presence rules, and the invalid payload fixtures
  - replay validation: missing field, explicit null, numeric enum, oversized input, out-of-bounds target, `dir = 0`, invalid terminal combination, an event-based replay running out of targets
- **Scheduling independence:** the same shot list is driven through `AdvanceTo` step patterns that mimic 30/60/144/240 FPS frame boundaries, plus random chunking. Decisions and results must be identical.
- **Replay:** every golden fixture passes `ReplayRunner` with zero mismatches; the unsupported fixture throws.
- **Architecture:** each test project asserts that its library's `GetReferencedAssemblies()` contains neither the other library nor `GodotSharp`.
- **Coverage:** at least 80% line coverage of Simulation and Protocol, enforced by `tools/test.ps1`.
- **Done means:**
  - `pwsh tools/test.ps1` passes on macOS locally and in Windows CI on each PR
  - the client still builds and the M0 headless smoke still exits 0 (the plan pins that command)
  - each milestone is one PR merged to `main`

## Decisions
| Question | Choice | Why |
|---|---|---|
| Phase 1 split | A = M1–M3, B = M4–M5, C = M6–M7 | Core first; Windows work is grouped in C |
| Git policy | `feature/<name>` branch + reviewed PR | Keeps `main` deployable |
| M0 scaffold | Committed first (`c05a137`) | Base for M1 |
| Windows box | Not yet; start A now | A is engine-free |
| Branches in A | One per milestone | Smaller reviewable PRs |
| CI | Tests only, `windows-latest` only | macOS runners cost 10× on a private repo; the Mac runs locally, so CI gives cross-OS determinism evidence |
| Coverage | 80% enforced | Global rule |
| Determinism core | SplitMix64 + Lemire, integer closed-form motion, canonical key=value SHA-256, versioned JSON replay | Decided by the Fable architect; vectors verified independently |
| Expiry gap | Replacement spawns at `expiryTick+1` | Matches §4.1 "next target appears on the following tick", symmetric with hits |
| Codex spec challenge | All 11 findings accepted and fixed: sequence initial value, terminal finality, replay terminal ordering and comparison, strict replay validation, UTF-8 byte limit, full DTO contracts, divide-by-zero guard, invariant seed encoding, `long` widening, custom-practice rules in `SessionStartRequest`, smoke exit kept. A vector that exercises RNG rejection was added. | Each one was checked against the spec and the parent plan |
| CPM | Not used | Godot.NET.Sdk's implicit versioned references conflict (NU1008 risk); only two projects consume packages |

## Assumptions
- PowerShell 7 (`pwsh`) runs the scripts on both macOS and Windows.
- The client and libraries have no lock files (see M1 `Directory.Build.props`). The client's packages are pinned by `Godot.NET.Sdk/4.7.2`, and the libraries have no packages.
- `.gitignore` already covers `bin/`, `obj/`, `.godot/`, `artifacts/`.
- `.uid` and `.import` sidecars are committed.

## Open Questions
None.
