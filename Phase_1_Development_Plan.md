# Precision Arena — Phase 1 Development Plan

**Status:** Proposed implementation plan; no gameplay implementation or feasibility result is claimed by this document.  
**Research reviewed:** November 4, 2026.  
**Parent:** [Development plan v0.2](Precision_Arena_Development_Plan_v0.1.md), whose existing filename is retained.  
**Deliverable:** A Windows x64 local-practice vertical slice, a reusable C# simulation, and measured foundations for later server/protection work.  
**Recommended stack:** Godot .NET, C#, Compatibility renderer, ordinary .NET class libraries, xUnit, and local JSON persistence.

This document refines the existing Phase 1 draft and uses the parent plan as direction, rather than treating each proposed implementation as settled. Engine capabilities below are linked to official sources. Architecture, rules, estimates, and budgets are project proposals to validate during implementation.

## 1. Outcome, scope, and relationship to the roadmap

Phase 1 combines the parent plan's **P0 — Foundation and feasibility** and **P1 — Playable 2D vertical slice**. The player can launch an exported build, choose Static Click or Moving Click, complete a 60-second practice round, inspect results, and return later to local history and personal bests. All results are explicitly **Local Practice**.

The main architectural commitment is that target motion, hit geometry, scoring, and replay work without Godot. A later server can reuse those rules, while the presentation continues to consume session updates. Local execution is still fully client-controlled; organizing it like an authoritative service does not make it trustworthy.

### 1.1 Phase 1 includes

- A pinned editor, matching .NET export templates, SDK, package dependencies, and reproducible build instructions.
- A small solution containing the Godot client and two engine-independent libraries: Simulation and Protocol.
- One circular target at a time, static and moving modes, configurable radius/lifetime, hit/miss feedback, HUD, menu, settings, results, and local history.
- Defined round lifecycle, scoring rules, input ordering, coordinate conversion, deterministic motion, and replay fixtures.
- A local session adapter with a nonblocking interface suitable for later network-backed updates.
- Windows x64 exports exercised outside the editor, including a machine without development tools.
- Export inventories, input/performance baselines, and bounded early protection feasibility experiments.

### 1.2 Future workstreams and the boundary prepared now

Use the parent's P0–P6 identifiers throughout. They are workstreams with overlapping research, not a requirement to finish one before investigating another.

| Parent workstream | Phase 1 commitment | Deferred implementation |
|---|---|---|
| P0 Foundation, §4 and §9 | Pin tools, document threat assumptions, prove export, record baselines | No production-readiness claim from a successful spike |
| P1 Playable slice, §4 | Complete the local practice loop and deterministic core | Tracking, multiple targets, relative/FPS cursor mode, polished content |
| P2 Ranked foundation, §5 | Reusable simulation, explicit session messages, visible-state snapshots, replay decisions | Authentication, live server, transport, synchronization, rewind, official results and leaderboards |
| P3 Protection research, §6 and §9.2 R0/R1 | Export inventory, native/AOT/custom-template spikes, explicit unprotected state | VM/compiler, staged loader, diversification, engine fork, protected distribution |
| P4 Client anti-cheat, §7 | Bounded in-game sample sink with provenance and disabled-by-default diagnostic recording | Integrity checks, enforcement, vendor integration, ranked admission |
| P5 Detection/review, §8 | Preserve useful event/version identifiers; separate replay truth from client observations | Remote telemetry, statistical detection, review dashboard, ML |
| P6 Validation/release, §10 | Repeatable checks and release-export baseline | Public release, signing infrastructure, updater, rollback drills and operational support |

**Trust rules retained from the parent:** practice scores cannot become verified ranked scores; server seeds, signing private keys, and private detection policies never belong in shipped client/shared assets. Future ranked results are produced and persisted by the server. A client-provided origin flag, hash, protection status, or score is not proof.

### 1.3 Deliberate refinements to the earlier draft

| Earlier proposal | Phase 1 decision and reason |
|---|---|
| Broad Godot 4.x/.NET choice | Use the dated stable release as an M0 candidate, then pin the proven combination. Do not assert compatibility from a version number alone. |
| Three layers with simulation depending on protocol | Keep Simulation and Protocol independent. The session adapter maps transport data to domain commands, so wire changes do not change scoring. |
| A session host that returns a result immediately | Use queued commands and completion/update events. A future network adapter will have delayed responses and failures. |
| Separate global scenes/scripts folders | Group Godot scenes with their scripts and feature assets. Keep shared libraries outside the Godot resource root. |
| All future directories/interfaces built immediately | Document future homes; create only useful seams and research artifacts in Phase 1. Do not add empty production services or speculative leaderboard DTOs. |
| Scoring, timing, and persistence left open | Adopt the concrete practice v1 rules in §4, and version changes explicitly. |
| Protection work described as a later phase only | Start bounded P3 feasibility alongside P1, as required by the parent's §9.1. Research failure can be an informative result. |

## 2. Language stack and researched Godot decisions

### 2.1 Recommended stack

| Area | Phase 1 choice | Rationale / constraint |
|---|---|---|
| Engine | **Godot 4.7.2 .NET, Windows x64**, candidate for M0 | The official download page lists this build on the research date. Pin editor and matching .NET templates only after the export gate. [G1] |
| Rendering | **Compatibility**, initially OpenGL | The official guide identifies Compatibility as suitable for 2D without advanced rendering features. Measure this workload before considering a different renderer. [G4] |
| Gameplay and client integration | **C#** | Reuse the same typed simulation in tests and a future .NET server. This is a project-fit choice, not a claim that C# always runs faster than GDScript. |
| Runtime target | **.NET 10 LTS / `net10.0`**, subject to M0 | Microsoft lists support through November 14, 2028. Confirm editor loading, export and clean-machine execution on the selected Godot build. [M1] |
| Simulation and messages | Ordinary **C# class libraries**, `Microsoft.NET.Sdk` | No Godot types, NuGet SDK, scene tree, clock reads, disk/network access, or protection runtime in the deterministic simulation. |
| Scene/resource formats | `.tscn`, `.tres`, `project.godot`, `export_presets.cfg` | Text-based Godot assets; C# owns gameplay. Use simple drawn circles/SVG, a theme, and small audio assets. |
| Local data | Versioned JSON via `System.Text.Json`; Godot `ConfigFile` for settings | Small local history needs no database service. Storage is practice-only and independently replaceable. |
| Tests | **xUnit** for pure C#; a development-only Godot smoke scene | Pin exact compatible packages in M1. Test rules without launching the renderer; test engine integration separately. |
| Build tooling | .NET CLI, Godot CLI, **PowerShell** scripts | One documented Windows workflow usable locally and later in CI. |
| Native research only | **C++ with a small C ABI**, called from C# via P/Invoke | Keeps the planned native boundary narrow; not a Phase 1 runtime dependency. GDExtension is optional if engine-object integration is actually needed. [G15] |
| Custom-engine research only | Godot's C++/SCons/Python build tooling | Needed only for the bounded custom .NET template experiment; does not expand the shipped language stack. [G17] |

