# Phase 1 Piece B — Godot Practice Loop and Persistence (M4–M5) Spec
2026-11-17 · PrecisionArena · Status: draft

Parent: `Phase_1_Development_Plan.md` (§3, §4.1–§4.5, §5.2, §6 M4–M5, §7.1). Builds on the piece A spec (`2026-11-16-phase1-core-spec.md`), whose Simulation and Protocol contracts are fixed inputs here. Where this spec is more specific than the parent plan, it wins for piece B.

## Problem & Goal
Piece A is on `main`: deterministic `RoundSimulation`, replays and golden fixtures, Protocol DTOs and `PayloadLimits`, plus Windows CI. The Godot client is still the M0/M2 probe scene. Piece B turns it into the playable practice loop:
- **M4:** menu → 3 s countdown → 60 s round → results, for Static Click and Moving Click. Adds the local session adapter (`LocalPracticeSession`), clock mapping, the shot queue, input routing and coordinate quantization, HUD, feedback and audio. Views only present DTOs.
- **M5:** settings (radius and lifetime custom practice, fullscreen, volume, opt-in replays), local history with personal bests, storage recovery, and focus/resize/input hardening with a manual display/input checklist.

Development moves to the Windows 11 x64 machine (`PRECISION_ARENA_GODOT` set at user level). Engine-free code and its tests still build and run on macOS.

## Non-goals
- No changes to `shared/Simulation` or `shared/Protocol` behaviour or DTO shapes. Golden fixtures must stay byte-identical.
- No exports beyond an optional sanity check, no clean-machine runs, performance baselines, `UseAccumulatedInput` comparison or research spikes. Those are piece C (M6–M7), along with M0's still-open clean-machine acceptance.
- No `IProtectionSession`/`UnprotectedSession` or `IInputEvidenceSink`/`BoundedInputRecorder`. They are P3/P4 seams that piece C needs for its measurements, so they ship with piece C.
- No networking, accounts, ranked play, uploads or a remote `ISessionClient`.
- No player-facing replay browser and no in-app replay loading. Saved replays are write-only in Phase 1.
- No pause/resume, interpolation between ticks, custom software cursor, tracking mode or multiple targets.
- No JSON preset assets (`content/rules/*.json`). Presets stay in code (see Decisions).

## Design
Godot code is a thin shell. Everything that decides, maps, validates or persists lives in a new **engine-free library, `shared/ClientCore`**: the session adapter, clock mapping, shot queue, coordinate quantization, settings model, history store and personal bests. xUnit therefore covers it with the same 80% line-coverage gate and Windows CI as piece A. Godot nodes read input, draw DTOs, play audio, resolve `user://` and route screens.

```
client (Godot.NET.Sdk) ──> ClientCore ──> Simulation
        │                      └────────> Protocol
        └──> Simulation, Protocol (kept for Main's --m0-smoke and DTO types)
```
- ClientCore references Simulation and Protocol. It never references Godot; the compiler enforces that because the project has no Godot package.
- Simulation and Protocol still reference nothing, ClientCore included. The future P2 server must not reference ClientCore: it is practice-only client logic.
- Views (`client/features/**`, `client/input/**`) see only Protocol DTOs and ClientCore view helpers. They never touch `RoundSimulation`, `ReplayRecord` or the stores.

Rejected alternatives:
- **Adapter compiled in the client assembly and tested only through a Godot harness** (parent §7.1). That means no coverage gate, no CI and slow tests for the most timing-sensitive code.
- **Linking client `.cs` files into a test project.** The boundary would rest on a text scan, and coverlet needs `IncludeTestAssembly` filter tricks.
- **ClientCore inside `client/`.** Godot.NET.Sdk's default `**/*.cs` glob would compile it twice (including its `obj/` generated files) unless excluded. Parent §5.2 keeps non-client sources out of the Godot root for this reason.
- **Adding countdown or score fields to `SessionSnapshot`.** The values can be derived (see Rules), and piece B leaves the DTOs fixed.
- **A new `AbortReason.DisplayChange`.** It would change the replay schema's enum set for a rare event (see Decisions).

## Units

