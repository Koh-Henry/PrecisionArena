# Gameplay Refinements Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a sensitivity setting with a game-drawn cursor, the "Moving: any direction" and "Chaos" modes, and three extensible circle cursor looks plus a player-supplied image, without disturbing existing modes, records or replays.

**Architecture:** New target motion lives in the integer-only `shared/Simulation` (closed form for straight lines, a seeded per-target stepper for Chaos), recorded in replay schema 2 while Static and Moving keep schema 1 byte for byte. Pure input, settings and image rules live in `shared/ClientCore` under the coverage gate. The Godot client adds a look registry (`client/features/cursor`), a practice pointer that captures the mouse, a hardware menu pointer, and the regrouped Settings screen.

**Tech Stack:** Godot 4.7.2 .NET (Compatibility renderer), C# / .NET SDK 10.0.403, xUnit + coverlet, PowerShell 7, Python 3 (independent fixture generator), GDScript (research probe only).

**Spec:** `docs/superpowers/specs/2026-11-23-gameplay-refinements-design.md`

## Global Constraints

- Work on branch `feature/gameplay-refinements` (cut from `696b592`). Never push; never switch branches.
- Godot 4.7.2 .NET, Compatibility renderer, Windows 11 x64, .NET SDK 10.0.403, PowerShell 7. Load Godot in every PowerShell call that needs it: `$env:PRECISION_ARENA_GODOT = [Environment]::GetEnvironmentVariable('PRECISION_ARENA_GODOT','User')`. A smoke run may end with `WARNING: N ObjectDB instances were leaked at exit`; that is benign. The gate is exit 0 plus `SMOKE PASS`.
- **Simulation:** integer arithmetic only, with no `float`/`double`, no clock and no engine. The same inputs give byte-identical replays.
- **Unchanged:** every existing golden fixture stays byte-identical. Preset hashes stay pinned: StaticClickV1 `ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c`, MovingClickV1 `5f92777218e8c00094c8843123846d74515832f804d9c8c73a2fbf4405a6abc3`. The `Ruleset` record's shape and the canonical hash form stay as they are.
- **Strict formats:** serializers keep rejecting unknown fields and checking versions. `ProtocolVersion` stays 1.
- **Boundaries:** ClientCore keeps the 80% line-coverage gate (`pwsh tools/test.ps1`). Views never reference Simulation types (ArchitectureTests).
- **Performance:** frame P99 ≤ 6.94 ms at the 144 FPS target. 120 Hz simulation per-tick P99 < 0.5 ms.
- **Exports:** the output file list in `tools/export_allowlist.json` is exact. Built-in looks add no asset files. Player images live only in user data.
- **Sensitivity:** 0.10–5.00 in steps of 0.01, default 1.00, stored as hundredths 10–500 (default 100). Cursor delta in arena logical units = device counts × sensitivity.
- **Cursor:** size 16–96 arena units in steps of 4, default 40. Default look `ring`.
  - Trail: off by default. It draws positions from the last 120 ms, with copies scaling from 60% to 100% size and fading up to 25% opacity, newest strongest.
  - Menu pointer: capped at 128 px, hotspot at the centre.
- **Custom image:** PNG only, ≤ 1 MiB, 16–512 px on each side, stored at `<data>/cursors/custom.png`. Note text: `Custom images may look blurry or off at some sizes.`
- **Moving: any direction:** 240 units/s within 1%, lifetime 120 ticks, mirror bounce.
- **Chaos:**
  - Speed 60–720 units/s, change timer 18–60 ticks, steering at most 20 units/s per tick (2400 units/s²), snap 1 in 3.
  - Lifetime = duration (7200), one target at a time, the next target on the tick after a hit.
  - Scoring unchanged; the best is the highest score.
- **Presets:** `moving_any_click_v1` = (1, MovingAny, 120, 7200, 32, 120, 240). `chaos_click_v1` = (1, Chaos, 120, 7200, 32, 7200, 720).
- **History:** the file goes to schema 2 and still reads schema 1.
- **New Godot scripts:** run `& $env:PRECISION_ARENA_GODOT --headless --path client --import` once and commit each generated `.cs.uid`.
- **Files:** keep LF line endings.
- **Commits:** Conventional Commits (`type: lowercase imperative summary`, no period). Commit as the repository's configured git identity only. No `--author`, no AI attribution, no Co-Authored-By trailer, no `--no-verify`.

## Review Focus

1. **A "decompression bomb" PNG** (a tiny file declaring 20000×20000 px) must be rejected from its header before Godot decodes it. Task 9 (`CustomCursorImageRules`) and Task 10 (import order).
2. **Alt-Tab, focus loss or a window resize in the middle of a round** must leave the Windows pointer visible and free, every time. Task 12 smoke checks `Input.MouseMode == Visible` after each exit path.
3. **A high-rate mouse** (8 kHz, accumulation off) sends hundreds of motion events per frame. The trail must stay bounded and allocation-free. Task 9 (`CursorTrail` capacity and allocation test).
4. **A hand-edited `settings.cfg`** with sensitivity 7, size 37, or look `../x` must load as defaults for those fields, with the reset message. Task 9 tests.
5. **Leaving Settings while the preview has hidden the mouse** (via Escape, Back or focus loss) must restore the visible pointer. Task 11 smoke.

---

### Task 1: Raw mouse input probe (research spike + user check)

Gates Task 12 only. Tasks 2–11 and 13 go ahead regardless.

**Files:**
- Create: `research/mouse_probe/project.godot`, `research/mouse_probe/probe.tscn`, `research/mouse_probe/probe.gd`, `research/mouse_probe/README.md`

- [ ] **Step 1: Write the probe.** It's a minimal Godot 4.7 GDScript project with no C#, opened with `Godot --path research/mouse_probe`.
  - `probe.gd` on the root `Node2D` handles three keys:
    - **Space** toggles `Input.mouse_mode` between `MOUSE_MODE_CAPTURED` and `MOUSE_MODE_VISIBLE`.
    - **R** resets the totals.
    - **Escape** quits.
  - It sums `InputEventMouseMotion.screen_relative` separately for captured and visible mode, plus the event count.
  - It shows the mode, both X/Y totals and the counts in a `Label`.
- [ ] **Step 2: Write `README.md`** with the procedure and an empty results table:
  - **Setup.** Mark two points 10 cm apart on the desk.
  - **Run A:** Windows pointer speed 10/11 with "Enhance pointer precision" on. In captured mode, move A→B once slowly and once fast, resetting between moves. Do the same in visible mode.
  - **Run B:** pointer speed 6/11 with precision off. Repeat the captured moves.
  - **Pass:** all four captured totals agree within ±5%, and the visible fast and slow totals differ by more than 10% in Run A, which shows that acceleration is visible to the probe.
- [ ] **Step 3: Smoke the probe headless.** Run `& $env:PRECISION_ARENA_GODOT --headless --path research/mouse_probe --quit-after 60`. Expected: exit 0, no script errors.
- [ ] **Step 4: Commit:** `chore: add a raw mouse input probe for the capture check`.
- [ ] **Step 5 (controller → user, non-blocking):** ask the user to run the procedure and paste the totals. Record them in the README's table, then commit `docs: record the raw mouse input check`. If the check fails, Task 12 stops and the controller brings alternatives back to the user (spec §1).

---

### Task 2: Moving: any direction in the simulation