**GDScript decision:** Godot supports GDScript and C#, and recommends GDScript for newcomers. C# remains appropriate here because reuse in an engine-free rules library and later server is central to the product. Avoid a mixed-language gameplay layer in Phase 1. The parent's possible GDScript-facing protection facade remains an optional P3 experiment. [G3]

**Platform boundary:** only Windows x64 ships in this phase. The official C# platform documentation lists desktop support and still excludes Godot 4 C# web exports. Mobile and browser builds are not implied by choosing Godot. [G2]

### 2.2 Toolchain gate and support policy

1. Start with the official .NET editor and its matching .NET export templates. Install a compatible x64 .NET SDK separately; a runtime installation alone is not a build toolchain. [G5]
2. Generate the minimal C# project in that editor. Test `net10.0` with a referenced engine-free library, an exported property, a signal, scene reload, and a Windows release export.
3. Record the actual `Godot.NET.Sdk` package emitted/resolved by that editor; pin that exact package in **the client project only**. Do not invent a `4.7.x` package value or apply the Godot SDK to ordinary libraries.
4. Pin the tested SDK using `global.json` with an exact SDK version, `allowPrerelease: false`, and `rollForward: disable`. SDK selection and target framework selection are separate. Update the pin deliberately when applying servicing releases. [M2]
5. Commit dependency lock files, shared nullable/analyzer settings, and exact direct package versions. Keep Godot-specific properties local to the client project; do not enable dynamic assembly loading, trimming, or AOT globally.
6. Record editor/template download URLs and SHA-256 hashes, resolved Godot SDK, .NET SDK/runtime, target framework, OS, architecture, renderer, and successful build commands in `docs/toolchain-manifest.md`.

The stable Godot C# basics page still gives a minimum for **Godot 4.5**; that does not establish every newer engine/runtime combination. M0 is required evidence, not a formality. [G5]

As of November 4, 2026, .NET 8 and .NET 9 remain supported until **November 10, 2026**; .NET 9 is not already out of support. Neither is a sensible long-lived fallback for this phase. If .NET 10 fails M0, record the precise failure and evaluate another supported stable Godot/.NET pairing. A temporary older-runtime diagnostic build does not pass the toolchain gate. [M1]

### 2.3 Godot conventions that affect this design

- Godot-attached C# classes are `partial`; attached class and `.cs` filename match. Build after changing exported properties/signals so the editor sees the generated bindings. [G5]
- Use ordinary C# events for domain/DTO payloads. Godot signals accept Variant-compatible types; do not make pure domain records inherit `GodotObject` just to emit them. Disconnect custom/captured callbacks on teardown. [G6]
- Feature folders use `snake_case`; C# files/classes use `PascalCase`. Keep scenes, scripts and exclusive assets together. [G7]
- Persist user files under `user://`; `res://` names shipped resources. Convert paths in the client adapter when using .NET file APIs. [G12]
- Ignore generated `.godot/`, `bin/`, `obj/`, exports and credentials; commit source assets, scenes, project files and safe export presets. [G13] Preserve source-adjacent `.import` metadata and any `.uid` sidecars generated by the pinned engine; do not blanket-ignore them. [G22], [G23]

## 3. Phase 1 architecture

### 3.1 Project dependencies and runtime ownership

Three production assemblies are enough for Phase 1. The arrows below mean **project references**, not trust relationships.

```mermaid
flowchart TD
    C[Godot client: presentation and adapters] --> S[Simulation: pure C# rules and replay]
    C --> P[Protocol: pure C# public DTOs]
    TS[Simulation tests] --> S
    TP[Protocol tests] --> P
    H[Future P2 server host] -.-> S
    H -.-> P
```

`Simulation` and `Protocol` do not reference each other or the client. In runtime flow, Godot views talk to `ISessionClient`; `LocalPracticeSession` maps DTOs to simulation commands and maps simulation outputs back to DTOs. The client project is the assembly boundary; folders inside it organize responsibilities without introducing unnecessary extra assemblies.

| Component / home | Owns | Must not own |
|---|---|---|
| `Main` / `client/app` | Composition, settings/store lifetime, screen routing, disposal | Scoring or global mutable match state |
| Views / `client/features` | Draw targets, display state, animate/audio feedback | Target validity, deadlines, score computation |
| `InputRouter` / `client/input` | GUI-aware input, mapping, timestamps, bounded queues | Collision-based hits or a trusted-input claim |
| `ISessionClient` / `client/session` | Start/submit/stop commands and state/outcome/result events | Synchronous network assumptions or node references |
| `LocalPracticeSession` / `client/session` | Local clock mapping, command validation, simulation ownership, output projection | Ranked admission or public leaderboard writes |
| `RoundSimulation` / `shared/Simulation` | Immutable rules, tick ordering, target state, hit/miss and final score | Godot APIs, storage, transport, authorization, current time reads |
| DTOs / `shared/Protocol` | Versioned public data, scalar coordinate/time fields, structural limits | Native callbacks, implementation interfaces, secrets, scene objects |
| `LocalScoreStore` / `client/persistence` | Practice history/settings persistence and recovery | Verification of ranked results |
| `IProtectionSession` / `client/protection` | Small lifecycle/status boundary; `UnprotectedSession` in Phase 1 | A universal boolean that certifies honest gameplay |
| `IInputEvidenceSink` / `client/diagnostics` | Optional bounded game-input observations and loss counts | Mandatory full motion recording or authoritative replay decisions |

Use an explicit `Main` composition root and constructor/property injection. Scene owners connect their children; reusable targets do not search the whole tree or reach into a global service locator. No autoload is needed initially. This follows Godot's guidance to keep scene relationships local and inject external dependencies. [G8]

### 3.2 Session interface and public data

Place `ISessionClient` in `client/session`, not in the wire DTO library. Its proposed shape is:

```text
Start(SessionStartRequest)     -> enqueue; state/outcome arrives through events
SubmitShot(ShotRequest)        -> enqueue; never return a hit synchronously
Stop(StopReason)               -> cancel and invalidate pending work
Pump()                        -> drain bounded work on the main thread
Dispose()                     -> unsubscribe and release session resources

Events: StateChanged(SessionSnapshot), ShotResolved(ShotOutcomeDto),
        Completed(SessionResultDto), Failed(SessionError)
```

`Pump()` is a client lifecycle hook. The local adapter gets a monotonic clock through an injected `ISessionClock`; a future remote adapter pumps network updates. The interface never lets the client advance an authoritative server clock.