### M4: practice loop (`shared/ClientCore`, `client/`)
| Unit | Purpose / interface |
|---|---|
| `shared/ClientCore/PrecisionArena.ClientCore.csproj` | `Microsoft.NET.Sdk`, `net10.0`, references Simulation and Protocol, no packages, no lock file. Added to the root `PrecisionArena.sln` and `client/PrecisionArena.Client.sln`. The client csproj gains a `ProjectReference`. |
| `tests/ClientCore.Tests` | xUnit with the same pinned packages as the other test projects. It has a lock file and an architecture test. `tools/test.ps1` gains the target `Include=[PrecisionArena.ClientCore]*`. |
| `Session/ISessionClient` | `: IDisposable`. Methods `void Start(SessionStartRequest)`, `void SubmitShot(ShotRequest)`, `void Stop(StopReason)`, `void Pump()`. Events (`event Action<T>`): `StateChanged(SessionSnapshot)`, `ShotResolved(ShotOutcomeDto)`, `Completed(SessionResultDto)`, `Failed(SessionError)`. |
| `Session/ISessionClock` | `long NowMicroseconds { get; }`: monotonic and never decreasing |
| `Session/ISessionEntropy`, `CryptoSessionEntropy` | `long NextRoundId()` (uniform in [0, 2^63)), `ulong NextSeed()`, both from `RandomNumberGenerator` |
| `Session/SessionLimits` | `sealed record`, defaults: `CountdownMicroseconds = 3_000_000`, `MaxCatchUpTicksPerPump = 32`, `MaxBacklogMicroseconds = 250_000`, `ShotQueueCapacity = 256`. Injectable so tests can reach every branch. |
| `Session/SessionPhase`, `StopReason` | `SessionPhase { Idle, Preparing, Countdown, Running, Finalizing, Completed, Aborted }`; `StopReason { Restart, Menu, FocusLoss, DisplayChange }` |
| `Session/TickMath` | `static long FloorDiv(long a, long b)`, `static long ToTick(long elapsedUs, int tickRate)` (floor, so negative elapsed time gives a negative tick) |
| `Session/RulesetCatalog` | `static bool TryResolve(SessionStartRequest, out Ruleset, out SessionError?)`: presets and custom-practice rules (see Rules) |
| `Session/LocalPracticeSession` | `ISessionClient`; constructor `(ISessionClock, ISessionEntropy, SessionLimits?)`. Also exposes `CompletedRound? LastRound` (not on the interface), with `CompletedRound(SessionResultDto Result, string RulesetId, Ruleset Rules, string InputCategory, ReplayRecord Replay, ReplayReport SelfCheck)`. |
| `Session/SessionMapper` | Maps simulation state to `SessionSnapshot`, `ShotOutcomeDto` and `SessionResultDto`, and enums to camelCase strings |
| `Session/HudStats` | Display-only live score and accuracy from snapshot counters, using the Simulation formulas. Tested to equal the final `SessionResultDto`. |
| `Input/ArenaQuantizer` | `static bool TryQuantize(double localX, double localY, out int x, out int y)` (see Rules) |
| `Input/ShotRequestFactory` | Per-round sequence counter: `ShotRequest Next(long timestampUs, int x, int y, long lastSnapshotId)`, sequence starting at 0, `Reset(long roundId)` |
| `client/project.godot` | Base size 1920×1080, `stretch/mode="canvas_items"`, `stretch/aspect="keep"`. `InputMap`: `shoot` = left mouse, `restart` = R, `menu` = Escape, `toggle_fullscreen` = F11. |
| `client/app/Main.cs`, `main.tscn` | Composition root with `ScreenRoot` and `OverlayLayer`. Builds the clock, entropy, session factory and (in M5) stores and recorder. Injects them into screens through `Init(...)` before `AddChild`. Keeps `--m0-smoke` working unchanged. |
| `client/app/SceneRouter.cs` | Keeps one screen under `ScreenRoot`, frees the previous one (`QueueFree`) and disposes its services |
| `client/features/menu/MainMenu` | Mode buttons (Static Click, Moving Click) and Start. History, Settings and Quit are added in M5. |
| `client/features/practice/PracticeScreen` | Owns one `SessionController`, `InputRouter`, `ArenaView`, `Hud` and `FeedbackLayer`. Handles `restart` and `menu`, and routes `Completed` to the results screen. |
| `ArenaView`, `target/TargetView`, `FeedbackLayer` | `Node2D` in logical units. One `TargetView` instance per screen is shown or hidden from the snapshot (subunits / 256). Feedback shows a neutral flash at click time, then a hit/miss marker when the outcome arrives. No physics nodes. |
| `client/features/hud/Hud` | `Control` tree, all `MouseFilter.Ignore`. Shows the 3-2-1 countdown, time remaining, hits, misses, live score and accuracy (`HudStats`), and a "Practice" label. |
| `client/features/results/ResultsScreen` | Shows the `SessionResultDto`: score, hits, misses, expired, accuracy, median and mean acquisition in ms. Labelled "Local Practice — unverified". Retry and Menu buttons. |
| `client/input/InputRouter`, `CoordinateMapper` | `_UnhandledInput` → timestamp → `MakeInputLocal` → `ArenaQuantizer` → `ShotRequestFactory` → `SubmitShot` |
| `client/session/MonotonicSessionClock` | `(long)Time.GetTicksUsec()` |
| `client/session/SessionController` | `Node`: calls `Pump()` in `_Process` and re-raises events to its screen. In `_ExitTree` it unsubscribes and calls `Dispose()`. |
| `client/features/practice/FeedbackAudio` | Short tones (hit, miss, countdown, go) generated as `AudioStreamWav` PCM in code. No binary audio assets. |
| `client/diagnostics/smoke_test.tscn`, `SmokeTest.cs`, `ManualSessionClock.cs`, `FixedSessionEntropy.cs` | Development-only headless harness (see Testing). `export_presets.cfg` gets `exclude_filter="diagnostics/*"`, and the client csproj removes `diagnostics/**` from `Compile` when `Configuration == ExportRelease`. |
| `tools/smoke.ps1` | Builds the client, imports, runs the smoke scene headless through `$env:PRECISION_ARENA_GODOT` with a 120 s timeout, and requires exit 0 plus `SMOKE PASS`. Logs to `artifacts/logs/smoke.log`. |