**Files:**
- Modify: `shared/Simulation/Rules/TargetMode.cs`, `shared/Simulation/Rules/Ruleset.cs`, `shared/Simulation/Rules/RulesetValidator.cs`, `shared/Simulation/Targets/TargetMotion.cs`, `shared/Simulation/Targets/PracticeTargetSource.cs`, `shared/Simulation/Round/RoundSimulation.cs`
- Create: `shared/Simulation/Targets/Directions.cs`, `shared/Simulation/Geometry/IntMath.cs`
- Test: `tests/Simulation.Tests/MovingAnyTests.cs`

**Interfaces:**
- Produces:
  - `TargetMode { Static = 0, Moving = 1, MovingAny = 2, Chaos = 3 }`. Chaos is declared here and validated in Task 3.
  - `Ruleset.MovingAnyClickV1`.
  - `Directions.Count = 256`, `Directions.Scale = 16384`, `int Directions.Cos(int heading)`, `int Directions.Sin(int heading)`, `(long X, long Y) Directions.Scaled(long magnitude, int heading)`.
  - `long IntMath.RoundDiv(long numerator, long denominator)`, which rounds half away from zero (denominator > 0).
  - `LogicalPoint TargetMotion.Center(TargetSpawn s, Ruleset r, int tick)`. It covers Static, Moving and MovingAny, and throws `InvalidOperationException` for Chaos. `TargetMotion.CenterX` keeps its signature and returns `Center(...).X`.
  - `LogicalPoint RoundSimulation.CenterOf(TargetSpawn spawn, int tick)` (closed-form modes) and `LogicalPoint? RoundSimulation.ActiveCenter` (the active target's centre at `CurrentTick`). `CenterXOf` stays as `CenterOf(...).X`.
  - For MovingAny, `TargetSpawn.Dir` holds the heading in [0, 256).

- [ ] **Step 1: Write the failing tests** in `MovingAnyTests.cs`:

```csharp
[Fact] public void Direction_table_is_rounded_cosine()
{
    for (int k = 0; k < Directions.Count; k++)
    {
        Assert.Equal((int)Math.Round(16384 * Math.Cos(2 * Math.PI * k / 256), MidpointRounding.AwayFromZero), Directions.Cos(k));
        Assert.Equal(Directions.Cos((k + 192) & 255), Directions.Sin(k));
    }
    Assert.Equal(16384, Directions.Cos(0)); Assert.Equal(0, Directions.Cos(64)); Assert.Equal(11585, Directions.Cos(32)); Assert.Equal(16384, Directions.Sin(64));
}

[Theory, InlineData(3, 2, 2), InlineData(-3, 2, -2), InlineData(5, 4, 1), InlineData(-5, 4, -1), InlineData(6, 4, 2), InlineData(-6, 4, -2)]
public void RoundDiv_rounds_half_away_from_zero(long n, long d, long expected) => Assert.Equal(expected, IntMath.RoundDiv(n, d));

[Fact] public void MovingAny_preset_is_pinned_and_valid()
{
    Assert.Equal(new Ruleset(1, TargetMode.MovingAny, 120, 7200, 32, 120, 240), Ruleset.MovingAnyClickV1);
    Assert.Empty(RulesetValidator.Validate(Ruleset.MovingAnyClickV1));
    Assert.Contains("MoveSpeed must be in [1, 4096] for MovingAny mode", RulesetValidator.Validate(Ruleset.MovingAnyClickV1 with { MoveSpeed = 0 }));
}

[Fact] public void Every_heading_moves_at_240_units_per_second_within_one_percent()
{
    for (int h = 0; h < Directions.Count; h++)
    {
        (long vx, long vy) = Directions.Scaled(512, h); // 240 u/s × 256 / 120 = 512 subunits per tick
        Assert.InRange(Math.Sqrt(vx * vx + vy * vy), 512 * 0.99, 512 * 1.01);
    }
}

[Fact] public void Generator_draws_cx_cy_heading()
{
    var rng = new PracticeRngV1(0);
    var b = TargetBounds.For(32);
    int cx = rng.NextInt32(b.MinCx, b.MaxCx + 1), cy = rng.NextInt32(b.MinCy, b.MaxCy + 1), heading = rng.NextInt32(0, 256);
    Assert.Equal(new TargetSpawn(0, 0, cx, cy, heading), new PracticeTargetSource(0, Ruleset.MovingAnyClickV1).Next(0, 0));
}

[Fact] public void Closed_form_matches_a_stepped_mirror_reference_and_stays_in_bounds()
{
    // For seeds 1..50: spawn = PracticeTargetSource(seed, MovingAnyClickV1).Next(0, 0); (vx, vy) = Directions.Scaled(512, spawn.Dir).
    // Reference per tick: x += vx; if (x < MinCx) { x = 2*MinCx - x; vx = -vx; } if (x > MaxCx) { x = 2*MaxCx - x; vx = -vx; } (same for y).
    // Assert TargetMotion.Center(spawn, rules, t) == reference after t steps, for every t in 0..1200.
}

[Fact] public void Shots_hit_the_moving_centre_including_y()
{
    // sim = new RoundSimulation(MovingAnyClickV1, new PracticeTargetSource(1, rules)); sim.AdvanceTo(30);
    // LogicalPoint c = sim.ActiveCenter!.Value; Assert Hit for Submit(new AcceptedShot(0, 30, c.X, c.Y)).
    // Over seeds 1..20, at least one active target has ActiveCenter.Y != spawn Cy at tick 30.
}
```

- [ ] **Step 2: Run** `dotnet test tests/Simulation.Tests --filter FullyQualifiedName~MovingAnyTests`. Expected: build FAILS, because `TargetMode.MovingAny`, `Directions` and `IntMath` are not defined.
- [ ] **Step 3: Implement.**
  - **`Directions`.** A literal `static ReadOnlySpan<short>`-style table (or `int[]`) of the 256 values `round(16384·cos(2πk/256))`, generated once by the implementer and pasted in. The test above pins it.
    - `Sin(k) = Cos((k + 192) & 255)`.
    - `Scaled(m, h) = (RoundDiv(m·Cos(h), 16384), RoundDiv(m·Sin(h), 16384))`.
  - **`TargetMotion`.** Extract the existing reflection formula into `private static int Reflect(int start, long velocityPerTick, long elapsed, int min, int max)`, keeping the exact arithmetic so Moving is unchanged.
    - Moving: velocity `Dir · MoveSpeed·256/TickRate` on X; Y = Cy.
    - MovingAny: X and Y each use `Reflect` with `Directions.Scaled(MoveSpeed·256/TickRate, Dir)`.
  - **Generator.** `PracticeTargetSource` draws cx, cy, then: Static/Moving `dir ∈ {−1, 1}` (unchanged); MovingAny `heading = NextInt32(0, 256)`.
  - **`RoundSimulation.IsInside`** uses `ActiveCenter`.
  - **`RulesetValidator`.** MovingAny reuses Moving's speed rules with the mode name in the message (`MoveSpeed must be in [1, 4096] for MovingAny mode`, `MoveSpeed*256 must be divisible by TickRate`).
- [ ] **Step 4: Run** `dotnet test tests/Simulation.Tests`. Expected: all pass, including the existing golden and motion tests unchanged.
- [ ] **Step 5: Commit:** `feat: add the any-direction moving mode to the simulation`.

---

### Task 3: Chaos in the simulation

**Files:**
- Create: `shared/Simulation/Targets/ChaosMotion.cs`
- Modify: `shared/Simulation/Targets/TargetSpawn.cs`, `shared/Simulation/Targets/PracticeTargetSource.cs`, `shared/Simulation/Round/RoundSimulation.cs`, `shared/Simulation/Rules/Ruleset.cs`, `shared/Simulation/Rules/RulesetValidator.cs`, `shared/Simulation/Geometry/IntMath.cs`
- Test: `tests/Simulation.Tests/ChaosTests.cs`

**Interfaces:**
- Consumes: `Directions`, `IntMath.RoundDiv`, `RoundSimulation.ActiveCenter` (Task 2).
- Produces:
  - `TargetSpawn(int Id, int SpawnTick, int Cx, int Cy, int Dir, ulong MotionSeed = 0)`. For Chaos, `Dir = 0`.
  - `Ruleset.ChaosClickV1`.
  - `long IntMath.CeilSqrt(long value)`.
  - `readonly record struct ChaosState(long XQ8, long YQ8, long VxQ8, long VyQ8, long DxQ8, long DyQ8, int Timer)`.
  - `sealed class ChaosMotion` with:
    - Constants: `SpeedMinQ8 = 32_768`, `SpeedMaxQ8 = 393_216`, `AccelQ8 = 10_923`, `TimerMin = 18`, `TimerMax = 60`, `SnapOneIn = 3`, `RequiredTickRate = 120`, `TopSpeed = 720`.
    - Constructors: `ChaosMotion(TargetSpawn spawn, Ruleset rules)` and `ChaosMotion(Ruleset rules, ChaosState state, ulong rngSeed)`, the second for tests.
    - Members: `ChaosState State`, `LogicalPoint Center`, `int Changes`, `int Snaps`, `int Bounces`, `void Step()`.
  - All velocities are in Q8 subunits per tick (1/256 subunit).

- [ ] **Step 1: Write the failing tests** in `ChaosTests.cs`:
  - `Chaos_preset_is_pinned_and_valid`: `Ruleset.ChaosClickV1 == new(1, TargetMode.Chaos, 120, 7200, 32, 7200, 720)` and is valid.
  - `Chaos_rules_are_fixed`:
    - `TickRate = 60` gives `TickRate must be 120 for Chaos mode`.
    - `MoveSpeed = 240` gives `MoveSpeed must be 720 for Chaos mode`.
    - `LifetimeTicks = 120` gives `LifetimeTicks must equal DurationTicks for Chaos mode`.
  - `CeilSqrt` theory: 0→0, 1→1, 2→2, 4→2, 5→3, 16→4, 17→5, 1_000_000_000_000→1_000_000, 1_000_000_000_001→1_000_001.
  - `Generator_draws_cx_cy_motion_seed`: replicate with `PracticeRngV1(0)`: cx, cy, then `NextUInt64()`. Expected `new TargetSpawn(0, 0, cx, cy, 0, seed)`.
  - `Same_seed_same_path` / `Different_seed_different_path`, over 7200 `Step()`s.
  - `Stays_in_bounds_and_under_top_speed`: seeds 1..200 × 7200 steps. The centre stays within `TargetBounds.For(32)`, and `Vx² + Vy² ≤ SpeedMaxQ8²` after every step.
  - `Changes_every_18_to_60_ticks_and_snaps_about_a_third`: per seed, `Changes ∈ [119, 400]` over 7200 steps. Over seeds 1..100, `Snaps / Changes ∈ [0.30, 0.37]`.
  - `Steering_is_rate_limited`: across steps where `Snaps` and `Bounces` didn't change, `|Δv| ≤ AccelQ8 + 2`.
  - `Bounce_mirrors_and_points_away`:
    - Construct with `ChaosState(XQ8: MinCx*256 + 100, YQ8: 150_000*256, VxQ8: -60_000, VyQ8: 0, DxQ8: -60_000, DyQ8: 0, Timer: 10)`, then `Step()`. `MinCx` is in subunits.
    - `State.XQ8 >= MinCx*256`, `State.VxQ8 > 0`, `State.DxQ8 > 0`, `Bounces == 1`.
  - `Round_chaos_targets_never_expire_and_respawn_on_the_next_tick`:
    - After `AdvanceTo(7199)` on a Chaos sim, `TargetEvents.Count == 1`.
    - In another sim, a hit at tick 100 on `ActiveCenter` spawns target 1 at tick 101 with a fresh path.
    - A completed round reports `Expired == 0`.
  - `ActiveCenter_equals_an_independent_stepper`: `new ChaosMotion(spawn, rules)` stepped `t − SpawnTick` times equals `sim.ActiveCenter` at tick t.
  - `CenterOf_throws_for_chaos`.
- [ ] **Step 2: Run** `dotnet test tests/Simulation.Tests --filter FullyQualifiedName~ChaosTests`. Expected: build FAILS, because `ChaosMotion` is not defined.
- [ ] **Step 3: Implement `ChaosMotion`.** Exact order of operations, which the independent Python generator in Task 4 copies:

```
rng = new PracticeRngV1(spawn.MotionSeed); min/max = TargetBounds.For(radius) << 8 (Q8)
Draw(): h = rng.NextInt32(0, 256); s = rng.NextInt32(SpeedMinQ8, SpeedMaxQ8 + 1); return Directions.Scaled(s, h)   // heading drawn before speed
init:  pos = (Cx << 8, Cy << 8); v = Draw(); d = Draw(); timer = rng.NextInt32(TimerMin, TimerMax + 1)
Step:  if (--timer == 0) { d = Draw(); timer = rng.NextInt32(TimerMin, TimerMax + 1); Changes++;
                           if (rng.NextInt32(0, SnapOneIn) == 0) { v = d; Snaps++; } }
       e = d - v; if (e.x² + e.y² > AccelQ8²) { len = CeilSqrt(e.x² + e.y²); e = (e.x * AccelQ8 / len, e.y * AccelQ8 / len); }  // C# truncating division
       v += e
       s2 = v.x² + v.y²; if (s2 > SpeedMaxQ8²) { len = CeilSqrt(s2); v = (v.x * SpeedMaxQ8 / len, v.y * SpeedMaxQ8 / len); }
       pos += v
       per axis: if (p < min) { p = 2*min - p; v = +|v|; d = +|d|; Bounces++ } else if (p > max) { p = 2*max - p; v = -|v|; d = -|d|; Bounces++ }
Center = (int)(pos.x >> 8), (int)(pos.y >> 8)
```

  - **`RoundSimulation`** keeps a `ChaosMotion? _chaos` for the active Chaos target. Per tick `b` in `AdvanceTo`: the completion check, then expiry (which never fires for Chaos), then `_chaos?.Step()` if the active target spawned before `b`, then the scheduled spawn. `Spawn` creates `_chaos` for Chaos, and a hit clears it.
  - **`ActiveCenter`** returns `_chaos.Center` for Chaos, or the closed form otherwise.
  - **The generator** draws `MotionSeed = NextUInt64()` after cx and cy for Chaos.
- [ ] **Step 4: Run** `dotnet test tests/Simulation.Tests`. Expected: all pass.
- [ ] **Step 5: Commit:** `feat: add the chaos mode to the simulation`.

---

### Task 4: Replays and golden rounds for the new modes

**Files:**
- Modify: `shared/Simulation/Replay/ReplayRecord.cs`, `ReplayRecorder.cs`, `ReplayRunner.cs`, `ReplayValidator.cs`, `shared/Simulation/Rules/SimulationVersions.cs`, `tests/Simulation.Tests/FixtureWriter.cs`, `tests/Simulation.Tests/GoldenReplayTests.cs`, `tests/fixtures/README.md`
- Create: `tests/fixtures/golden_rounds/moving_any_three_shots.json`, `chaos_three_shots.json` (Python), `moving_any_mixed.json`, `chaos_mixed.json` (C# writer)
- Test: `tests/Simulation.Tests/ReplaySerializationTests.cs`, `ReplayValidatorTests.cs`, `GoldenReplayTests.cs`

**Interfaces:**
- Consumes: `TargetSpawn.MotionSeed`, `ActiveCenter` (Tasks 2–3).
- Produces:
  - `ReplayTarget(int Id, int SpawnTick, int Cx, int Cy, int Dir, ulong? MotionSeed = null)`. `MotionSeed` carries `[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]` and is written as a decimal string.
  - `SimulationVersions.ReplaySchemaVersion = 2` (the newest), and `int SimulationVersions.ReplaySchemaFor(TargetMode mode)`, which is 1 for Static and Moving and 2 otherwise. The other versions stay 1.

- [ ] **Step 1: Write the failing tests:**
  - `Static_and_moving_replays_keep_schema_1_and_no_motionSeed`: serialized JSON contains `"replaySchemaVersion": 1` and does not contain `motionSeed`.
  - `Chaos_replay_round_trips_with_motionSeed_as_a_string`: a recorded Chaos round with one hit serializes `"motionSeed": "`, deserializes to an equal record (compare targets element-wise), and `ReplayRunner.Run(...).Passed`.
  - `MovingAny_replay_round_trips_and_runs`, with schema 2.
  - Validator rejections, each an `InvalidReplayException` whose message starts with the path:
    - schema 1 with a Chaos ruleset → `replaySchemaVersion: …`
    - schema 2 with Static → `replaySchemaVersion: …`
    - MovingAny dir 256 → `targets[0].dir: 256 is not a heading in [0, 256)`
    - Chaos dir 1 → `targets[0].dir: must be 0 for chaos`
    - Chaos without a seed → `targets[0].motionSeed: required for chaos`
    - Static with a seed → `targets[0].motionSeed: only chaos targets have one`
  - Runner: schema 3 throws `UnsupportedReplayException` with `replaySchemaVersion: found 3, supported 1-2`. Update any existing assertion on the old `supported 1` text.
  - Golden: add the four new names to `RoundFixtures`, and pin `MovingAnyHash` and `ChaosHash` (`RulesetHash.Compute` of each preset) as literals once the Python generator prints the same values.
- [ ] **Step 2: Run** `dotnet test tests/Simulation.Tests --filter "FullyQualifiedName~Replay|FullyQualifiedName~Golden"`. Expected: FAIL (missing `MotionSeed`, missing fixtures).
- [ ] **Step 3: Implement.**
  - The recorder copies `MotionSeed` (null unless Chaos) and writes `ReplaySchemaFor(rules.Mode)`.
  - The runner accepts schema 1 or 2, round-trips `MotionSeed` in `ToSpawns`, and compares `motionSeed` in `CompareTargets`.
  - The validator checks the schema against the mode and applies the per-mode dir and seed rules above. Static and Moving keep the `-1 or +1` message.
- [ ] **Step 4: Extend the Python generator** in `tests/fixtures/README.md`. It is independent and imports nothing from the repo.
  - The cosine table is computed with `math.cos`, rounded half away from zero.
  - Python's `//` floors, but C# division truncates toward zero. Port `RoundDiv` and the steering and clamp divisions with explicit sign handling: `q = abs(a) // b; q = q if a >= 0 else -q`.
  - Spawn draws per mode, `center` for `moving_any`, a port of `ChaosMotion` (Step 3 pseudocode), stepping inside `advance` in the same order as `RoundSimulation`, and `replaySchemaVersion` per mode.
  - Chaos targets carry `motionSeed` as a string.
  - It writes:
    - `moving_any_three_shots` (seed 0): hit at tick 10 on the computed centre, hit at tick 14 on target 1, miss at tick 20 at `(0, 24576)`.
    - `chaos_three_shots` (seed 0): hit at tick 30 on target 0, hit at tick 200 on target 1 (spawned at 31), miss at tick 250 at the corner. Expected result: 2 hits, 1 miss, 0 expired.
  - It prints all four preset hashes.
  - Run the README's command. Expected: the existing hand-authored files are unchanged (`git diff --exit-code` on them) and the two new files are written.
- [ ] **Step 5: Extend `FixtureWriter`.** The `Mixed` helper aims with `sim.ActiveCenter`. Add:
  - `Write(directory, "moving_any_mixed", Mixed(Ruleset.MovingAnyClickV1, seed: 4, step: 41, aimEvery: 3, recordedSeed: 4))`
  - `Write(directory, "chaos_mixed", Mixed(Ruleset.ChaosClickV1, seed: 5, step: 45, aimEvery: 2, recordedSeed: 5))`

  Regenerate with `$env:PA_WRITE_FIXTURES='1'; dotnet test tests/Simulation.Tests --filter FullyQualifiedName~FixtureWriter`. Expected: `git diff --exit-code` on every pre-existing fixture is empty, and the two new files appear.
- [ ] **Step 6: Run** `pwsh tools/test.ps1`. Expected: exit 0. Simulation passes with ≥ 80% coverage.
- [ ] **Step 7: Commit:** `feat: record the new modes in replays and add golden rounds`.

---

### Task 5: Protocol accepts the new modes

**Files:**
- Modify: `shared/Protocol/PayloadLimits.cs`, `tests/Protocol.Tests/PayloadLimitsTests.cs`, `tests/Protocol.Tests/InvalidPayloadFixtureTests.cs`
- Create: `tests/fixtures/invalid_payloads/start_custom_mode_out_of_range.json` (custom practice with `"mode": 4`)

**Interfaces:**
- Produces: `RulesetId` ∈ {`static_click_v1`, `moving_click_v1`, `moving_any_click_v1`, `chaos_click_v1`, `custom_practice`}, and custom `Mode` ∈ [0, 3], with the message `CustomRules.Mode must be 0 to 3`.

- [ ] **Step 1: Write failing tests.**
  - Both new ids validate with `CustomRules` null.
  - A custom request with Mode 3 passes the structural checks.
  - Mode 4 returns `CustomRules.Mode must be 0 to 3`.
  - The new fixture is listed in `InvalidPayloadFixtureTests` with that message.
- [ ] **Step 2: Run** `dotnet test tests/Protocol.Tests`. Expected: FAIL.
- [ ] **Step 3: Implement** the two literals and the range in `PayloadLimits`.
- [ ] **Step 4: Run** `dotnet test tests/Protocol.Tests`. Expected: PASS.
- [ ] **Step 5: Commit:** `feat: accept the new practice modes in start requests`.

---

### Task 6: Practice catalog, history and labels for four modes

**Files:**
- Create: `shared/ClientCore/Session/PracticeModes.cs`
- Modify: `shared/ClientCore/Session/RulesetCatalog.cs`, `shared/ClientCore/Session/LocalPracticeSession.cs` (snapshot ~lines 430–451 and `SnapshotKey`), `shared/ClientCore/Persistence/PracticeHistory.cs`, `shared/ClientCore/Persistence/HistoryJson.cs`, `shared/ClientCore/Session/HudStats.cs` (`DisplayFormat.Configuration`)
- Test: `tests/ClientCore.Tests/CatalogAndInputTests.cs`, `SettingsAndHistoryTests.cs`, `HistoryStoreTests.cs`, `SessionShotTests.cs`

**Interfaces:**
- Produces:
  - `PracticeMode { Static = 0, Moving = 1, MovingAny = 2, Chaos = 3 }`.
  - `RulesetCatalog.MovingAnyClickV1Id`, `RulesetCatalog.ChaosClickV1Id`.
  - `PracticeModes` (`static class PracticeModes`) with `IReadOnlyList<PracticeMode> All` (in enum order) and these names:

    | Member | Static | Moving | MovingAny | Chaos |
    |---|---|---|---|---|
    | `string MenuName(PracticeMode)` | "Static Click" | "Moving Click (side to side)" | "Moving: any direction" | "Chaos" |
    | `string ShortName(PracticeMode)` | "Static" | "Moving" | "Moving: any direction" | "Chaos" |
    | `string HistoryName(PracticeMode)` | "static" | "moving" | "moving_any" | "chaos" |

    Plus `bool TryParseHistoryName(string, out PracticeMode)` and `PracticeMode FromTargetMode(TargetMode)`.
  - `PracticeSummary.MovingAnyMode = "moving_any"`, `ChaosMode = "chaos"`.
  - `HistoryJson.SchemaVersion = 2`.

- [ ] **Step 1: Write failing tests.**
  - **Catalog:**
    - `PresetFor` and `PresetIdFor` cover all four modes, and `TryResolve` resolves both new ids.
    - `PracticeRequests.For(Chaos)` and `For(Chaos, 32, 300)` give the preset `chaos_click_v1`. `For(Chaos, 40, 300)` gives custom rules with radius 40 and lifetime 7200.
    - A custom Chaos request with lifetime 120 fails with `custom chaos practice may change only targetRadius`. A custom MovingAny request with lifetime 300 succeeds.
  - **Names:** every `PracticeModes` name matches the table, and history names round-trip.
  - **Session:** over the first 60 ticks of a MovingAny round (test entropy), the presented target's `Cy` takes more than one value, and every `(Cx, Cy)` equals what the simulation reports. Chaos does the same.
  - **History:**
    - `PracticeSummary.From` on a Chaos round gives mode `chaos` and lifetime 7200.
    - `HistoryJson` writes schema 2 and reads schema 1 documents.
    - A schema-1 document containing a `chaos` entry is invalid.
    - A schema-2 `chaos` entry with lifetime 120 fails with `lifetimeTicks must be 7200 for chaos`. `moving_any` keeps the 60–360 range.
  - **`DisplayFormat.Configuration`:** a custom Chaos round shows `Chaos · r=40, until hit`, a preset MovingAny round shows `Moving: any direction`, and Static stays `Static`.
- [ ] **Step 2: Run** `dotnet test tests/ClientCore.Tests`. Expected: FAIL.
- [ ] **Step 3: Implement.**
  - **Snapshots** take `Cx` and `Cy` from `sim.ActiveCenter`, and `SnapshotKey` gains `int TargetCy`.
  - **`TryCustom`**, for Chaos: the candidate with the preset's radius must equal the preset. The radius range check stays, and the lifetime range check is skipped.
  - **`HudStats`/`DisplayFormat`** use `PracticeModes` instead of the `moving ? … : …` branches.
- [ ] **Step 4: Run** `pwsh tools/test.ps1`. Expected: exit 0, and ClientCore ≥ 80%.
- [ ] **Step 5: Commit:** `feat: add the new modes to the practice catalog and history`.

---

### Task 7: Four modes in the menu and history screens

**Files:**
- Modify: `client/features/menu/MainMenu.cs` (mode row), `client/features/history/HistoryScreen.cs` (filter), `client/diagnostics/SmokeTest.cs`

**Interfaces:**
- Consumes: `PracticeModes.All`, `MenuName`, `HistoryName` (Task 6).
- Produces: `MainMenu.ModeButtons` (`IReadOnlyList<Button>`, in `PracticeModes.All` order). It replaces `StaticButton`/`MovingButton`, so update the smoke references.

- [ ] **Step 1: Add smoke scenario S14** in `SmokeTest.cs`. For MovingAny and for Chaos: select the mode button, start, wait for `running`, advance to results, and check:
  - `Terminal == completed`.
  - `round.SelfCheck.Passed`.
  - For Chaos, the result's `Expired == 0`.
  - The history filter has 5 items: "All" plus the four menu names.
- [ ] **Step 2: Run smoke.** Run `pwsh tools/smoke.ps1`, with Godot loaded. Expected: FAIL (`ModeButtons` missing).
- [ ] **Step 3: Implement.** Build the mode toggles from `PracticeModes.All` with `MenuName`. The history filter lists "All" plus the menu names and maps them through `HistoryName`.
- [ ] **Step 4: Run** `pwsh tools/smoke.ps1`. Expected: exit 0 and `SMOKE PASS`.
- [ ] **Step 5: Commit:** `feat: show the new modes in the menu and history`.

---

### Task 8: Cursor look registry and the three built-in looks

**Files:**
- Create: `client/features/cursor/ICursorLook.cs`, `CleanRingLook.cs`, `SoftGlowLook.cs`, `AccentRingLook.cs`, `CursorLooks.cs` (+ `.cs.uid` each)
- Modify: `client/diagnostics/SmokeTest.cs`

**Interfaces:**
- Produces:

```csharp
public interface ICursorLook
{
    string Id { get; }
    string DisplayName { get; }
    /// <summary>Draws centred at <paramref name="centre"/>; <paramref name="diameter"/> in the canvas's units;
    /// <paramref name="pixel"/> = canvas units per screen pixel (line widths are in screen pixels); opacity 0..1.</summary>
    void Draw(CanvasItem canvas, Vector2 centre, float diameter, float pixel, float opacity);
}

public static class CursorLooks
{
    public const string DefaultId = "ring";
    public static IReadOnlyList<ICursorLook> All { get; }      // the one ordered list: ring, glow, accent (custom added in Task 10)
    public static IReadOnlySet<string> Ids { get; }
    public static ICursorLook Resolve(string id);               // unknown id → the "ring" look
}
```

- [ ] **Step 1: Add smoke scenario S15.**
  - `CursorLooks.All` ids are exactly `["ring", "glow", "accent"]` in order, with display names "Clean ring", "Soft glow" and "Accent ring".
  - `Resolve("nope").Id == "ring"`.
  - A throwaway `Node2D` whose `_Draw` calls each look's `Draw` at sizes 16, 40 and 96 and opacities 1 and 0.25 renders for one frame without errors (`GD` error count unchanged).
- [ ] **Step 2: Run smoke.** Expected: FAIL (types missing).
- [ ] **Step 3: Implement the looks** from the spec §2 table, with widths × `pixel`:
  - **ring:** a 5 px black ring at 75% opacity, then a 3 px white ring, and a 2.5 px white aim dot.
  - **glow:** a radial `GradientTexture2D` with stops 0 → white at 10% opacity, 0.72 → `(1, 0.925, 0.98)` at 28%, 0.88 → white at 95%, 1 → `(1, 0.78, 0.94)` at 0%. Draw it with `DrawTextureRect` and add the aim dot.
  - **accent:** halo arcs in `#40E0FF` at 9 px and 15% opacity, then 6 px and 25%, then a 3 px ring, and a cyan aim dot.

  Run `--import` and commit the `.uid` files.
- [ ] **Step 4: Run** `pwsh tools/smoke.ps1`. Expected: `SMOKE PASS`.
- [ ] **Step 5: Commit:** `feat: add the cursor look registry and the built-in looks`.

---

### Task 9: Mouse and cursor settings, cursor maths and image rules

**Files:**
- Modify: `shared/ClientCore/Settings/PracticeSettings.cs`, `client/persistence/SettingsStore.cs`, `client/features/settings/SettingsScreen.cs` (only the `Normalize` call), `client/features/menu/MainMenu.cs` (custom label)
- Create: `shared/ClientCore/Input/VirtualCursor.cs`, `shared/ClientCore/Input/CursorTrail.cs`, `shared/ClientCore/Settings/CustomCursorImageRules.cs`
- Test: `tests/ClientCore.Tests/MouseAndCursorSettingsTests.cs`, `tests/ClientCore.Tests/VirtualCursorTests.cs`

**Interfaces:**
- Consumes: `CursorLooks.Ids` (Task 8), `PracticeModes` (Task 6).
- Produces:
  - **`PracticeSettings`** gains four parameters appended after `SaveReplays`: `int SensitivityHundredths, string CursorLook, int CursorSize, bool CursorTrail`.
    - Constants: `MinSensitivityHundredths = 10`, `MaxSensitivityHundredths = 500`, `DefaultSensitivityHundredths = 100`, `MinCursorSize = 16`, `MaxCursorSize = 96`, `CursorSizeStep = 4`, `DefaultCursorSize = 40`, `DefaultCursorLook = "ring"`.
    - Members: `double Sensitivity`, `(PracticeSettings, IReadOnlyList<string>) Normalize(IReadOnlySet<string> knownCursorLooks)` (which replaces the parameterless overload), `static int? ParseSensitivity(string text)`, `static string FormatSensitivity(int hundredths)`, `string? CustomLabel(PracticeMode mode)`.
  - **`VirtualCursor(int sensitivityHundredths)`** with `double X`, `double Y`, `void StartAt(double localX, double localY)`, `void Move(double deviceDx, double deviceDy)`, `void Place(double x, double y)`, and constants `MaxX = 1920 − 1/256` and `MaxY = 1080 − 1/256`. The fallback centre is (960, 588).
  - **`CursorTrail`** with `Capacity = 64`, `WindowUs = 120_000`, `void Add(long timestampUs, float x, float y)`, `void Prune(long nowUs)`, `void Clear()`, `int Count`, and `TrailPoint this[int index]` (oldest first). `readonly record struct TrailPoint(long TimestampUs, float X, float Y)`.
  - **`CustomCursorImageRules`** with `MaxBytes = 1_048_576`, `MinSide = 16`, `MaxSide = 512`, `static string? CheckLength(long bytes)`, `static bool TryReadPngSize(ReadOnlySpan<byte> data, out int width, out int height)` (signature plus IHDR at bytes 8–23), and `static string? CheckPng(ReadOnlySpan<byte> data)`.
    - Messages: `The image is larger than 1 MiB.`, `The file is not a PNG image.`, `The image must be 16 to 512 pixels on each side.`
  - **`settings.cfg` keys:** `[mouse] sensitivity_hundredths`, `[cursor] style`, `[cursor] size`, `[cursor] trail`.

- [ ] **Step 1: Write failing tests:**

```csharp
[Fact] public void New_defaults()
{
    var d = PracticeSettings.Defaults;
    Assert.Equal((100, "ring", 40, false), (d.SensitivityHundredths, d.CursorLook, d.CursorSize, d.CursorTrail));
}

[Theory, InlineData(9, 100), InlineData(501, 100), InlineData(10, 10), InlineData(500, 500)]
public void Sensitivity_out_of_range_resets(int value, int expected) { /* Normalize(Known); Reset contains "SensitivityHundredths" iff value != expected */ }

[Theory, InlineData(37, 40), InlineData(12, 40), InlineData(100, 40), InlineData(96, 96), InlineData(16, 16)]
public void Cursor_size_must_be_on_the_step_grid(int value, int expected) { /* Reset contains "CursorSize" iff changed */ }

[Fact] public void Unknown_or_hostile_look_ids_reset_to_ring()
{   // Known = {"ring","glow"}; "../x", "", "nope" → "ring" + "CursorLook" in Reset; "glow" kept
}

[Theory, InlineData("1.234", 123), InlineData("0.05", 10), InlineData("9", 500), InlineData("2.5", 250), InlineData("abc", null), InlineData("NaN", null), InlineData("1,5", null)]
public void ParseSensitivity_clamps_and_rounds(string text, int? expected) => Assert.Equal(expected, PracticeSettings.ParseSensitivity(text));

[Fact] public void FormatSensitivity_has_two_decimals() { Assert.Equal("1.00", PracticeSettings.FormatSensitivity(100)); Assert.Equal("1.23", PracticeSettings.FormatSensitivity(123)); }

[Fact] public void Chaos_custom_label_ignores_lifetime()
{   // Defaults with { TargetRadius = 40 }.CustomLabel(Chaos) == "Custom practice: radius 40, until hit";
    // Defaults with { LifetimeTicks = 300 }.CustomLabel(Chaos) is null; .CustomLabel(Static) starts with "Custom practice: radius 32, lifetime 2.50 s"
}
```

  - **`VirtualCursorTests`:**
    - `StartAt(100, 200)` gives (100, 200). `StartAt(-5, 300)`, `StartAt(1920, 500)` and `StartAt(double.NaN, 1)` give (960, 588).
    - With sensitivity 150, `Move(10, -4)` from (100, 200) gives (115, 194).
    - `Move(1e6, 1e6)` gives `(MaxX, MaxY)`, and `ArenaQuantizer.TryQuantize(MaxX, MaxY)` is true with (491519, 276479). `Move(-1e6, -1e6)` gives (0, 0).
    - `Move(double.NaN, 5)` changes nothing.
    - A position in the HUD band (y = 40) is reachable, and `TryQuantize` rejects it.
  - **`CursorTrailTests`:**
    - 10,000 `Add`s leave `Count ≤ 64`, newest last.
    - `Prune(now)` drops points older than `now − 120_000`.
    - After a warm-up, 1,000 `Add` + `Prune` calls allocate 0 bytes (`GC.GetAllocatedBytesForCurrentThread`).
  - **`CustomCursorImageRules` tests:** build headers with a helper `PngHeader(int w, int h)` (8-byte signature, `00 00 00 0D`, `IHDR`, big-endian w and h, 5 zero bytes).
    - 64×64 passes.
    - 20000×20000, 8×8 and 513×16 fail with the side message.
    - `"GIF89a…"` and a 10-byte buffer fail with the not-a-PNG message.
    - `CheckLength(1_048_577)` fails with the size message. `CheckLength(1_048_576)` passes.
- [ ] **Step 2: Run** `dotnet test tests/ClientCore.Tests`. Expected: build FAILS.
- [ ] **Step 3: Implement.**
  - `ParseSensitivity` uses `double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, …)`, rejects non-finite values, clamps to [0.10, 5.00], then applies `Math.Round(v * 100, MidpointRounding.AwayFromZero)`.
  - `SettingsStore` reads and writes the new keys, with missing keys taking their defaults, and calls `Normalize(CursorLooks.Ids)`. `SettingsScreen.Leave` passes `CursorLooks.Ids`.
  - `MainMenu` shows `settings.CustomLabel(mode)` for the selected mode.
- [ ] **Step 4: Run** `pwsh tools/test.ps1` and `pwsh tools/smoke.ps1`. Expected: both pass, ClientCore ≥ 80%, and S8 (settings and history persistence) still passes.
- [ ] **Step 5: Commit:** `feat: add mouse and cursor settings with the cursor maths`.

---

### Task 10: Custom image look and the menu pointer

**Files:**
- Create: `client/features/cursor/CustomCursorImage.cs`, `client/features/cursor/CustomImageLook.cs`, `client/features/cursor/MenuPointer.cs` (+ `.uid`)
- Modify: `client/features/cursor/CursorLooks.cs`, `client/app/AppServices.cs`, `client/app/Main.cs`, `client/diagnostics/SmokeTest.cs`

**Interfaces:**
- Consumes: `CustomCursorImageRules`, the settings fields (Task 9), `ICursorLook` (Task 8).
- Produces:
  - **`CustomCursorImage(string dataDirectory)`:**
    - `string StoredPath` = `<data>/cursors/custom.png`.
    - `Texture2D? Texture`, `Image? Image`.
    - `string? Load()`: null on success or when no file exists, otherwise a message.
    - `string? Import(string sourcePath)`: null on success, else a rule message, or `The image could not be read.` on a decode failure.
  - **`CursorLooks`:** `All` adds a `custom` look ("Custom image"), and a new `CursorLooks.Init(CustomCursorImage custom)` hooks it up. `Resolve("custom")` returns `ring` when no texture is loaded.
  - **`AppServices.CustomCursor`** (`CustomCursorImage`), loaded at startup. A load failure joins the startup message as `Custom cursor image could not be loaded; Clean ring is used.`
  - **`MenuPointer`** (a `Node` under Main):
    - `void Apply(PracticeSettings settings)` and `string? AppliedLookId`.
    - It renders the resolved look through a transparent `SubViewport` (`RenderTargetUpdateMode.Once`) at `min(128, max(8, round(CursorSize × arenaScale)))` px, with `arenaScale = min(window.X/1920, window.Y/1080)`.
    - It then calls `Input.SetCustomMouseCursor(image, Input.CursorShape.Arrow, centre)`.
    - The custom look uses `Image` resized directly.
    - It is applied at startup, on `Root.SizeChanged`, and after `UpdateSettings`. Any failure falls back to `Input.SetCustomMouseCursor(null)`.

- [ ] **Step 1: Add smoke scenario S16.** It uses temp PNG files written with `Image.CreateEmpty(...).SavePng`, plus raw bytes for the bad cases.
  - A valid 64×64 file imports, the stored file exists, `Resolve("custom").Id == "custom"`, and `MenuPointer.AppliedLookId == "custom"` after `Apply`.
  - Bad files return their messages and leave the stored file untouched: 600×600, a 20000×20000 header-only file, non-PNG bytes, and a file over 1 MiB.
  - Deleting the stored file and calling `Load()` makes `Resolve("custom")` fall back to `ring`.
- [ ] **Step 2: Run smoke.** Expected: FAIL.
- [ ] **Step 3: Implement.** `Import` validates in this order: `FileInfo.Length` → `CheckLength`; read bytes → `CheckPng` (header only, before any decode); `Image.LoadPngFromBuffer`. It then writes to `custom.png.tmp`, moves the temp file over `custom.png`, and loads the texture. The original path is never read again.
- [ ] **Step 4: Run** `pwsh tools/smoke.ps1`. Expected: `SMOKE PASS`.
- [ ] **Step 5: Commit:** `feat: add the custom image cursor and the menu pointer`.

---

### Task 11: Regrouped Settings screen with the cursor preview

**Files:**
- Modify: `client/features/settings/SettingsScreen.cs`, `client/diagnostics/SmokeTest.cs`
- Create: `client/features/settings/CursorPreview.cs` (+ `.uid`)

**Interfaces:**
- Consumes: settings (Task 9), `CursorLooks`, `CustomCursorImage`, `MenuPointer` (Tasks 8, 10).
- Produces: public controls for smoke: `Mode` (`OptionButton`, four items from `PracticeModes`), `Sensitivity` (`HSlider` over 10–500 hundredths), `SensitivityBox` (`LineEdit`), `CursorLook` (`OptionButton`, from `CursorLooks.All`), `ChooseImageButton` (`Button`, visible only for `custom`), `CursorSize` (`HSlider` 16–96, step 4), `CursorTrail` (`CheckBox`), `Preview` (`CursorPreview`), and `string? ImportMessage`, plus `void ImportCursorImage(string path)` (the dialog callback, also called by smoke).

- [ ] **Step 1: Add smoke scenario S17.**
  - Open Settings and check the section labels in order: "PRACTICE", "MOUSE & CURSOR", "DISPLAY & SOUND", "DATA".
  - Typing `2.346` into `SensitivityBox` and submitting makes the box show `2.35` and the slider read 235.
  - Selecting `glow`, size 64 and trail on, then going Back, gives `Services.Settings == (…, 235, "glow", 64, true)`, and `MenuPointer.AppliedLookId == "glow"`.
  - Selecting Chaos in `Mode` shows the note `Chaos targets stay until hit`.
  - After a simulated preview hover, `Preview.OnMouseEntered()` then `Escape`, `Input.MouseMode == Visible`.
  - `ImportCursorImage(<600×600 png>)` shows `The image must be 16 to 512 pixels on each side.`, and selecting `custom` shows the note `Custom images may look blurry or off at some sizes.`
- [ ] **Step 2: Run smoke.** Expected: FAIL.
- [ ] **Step 3: Implement the layout** from spec §7, as a centred title with four titled sections in a `GridContainer`.
  - **Preview.** `CursorPreview` is a `Control`, 260×90 logical, that draws the sample target and the look plus trail (using a `CursorTrail`). While hovered, it sets `Input.MouseMode = Hidden` and follows the local mouse position. It restores `Visible` on `MouseExited`, on `_ExitTree` and on focus loss.
  - **Choose image…** opens a `FileDialog { UseNativeDialog = true, FileMode = OpenFile, Access = Filesystem, Filters = ["*.png ; PNG images"] }` whose `FileSelected` calls `ImportCursorImage`.
  - **Leaving** normalizes with `CursorLooks.Ids`, saves, and calls `MenuPointer.Apply`.
- [ ] **Step 4: Run** `pwsh tools/smoke.ps1`. Expected: `SMOKE PASS`.
- [ ] **Step 5: Commit:** `feat: regroup the settings screen and add the cursor options`.

---

### Task 12: Practice pointer: capture, sensitivity and the drawn cursor

**Gate:** only after Task 1's check passed. If it hasn't been run or it failed, stop and ask the user.

**Files:**
- Create: `client/features/practice/PracticePointer.cs` (+ `.uid`)
- Modify: `client/features/practice/PracticeScreen.cs`, `client/input/InputRouter.cs`, `client/instrumentation/InputEvidenceTap.cs`, `client/app/Main.cs`, `client/diagnostics/SmokeTest.cs`, `docs/phase_1_test_checklist.md` (P4 and D-rows wording)

**Interfaces:**
- Consumes: `VirtualCursor`, `CursorTrail` and the settings fields `SensitivityHundredths`, `CursorLook`, `CursorSize`, `CursorTrail`, read from `AppServices.Settings` when the screen is created (Task 9); `CursorLooks` (Tasks 8, 10); `InputEvidenceTap`'s existing guards.
- Produces:
  - **`PracticePointer`** is a `Node2D` on a `CanvasLayer { Layer = 2 }` in arena logical units. Its members:
    - `Vector2 Position`, `bool Captured`.
    - `void StartFromViewport(Vector2 viewportPosition)`, which maps through `ArenaView`'s `GetGlobalTransformWithCanvas().AffineInverse()` and then `VirtualCursor.StartAt`.
    - `void Place(Vector2 logical)` (the test hook) and `void Release()`.
  - **`InputRouter.Init(…, PracticePointer pointer, …)`:** shots quantize `pointer.Position` with `ArenaQuantizer.TryQuantize`, and `CoordinateMapper` is no longer used for shots.
  - **`InputEvidenceTap`** becomes a plain class, `void Observe(InputEvent e, long nowUs, Vector2 position)`, called by `PracticePointer._Input` after it applies motion. Same guards as before, one sample per event.

- [ ] **Step 1: Update the smoke scenarios.**
  - **S1 and the other shooting scenarios** aim with `practice.Pointer.Place(new Vector2(cx/256f, cy/256f))` before `Click`.
  - **S9:** for each window size:
    1. `StartFromViewport(offset + logical × scale)` gives `Position ≈ logical` (±1/256) for the three logical points.
    2. Pushing `InputEventMouseMotion { ScreenRelative = (100, 50) }` moves the cursor by exactly `(100, 50) × Sensitivity`, whatever the window size.
    3. Placed points submit requests within ±1 subunit, and a HUD-band placement is ignored.
    4. `Move` far left clamps `X` to 0, so the letterbox is unreachable.

    The resize-abort check stays.
  - **New S18:**
    - `Input.MouseMode` is `Captured` during the countdown and running.
    - It is `Visible` after each exit path: results, Escape, R-restart, then Escape, focus loss (`OnFocusLost`), and resize.
    - With sensitivity 150, a pushed motion of (20, 0) moves 30 units.
    - With the trail on, the pointer's trail count is > 0 after motion.
- [ ] **Step 2: Run smoke.** Expected: FAIL.
- [ ] **Step 3: Implement.**
  - **`PracticePointer._Ready`:** `StartFromViewport(GetViewport().GetMousePosition())`, then `Input.MouseMode = Captured`.
  - **`_Input`:** read the clock first. On motion, `Move(ScreenRelative.X, ScreenRelative.Y)`, add to the trail and `QueueRedraw`. Then `tap?.Observe(event, now, Position)`.
  - **`_Draw`:** prune the trail, draw the trail copies (the oldest at 60% size, rising to 100% for the newest; opacity from 0 up to 25%), then the look at `Position` with `pixel = 1 / GetViewport().GetScreenTransform().Scale.X`.
  - **`Release()`** is idempotent: `Input.MouseMode = Visible`, then `GetViewport().WarpMouse(arena.GetGlobalTransformWithCanvas() * Position)`. It is called from `PracticeScreen._ExitTree` and at the start of `PracticeScreen.OnFocusLost`.
  - **`Main`** sets `Input.MouseMode = Visible` on `NotificationWMCloseRequest` and `NotificationPredelete`.
  - **Checklist:** in `docs/phase_1_test_checklist.md`, reword P4 to "Move the cursor into the HUD band and click".
- [ ] **Step 4: Run** `pwsh tools/smoke.ps1` and `pwsh tools/test.ps1`. Expected: both pass.
- [ ] **Step 5: Commit:** `feat: capture the mouse in practice and draw the game cursor`.

---

### Task 13: Diagnostics fields, bench cases and the baseline report

**Files:**
- Modify: `shared/ClientCore/Instrumentation/DiagnosticsReport.cs` (`DiagnosticsEnvironment` + `SchemaVersion = 2`), `client/instrumentation/DiagnosticsProbe.cs`, `client/app/AppServices.cs` (the environment factory gets the settings), `tools/DevTools/Bench/SimulationBench.cs`, `tools/DevTools/Bench/BaselineReport.cs`
- Test: `tests/ClientCore.Tests/DiagnosticsTests.cs`, `tests/DevTools.Tests/BenchAndBaselineTests.cs`

**Interfaces:**
- Produces:
  - `DiagnosticsEnvironment` gains `int SensitivityHundredths, string CursorLook, bool CursorTrail`, appended after `InputAccumulation`. Reports are schema 2, and schema 1 reads as `schemaVersion 1 is not supported`.
  - `SimulationBench.RulesFor(int tickRate, TargetMode mode)`:
    - MovingAny returns `(1, MovingAny, r, 60r, 32, r, 240)`.
    - Chaos is defined only for r = 120 and returns `Ruleset.ChaosClickV1`. Other rates throw `ArgumentOutOfRangeException`.
  - `Run` adds a MovingAny case at every rate and a Chaos case at 120 Hz only.

- [ ] **Step 1: Write failing tests.**
  - Report round-trip with the three new fields at schema 2.
  - `RulesFor(120, MovingAny)` is valid and has speed 240. `RulesFor(120, Chaos) == Ruleset.ChaosClickV1`. `RulesFor(60, Chaos)` throws.
  - A short `Run(rounds: 1, warmup: 0, …)` contains cases `movingany` × {60, 120, 240} and `chaos` × {120}.
  - `BaselineReport` builds from schema-2 reports, and its table checks (`MarkdownTables.AssertWellFormed`) still pass.
- [ ] **Step 2: Run** `pwsh tools/test.ps1`. Expected: FAIL.
- [ ] **Step 3: Implement.** The bench's `PlayRound` aims with `sim.ActiveCenter`.
- [ ] **Step 4: Run** `pwsh tools/test.ps1`, then `dotnet run --project tools/DevTools -c Release -- bench --rounds 5 --warmup 2 --build-id local --out artifacts/bench/local.json`. Expected:
  - The tests pass, with DevTools ≥ 80%.
  - The bench prints a 120 Hz `chaos` row whose P99 is < 500,000 ns.
- [ ] **Step 5: Commit:** `feat: record cursor settings in diagnostics and bench the new modes`.

---

### Task 14: Checklist rows and final verification

**Files:**
- Modify: `docs/phase_1_test_checklist.md`

- [ ] **Step 1: Add manual rows** (Result left blank for the user), under a new "Gameplay refinements" heading:

| ID | Check | Expected |
|---|---|---|
| G1 | Sensitivity 0.5, 1.0 and 2.0: move the same 10 cm | The cursor covers about half, one and two times the distance |
| G2 | Toggle "Enhance pointer precision", then play a round | No change in where the cursor goes |
| G3 | Alt-Tab during a round and during the countdown | Round aborts or cancels as before; the Windows pointer is free and visible |
| G4 | Each look at sizes 16, 40 and 96, windowed and fullscreen | Crisp, centred aim dot; size relative to targets unchanged |
| G5 | Trail on and off | Trail follows only in practice; off by default |
| G6 | Custom image: a good PNG, a 600 px PNG, a renamed .jpg, a corrupt file | Good one shows; others show a reason and keep the previous look |
| G7 | Menu pointer | Shows the chosen look in menus with no trail |
| G8 | Play Moving: any direction | Straight lines in every direction, mirror bounces, 1 s lifetime |
| G9 | Play Chaos | Smooth swerves with occasional snaps; bounces; a target stays until hit |
| G10 | Drawn-cursor lag | Feels acceptable compared with the Windows pointer |

- [ ] **Step 2: Full gates.**
  - Run `pwsh tools/test.ps1`. Expected: exit 0, with all four suites at 80% or more.
  - Run `pwsh tools/smoke.ps1`. Expected: `SMOKE PASS`.
  - Run `dotnet build PrecisionArena.sln -c Release`. Expected: 0 warnings.
- [ ] **Step 3: Both exports.** Run `pwsh tools/export_windows.ps1 -Configuration Debug`, then `-Configuration Release`. Expected:
  - `EXPORT PASS` for each.
  - The release exe started with `-- --diagnostics=samples` writes a schema-2 report after one round.
- [ ] **Step 4: Unchanged formats.** Run `git diff --stat 696b592 -- tests/fixtures/golden_rounds/static_zero_shots.json tests/fixtures/golden_rounds/static_all_miss.json tests/fixtures/golden_rounds/static_mixed.json tests/fixtures/golden_rounds/moving_three_shots.json tests/fixtures/golden_rounds/moving_mixed.json tests/fixtures/golden_rounds/moving_wall_reflection.json tests/fixtures/golden_rounds/aborted_restart.json tests/fixtures/golden_rounds/event_based_static.json tests/fixtures/golden_rounds/unsupported_schema.json tests/fixtures/invalid_payloads`. Expected: the only change is the one added invalid-payload file.
- [ ] **Step 5: Commit:** `docs: add the gameplay refinement checks to the manual checklist`.
- [ ] **Step 6 (controller → user):**
  - Hand over rows G1–G10.
  - Note that the C2 baseline runs (B1–B4) now use a release build from this branch.