| Data | Minimum fields and ownership |
|---|---|
| `SessionStartRequest` | Request/schema version, requested mode/ruleset ID, input category; custom public settings accepted only for practice. No future ranked seed. |
| `ShotRequest` | Round ID, monotonically increasing shot sequence, callback timestamp, quantized logical x/y, last presented snapshot ID. No hit/score claim. |
| `SessionSnapshot` | Round ID, lifecycle state, simulation tick, snapshot ID, public rules hash, visible targets and score counters. No source seed, full simulation object or unrevealed schedule. |
| `ShotOutcomeDto` | Round/shot IDs, accepted tick, hit/miss/rejected status, reason, consumed target ID if any, current counters. |
| `SessionResultDto` | Round ID, origin, terminal status, rules/version identifiers, final statistics. Phase 1 origin is always `LocalPractice`; the field itself never grants trust. |
| `ReplayRecord` | A Simulation-owned format: rules snapshot, versions, target events, accepted tick/sequence decisions, outcomes and terminal reason. It is not a network message. |

Avoid arbitrary object serialization. Define bounded primitive DTOs now; choose and test a wire encoding in P2. Do not assume .NET records automatically become valid Godot RPC arguments. A future Godot RPC adapter needs compatible values/bytes and stable RPC node paths/signatures. [G14]

### 3.3 Session lifecycle and shot flow

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Preparing: Start
    Preparing --> Countdown: configuration accepted
    Countdown --> Running: start deadline
    Running --> Finalizing: 60 second deadline
    Finalizing --> Completed: one immutable result
    Preparing --> Aborted: cancel or failure
    Countdown --> Aborted: cancel or failure
    Running --> Aborted: restart, focus loss, menu or failure
    Completed --> Idle: return or retry
    Aborted --> Idle: return or retry