### M5: settings, history, hardening
| Unit | Purpose / interface |
|---|---|
| `ClientCore/Settings/PracticeSettings` | `sealed record(TargetMode DefaultMode, int TargetRadius, int LifetimeTicks, bool Fullscreen, int MasterVolumePercent, bool SaveReplays)`. Defaults `(Static, 32, 120, false, 80, false)`. `Normalize()` returns a valid copy and the names of the fields it reset. `ToStartRequest(TargetMode)` builds the request. |
| `ClientCore/Persistence/PracticeSummary` | One history entry (fields in Data & API) |
| `ClientCore/Persistence/PracticeHistory` | In-memory list: `bool Add(PracticeSummary)` (deduplicates by `RoundId`, evicts past 500), `PracticeSummary? BestFor(BestKey)`, `IReadOnlyList<PracticeSummary> Entries` |
| `ClientCore/Persistence/IFileStore`, `PhysicalFileStore` | `Exists`, `ReadAllBytes`, `WriteFlushed(path, bytes)`, `Replace(src, dest, backup)`, `Move(src, dest, overwrite)`, `Copy`, `Delete`, `List(dir, pattern)`. The physical version wraps `System.IO` (`FileStream.Flush(true)`, `File.Replace`). |
| `ClientCore/Persistence/HistoryStore` | `(IFileStore, string dataDir)`. `HistoryLoadResult Load()`, `SaveResult Save(PracticeHistory)`, with the recovery rules below. |
| `ClientCore/Persistence/ReplayArchive` | Opt-in. `SaveResult Save(ReplayRecord, long roundId, DateTimeOffset at)`, keeping the newest 20 files. |
| `ClientCore/Persistence/PracticeRecorder` | `Record(CompletedRound, DateTimeOffset at, string? abortDetail)`: summary → history → save → optional replay. Returns `RecordOutcome(bool Saved, string? Message, bool NewPersonalBest, PracticeSummary? PreviousBest)`. |
| `client/persistence/SettingsStore` | Godot `ConfigFile` at `user://settings.cfg`. Validates through `PracticeSettings.Normalize`. |
| `client/persistence/UserPaths` | `ProjectSettings.GlobalizePath("user://")`, the only place a `user://` path is converted for .NET I/O |
| `client/features/settings/SettingsScreen` | Mode default, radius 16–64 (step 1), lifetime 0.50–3.00 s (step 0.05 s = 6 ticks), fullscreen, volume, save replays. Saves when the screen is left, never in the input path. |
| `client/features/history/HistoryScreen` | Newest first, filter by mode, one personal best per configuration. Read-only. |
| `ResultsScreen` (extended) | Saved/unsaved status with its message, "New personal best" and the previous best |
| Focus, resize, fullscreen handling | In `Main` and `PracticeScreen` (rules below) |
| `docs/phase_1_test_checklist.md` | Manual display/input/scene checklist from parent §7.1, with the hardware actually used for each row |

## Rules (normative)

### Ruleset resolution
`RulesetCatalog.TryResolve` runs after `PayloadLimits.Validate(SessionStartRequest)` returns `null`.
- `static_click_v1` → `Ruleset.StaticClickV1`; `moving_click_v1` → `Ruleset.MovingClickV1`. `CustomRules` must be `null`, as `PayloadLimits` already enforces.
- `custom_practice` → map `CustomRules` to a `Ruleset`. Every field must equal the mode's preset except `TargetRadius` ∈ [16, 64] and `LifetimeTicks` ∈ [60, 360], and the result must pass `RulesetValidator`. Anything else gives `SessionError("invalidRules", …)`.
- `InputCategory` must be `"mouse"`, the only Phase 1 category; otherwise `invalidRequest`.
- `PracticeSettings.ToStartRequest(mode)` sends the preset ID when radius is 32 and lifetime is 120, otherwise `custom_practice`. Identical rules always hash identically, so they share a personal best either way.