```

Restart aborts the old round, clears queues, creates a new round ID, and starts a fresh countdown. Duplicate finalization and stale callbacks cannot save a result twice. There is no pause/resume in practice v1: Escape, focus loss or an active-round display-mode change aborts with a reason. This keeps the first ruleset's uninterrupted 60-second timing explicit; pausable training can become a separate later variant.

For a shot:

1. `_UnhandledInput` accepts a mouse-button press only while Running and inside the playable area. UI interactions have already had a chance to consume it.
2. `InputRouter` records callback time, logical coordinates and a sequence, then queues a `ShotRequest`. It performs no disk, native-protection or network work.
3. The local adapter validates round/state/sequence/range, maps the timestamp to a tick, and orders pending commands before advancing the simulation.
4. Simulation evaluates the target at that accepted tick and returns an immutable outcome. Only this outcome changes score.
5. Presentation may show a neutral click flash immediately; hit/miss feedback follows the outcome. Local execution normally resolves in the same frame. Predicted hit feedback and server reconciliation are P2 work.
6. At the terminal deadline, the adapter publishes one result, and the store persists a practice summary by round ID.

The nonblocking interface reduces coupling. P2 still requires substantial transport, authentication, delay, prediction, rewind and disconnect work; it is not a drop-in security upgrade.

### 3.4 Godot scene tree and lifetime

```text
Main (Node, Main.cs; persistent composition root)
├── ScreenRoot (Node)
│   └── PracticeScreen (Node, instantiated for one practice screen)
│       ├── Arena (Node2D, logical coordinates)
│       │   ├── TargetLayer (Node2D)
│       │   │   └── TargetView (Node2D; target.tscn PackedScene)
│       │   └── FeedbackLayer (Node2D)
│       ├── HudLayer (CanvasLayer)
│       │   └── Hud (Control: score, accuracy, countdown/time, Practice label)
│       ├── SessionController (Node; owns one ISessionClient)
│       └── InputRouter (Node)
└── OverlayLayer (CanvasLayer; errors and modal controls)
```

`main_menu.tscn`, `practice_screen.tscn`, `results.tscn`, `history.tscn`, and `settings.tscn` occupy `ScreenRoot` one at a time. Persist data/services in Main and dispose round services when leaving practice. Use a native visible absolute pointer initially; a custom software cursor is a later presentation option, since it can add frame-dependent perceived latency.

Targets are presentation nodes with a target ID and visual state. Use drawing or a sprite matching the mathematical radius. No `RigidBody2D`, physics collision signal, or `Area2D` owns scoring. Do not add a `Camera2D`, nested gameplay viewport, ECS, general event bus, or dependency-injection framework without a concrete need.

## 4. Concrete gameplay and data design

All numeric choices in this section are proposed defaults for **practice rules v1**. Changing an outcome-affecting value changes the rules hash/version; it does not silently rewrite an existing personal best or replay.

### 4.1 Rules and scoring

| Rule | Initial behavior |
|---|---|
| Modes | Static Click and Moving Click; one active circular target maximum |
| Logical viewport | 1920 × 1080, fixed 16:9; top 96 logical units reserved for HUD |
| Playable rectangle | `0 <= x < 1920`, `96 <= y < 1080`; targets remain inside with 16 units of padding beyond their radius |
| Start / duration | 3-second countdown outside scoring; 60 seconds of active simulation |
| Target size / lifetime | Radius 32 logical units; lifetime 120 ticks at 120 Hz (1 second). Practice settings allow radius 16–64 and lifetime 0.5–3 seconds, converted to whole ticks. |
| Static movement | No movement during target lifetime |
| Moving movement | Horizontal motion at 240 logical units/second, random initial left/right direction, reflection at legal center bounds. No physics engine or random per-frame velocity. |
| Spawn | First target at tick 0. After a hit or expiry, next target appears on the following tick. No replacement is hittable in the same tick that consumed the previous target. |
| Click | Left-button press edge; holding the button does not autofire. At most one accepted shot per tick; excess events are rejected with a reason. |
| Hit | Quantized point lies inside or on the circle at accepted tick, and the target is active and unconsumed |
| Miss | An otherwise valid accepted shot does not hit an active target; includes a shot during the one-tick replacement gap |
| Expiry | Increment expired-target count; no implicit shot/miss and no score penalty |
| Score | `100 × hits`; no speed bonus or miss penalty in v1. Acquisition time remains a separate metric. |
| Accuracy | `hits / (hits + misses) × 100`; zero accepted shots displays 0%, with hit/miss counts shown |
| Rejected/ignored input | Does not change accuracy or score; record a reason/counter for diagnostics |
| Reaction summary | Accepted hit tick minus target spawn tick; report median/mean acquisition time. This is simulation-relative time, not measured monitor-to-click reaction time. |
| Personal best | Completed uninterrupted rounds only; compare within exact mode, rules hash and input category. Paused/custom/changed rules never share an incompatible best. |
| Ties | Higher score, then fewer misses; preserve the earlier entry on a complete tie |

Public configuration is validated once and frozen per round. Reject impossible geometry, invalid modes, negative/oversized durations, nonfinite coordinates and arithmetic overflow before simulation. A radius/speed/lifetime change produces a separately identified custom-practice configuration. Do not tune a supposedly ranked formula in this phase.

### 4.2 Time and deterministic execution

Start with **120 ticks/second** and **256 integer subunits per logical unit**. Use signed 64-bit intermediates for distance squares and movement products. The target generator uses a versioned, checked-in integer PRNG algorithm with fixed seed/output test vectors; do not make replay stability depend on an unspecified framework RNG implementation. It is a practice generator, not a source of ranked unpredictability.

- A round is active on ticks `[0, 7200)`. A shot at tick 7199 can score; tick 7200 finalizes and rejects gameplay. Target validity is `[spawn_tick, expiry_tick)`.
- Map elapsed monotonic microseconds with `floor(elapsed_us × tick_rate / 1_000_000)`. Store the resolved tick with each accepted decision. Countdown time is outside this epoch.
- At each boundary: apply the round deadline first, expire old targets, create already-scheduled replacements, then process accepted shots in sequence order. Consume a target once and schedule replacement for the next tick.
- Keep accepted input ordered by `(accepted_tick, shot_sequence)`. Reject duplicates, wrong round IDs and retroactive events. Several frames within the same tick do not process its expiry/spawn twice.
- Integer target motion is a function of spawn state and elapsed ticks, including reflection. Define positive-modulo behavior explicitly and add wall/boundary fixtures. Presentation converts the resulting integers to Godot vectors only for drawing.
- `RoundSimulation.AdvanceTo(tick)` consumes an external tick; it never reads a clock. The local adapter drains queued shots in timestamp order before advancing to its current clock horizon. It does not use `_Process(delta)` accumulation or `Timer.Timeout` as the authoritative duration.
- The adapter may be pumped from `_Process`, but frame rate controls scheduling opportunities rather than game time. Draw the latest evaluated tick state initially; add interpolation only with matching displayed-state/shot tests.
- Cap catch-up work at 32 ticks per pump initially. If backlog exceeds 250 ms, abort with `TimingDiscontinuity` instead of extending the round, silently dropping time or blocking indefinitely. Benchmark these limits before freezing v1.

Godot documents monotonic tick APIs for interval measurement, while system-clock APIs can change when the clock is adjusted. Use `Time.GetTicksUsec()` behind `ISessionClock` in the Godot adapter and a controllable fake clock in tests. Callback timestamps describe when the application received an event; they do not recover hardware event time or the exact physical display time. [G11]

A later P2 server owns tick acceptance and bounded rewind. The client's timestamp and last-presented snapshot are hints requiring server validation; Phase 1's local clock mapping is not a latency-compensation algorithm.

### 4.3 Input, viewport and responsiveness

Set the Godot base size to 1920 × 1080, **stretch mode `canvas_items`**, and **stretch aspect `keep`**. This combination is a project choice to preserve competitive geometry; do not use `expand` to expose a larger aim field on ultrawide monitors. Allow normal window resizing between rounds and retain DPI awareness. [G9]

Use `InputMap` actions `shoot`, `restart`, `menu`, and `toggle_fullscreen`. Map gameplay button presses through `_UnhandledInput`, not frame-polled `Input.IsActionPressed`, so menus can consume clicks first. Decorative HUD/root Controls use `MouseFilter.Ignore`; actual controls/modal surfaces stop or accept input deliberately. Test the Start button's initiating click does not fire a shot in the new round. [G10]

Mouse-event positions have already passed through Godot's viewport stretch handling. Convert the event to Arena-local coordinates with `CanvasItem.MakeInputLocal` (or the equivalent inverse canvas transform), validate the half-open playable rectangle, then quantize with a documented nearest-subunit rule. Do not apply physical-window scaling twice and do not clamp clicks from black bars onto an edge target. [G20]

Use a round trip screen/viewport/local mapping test at edges and corners for 720p, 1080p, 1440p, 4K, ultrawide and 100/150/200% Windows scaling. If the engine suppresses an outside-viewport event, no shot is emitted; if it delivers one, bounds rejection must produce the same outcome.

Benchmark `Input.UseAccumulatedInput` both ways. Godot enables accumulation by default and documents the CPU/responsiveness tradeoff of disabling it. Prefer disabled accumulation during active play only if measured behavior is acceptable; restore the setting outside the round. This setting is not proof of hardware input and does not promise that every mouse report reaches the application. [G21]

Keep queues separate:

- **Shots:** fixed capacity 256; never merge or silently discard a shot. Overflow aborts the round with a diagnostic reason.
- **Optional motion diagnostics:** fixed ring capacity 16,384 records and at most 8 MiB retained per round; sample/drop according to a documented policy and count loss. Record only while focused and playing. Disabled by default.
- **Replay:** accepted commands/target events and timing decisions, not every cursor movement. Click-mode replay does not require a full motion trace.

The normal input callback performs no file writes, reflection-heavy serialization, logging per sample, or protection work. Avoid per-frame LINQ/temporary collections in hot paths; optimize measured allocation sources rather than introducing object pools by default.

### 4.4 Replay, configuration and versioning

Define and persist `RulesetVersion`, canonical `RulesetHash`, `SimulationVersion`, `GeneratorVersion`, `ArithmeticVersion`, and `ReplaySchemaVersion`. Protocol schema is a separate version. Serialize the rule fields in a specified canonical order before hashing; the hash identifies configuration and provides no tamper resistance.

A replay contains the rules snapshot, initial practice seed/generator identity, generated target events, ordered accepted/rejected shot decisions with reasons, terminal reason, and expected result. A seed-based generator replay checks generation; an event-based replay checks scoring from the actual recorded target events. Record accepted ticks, so replay does not recompute historical clock mapping. The future ranked equivalent is stored on the server; a practice seed may be local but is never included in the public session snapshot.

Reject unsupported replay/rules versions with a useful message. Do not silently reinterpret them with newer motion/scoring code. The Phase 1 requirement is a test/debug replay runner and a golden fixture corpus; a polished player-facing replay browser is deferred.

### 4.5 Persistence and failure behavior

Proposed app data layout, outside the source repository:

```text
user://
├── settings.cfg
├── practice_history_v1.json         # at most 500 summaries
├── practice_history_v1.json.bak     # last known-good save
├── replays/                         # opt-in, at most 20 files / 4 MiB each
└── diagnostics/                     # opt-in, bounded local observations
```

Use the Godot user-data location for writable state. Resolve `user://` at the client boundary before passing an OS path to .NET storage; never pass a literal `user://` string to `System.IO.File`. [G12]

- A summary stores a unique round ID, timestamp for display, terminal status, mode, rules hash/versions, input category, counts, score and acquisition statistics. Wall-clock changes affect display timestamps only.
- Write after a round or settings change, not in the input path. Use a temporary file in the same directory, flush, and replace the previous file with recovery/backup handling. Deduplicate summaries by round ID.
- Validate sizes, counts, schema and numeric ranges before accepting saved data. Derive personal bests from compatible completed history; all of it remains editable practice data.
- On corrupt JSON, keep the original, try the last known-good backup, and show a recoverable message. On an unsupported newer schema, preserve it and disable writes to that file until migration is defined.
- A disk-full/permission failure leaves the result visible and marks it unsaved; the game stays usable. A missing native/protection component is normal in Phase 1 and must not stop practice.
- Remote upload, cloud synchronization, accounts and a database migration system are outside this phase.

## 5. Proposed repository and file tree

### 5.1 What exists and what this document creates

At review time the repository contains the master plan, its archived original, README, LICENSE, and an untracked Phase 1 draft. There is no `project.godot`, solution or game source yet. **The tree below is the implementation target, not a claim that these files already exist.** Keep both plans at the root; the archived v0.1 stays untouched.

### 5.2 Phase 1 target

```text
PrecisionArena/
├── README.md
├── LICENSE
├── Precision_Arena_Development_Plan_v0.1.md       # current master, v0.2 content
├── Phase_1_Development_Plan.md                  # this plan
├── archive/
│   └── Precision_Arena_Development_Plan_v0.1.md # original, unchanged
├── PrecisionArena.sln
├── global.json                                 # exact tested .NET SDK
├── Directory.Build.props                       # engine-neutral C# settings
├── .editorconfig
├── .gitattributes
├── .gitignore
├── docs/
│   ├── toolchain-manifest.md
│   ├── phase_1_test_checklist.md
│   └── decisions/
│       ├── 0001-engine-runtime-renderer.md
│       └── 0002-rules-time-and-session-boundary.md
│
├── client/                                     # sole Phase 1 Godot res:// root
│   ├── project.godot
│   ├── PrecisionArena.Client.csproj             # Godot.NET.Sdk; 2 ProjectReferences
│   ├── packages.lock.json
│   ├── export_presets.cfg                      # Windows Desktop, x64
│   ├── icon.svg
│   ├── app/
│   │   ├── main.tscn
│   │   ├── Main.cs
│   │   └── SceneRouter.cs
│   ├── features/
│   │   ├── menu/
│   │   │   ├── main_menu.tscn
│   │   │   └── MainMenu.cs
│   │   ├── practice/
│   │   │   ├── practice_screen.tscn
│   │   │   ├── PracticeScreen.cs
│   │   │   ├── arena.tscn
│   │   │   ├── ArenaView.cs
│   │   │   ├── FeedbackLayer.cs
│   │   │   └── target/
│   │   │       ├── target.tscn
│   │   │       └── TargetView.cs
│   │   ├── hud/
│   │   │   ├── hud.tscn
│   │   │   └── Hud.cs
│   │   ├── results/
│   │   │   ├── results.tscn
│   │   │   └── ResultsScreen.cs
│   │   ├── history/
│   │   │   ├── history.tscn
│   │   │   └── HistoryScreen.cs
│   │   └── settings/
│   │       ├── settings.tscn
│   │       └── SettingsScreen.cs
│   ├── input/
│   │   ├── InputRouter.cs
│   │   └── CoordinateMapper.cs
│   ├── session/
│   │   ├── ISessionClient.cs
│   │   ├── ISessionClock.cs
│   │   ├── MonotonicSessionClock.cs
│   │   ├── SessionController.cs
│   │   ├── LocalPracticeSession.cs
│   │   └── SessionMapper.cs                    # DTO <-> domain projection
│   ├── persistence/
│   │   ├── ILocalScoreStore.cs
│   │   ├── LocalScoreStore.cs
│   │   └── SettingsStore.cs
│   ├── protection/
│   │   ├── IProtectionSession.cs
│   │   └── UnprotectedSession.cs
│   ├── diagnostics/
│   │   ├── IInputEvidenceSink.cs
│   │   ├── NullInputEvidenceSink.cs
│   │   ├── BoundedInputRecorder.cs
│   │   ├── smoke_test.tscn                     # development-only harness
│   │   └── SmokeTest.cs
│   ├── content/
│   │   └── rules/
│   │       ├── static_click_v1.json            # public default presets
│   │       └── moving_click_v1.json
│   └── assets/                                 # resources shared by several scenes
│       ├── theme.tres
│       └── audio/                              # small feedback sounds
│
├── shared/
│   ├── Simulation/
│   │   ├── PrecisionArena.Simulation.csproj     # Microsoft.NET.Sdk; no Godot/Protocol
│   │   ├── Rules/
│   │   │   ├── Ruleset.cs
│   │   │   ├── RulesetValidator.cs
│   │   │   └── RulesetHash.cs
│   │   ├── Geometry/
│   │   │   ├── LogicalPoint.cs
│   │   │   └── CircleHitTest.cs
│   │   ├── Targets/
│   │   │   ├── TargetState.cs
│   │   │   ├── TargetMotion.cs
│   │   │   ├── ITargetSource.cs
│   │   │   ├── PracticeTargetSource.cs
│   │   │   └── PracticeRngV1.cs
│   │   ├── Round/
│   │   │   ├── RoundSimulation.cs
│   │   │   ├── AcceptedShot.cs
│   │   │   ├── ShotDecision.cs
│   │   │   └── RoundResult.cs
│   │   └── Replay/
│   │       ├── ReplayRecord.cs
│   │       ├── ReplayTargetSource.cs
│   │       └── ReplayRunner.cs
│   └── Protocol/
│       ├── PrecisionArena.Protocol.csproj       # Microsoft.NET.Sdk; no Godot/Simulation
│       ├── SessionStartRequest.cs
│       ├── PublicRulesetDto.cs
│       ├── ShotRequest.cs
│       ├── ShotOutcomeDto.cs
│       ├── SessionSnapshot.cs
│       ├── SessionResultDto.cs
│       ├── SessionError.cs
│       ├── ProtocolVersion.cs
│       └── PayloadLimits.cs
│
├── tests/
│   ├── Simulation.Tests/
│   │   ├── PrecisionArena.Simulation.Tests.csproj
│   │   ├── packages.lock.json
│   │   ├── GeometryTests.cs
│   │   ├── TimingAndOrderingTests.cs
│   │   ├── GenerationAndMotionTests.cs
│   │   ├── ScoringTests.cs
│   │   └── GoldenReplayTests.cs
│   ├── Protocol.Tests/
│   │   ├── PrecisionArena.Protocol.Tests.csproj
│   │   ├── packages.lock.json
│   │   └── ContractValidationTests.cs
│   └── fixtures/
│       ├── golden_rounds/
│       └── invalid_payloads/
├── tools/
│   ├── build.ps1
│   ├── test.ps1
│   ├── export_windows.ps1
│   └── inventory_export.ps1
├── research/
│   ├── threat_model.md                         # references parent §3; scoped updates
│   ├── experiment_log.md
│   ├── export_inventory.md
│   ├── nativeaot_feasibility.md
│   ├── native_bridge.md
│   ├── custom_template_pck_coverage.md
│   ├── performance_baseline.md
│   └── spikes/                                 # minimal reproducible lab sources
│       ├── native_bridge/
│       ├── nativeaot/
│       └── custom_templates/                   # recipes, not engine source/binaries
└── artifacts/                                  # generated builds/reports; git-ignored
```

Create lock files wherever the selected restore workflow produces dependency graphs; the tree lists the package-consuming projects rather than prescribing hand-written locks. Keep script classes attached to scenes by their exact PascalCase `.cs` names even when scene filenames use snake_case.