### Lifecycle
- `Start`, `SubmitShot` and `Stop` only change internal state. **Every event is raised from inside `Pump()` or `Stop()`**, in this order: `ShotResolved` (in decision order), at most one `StateChanged`, then `Completed` or `Failed`. A future remote adapter has the same shape.
- **Start.** Accepted in `Idle`, `Completed` or `Aborted` with no start already pending; otherwise `Failed("busy")`. On the next pump the session enters `Preparing` and resolves the rules. On failure it raises `Failed(invalidRequest | invalidRules)` and returns to its previous phase without creating a round. On success it draws a new `RoundId` and seed from entropy, sets `epochUs = now + CountdownMicroseconds`, resets the queue and enters `Countdown`.
- **Countdown.** The snapshot `Tick` is `ToTick(now − epochUs, TickRate)`, which runs from −360 to −1 at 120 Hz. The HUD shows `ceil(−Tick / TickRate)`. There is no backlog check. When `now ≥ epochUs`, the session creates `RoundSimulation(rules, new PracticeTargetSource(seed, rules))`, enters `Running` and continues with the running step in the same pump.
- **Running step** (each `Pump`, and once inside `Stop`):
  ```
  raw     = ToTick(now − epochUs, TickRate)
  horizon = min(raw, DurationTicks)
  if horizon − sim.CurrentTick > MaxBacklogTicks: Abort(TimingDiscontinuity); return
  target  = min(horizon, sim.CurrentTick + MaxCatchUpTicksPerPump)
  while queue not empty and sim.State == Running:
      s = queue.Peek(); t = ToTick(s.CallbackTimestampUs − epochUs, TickRate)
      if t < 0:   dequeue; reject "beforeStart"; continue
      if t > raw: dequeue; reject "futureTimestamp"; continue
      if t > target: break                       // stays queued for the next pump
      dequeue; d = sim.Submit(new AcceptedShot(s.Sequence, (int)t, s.X, s.Y)); emit outcome(d)
  if sim.State == Running: sim.AdvanceTo(target)
  if sim.State != Running: Finalize()
  ```
  `MaxBacklogTicks = FloorDiv(MaxBacklogMicroseconds × TickRate, 1_000_000)`, which is 30 at 120 Hz. The backlog uses the **clamped** horizon, so a stall that only crosses the deadline still completes the round. At 120 Hz the backlog abort (30) trips before the catch-up cap (32), so in v1 the cap is a safety bound. Piece C benchmarks both limits (parent §4.2). All multiplications are `checked` `long`. An overflow is caught like any other exception (below).
- **Why `Retroactive` cannot occur.** Godot delivers input callbacks on the main thread before `_Process`, and the router reads `Time.GetTicksUsec()` inside the callback. Every queued timestamp is therefore later than the previous pump's clock read, so `t ≥ sim.CurrentTick`. A `Retroactive` decision from a real session is an adapter bug, and the replay self-check reports it.
- **SubmitShot**, checked in order; a check that fails queues a rejected outcome for the next flush:
  1. `PayloadLimits.Validate` fails → `invalidPayload`
  2. `RoundId` is not the current round → `wrongRound`
  3. phase is not `Running` → `notRunning`
  4. the queue already holds `ShotQueueCapacity` shots → that shot gets `queueOverflow`, and the round aborts with `QueueOverflow` on the next pump
  5. otherwise enqueue