**Build boundaries:** `client/PrecisionArena.Client.csproj` uses `ProjectReference` entries for `../shared/Simulation/PrecisionArena.Simulation.csproj` and `../shared/Protocol/PrecisionArena.Protocol.csproj`, resolved from `client/`. Shared code is compiled into assemblies, not loaded as `res://../shared` assets. Keeping `project.godot` under `client/` also prevents its default C# source glob from accidentally compiling server/test sources. Verify referenced DLLs are included in exports.

JSON preset assets need an explicit export inclusion rule if the selected export mode does not discover them as resources. Exclude development smoke scenes/scripts, test fixtures and research files from the release artifact; verify both packaged resources and compiled assembly contents rather than relying solely on a folder name.

### 5.3 Future homes, documented rather than scaffolded now

| Future path | Purpose / prerequisite |
|---|---|
| `server/` | Separate headless Godot .NET project in P2. Owns admission, live clocks, private target source/seed, validation and finalization. References Simulation and Protocol; client never references it. |
| `backend/` | P2 official-result persistence/accounts and P5 telemetry/review. Select service/database technology when its deployment requirements exist. |
| `native/Protection/` | P3 production C ABI runtime, promoted from a proven small research boundary. No kernel driver or universal engine fork is assumed. |
| `tools/ProtectionBuild/` | P3 restricted compiler, package/diversity tooling and private release recipes. |

Godot supports headless execution and dedicated-server exports without a separate specialized server binary. A plain .NET host is a later alternative, but it needs an explicit protocol adapter; sharing DTOs does not make it understand Godot scene RPC. [G18], [G14]

## 6. Implementation sequence and milestones

The first build/export happens before substantial gameplay. Define rules and contracts before implementing the simulation that uses them. Milestone completion requires the evidence below, not just the existence of files.

| ID | Work / deliverable | Depends on | Exit evidence | Proposed effort |
|---|---|---|---|---|
| M0 | Minimal .NET scene, toolchain/renderer spike, clean-machine export | None | Exact supported versions/hashes; shared DLL loads; exported property/signal works; exported app runs without editor/SDK or a separately installed .NET runtime | 1–2 days |
| M1 | Solution, feature folders, two plain libraries, restore/build/test/export scripts | M0 | Fresh checkout builds; locked restore succeeds; engine-free tests run without Godot; client has only approved project references | 1–2 days |
| M2 | Rules v1, lifecycle, DTOs, input ordering, version fields, chosen PRNG/test vectors | M1 | Written examples for zero shots, expiry boundary, duplicate input and deadline; no circular dependencies or secrets in DTOs | 1–2 days |
| M3 | Geometry, static generation, moving-target motion, scoring, replay runner | M2 | Golden tests reproduce identical target events, hit/miss decisions and result across explicitly supplied tick schedules | 3–5 days |
| M4 | Menu → countdown → practice → results loop; local session adapter; HUD/audio | M3 | Both modes complete; views cannot set score; fake-clock integration checks cover the local adapter; UI clicks and stale callbacks do not leak into gameplay | 3–5 days |
| M5 | Settings/history, storage recovery, input/resize/focus hardening | M4 | Bests separated by configuration; malformed saves recover; display/input matrix passes; no silently lost shots | 2–4 days |
| M6 | Windows debug/release exports, output inventory, performance/input comparison | M5 | Full exported loop tested on a clean machine; assembly/asset allowlist checked; named-hardware baseline report and regression evidence | 2–3 days |
| M7 | Acceptance review, research synthesis, P2/P3 handoff | M6 and bounded research reports | Checklist complete; unresolved issues assigned; toolchain/rules locked; next workstreams re-estimated from measurements | 1 day |

Planning allowance: approximately **4–7 full-time person-weeks** including the research boxes below and integration contingency. This refines the parent's P0+P1 estimate, rather than promising a delivery date. Learning Godot/.NET/native tooling can expand it; no staffing or calendar deadline has been assumed.

Run the R0/R1 research below alongside M3–M6 where capacity permits. P2 design can start after M3; a native VM is not a prerequisite for the ranked server design. Do not schedule core correctness behind open-ended protection research.

### 6.1 Time-boxed P0/P3 feasibility research

Keep minimal reproducible spike sources/recipes under `research/spikes/` and logs in the named reports. They are laboratory code, excluded from client builds. A report must say **passed**, **failed**, or **time-box exhausted**, including reproduction steps and the next decision. An exhausted research box is not a claim of feasibility and does not fail Phase 1 by itself.

| Experiment | Time box | Required evidence / decision |
|---|---:|---|
| Export inventory / R0 baseline | 0.5 day | List shipped EXE/DLL/PCK/data files, hashes, sizes and dependency origins. Inspect our own exported assembly and resources to establish what is exposed. Save an ordinary debug and release-equivalent baseline with build IDs. |
| NativeAOT | 1 day | Attempt the smallest exported scene on the pinned stack; exercise Godot bindings, signals and serialization. Record build/runtime errors, trimming/dynamic-loading constraints, file differences, startup and size. Standard .NET export remains the default. |
| Native bridge | 1 day | Build an x64 C++ DLL exposing one fixed-width, versioned C function; call it through P/Invoke. Specify calling convention, ownership and error return. Test missing DLL, wrong version and clean-machine dependencies. No memory scanner or anti-cheat agent is required. |
| Custom .NET templates + PCK coverage | 2 days | Build from the pinned engine revision with .NET support, correct glue/managed assemblies and matching debug/release templates. Test correct-key loading, wrong-key failure, non-empty encryption filters and which exported files remain outside encryption. Archive recipes and results, not secrets/binaries in source control. |

NativeAOT compiles to native code and has restrictions on dynamic assembly loading and runtime code generation. A successful ordinary C# export does not prove an AOT export will work, and native output is not an anti-analysis guarantee. [M3]

Godot PCK encryption requires custom templates with the key and explicit include filters. Treat it as protection of selected packaged resources at rest, not automatic coverage of exported managed/native libraries. The .NET template build also needs the .NET module, generated bindings and matching managed assemblies. [G16], [G17]

GDExtension allows native libraries without recompiling the engine, but the first spike uses a direct C ABI because it needs no Godot object classes. Only evaluate an extension or engine module after identifying a concrete missing hook. Do not assume a GDExtension supplies generated strongly typed C# bindings. [G15]

### 6.2 Build workflow to implement in M1

The scripts in §5 should resolve paths from the repository root, check exit codes, stop on failures, and save logs/build IDs. Document the selected tool path as `PRECISION_ARENA_GODOT`; it must point to the pinned .NET editor, not an unrelated executable on PATH.

Expected workflow, **to verify against the pinned toolchain rather than claiming it was run for this planning task**:

```powershell
dotnet restore PrecisionArena.sln --locked-mode
dotnet test tests/Simulation.Tests/PrecisionArena.Simulation.Tests.csproj --no-restore
dotnet test tests/Protocol.Tests/PrecisionArena.Protocol.Tests.csproj --no-restore
dotnet build client/PrecisionArena.Client.csproj --configuration Debug --no-restore
& $env:PRECISION_ARENA_GODOT --headless --editor --path client --import
& $env:PRECISION_ARENA_GODOT --headless --path client res://diagnostics/smoke_test.tscn
& $env:PRECISION_ARENA_GODOT --headless --path client --export-release 'Windows Desktop' ../artifacts/windows-x64/PrecisionArena.exe
```