- **Every `SubmitShot` produces exactly one `ShotResolved`**, including on stop, abort, overflow and completion. When the round turns terminal, shots still queued are rejected with `roundNotActive`.
- **Finalize.** Enter `Finalizing`. Build `ReplayRecorder.From(sim, rules, seed)` and the `SessionResultDto`, then run `ReplayRunner.Run` on the record as a **self-check**. A mismatch is stored in `LastRound.SelfCheck` and logged with `GD.PushError` by the controller; it does not fail the round. Then enter `Completed` or `Aborted`, raise `StateChanged`, then raise `Completed(result)` exactly once per round.
- **Stop(reason).** A pending start is dropped. In `Countdown` the phase becomes `Aborted` and a snapshot is raised, with no result, replay or history entry, because only rounds that reached `Running` have results. In `Running` the running step runs first; if it completes or aborts the round, that outcome wins. Otherwise the round aborts with the mapped reason: Restart → `Restart`, Menu → `Menu`, FocusLoss → `FocusLoss`, DisplayChange → `Failure` plus `Failed("displayChanged")`. In any other phase `Stop` is a no-op, so a second `Stop` changes nothing.
- **Exceptions.** `Pump` and `Stop` catch every exception at the adapter boundary. A running round aborts with `Failure`, `Failed("internalError", <exception type name>)` is raised, and the phase becomes `Aborted`. Nothing is rethrown into the Godot frame.
- **Dispose.** All handlers are cleared and later calls are no-ops. A live round is abandoned without events or persistence; callers `Stop` first.
- **Restart** (R in Countdown or Running) is `Stop(Restart)`, then `Start(sameRequest)`: a new round ID and a new countdown. **Menu** (Escape) is `Stop(Menu)`, then route to the menu.

### Projection
- `SessionSnapshot` is raised at most once per pump, and only when phase, tick, counters, or the active target's id or centre changed. `SnapshotId` starts at 1 and increases across rounds within one session object.
- `State` is the phase in camelCase. `RulesHash` is `RulesetHash.Compute(rules)`, or `""` before the first round.
- `Targets` holds the active target while `Running`: `{Id, Cx = sim.CenterXOf(active, sim.CurrentTick), Cy, Radius = TargetRadius × 256}`, all in subunits. Otherwise it is empty.
- While running, `Hits` and `Misses` are counted from decisions. `Expired = TargetEvents.Count − Hits − (ActiveTarget is null ? 0 : 1)`. Terminal snapshots use `Result`.
- `ShotOutcomeDto`: `Status` ∈ {`hit`, `miss`, `rejected`}. `Reason` is a camelCase `RejectReason` or one of the adapter reasons `invalidPayload`, `wrongRound`, `notRunning`, `queueOverflow`, `beforeStart`, `futureTimestamp`, `roundNotActive`. `AcceptedTick` is the decision tick for simulation decisions; for adapter rejections it is the current tick, or 0 before `Running`.
- `SessionResultDto`: `Origin = "LocalPractice"`, `Terminal` ∈ {`completed`, `aborted`}, camelCase `AbortReason`, `SimulationVersions.SimulationVersion`, `ProtocolVersion.Current`, and statistics copied from `RoundResult`.
- Every outbound DTO passes `PayloadLimits.Validate` before it is raised. A failure is an internal error.
- Views ignore any event whose `RoundId` is not the round they are presenting.

### Input and coordinates
- `InputRouter._UnhandledInput` accepts only an `InputEventMouseButton` with `ButtonIndex == Left`, `Pressed`, and `IsActionPressed("shoot", false, true)`. The last snapshot the screen applied must be `running` for the current round. The router reads `Time.GetTicksUsec()` first, then marks the event handled.
- `CoordinateMapper` converts the event with `arena.MakeInputLocal(ev)` and passes the local position to `ArenaQuantizer`. The router never applies window scaling itself.
- `ArenaQuantizer.TryQuantize` rejects non-finite values and `|v| ≥ 1e6`. It requires `0 ≤ x < 1920` and `96 ≤ y < 1080` in logical units, then computes `q = (int)Math.Floor(v × 256 + 0.5)`. The quantized point must also be inside `[PayloadLimits.MinX, MaxXExclusive) × [MinY, MaxYExclusive)`. The double check means a sub-subunit click past an edge, or in the letterbox bars, never clamps onto the edge.
- A rejected point emits no `ShotRequest`; the router counts it in `IgnoredOutsideArena`. HUD-band and bar clicks therefore never fire.
- `LastSnapshotId` is the id of the snapshot the screen most recently drew. Phase 1 records it but does not act on it.
- The Start and Retry buttons fire on release, from a screen that is freed before practice begins. The round is also in `Countdown` for 3 s. Either fact alone keeps the initiating click out of the round.
- Decorative `Control`s use `MouseFilter.Ignore`. Real buttons and the overlay stop input.

### Focus, display and fullscreen (M5)
- `NotificationApplicationFocusOut` or `NotificationWMWindowFocusOut` during Countdown or Running → `Stop(FocusLoss)`. The results screen says "Round aborted: focus lost".
- The root viewport's `size_changed` during Countdown or Running → `Stop(DisplayChange)`. This covers OS resizes, snapping, DPI changes and monitor moves. A Windows title-bar drag that blocks the main loop for more than 250 ms aborts with `TimingDiscontinuity` first.
- `toggle_fullscreen` is ignored during Countdown or Running. Elsewhere it toggles `DisplayServer.WindowSetMode` and saves `Fullscreen`.
- Window resizing between rounds is allowed. Geometry is unaffected because of `canvas_items`/`keep`.

### Persistence (M5)
Files live under the globalized `user://` directory: `practice_history_v1.json`, `.bak`, `.tmp`, `practice_history_v1.json.corrupt-<yyyyMMddTHHmmssZ>` (newest 3 kept), `replays/`, `settings.cfg`.
- **History format.** `{ "schemaVersion": 1, "summaries": [ … ] }` with the replay serializer's strictness: camelCase, `UnmappedMemberHandling.Disallow`, strict numbers, `RespectNullableAnnotations`, `MaxDepth = 8`, `NewLine = "\n"`, indented. Files over 2 MiB are rejected before parsing.
- **Validation is whole-file.** Any violation makes the file invalid:
  - `summaries.Count ≤ 500`, unique `roundId`s, strings ≤ 64 characters
  - `terminal` ∈ {`completed`, `aborted`}, and `abortReason` is null exactly when completed
  - `mode` ∈ {`static`, `moving`}, `rulesHash` is 64 lowercase hex characters, `rulesetVersion == 1`
  - `targetRadius` ∈ [16, 64], `lifetimeTicks` ∈ [60, 360]
  - counts ∈ [0, 3_601_024], `score == 100 × hits`, `accuracyBasisPoints` ∈ [0, 10000]
  - acquisition values ≥ 0 or null, and null exactly when `hits == 0`
  - `origin == "LocalPractice"`
- **Load:**
  1. Neither file exists → empty history, writes enabled.
  2. Main file valid → use it.
  3. Main file is a JSON object with an integer `schemaVersion > 1` → `NewerSchema`. Nothing is read or touched, writes are disabled for the session, and results show "not saved: history was written by a newer version".
  4. Main file invalid → copy it to `.corrupt-<UTC>`, then try `.bak`. If `.bak` is valid the status is `RecoveredFromBackup`; otherwise `Corrupt` with an empty history. Both show a message, and writes stay enabled.
  5. Main file missing and `.bak` valid → `RecoveredFromBackup`.

  In cases 4 and 5 the main file is untrusted, so the **first** save uses `Move(tmp, main, overwrite: true)`. That keeps the good `.bak` from being replaced with the corrupt file.
- **Save.** Serialize, `WriteFlushed(.tmp)`, then `Replace(.tmp, main, .bak)` (or `Move` as above). An `IOException` or `UnauthorizedAccessException` gives `SaveResult.Failed(message)`: the temp file is deleted on a best-effort basis, the summary stays in memory and is retried on the next save, the result is shown as unsaved, and the game keeps running. Saves happen when a round is recorded or settings change, never in the input path.
- **Eviction.** Above 500 entries, drop the oldest entry that is not the current best for its key. If every entry is a best, drop the oldest.
- **Personal best.** The key is `(mode, rulesHash, inputCategory)`, completed rounds only. Order by higher score, then fewer misses; on a full tie the earlier entry wins.
- **Replays.** Saved only when `SaveReplays` is on, as `replays/<yyyyMMddTHHmmssfffZ>-<roundId>.json` via `ReplaySerializer.Serialize`. They use the same temp-then-move write. After a save, the oldest files beyond 20 (by name) are deleted. A failure is reported and never fatal. File names contain only formatted integers and timestamps, never user text.
- **Settings.** If `ConfigFile.Load` fails, the file is copied to `settings.cfg.corrupt-<UTC>` and defaults are used, with a message. Out-of-range values are reset by `Normalize`, which names the fields it reset. Volume sets the Master bus.

## Data & API
`PracticeSummary` (camelCase JSON):
- identity and labels: `roundId` (long), `recordedAtUtc` (ISO 8601 round-trip string, display only), `origin`
- outcome: `terminal`, `abortReason`, `abortDetail` (an error code such as `displayChanged`, or null)
- configuration: `rulesetId`, `mode`, `rulesHash`, `rulesetVersion`, `simulationVersion`, `inputCategory`, `targetRadius`, `lifetimeTicks`
- statistics: `hits`, `misses`, `expired`, `rejected`, `score`, `accuracyBasisPoints`, `medianAcquisitionTicks`, `meanAcquisitionTicksX1000`

`SessionError` codes: `invalidRequest`, `invalidRules`, `busy`, `displayChanged`, `internalError`. Messages are at most 256 characters and contain no stack traces.

Display conversions: ms = ticks × 1000 / TickRate, accuracy % = basis points / 100. Both are formatting only.