Generate/commit the initial lock files before locked restore, and have the export script create its output directory first. The smoke scene must terminate with an explicit success/failure exit code. Import and export require editor capabilities; a headless pass proves neither graphics rendering nor physical mouse latency. Follow it with an interactive exported-build check. Godot's CLI supports these automation workflows; validate the exact options on the pinned binary. [G19]

Keep a separate clean-machine export check: copy the complete output directory, launch without editor/SDK/preinstalled runtime dependencies, play both modes, restart, change settings, relaunch, and verify persistence. Copying only the EXE is not a packaging test.

## 7. Verification and definition of done

### 7.1 Required verification matrix

| Area | Cases | Evidence / pass condition |
|---|---|---|
| Geometry | Center, exact radius, one subunit outside, negative/out-of-bounds/nonfinite input, maximum coordinate products | Correct boundary results; invalid inputs rejected before conversion; no overflow |
| Target generation/motion | Repeated seed, different seeds, all legal radii, reflection boundaries, expired/consumed targets | Stable test vectors; no target crosses legal center bounds; no repeated consumption |
| Tick semantics | Last legal tick, deadline tick, exact expiry, same-tick duplicate presses, hit then replacement | Matches §4 ordering; one terminal result; deterministic rejection reasons |
| Scheduling | Same timestamped command corpus under 30/60/144/240 FPS scheduling, small hitches, >250 ms discontinuity | Identical decisions when within catch-up policy; documented abort beyond it; no hidden round extension |
| Replay | Golden static/moving rounds, zero shots, all misses, mixed outcomes, abort, unsupported schema | Zero mismatched targets/decisions/results on supported pinned builds; unsupported versions fail clearly |
| Contracts | Wrong round, duplicate sequence, malformed/range-invalid DTOs, queue overflow, fake score field | Bounded rejection; no client score claim can enter a computed result |
| Scene integration | Start click, modal clicks, target despawn, repeated restart, results→menu→practice, focus loss | No click-through, dangling subscriptions, duplicate saves, orphan targets or input from an old round |
| Display/input | 720p/1080p/1440p/4K, ultrawide bars, Windows 100/150/200% scaling, corners, fullscreen, multi-monitor | Same logical point/radius produces same result; bars/HUD do not fire shots; active resize follows abort policy |
| Mouse sampling | 125/500/1000 Hz devices and higher polling rates where available; accumulation on/off | Measured delivery/queue behavior, no silently discarded clicks, diagnostics report their losses |
| Persistence | Missing file, corrupt/truncated JSON, newer schema, duplicate round, disk full, unwritable folder | Preserve source data, recover where possible, show unsaved state without crashing, segregate bests |
| Export | Debug and release, clean machine, referenced shared DLLs, JSON presets, fonts/audio, case-sensitive resource paths | Full playable loop, complete package, no missing bindings/assets or dependence on the development machine |
| Architecture/distribution | Project references, shared imports, compiled assembly contents, packaged file list | No Godot dependency in shared libraries; no server/research/test code or secret material in release |

Use xUnit for pure rules/contracts. Use the development Godot harness with an injected fake clock for local-adapter scheduling/lifecycle tests, because the adapter is compiled in the client assembly. Use manual checks for physical input/display/export behavior. Report the platform actually tested; Windows passing does not establish cross-platform deterministic equivalence. P2 adds the supported server OS matrix and network abuse/latency tests.

### 7.2 Performance baseline

The parent's budgets remain starting targets. Record a named reference machine before measurement: CPU/GPU/RAM, OS, driver, monitor refresh/resolution, mouse/polling setting, renderer, VSync/frame cap, engine/runtime, build hash, and diagnostic settings.

- Run release exports after warm-up; capture at least five 60-second rounds per mode. Separate startup, loading and settings transitions from steady play.
- Aim for **144 FPS**, approximately **6.94 ms per frame**. Record frame-time P50/P95/P99, stalls, allocation/GC observations, memory and CPU/GPU behavior. A miss requires a documented optimization or revised target decision, not an unqualified pass.
- Start at **120 Hz**; compare 60/120/240 Hz with equivalent durations/motion to evaluate tick precision and cost. Version any selected change before freezing replay fixtures.
- Initial simulation-cost budget: **P99 under 0.5 ms per tick** for the one-target local workload on the reference machine. This is a proposed Phase 1 budget, not a measured result or future multi-session-server capacity promise.
- Capture callback→queue→decision→render-submission timing and input-loss counters separately. Report this as software timing; optical click-to-photon latency requires suitable measurement equipment.
- Run with motion recording disabled, then enabled, and with accumulated input on/off. Keep queue capacity and overflow behavior in the report.
- Preserve ordinary debug and release-equivalent builds for P3 comparisons. Later protection overhead is evaluated against the same hardware/settings/workload, including the parent's P99/frame, initialization and memory budgets.

### 7.3 Phase 1 exit checklist

- [ ] Supported editor/SDK/runtime/template combination passes M0 and is pinned with reproducible instructions.
- [ ] Both 60-second modes run from menu to results in an exported Windows x64 build.
- [ ] Hit/miss, expiry, restart, focus, deadline, zero-shot accuracy and target replacement semantics are implemented as specified.
- [ ] Shared libraries build/test without the engine; scene scripts only present and route outcomes.
- [ ] Golden fixtures have zero decision/result mismatches; version changes are explicit.
- [ ] Coordinate/UI input checks pass; no silent shot loss or menu click-through.
- [ ] Local history and configuration-specific bests persist; corruption/unsupported-schema failures preserve data.
- [ ] Complete release output runs on a clean machine, and its inventory excludes development/server/research content.
- [ ] Performance/input measurements identify the reference hardware and any approved budget changes.
- [ ] Every bounded protection experiment has a result, reproduction evidence and follow-up decision; successful protection is not required to label practice complete.
- [ ] P2/P3 handoff records versions, boundaries, remaining risks and updated estimates.

A playable editor scene alone does not complete Phase 1. A completed Phase 1 is also not a public ranked release or a protected research prototype.

## 8. Risks, decisions and next-workstream handoff