Scene tree (refines parent §3.4):
```text
Main (Node, Main.cs; composition root)
├── ScreenRoot (Node)              # one of: MainMenu | PracticeScreen | ResultsScreen | HistoryScreen | SettingsScreen
│   └── PracticeScreen (Node)
│       ├── Arena (Node2D)         # ArenaView; TargetLayer/TargetView; FeedbackLayer
│       ├── HudLayer (CanvasLayer) → Hud (Control, MouseFilter.Ignore)
│       ├── SessionController (Node; owns one LocalPracticeSession via ISessionClient)
│       └── InputRouter (Node)
└── OverlayLayer (CanvasLayer)     # messages and modals
```
`Main` owns the session factory and (in M5) `PracticeRecorder`. It subscribes to `Completed` on the concrete `LocalPracticeSession` to record `LastRound`, so screens never see the session type, the stores or replays.

## Security
Practice is offline and fully client-controlled. Nothing here is trusted, and the labels say so.
- `SessionStartRequest` and `ShotRequest` are validated with `PayloadLimits` in the adapter even though our own router produces them. This keeps the P2 shape, and an adapter bug can't widen what reaches the simulation.
- History, settings and replay files are user-editable, untrusted input: size limits before parsing, strict JSON, whole-file range validation, and preserving originals instead of overwriting them. Personal bests are derived from that editable data and are labelled practice-only.
- No seed in any DTO. Saved replays contain the practice seed, which is acceptable for practice and never a ranked secret (parent §8).
- File paths come only from the globalized user directory and formatted integers or timestamps, so user text cannot cause path traversal.
- Error messages shown in the UI carry codes and short messages, not exception dumps.
- Release builds compile out `client/diagnostics/**`. Piece C verifies the packaged contents.

## Testing
- **ClientCore xUnit tests** (gate: 80% line coverage of `PrecisionArena.ClientCore`):
  - `TickMath`: floor at negative elapsed (−1 µs → −1), the 120 Hz tick edges (8,333 µs → 0, 8,334 µs → 1), large values without overflow
  - lifecycle: countdown snapshots with negative ticks; `Running` exactly at the epoch; `busy`; invalid start (each `PayloadLimits` and catalog failure) creates no round; custom-practice field rules
  - shot flow: a centre click is a hit on the next pump; event order; every adapter reason; one `ShotResolved` per `SubmitShot` on every path; the 257th shot in a pump overflows and aborts with `QueueOverflow`
  - timing: 30-tick lag passes and 31 aborts with `TimingDiscontinuity`; a stall across the deadline completes; a countdown stall does not abort; a small injected `MaxCatchUpTicksPerPump` leaves shots queued across pumps
  - **scheduling independence through the adapter:** one timestamped click corpus, pumped by fake clocks at 30, 60, 144 and 240 FPS plus seeded jitter within the backlog limit, must give identical outcomes, identical results and **byte-identical replay JSON**
  - **self-consistency:** every terminal round (completed, and aborted for each reason) has `SelfCheck.Passed`
  - stop and stale callbacks: stop in countdown gives no result; stop drains due shots first; double stop; stop after completion; restart; an old-round shot gets `wrongRound` and leaves the new round untouched; no events after `Dispose`
  - projection: at most one snapshot per pump, `SnapshotId` monotonic across rounds, `Cx == CenterXOf`, derived `Expired` equals the final `Result.Expired`, every outbound DTO passes `PayloadLimits`, `HudStats` on the final snapshot equals the result
  - `ArenaQuantizer`: corners, `1919.999` rejected, `−0.001` rejected, the HUD band, NaN and ±∞, `1e300`
  - settings: `Normalize` per field, and `ToStartRequest` choosing preset or custom
  - history: round trip, deduplication, eviction keeping bests, best ordering and ties, custom versus preset keys, each validation rule, the 2 MiB limit, and every load case (missing, valid, corrupt plus valid backup, both corrupt, newer schema with writes disabled, main missing plus backup). The first save after corruption keeps `.bak`. Injected `IOException` and `UnauthorizedAccessException` each yield `Failed`. `PhysicalFileStore` is exercised in a real temp directory.
  - replay archive: names, pruning to 20, failure is not fatal
  - architecture: ClientCore references only System assemblies, Simulation and Protocol; Simulation and Protocol do not reference ClientCore. A source scan finds no `PrecisionArena.Simulation` in `client/features/**` or `client/input/**`.
- **Godot smoke harness** (`pwsh tools/smoke.ps1`, run locally; CI has no Godot). It drives `Main` with `ManualSessionClock`, `FixedSessionEntropy` and a temp data directory, injects input with `Input.ParseInputEvent` (falling back to `Viewport.PushInput`), and advances the clock at most 250 ms per frame.
  - **S1:** static round from menu to results; a centre click is a hit; the HUD shows 100; the results equal the session result; self-check passes
  - **S2:** moving round completes
  - **S3:** the Start click produces no shot
  - **S4:** restart three times in Running: distinct round IDs, one result per round, at most one target node, unchanged `Performance.ObjectOrphanNodeCount` after returning to the menu
  - **S5:** results → menu → practice → results; an injected stale outcome is ignored
  - **S6 (M5):** Escape aborts with `menu`, and the aborted summary is persisted
  - **S7 (M5):** a focus-out notification aborts with `focusLoss`
  - **S8 (M5):** a completed round persists, a relaunched `Main` lists it, and a corrupted file shows the recovery message
  - **S9 (M5):** for root sizes 1280×720, 1920×1080, 2560×1440, 3840×2160 and 2560×1080, events at the window pixels of the arena corners and the bars give the expected quantized points or are ignored. If headless Godot doesn't honour the root size, S9 moves to the manual checklist and the spec records that.
- **Manual checklist** (`docs/phase_1_test_checklist.md`, M5): visible play of both modes; F11 ignored during a round; alt-tab; window drag; the display/input rows of parent §7.1 on available hardware. Rows the hardware can't cover are marked "not tested", not passed.
- **Done means:**
  - `pwsh tools/test.ps1` passes on Windows locally and in CI, with Simulation, Protocol and ClientCore each at ≥ 80%
  - `pwsh tools/smoke.ps1` exits 0 on Windows
  - the client builds with 0 warnings, and `--m0-smoke` still exits 0
  - `git diff main -- shared/Simulation shared/Protocol tests/fixtures` is empty
  - each milestone is one reviewed PR merged to `main`
  - optional, not a gate: a debug export runs one round, confirming `PrecisionArena.ClientCore.dll` is packaged

## Decisions
| Question | Choice | Why |
|---|---|---|
| Piece B branches | `feature/m4-practice-loop`, then `feature/m5-persistence-hardening` | One per milestone, as in piece A |
| Where engine-free client logic lives | New `shared/ClientCore` library (fourth production assembly) | xUnit, the coverage gate and CI without Godot; a compiler-enforced no-Godot boundary. Supersedes parent §7.1's Godot-harness-only adapter tests. |
| Godot integration tests | Headless smoke scene, local gate only | CI has no Godot; adding it belongs with piece C's export work |
| Countdown in snapshots | Negative `Tick` | Derivable, so no DTO change |
| Display change during a round | Abort with `Failure`, `Failed("displayChanged")`, summary `abortDetail` | Avoids changing the Simulation enum and replay schema; the cause is still shown and stored |
| Fullscreen key during a round | Ignored | A deliberate key shouldn't silently cost a round |
| Live HUD score | `HudStats` from snapshot counters, display only | DTOs stay fixed; results show the authoritative `SessionResultDto` |
| Event delivery | Only from `Pump`/`Stop` | Same shape as a future remote adapter; no re-entrancy from input callbacks |
| Replay self-check | On every terminal round, logged | Turns real play into adapter-bug evidence (piece A spec, `Retroactive` note) |
| Round IDs | Random in [0, 2^63) | Unique across launches for history deduplication |
| Presets | Code (`Ruleset` statics), no JSON assets | One source of truth; no export inclusion rule |
| Settings storage | Godot `ConfigFile`, normalized by ClientCore | Parent choice; low stakes; validation is still unit-tested |
| Invalid history entry | Whole file rejected, then backup recovery | Predictable; the original is preserved |
| Audio | Tones generated in code | No binary assets or licensing |
| Protection and diagnostics seams | Piece C | They serve P3/P4 spikes and M6 measurements |

## Assumptions
- Windows 11 x64 dev machine, .NET SDK 10.0.403, pwsh 7.7, and `PRECISION_ARENA_GODOT` set at user level to the 4.7.2 .NET console editor.
- Godot 4.7.2 runs input callbacks on the main thread before `_Process`, and `Time.GetTicksUsec()` is monotonic (parent §4.2 [G11]).
- `MakeInputLocal` includes the `canvas_items` stretch transform (parent §4.3 [G20]).
- Headless Godot routes injected mouse events through GUI picking and `_UnhandledInput`. M4's first task verifies this, falling back to `Viewport.PushInput`.
- `File.Replace` and `FileStream.Flush(true)` behave atomically enough on NTFS, and on APFS for the macOS test run.

## Open Questions
None blocking. Most worth a review before planning: the fourth assembly (`shared/ClientCore`), and mapping display changes to `Failure` instead of adding an abort reason.