| Risk / open decision | Resolution owner and gate |
|---|---|
| Current engine/runtime compatibility is unproven | M0 records actual export/runtime behavior; choose a supported stable pairing before feature work depends on it. |
| Local code is mistaken for trusted server code | Keep `LocalPractice` explicit in storage/UI; no uploader or official-result writer. P2 re-establishes authority on the server. |
| Session interface hides latency assumptions | Queue commands and use events now; P2 still designs synchronization, visible-state delay, prediction, bounded rewind and failure behavior. |
| Moving target is drawn at a different time than the shot is evaluated | Record accepted/presented ticks, start with non-interpolated presentation, quantify mismatch during M5/M6; do not claim perfect reaction-time fairness. |
| Custom templates/AOT absorb the gameplay schedule | Stop at the research time box, report blocker and keep the proven ordinary export path. |
| Engine bindings break under future protection | Preserve an exported-property/signal/scene-load fixture for P3; keep gameplay math out of native/VM hot paths. |
| Practice RNG is accidentally reused as ranked unpredictability | P2 supplies a private target source and keeps seed/unrevealed schedule server-side; evaluate a suitable source of unpredictability then. |
| Replay rules drift | Freeze integer arithmetic/order, rules hash and fixtures together; reject unsupported historical versions. |
| Persistence or high-rate diagnostics hurt input | Bound queues/history and perform serialization outside input callbacks; baseline with recording disabled. |
| Reference hardware, scoring feel and chosen tick rate are unresolved | Select hardware before M6; playtest v1, compare tick rates and publish the final decision before M7. |

The handoff bundle should contain the pinned toolchain, source/build IDs, public DTO specification, rules snapshot/hash, golden replay corpus, export allowlist, baseline reports and every spike outcome. Preserve the following boundaries when later work begins:

- **P2:** separate headless host and server-private generation; connection-derived identity; validated inputs; authenticated encrypted transport before public ranked play; server-produced immutable results. Sharing the simulation does not replace these controls.
- **P3:** versioned native ABI and selective protected routines outside scoring/input/rendering hot paths. Custom template coverage, AOT and any GDScript-facing facade are evidence-led choices.
- **P4:** incremental process-scoped evidence through a bounded sink. An unprotected, missing or failed component is a status/eligibility issue, not conclusive evidence of cheating.
- **P5:** keep client observations separate from server decisions and label their provenance. No detection accuracy or false-positive promise can be inferred from Phase 1 samples.
- **P6:** rerun release-equivalent replay, packaging, compatibility and performance checks with the integrated server/protection/update systems.

The next implementation action is **M0: prove and pin the smallest exported Godot C# application with one referenced plain C# library**. That result decides the toolchain the rest of this plan builds on.

## 9. Research sources

Reviewed November 4, 2026. These are official Godot/Microsoft sources. Live `stable` documentation may move; record version-specific pages or source revisions with the M0 manifest. The parent plan remains the reference for broader anti-cheat/protection research and long-term product goals.

| ID | Source | Used for |
|---|---|---|
| G1 | [Godot — Windows downloads][G1] | Dated stable editor and .NET template candidate |
| G2 | [Godot — C#/.NET platform support][G2] | Desktop support and web limitation |
| G3 | [Godot — Frequently asked questions][G3] | Language choice and tradeoffs |
| G4 | [Godot — Overview of renderers][G4] | Compatibility as the initial 2D renderer |
| G5 | [Godot — C# basics][G5] | SDK setup, generated project, script naming and binding workflow |
| G6 | [Godot — C# signals][G6] | Variant-compatible payloads and disconnection lifetime |
| G7 | [Godot — Project organization][G7] | Feature-local assets and filename conventions |
| G8 | [Godot — Scene organization][G8] | Composition, injection and scene ownership |
| G9 | [Godot — Multiple resolutions][G9] | Stretch, aspect ratio and DPI |
| G10 | [Godot — Using InputEvent][G10] | Input propagation and GUI consumption |
| G11 | [Godot — Time][G11] | Monotonic interval measurement |
| G12 | [Godot — File paths in projects][G12] | Resource versus user-data paths |
| G13 | [Godot — Version control systems][G13] | Generated caches, safe source files and line endings |
| G14 | [Godot — High-level multiplayer][G14] | Future adapter/RPC requirements |
| G15 | [Godot — What is GDExtension?][G15] | Optional native extension boundary |
| G16 | [Godot — Compiling with PCK encryption key][G16] | Template/key/filter requirements |
| G17 | [Godot — Compiling with .NET][G17] | Native engine plus managed bindings/template workflow |
| G18 | [Godot — Exporting for dedicated servers][G18] | Later headless host and export choices |
| G19 | [Godot — Command line tutorial][G19] | Import, headless checks and export automation |
| G20 | [Godot — Viewport and canvas transforms][G20] | Input-event coordinate conversion |
| G21 | [Godot — Input][G21] | Input accumulation behavior |
| G22 | [Godot — Import process][G22] | Imported-resource access and source metadata |
| G23 | [Godot — UID changes in 4.4, January 2025][G23] | Historical introduction of source UID sidecars; verify generated metadata on the pinned engine |
| M1 | [Microsoft — .NET support policy][M1] | Runtime support dates |
| M2 | [Microsoft — global.json][M2] | SDK selection and roll-forward policy |
| M3 | [Microsoft — Native AOT deployment][M3] | AOT behavior and restrictions |

[G1]: https://godotengine.org/download/windows/
[G2]: https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/index.html
[G3]: https://docs.godotengine.org/en/stable/about/faq.html
[G4]: https://docs.godotengine.org/en/stable/tutorials/rendering/renderers.html
[G5]: https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/c_sharp_basics.html
[G6]: https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/c_sharp_signals.html
[G7]: https://docs.godotengine.org/en/stable/tutorials/best_practices/project_organization.html
[G8]: https://docs.godotengine.org/en/stable/tutorials/best_practices/scene_organization.html
[G9]: https://docs.godotengine.org/en/stable/tutorials/rendering/multiple_resolutions.html
[G10]: https://docs.godotengine.org/en/stable/tutorials/inputs/inputevent.html
[G11]: https://docs.godotengine.org/en/stable/classes/class_time.html
[G12]: https://docs.godotengine.org/en/stable/tutorials/io/data_paths.html
[G13]: https://docs.godotengine.org/en/stable/tutorials/best_practices/version_control_systems.html
[G14]: https://docs.godotengine.org/en/stable/tutorials/networking/high_level_multiplayer.html
[G15]: https://docs.godotengine.org/en/stable/engine_details/engine_api/gdextension/what_is_gdextension.html
[G16]: https://docs.godotengine.org/en/stable/engine_details/development/compiling/compiling_with_script_encryption_key.html
[G17]: https://docs.godotengine.org/en/stable/engine_details/development/compiling/compiling_with_dotnet.html
[G18]: https://docs.godotengine.org/en/stable/tutorials/export/exporting_for_dedicated_servers.html
[G19]: https://docs.godotengine.org/en/stable/tutorials/editor/command_line_tutorial.html
[G20]: https://docs.godotengine.org/en/stable/tutorials/2d/2d_transforms.html
[G21]: https://docs.godotengine.org/en/stable/classes/class_input.html
[G22]: https://docs.godotengine.org/en/stable/tutorials/assets_pipeline/import_process.html
[G23]: https://godotengine.org/article/uid-changes-coming-to-godot-4-4/
[M1]: https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core
[M2]: https://learn.microsoft.com/en-us/dotnet/core/tools/global-json
[M3]: https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/
