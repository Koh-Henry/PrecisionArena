# Phase 1 Piece C — Exports, Baseline, Research and Acceptance (M6–M7) Spec
2026-11-19 · PrecisionArena · Status: draft

Parent: `Phase_1_Development_Plan.md` (§1.2, §3.1, §4.2–§4.3, §5.2, §6 M6–M7, §6.1–§6.2, §7, §8) and the P3 milestones R0/R1 in `Precision_Arena_Development_Plan_v0.1.md` §9.2. Builds on the piece A spec (`2026-11-16-phase1-core-spec.md`) and the piece B spec (`2026-11-17-phase1-client-spec.md`), whose contracts are fixed inputs here. Where this spec is more specific than the parent plan, it wins for piece C.

## Problem & Goal
Piece A (engine-free Simulation and Protocol, CI) is on `main`. Piece B (practice loop, ClientCore, persistence, hardening) is in PRs #6 and #7, with the manual checklist run on 2026-11-17. Five gaps remain before Phase 1 can close:
- **M0 is still open.** No exported build has run on a Windows machine without the editor, SDK or .NET runtime, and the download hashes were never compared with the publisher's checksums.
- **Exports are unchecked.** Nothing scripts them, checks what they contain, or catches a packaging regression. CI has no Godot.
- **Release libraries aren't optimized.** The M0 Windows release export built `PrecisionArena.Simulation.dll` without optimizations. Godot's `ExportRelease` configuration isn't `Release`, so Microsoft.NET.Sdk doesn't optimize the plain libraries.
- **There are no measurements.** There is no frame-time, simulation-cost, input-delivery or latency baseline. The catch-up and backlog limits, tick rate and input accumulation are all unbenchmarked (parent §4.2, §4.3, §7.2).
- **The research and handoff aren't done.** There are no R0/R1 results, no P3/P4 seams, no acceptance review and no P2/P3 handoff.

Piece C delivers:
- **M6:** scripted Windows debug and release exports, with an inventory and checks on the file list, assemblies and PCK. A Godot CI job. The clean-machine run, which closes M0. The `IProtectionSession` and `IInputEvidenceSink` seams. Opt-in instrumentation, a benchmark tool, and a performance and input baseline on named hardware.
- **R0/R1 research (time-boxed):** export exposure (R0), then NativeAOT, a native C ABI bridge, and custom .NET templates with PCK encryption coverage (R1). Each one ends in a report.
- **M7:** an acceptance review against parent §7.3, ADRs that lock the toolchain and rules, a research synthesis, and the P2/P3 handoff with re-estimates.

## Non-goals
- No change to Simulation or Protocol behaviour, DTO shapes, rulesets, the tick rate or golden fixtures. No change to the persisted history, settings or replay schemas. If a measurement argues for another tick rate, ADR 0002 records it as a P2 decision; the ruleset stays as it is.
- No protection in the shipped build: no obfuscation, NativeAOT, native library, custom template or PCK encryption. Spikes stay lab code under `research/`.
- No code signing, installer, updater, version resources or icon work (P6).
- No upload, telemetry, accounts or networking. Diagnostics stay local and opt-in.
- No gameplay changes and no player-facing viewer for replays or diagnostics.
- No kernel driver, memory scanning, anti-cheat agent or integrity enforcement (P4).
- No platform other than Windows x64.
- No change to the `user://` location. Editor runs and exported builds share `%APPDATA%\Godot\app_userdata\Precision Arena\`.

## Design
Exports come only from `tools/export_windows.ps1`. It runs the pinned Godot headless into a fresh `artifacts/` folder, moves release symbols aside, writes a build record, and hands the folder to **`tools/DevTools`**. That is a new engine-free .NET console project which never ships and which no shipped project references. It inventories and checks exports, benchmarks the simulation and adapter, and aggregates baseline reports. Its logic is under xUnit with the same 80% gate.

The shipped seams and instrumentation are engine-free code in `shared/ClientCore/Protection` and `shared/ClientCore/Instrumentation`. Thin Godot probes live in `client/instrumentation/`. All of it is inert unless the game is launched with `-- --diagnostics`. The R1 spikes are separate projects under `research/spikes/`. They are outside both solutions, CI and the build scripts.

```
client (Godot.NET.Sdk) ──> ClientCore ──> Simulation
        │                      └────────> Protocol
        └──> Simulation, Protocol
DevTools (dev only)   ──> ClientCore, Simulation      # nothing references DevTools
research/spikes/*     ──> may reference Simulation    # nothing references spikes
```

Rejected alternatives:
- **PowerShell-only export checks.** Metadata and PCK parsing in PowerShell can't be unit-tested or covered. PowerShell still drives Godot and the file system.
- **The parent's `client/diagnostics/` home for the recorder.** Piece B compiles that folder out of `ExportRelease` because it holds the smoke harness, and the baseline must run on release builds.
- **A diagnostics checkbox in Settings.** It changes the settings schema and UI. A launch argument is reproducible in scripted baseline runs.
- **A second export preset without symbols.** `dotnet/include_debug_symbols` is per preset. Moving the PDBs out after export keeps them byte-matched to the shipped DLLs and needs no second preset.
- **Running the smoke harness against an exported build.** The harness is dev-only and excluded from exports. Exported builds get the automated `--m0-smoke` check and manual play.
- **Spikes inside `client/`.** Godot.NET.Sdk's `**/*.cs` glob would compile and ship them.
- **An exact PCK entry list.** Exported scene paths embed content hashes, so every scene edit would break it. The PCK is checked with patterns instead; the output file list is exact.

## Units

### C1: exports, CI and R0 (`feature/m6-exports`)
| Unit | Purpose / interface |
|---|---|
| `tools/DevTools/PrecisionArena.DevTools.csproj` | `Microsoft.NET.Sdk` console app, `net10.0`, references ClientCore and Simulation, no packages, no lock file. Root `PrecisionArena.sln` only. Entry `Cli.Run(string[] args, TextWriter out, TextWriter err) → int`. Exit codes: 0 = pass, 1 = check failed, 2 = usage or I/O error. |
| `tests/DevTools.Tests` | xUnit with the pinned packages, lock file and architecture test. `tools/test.ps1` gains `Include=[PrecisionArena.DevTools]*`. |
| `DevTools inventory <dir> --config debug\|release --out <file>` | `ExportInventory`: every file, relative path with `/`, sorted ordinally, bytes, lowercase SHA-256, plus totals and the PCK listing (Data & API) |
| `DevTools check-export <dir> --config … --allowlist <file> --out <file>` | Applies the file, assembly and PCK rules (Rules), writes an `ExportCheckReport` and prints each violation |
| `DevTools allowlist-update <dir> --config … --allowlist <file>` | Rewrites that config's exact file list from an export. The diff is reviewed in the PR. |
| `PckReader` | Reads the header and directory of the PCK format that Godot 4.7.2 writes. The plan pins the layout from the engine source at tag `4.7.2-stable` and checks it on a real export. It reports format version, engine version, flags and, per entry, path, offset, size and encrypted flag. |
| `AssemblyInspector` | `System.Reflection.Metadata` only, never `Assembly.Load`. Reads name, referenced assemblies, type names, `DebuggableAttribute` and `res://` string literals. |
| `tools/export_allowlist.json` | Exact file list per config, denied file patterns, assembly rules and PCK patterns (Data & API) |
| `Directory.Build.props` (changed) | `<Optimize>true</Optimize>` when `Configuration == ExportRelease`. Godot builds the plain libraries with that configuration, and Microsoft.NET.Sdk optimizes only `Release` by default. In the M0 Windows release export (`artifacts/m0/run-001`), `PrecisionArena.Simulation.dll` had `DisableOptimizations` set while `PrecisionArena.Client.dll` was optimized. The assembly check below keeps it fixed. Integer-only rules mean the golden fixtures and scheduling tests must still pass unchanged. |
| `tools/export_windows.ps1 -Configuration Debug\|Release [-Zip] [-Preserve]` | The export pipeline (Rules) |
| `tools/inventory_export.ps1 -Path <dir> -Configuration …` | Runs `DevTools inventory` and `check-export` on any export folder; called by the export script |
| `tools/godot-pins.json`, `tools/install_godot.ps1 -Destination <dir>` | Pinned editor and template archives (URL, file name, SHA-256). The script downloads them if missing, verifies the hashes, extracts the editor, and installs only the Windows template files into `%APPDATA%\Godot\export_templates\4.7.2.stable.mono\`. It never edits user environment variables. |
| `.github/workflows/ci.yml`, job `godot` | `windows-latest`, beside `test`. Caches the editor and template subset, keyed on the hash of `godot-pins.json`. Runs `install_godot.ps1`, `tools/smoke.ps1` and `export_windows.ps1` for both configs. Uploads logs, inventories and check reports, never binaries. |
| `tools/clean_machine.ps1 -BuildId <id>` | Prepares `artifacts/clean-machine/<buildId>/`: the release zip and its `.sha256`, `check.ps1` (for Windows PowerShell 5.1) and `sandbox.wsb` (Rules) |
| `docs/toolchain-manifest.md` | Windows host section, Windows archive hashes compared with the publisher's checksum file, and M0 acceptance closed with clean-machine evidence |
| `docs/phase_1_test_checklist.md` | New sections: "Clean-machine procedure" and "Exported build" rows E1–E10 with their own run record |
| `research/threat_model.md` | Phase 1 threat model scoped from parent §3: assets, the practice attacker, everything client-side treated as untrusted, the trust rules, and R0 observations |
| `research/export_inventory.md` (R0) | Debug and release inventories, what each exposes, two tamper demonstrations, and the R0 decision (Rules) |
| `research/experiment_log.md` | Append-only: date, experiment, build ID, commands, result, link to the report |

### C2: seams, instrumentation and baseline (`feature/m6-baseline`)
| Unit | Purpose / interface |
|---|---|
| `ClientCore/Protection/IProtectionSession` | `: IDisposable`. `ProtectionStatus Status { get; }`, `void Initialize()`, `void BeginRound(long roundId)`, `void EndRound(long roundId)` |
| `ProtectionStatus`, `ProtectionState` | `sealed record ProtectionStatus(ProtectionState State, string Provider, string? Detail)`; `ProtectionState { Unprotected, Initializing, Active, Degraded, Failed }` |
| `ClientCore/Protection/UnprotectedSession` | Always `(Unprotected, "none", null)`; every call is a no-op. The only implementation that ships in Phase 1. |
| `ClientCore/Instrumentation/LaunchOptions` | `static LaunchOptions Parse(IReadOnlyList<string> userArgs)` → `DiagnosticsLevel Diagnostics` (`Off`, `Timing`, `Samples`), `InputAccumulation Accumulation` (`Default`, `OffDuringRounds`), `IReadOnlyList<string> Warnings` |
| `IInputEvidenceSink`, `NullInputEvidenceSink`, `BoundedInputRecorder` | `void Record(in InputSample sample)`. The recorder preallocates 16,384 samples and has `Reset(long roundId)`, `Stored`, `Dropped` per kind, `Totals` per kind and an interval histogram per kind. |
| `InputSample`, `InputSampleKind` | `readonly record struct InputSample(InputSampleKind Kind, long TimestampUs, float X, float Y)`, with the virtual cursor position in arena logical units. `InputSampleKind { Motion, Press, Release }` |
| `LatencyHistogram` | Fixed buckets (Rules). `Add(long us)`, `Count`, `Min`, `Max`, `Sum`, `Percentile(double p)`, sparse export |
| `ShotTimingTracker` | Per round: `OnSubmitted(int seq, long callbackUs, int presentedTick)`, `OnResolved(ShotOutcomeDto o, long nowUs)`, `OnPostDraw(long nowUs)`, `Unresolved`, `PendingOverflow` |
| `FrameStats`, `PumpStats` | Frame interval and process time; pump duration and ticks advanced per pump |
| `RoundDiagnostics` | Times practice pumps and owns the recorder, tracker, stats, environment and memory readings for one round. `DiagnosticsReport Build(CompletedRound, DateTimeOffset)`. |
| `DiagnosticsReport`, `DiagnosticsSerializer`, `DiagnosticsArchive` | Schema v2 JSON (Data & API). The archive writes `diagnostics/<yyyyMMddTHHmmssfffZ>-<roundId>.json` through `IFileStore` with temp-then-move, keeps the newest 20, and reports failures without ever being fatal. |
| `client/instrumentation/InputEvidenceTap` | `Node` added to `PracticeScreen` only at `Samples` level. `_Input` reads the clock first, then records motion, press and release while the round is Running. It never marks events handled and does no I/O. |
| `client/instrumentation/FrameProbe` | `Node` added at `Timing` level or above. Records the frame interval and `Performance` process time per frame, and connects `RenderingServer.FramePostDraw` to the tracker. |
| `SessionController`, `InputRouter`, `PracticeScreen` (changed) | With diagnostics on: `Pump()` is timed with `Stopwatch.GetTimestamp()`, and the router reports `(sequence, timestamp, presented.Tick)` after `SubmitShot`. With `OffDuringRounds`, the screen saves and clears `Input.UseAccumulatedInput` when Running starts and restores it when the round ends and in `_ExitTree`. |
| `AppServices`, `Main` (changed) | Parse `LaunchOptions`. Own the `IProtectionSession` (smoke can inject a spy) and one `RoundDiagnostics` per round. Diagnostics reports are written in the same deferred end-of-frame call as the history record. `--m0-smoke` handling is unchanged. |
| `DevTools bench [--rounds N] [--out <file>]` | Simulation per-tick cost at 60/120/240 Hz and adapter pump cost under lag (Rules) |
| `DevTools baseline-report <dir> --out <file.md>` | Groups diagnostics reports by build, mode and options, and writes the markdown tables for the baseline |
| `client/diagnostics/SmokeTest.cs` (S11–S13) | Diagnostics report, protection lifecycle and accumulation restore (Testing) |
| `research/performance_baseline.md` | Reference machine, procedure, bench and play results, and decisions (Rules) |
| `docs/phase_1_test_checklist.md` | D11 attempted with the recorder; baseline run record |

### C3: R1 research spikes (`feature/r1-spikes`)
| Unit | Purpose / interface |
|---|---|
| `research/Directory.Build.props`, `research/Directory.Build.targets` | Empty `<Project/>`s, so the root analyzer and warnings-as-errors settings neither apply to nor break lab code |
| `research/spikes/nativeaot/` | Minimal Godot .NET project with `PublishAot=true`: an `[Export]` property, a `[Signal]`, a scene reload, and a round trip of `tests/fixtures/golden_rounds/static_zero_shots.json` through `ReplaySerializer` and `ReplayRunner`. `run.ps1` exports it and runs its smoke flag. |
| `research/spikes/native_bridge/` | `native/pa_bridge.h`, `native/pa_bridge.cpp`, `build.ps1` (MSVC, `/MT` and `/MD` variants, plus an ABI v2 DLL for the mismatch test). A `managed/` console harness and a minimal Godot scene call it through `LibraryImport`, wrapped in a spike-only `NativeProbeSession : IProtectionSession`. |
| `research/spikes/custom_templates/` | `recipe.md` and `build_templates.ps1`: engine source checkout, .NET glue, managed assemblies, debug and release templates with a throwaway PCK key, and the encryption export matrix. Recipes only, never engine source, binaries or keys. |
| `research/nativeaot_feasibility.md`, `research/native_bridge.md`, `research/custom_template_pck_coverage.md` | One report per spike (Rules) |

### C4: acceptance and handoff (`feature/m7-acceptance`)
| Unit | Purpose |
|---|---|
| `docs/decisions/0001-engine-runtime-renderer.md` | Locks Godot 4.7.2 .NET, `net10.0`, SDK 10.0.403 and Compatibility (with the GL driver path seen on each machine), with evidence links. Supersedes the unmerged Windows M0 ADR in the local backup. |
| `docs/decisions/0002-rules-time-and-session-boundary.md` | Rules v1 and hashes, 120 Hz, the catch-up and backlog limits, the accumulation decision, the ClientCore and `ISessionClient` boundary, and the mapping of display changes to `Failure`. Each with its measurement. |
| `docs/phase_1_acceptance.md` | Parent §7.3 exit checklist with one evidence link per item, and the parent §7.1 matrix row by row: automated, manual, or not tested with the reason |
| `docs/phase_1_handoff.md` | The parent §8 bundle (Rules) and the boundaries to preserve (P2–P6). An updated risk register, an unresolved-items table (item, why it's open, owning workstream, next step) and P2/P3 re-estimates from the measured results. |
| `research/experiment_log.md` | Synthesis section: what each experiment changed in the plan |
| `docs/toolchain-manifest.md`, `README.md` | Manifest marked locked; README links to the piece C docs |

## Rules (normative)

### Export pipeline (`tools/export_windows.ps1`)
1. Require `PRECISION_ARENA_GODOT`, exiting 2 as `smoke.ps1` does. Compute the build ID `yyyyMMddTHHmmssZ-<7-char sha>[-dirty]`.
2. Delete `artifacts/windows-x64-<cfg>/` only after checking that its full path is inside the repository's `artifacts/`. Then recreate it.
3. Run `--headless --path client --import`, then `--headless --path client --export-<debug|release> "Windows Desktop" <out>/PrecisionArena.exe --log-file artifacts/logs/export-<cfg>.log`.
4. **Failure** means any of: a non-zero exit, a log line containing `ERROR:` or `Build failed`, or a missing `PrecisionArena.exe`, `PrecisionArena.pck` or `data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Client.dll`. M0 saw the exporter exit 0 without a solution file, so the exit code alone is not enough.
5. **Release only:** move every `*.pdb` in the output to `artifacts/symbols/<buildId>/`, keeping relative paths. This is the private symbol archive (parent §6.2, release hygiene).
6. Write `artifacts/windows-x64-<cfg>.build-info.json` (Data & API), then run `inventory_export.ps1`. A check violation fails the script.
7. **Exported smoke:** start the exported executable (`PrecisionArena.console.exe` for debug, `PrecisionArena.exe` for release) with `--headless --log-file <log> -- --m0-smoke` and allow 60 s. Require exit 0, `M2 OK` in the log, and no `SCRIPT ERROR` or `ERROR:` line.
8. `-Zip` writes `artifacts/PrecisionArena-<buildId>-win-x64-<cfg>.zip` and records its SHA-256 and size in the build info. `-Preserve` copies the zip, inventory, check report, build info and symbols to `artifacts/baselines/<buildId>/`. That is how the debug and release baselines are kept for P3 comparisons.

The preset stays as it is: `Windows Desktop`, `exclude_filter="diagnostics/*"`, no encryption, no embedded PCK. `client/diagnostics/**` is compiled out of `ExportRelease` (piece B).

### Export checks (`DevTools check-export`)
- **Files.** The output's sorted path list must equal the config's exact list in `export_allowlist.json`. Each missing or unexpected path is one violation. Denied patterns fail even for a listed path: release denies `**/*.pdb` and `PrecisionArena.console.exe`, and both configs deny `**/*.cs`, `**/*.csproj`, `**/*.sln`, `**/export_credentials.cfg`, `**/*.key`, `**/*Tests*.dll`, `**/xunit*`, `**/coverlet*` and `**/Microsoft.TestPlatform*`. Patterns use `/`, `*` (within a segment), `**` (across segments) and `?`, matched case-insensitively.
- **Assemblies** (every `data_*/PrecisionArena.*.dll`):
  - The set is exactly Client, ClientCore, Simulation and Protocol.
  - ClientCore, Simulation and Protocol reference no `GodotSharp*`.
  - None references `GodotSharpEditor`, DevTools, xunit, coverlet, `Microsoft.TestPlatform*` or `*.Tests`.
  - In release, `PrecisionArena.Client.dll` defines none of the denied types (`SmokeTest`, `ManualSessionClock`, `FixedSessionEntropy`), and every `PrecisionArena.*` assembly is optimized: its `DebuggableAttribute` lacks `DisableOptimizations`.
  - In release, every `res://` literal in `PrecisionArena.Client.dll`'s user strings must name a PCK entry `X`, `X.remap` or `X.import` with exact case. This is the parent §7.1 case-sensitive resource path check: NTFS hides case mistakes and PCK lookups don't.
- **PCK.**
  - The reader must parse the whole directory. An unsupported format version or an encrypted directory is a violation that names the value; the reader never guesses.
  - Limits: at most 100,000 entries, paths of at most 4,096 bytes, and every offset and size within the file.
  - There must be no entry under `res://diagnostics/`, and no entry matching the PCK denied patterns (`**/*.csproj`, `**/*.sln`, `res://export_presets.cfg`, `**/export_credentials.cfg`).
  - No `.cs` entry may hold source text. `dotnet/include_scripts_content=false` should export placeholders; the plan pins their observed size.
- The check report lists every violation; it does not stop at the first.

### Godot CI job
- `install_godot.ps1` verifies SHA-256 before extracting. A mismatch fails the job, and so does a hash missing from `godot-pins.json`. Only cache-miss runs download (the template archive is 1.2 GB). The cache holds the extracted editor and the Windows template files only.
- The job sets `PRECISION_ARENA_GODOT` for itself, then runs `tools/smoke.ps1`, `export_windows.ps1 -Configuration Debug` and `export_windows.ps1 -Configuration Release`. It must be green before merge, like `test`. Headless Godot needs no GPU, so a hosted runner is enough.
- Publisher checksums: C1 compares the Windows editor zip and the template archive against the checksum file published with the `4.7.2-stable` release (`SHA512-SUMS.txt`; the plan confirms the name) and records the result in the manifest. The macOS archive is out of scope, since development moved to Windows.

### Clean-machine procedure (closes M0; ported from the M0 guide §8)
- **Environment:** Windows Sandbox on the dev PC is preferred. It is disposable and inherits no installed apps. A Hyper-V VM (Hyper-V is running) or a separate PC also qualifies. Record the OS build, the GPU seen, and the rendering driver the game reports (`opengl3` or the ANGLE fallback).
- `clean_machine.ps1` writes `sandbox.wsb` with three settings: the build folder mapped read-only at `C:\PA-Input`, an evidence folder mapped writable at `C:\PA-Evidence`, and `<Networking>Disable</Networking>`. Every run is therefore offline. The game needs no network, so a separate online run adds nothing.
- `check.ps1` must run on **Windows PowerShell 5.1**, the only shell a clean Windows has. It:
  1. verifies the zip's SHA-256;
  2. extracts the zip to `C:\PA Test With Spaces\`;
  3. records that `Get-Command dotnet` finds nothing and that `$env:ProgramFiles\dotnet` doesn't exist;
  4. runs the headless `--m0-smoke` check (exit 0 and `M2 OK`);
  5. copies the logs to the evidence folder and prints the manual rows.
- **Manual rows E1–E10:**

  | Row | Check |
  |---|---|
  | E1 | Clean environment: no editor, SDK or modern .NET |
  | E2 | Hash verified; extracted to a path with spaces |
  | E3 | Headless smoke passes |
  | E4 | Both modes play visibly from menu to results |
  | E5 | Restart, Escape and a settings change, then quit and relaunch: history and settings persist |
  | E6 | Launch from a different working directory |
  | E7 | Runs offline throughout |
  | E8 | Renderer and adapter recorded |
  | E9 | Debug export: E3 and E4 on the dev machine, with console output visible |
  | E10 | Release export on the dev machine: P1, P2, P5, P6, D1 and D4 re-run |

  Save a screenshot and `user://logs/godot.log` with the evidence.
- **Failures.** A missing runtime fails packaging; never fix it by installing .NET. If the Sandbox can't render at all, the headless check still counts for E1–E3. E4–E8 then move to a Hyper-V VM or another PC, and the record says so. Don't diagnose a missing GL driver as a missing runtime.

### R0: export exposure (0.5-day box)
- Inventory both configs. Use `AssemblyInspector` output to record that the shipped IL, type and member names and string literals are readable. Also record that the PCK is unencrypted, whether `.cs` placeholders exist, and that PDBs ship unless moved.
- Two tamper demonstrations, recorded and then reverted:
  - Edit `practice_history_v1.json` to a fake personal best. Expected: it is accepted, because practice data is editable. This documents the trust model.
  - Flip one byte in a copy of `PrecisionArena.ClientCore.dll` or the PCK. Expected: a crash, a load failure or silent acceptance. Whichever happens, it shows there is no integrity check.
- Decision recorded: Phase 1 protects no routine. Candidate routines for P3, and whether AOT is viable, are carried to R1 and the handoff.

### Protection seam
- `UnprotectedSession` is the only shipped implementation. Its status proves nothing and is never shown as a trust claim. It is not persisted, and "Local Practice — unverified" is unchanged. Main logs one startup line: `Protection: unprotected (none)`.
- `Initialize` runs once at startup. `PracticeRoundMonitoring` calls `BeginRound` once inside `Pump` when the round first runs. If that same pump aborts before display, the terminal snapshot and matching `LastRound` identify the round. Cancelling a countdown has no result and triggers neither call. `EndRound` runs in the deferred end-of-frame record call because an input handler can call `Stop()` and raise `Completed`.
- Practice never depends on it. `AppServices` catches any exception from the seam, switches to `(Failed, provider, exception type)`, logs a warning, and carries on (parent §4.5: a missing component is normal in Phase 1).
- The `--m0-smoke` path (exported property, signal and shared-library hash) is kept unchanged as the binding fixture for P3, and the R1 spikes reuse its pattern.

### Instrumentation
- **Off by default.** `-- --diagnostics` selects `Timing`; `-- --diagnostics=samples` selects `Samples`. `--input-accumulation=default|off-during-rounds` picks the accumulation behaviour; `Default` leaves Godot's setting alone. Unknown, duplicate or malformed arguments each add a warning, which is logged at startup and otherwise ignored. `--m0-smoke` is a known argument and behaves as before.
- **Input callbacks stay cheap.** The tap and router do O(1) array or histogram updates only: no I/O, no per-event allocation, no per-event logging. Disk writes happen only in the deferred end-of-round record.
- **Capture window** spans the first `running` snapshot through the terminal snapshot. Memory deltas include synchronous replay self-check and exclude deferred history, replay writes and report construction. If the first pump after countdown aborts before display, both memory readings occur at the terminal snapshot. Its report identifies the round and abort reason, with one timed pump and no frame or input samples. Startup is measured once per launch, from `Process.StartTime` to the first menu frame, and copied into each report.
- **Clocks:** event timestamps (callback, decision, post-draw, frame interval) use `ISessionClock`, the same base as `CallbackTimestampUs`, so the smoke harness's manual clock drives them. Durations (pump time) use `Stopwatch`.
- **Recorder** keeps the first 16,384 samples of a round and counts every later one as dropped, per kind. Totals and interval histograms cover every event, including drops. It records only while Running. Each position comes from the virtual cursor after applying the event, including motion sensitivity and clamping to the arena. Samples never feed scoring.
- **Shot timing.** For each shot the router submitted, the tracker records:
  - callback → decision: the clock when `ShotResolved` is handled in the pump
  - decision → post-draw: the first `FramePostDraw` after it
  - callback → post-draw
  - presented lag `= AcceptedTick − presentedTick`, for hit and miss only; adapter rejections are counted separately

  The tracker holds at most 256 pending shots, the same as the shot queue; overflow is counted. Shots still unresolved at round end are counted, and must be 0. `FramePostDraw` marks render submission, not presentation or photons (parent §7.2).
- **Input consistency check** (`Samples` level, per round): the left-button presses the tap saw in `_Input` while the presented snapshot was `running` must equal the router's `submitted + ignoredOutsideArena` for that round. Both read the same presented snapshot within a frame. A mismatch means a click was lost or duplicated between `_Input` and `_UnhandledInput`.
- **Histogram buckets:** 10 µs wide below 1 ms, 100 µs wide from 1 ms to 100 ms, 10 ms wide from 100 ms to 10 s, then one overflow bucket. `Percentile(p)` takes rank `ceil(p × n)` (1-based) and returns the upper bound of the bucket holding it, capped at the exact `Max`. Count, sum, min and max are exact. A negative input counts as 0 and increments `NegativeSamples`. Histograms are serialized sparsely, as `[upperBoundUs, count]` pairs.
- **Per-frame and per-round values:**
  - every frame: interval and process time
  - the full duration of each pump that starts, advances or ends a round, and its tick delta from the previous pump (initial tick 0, histogram 0..32 plus overflow). A separate `Stop()` contributes no pump.
  - stalls: frame intervals over 50 ms and over 250 ms
  - at round start and end: GC counts for generations 0–2, `GC.GetAllocatedBytesForCurrentThread()`, `GC.GetTotalMemory(false)`, `Environment.WorkingSet` and `OS.GetStaticMemoryUsage()`
  - render CPU and GPU time where the renderer reports it, otherwise recorded as unavailable
- Each report pairs the round identity and outcome with the runtime environment, measurements and optional input samples. It omits the seed.

### Benchmark (`DevTools bench`)
- Run `-c Release` on AC power. Warm-up rounds are discarded; the default is 20 measured rounds.
- **Simulation:** for tick rates `r` ∈ {60, 120, 240} and both modes, use the bench-only ruleset `(1, mode, r, 60r, 32, r, moving ? 240 : 0)`, which passes `RulesetValidator` (`240×256 % r == 0`). The shot corpus is deterministic from `PracticeRngV1(1)`: one shot every `r/4` ticks, alternating the active target's centre (a hit) and an empty point (a miss). Time each `AdvanceTo(t)`, plus any `Submit` at `t`, with `Stopwatch.GetTimestamp()`. Report ns P50/P95/P99/max from the exact sorted samples, together with the Stopwatch resolution.
- **Adapter:** `LocalPracticeSession` with a bench clock, pumped at lags of {1, 2, 4, 8, 16, 30} ticks, with 0 and 4 queued shots. Report the pump duration distribution, and confirm that a lag of 31 aborts with `TimingDiscontinuity`.
- **Budget lines printed:** 120 Hz P99 per tick under 0.5 ms (parent §7.2), and the 30-tick pump P99 against the 6.94 ms frame budget.
- Output is a markdown table on stdout plus `artifacts/bench/<buildId>.json`. The bench rulesets never ship; 60 and 240 Hz exist only to inform P2's server-cost estimate.

### Performance and input baseline (`research/performance_baseline.md`)
- **Reference machine:** the dev laptop already named in the checklist run record. Record:
  - power source and Windows power mode
  - the GPU that actually rendered, from the report (the laptop has NVIDIA and Intel GPUs)
  - panel resolution and refresh rate
  - mouse model and polling rate (from the user)
  - VSync and frame cap, engine and runtime versions
  - build ID and zip SHA-256
- **Build:** a `-Preserve`d release export. Each configuration is a fresh launch, and its first round is a discarded warm-up.

  | ID | Launch | Rounds |
  |---|---|---|
  | B1 primary | fullscreen, VSync on (default), `-- --diagnostics` | 5 Static + 5 Moving |
  | B2 headroom | `--disable-vsync -- --diagnostics` | 3 Moving |
  | B3 recorder | `-- --diagnostics=samples` | 3 Moving |
  | B4 accumulation | `-- --diagnostics=samples --input-accumulation=off-during-rounds` | 3 Moving |
- **Report:**
  - every parent §7.2 field for the machine and build
  - for each configuration: frame interval and process time P50/P95/P99/max, stall counts, pump cost and ticks per pump, shot latencies, presented lag, input counts and drops, GC and allocation deltas, memory, startup time
  - the bench tables
- **Decisions, each recorded with its numbers:**
  - **144 FPS target:** met if B1's frame interval P99 is at most 6.94 ms in both modes. Otherwise record an optimization or a revised target; an unqualified pass is not allowed (parent §7.2).
  - **Simulation budget:** bench P99 per tick at 120 Hz under 0.5 ms.
  - **No silent loss:** in every round, `Unresolved == 0` and the input consistency check holds.
  - **Recorder:** report the B3 − B1 process-time P99 delta and B3's drops. Drops at the measured polling rate are a P4 capacity note; Phase 1 doesn't change the recorder.
  - **Accumulation:** keep `Default` unless B4 against B3 improves shot callback → decision P99 or presented lag by at least one tick (8.33 ms) with frame P99 still within budget. If it does, the `LaunchOptions` default becomes `OffDuringRounds` (a one-line change and its test), and ADR 0002 records it.
  - **Catch-up and backlog:** keep 32 ticks and 250 ms if no baseline round aborted with `TimingDiscontinuity` and the bench's 30-tick pump fits the frame budget. Otherwise ADR 0002 records the finding for P2. Changing `SessionLimits` is allowed but not expected.
  - **Tick rate:** 120 Hz stays for practice v1, and the 60/240 Hz bench numbers go to the handoff.
- **D11:** if the mouse software can set 125/500/1000 Hz, run B3 once at each rate. The motion interval histogram measures delivery. Otherwise D11 stays "not tested" and M7 assigns it.

### Research spikes (R1)
- **Every report has:** date, time box and time spent, toolchain, build IDs, question, setup with exact commands, observations, and a result of **passed**, **failed** or **time-box exhausted**, followed by the next decision. Each run also gets an `experiment_log.md` line. An exhausted box is not a feasibility claim and does not fail Phase 1 (parent §6.1).
- **Isolation:** lab code lives under `research/spikes/<name>/`, outside both solutions, CI and `tools/*.ps1`. Nothing in `client/`, `shared/` or `tests/` references it. Outputs go to `artifacts/spikes/<name>/`. No secrets, keys, engine source or binaries are committed.
- **NativeAOT (1 day).** Questions:
  - Does the pinned stack export an AOT build for Windows x64?
  - Do the exported property, signal and scene reload work?
  - Does reflection-based `System.Text.Json` in `ReplaySerializer` survive trimming? It is expected not to by default. Record the IL2026/IL3050 warnings and try a source-generated context in the spike copy only.

  Compare file count, size and startup time (process start to `M2 OK`) with the ordinary export, and record what an inspector still sees. Standard export remains the default (parent §6.1).
- **Native bridge (1 day).**
  - ABI: `extern "C" __declspec(dllexport)`, x64, declared `__cdecl` and matched with `CallingConvention.Cdecl`. `uint32_t pa_bridge_abi_version(void)` returns 1. `int32_t pa_bridge_checksum(const uint8_t* data, int32_t length, uint32_t* out)` returns 0, or −1 for a null pointer, or −2 for a negative length.
  - Ownership: the caller owns every buffer. No allocation, callback or string crosses the boundary.
  - Managed side: `LibraryImport` (source-generated, AOT-friendly) behind `NativeLibrary.TryLoad`. A missing DLL gives `(Failed, "native-bridge", "missing")`, and a version other than 1 gives `"abi mismatch"`.
  - Tests: missing DLL, the v2 DLL, and the `/MD` build on the clean Sandbox (expected to fail without the VC++ runtime) against the `/MT` build. Record `dumpbin /dependents` output. Also check whether a Godot export copies the DLL at all.
- **Custom .NET templates and PCK coverage (2 days).**
  - Build: check out `4.7.2-stable` into `artifacts/spikes/godot-src/`. Build with `module_mono_enabled=yes`, generate the glue, build the managed assemblies, then build `template_debug` and `template_release` with `SCRIPT_AES256_ENCRYPTION_KEY` set to a key generated for that run and stored only under `artifacts/spikes/keys/`.
  - Export a copy of the client from `artifacts/spikes/` with `encrypt_pck=true`, non-empty `encryption_include_filters`, and `encrypt_directory` both on and off.
  - Tests: the correct key loads (`--m0-smoke` passes); a wrong key fails, with its error recorded; `DevTools` shows encrypted flags per entry; and an explicit list of everything left outside encryption (the executable and every `data_*` file, including managed DLLs).
  - The report records each key's SHA-256 fingerprint only. No key is ever written into `client/`.
- **Prerequisites not on the dev machine (checked 2026-11-19):** Visual Studio 2022 Build Tools with the C++ desktop workload and a Windows SDK, CMake and SCons. NativeAOT also needs MSVC's linker on Windows. Python 3.13.5 is present, Hyper-V is running, and Windows Sandbox is not enabled. The user installs or enables these; a spike whose prerequisite is missing reports "time-box exhausted" with that reason.

### Acceptance and handoff (M7)
- `phase_1_acceptance.md` ticks a parent §7.3 item only with an evidence link (log, report, commit or checklist row). A row the hardware couldn't exercise stays "not tested", is never marked passed, and goes to the unresolved table. Today that is D9, D10 and possibly D11.
- **The handoff bundle has:**
  - the pinned toolchain (manifest and pins)
  - source commit and build IDs with zip hashes for the preserved baselines
  - the public DTO specification (piece A spec, Data & API) and rules snapshots with hashes
  - the golden replay corpus location
  - `export_allowlist.json`, the bench and baseline reports, and every spike result
  - the P2 replay-trust requirements already recorded in the piece A spec
- **Locking:** after M7, changing a pinned version, ruleset or limit requires a new ADR, plus a version bump where the parent's versioning rules call for one.
- **Re-estimates:** P2 and P3 are re-estimated from measured spike outcomes, with the reason for each change. Creating GitHub issues from the unresolved table is optional and happens only on the user's go-ahead.

## Data & API
`export_allowlist.json`:
```json
{
  "schemaVersion": 1,
  "files":  { "debug": ["…exact sorted paths…"], "release": ["…"] },
  "deniedFiles": { "all": ["**/*.cs", "…"], "release": ["**/*.pdb", "PrecisionArena.console.exe"] },
  "assemblies": {
    "expected": ["PrecisionArena.Client", "PrecisionArena.ClientCore", "PrecisionArena.Simulation", "PrecisionArena.Protocol"],
    "engineFree": ["PrecisionArena.ClientCore", "PrecisionArena.Simulation", "PrecisionArena.Protocol"],
    "deniedReferences": ["GodotSharpEditor", "PrecisionArena.DevTools", "xunit*", "coverlet*", "Microsoft.TestPlatform*", "*.Tests"],
    "releaseDeniedTypes": ["SmokeTest", "ManualSessionClock", "FixedSessionEntropy"]
  },
  "pck": { "denied": ["res://diagnostics/**", "**/*.csproj", "**/*.sln", "res://export_presets.cfg", "**/export_credentials.cfg"] }
}
```
- **Inventory:** `{ schemaVersion: 1, buildId, config, fileCount, totalBytes, files: [{ path, bytes, sha256 }], pck: { formatVersion, engineVersion, flags, entryCount, entries: [{ path, bytes, encrypted }] } }`
- **Check report:** `{ schemaVersion: 1, buildId, config, passed, violations: [{ rule, path, detail }] }`
- **Build info:** `{ buildId, commit, dirty, config, godotVersion, dotnetSdk, createdUtc, exportLog, zip: { file, bytes, sha256 } | null }`
- **Diagnostics report** uses `schemaVersion: 2`, camelCase, strict options as for history and `NewLine = "\n"`. Readers enforce the 8 MiB limit before parsing and reject unsupported versions before binding the v2 environment.
  - identity: `roundId`, `rulesetId`, `rulesHash`, `terminal`, `abortReason`, `recordedAtUtc`
  - environment:
    - `buildKind`: `editor`, `debug` or `release`
    - `godotVersion`, `runtime`, `os`, `cpu`
    - `adapter`, `adapterVendor`, `renderingDriver`
    - `vsync`, `maxFps`, `refreshHz`, `windowMode`, `windowSize`, `screenScale`
    - `diagnostics`, `inputAccumulation`, `sensitivityHundredths`, `cursorLook`, `cursorTrail`, `startupMs`
  - measurements:
    - `frames` (interval and process histograms, stall counts)
    - `pumps` (duration histogram, ticks histogram, max)
    - `shots` (`submitted`, `resolved`, `unresolved`, `awaitingPostDraw`, `pendingOverflow`, `rejected`, three latency histograms, a presented-lag histogram)
    - `input` (presses seen by the tap, ignored-outside, per-kind totals, stored and dropped counts, interval histograms)
    - `memory` (start and end snapshots)
    - `render` (CPU and GPU histograms, or `null`)
  - `samples` holds `[[kind, tUs, x, y], …]` at the `Samples` level and `null` at the `Timing` level
- **Launch arguments:** after `--`: `--m0-smoke`, `--diagnostics[=timing|samples]`, `--input-accumulation=default|off-during-rounds`. Engine options such as `--disable-vsync`, `--max-fps` and `--headless` go before `--`.

## Security
Practice stays offline and client-controlled. Piece C adds tooling and evidence; it adds no trust.
- **The protection status is not proof.** `Unprotected` is the truthful Phase 1 state. No result, label or file treats any status as a verification.
- **Diagnostics hold behavioural data.** Mouse traces can be personal, so they are opt-in, local only and never uploaded. Each report is at most 8 MiB, the newest 20 are kept, and file names come only from timestamps and round IDs. `DevTools` reads reports as untrusted input: a size limit before parsing, and strict JSON.
- **Release hygiene is enforced, not assumed.** `check-export` blocks dev harness types, test assemblies, sources, project files, credentials and PDBs. Symbols are kept privately in `artifacts/`.
- **Untrusted binaries are parsed, never executed.** `DevTools` reads PCKs and DLLs with bounded, offset-checked reads and `System.Reflection.Metadata`. It never loads code from an export.
- **Downloads are verified.** CI verifies archives against pinned SHA-256 before use, and the cache key is bound to the pins file. A hash records identity; the publisher checksum comparison is recorded separately.
- **Keys are throwaway.** Spike keys live only under `artifacts/spikes/keys/`, are recorded by fingerprint, and never reach `client/`. `export_credentials.cfg` stays git-ignored.
- **The native bridge is narrow:** fixed-width arguments, validated lengths, no callbacks, and no arbitrary memory access or native calls.
- **Clean-machine runs are isolated:** the input folder is mapped read-only and networking is off.

## Testing
- **DevTools.Tests** (gate: 80% line coverage of `PrecisionArena.DevTools`):
  - inventory on a temp tree: order, `/` paths, hashes, totals
  - glob rules: each operator, case-insensitivity, `..` can't escape
  - file rules: missing, unexpected, denied-overrides-listed, and `allowlist-update` round trip
  - assembly rules on real built assemblies (ClientCore passes `engineFree`; a fixture assembly with a denied type or reference fails), the `res://` literal check, and the optimized-build check
  - `PckReader` on synthetic PCKs built to the pinned layout: entries, encrypted flags, bad magic, unsupported version, truncation, offsets past the end, the count limit
  - bench smoke: a tiny run produces every configuration with correct counts; timings are not asserted
  - `baseline-report` on two synthetic reports
  - architecture: DevTools has no Godot reference, and no shipped assembly references DevTools
- **ClientCore tests** (gate unchanged):
  - `LaunchOptions`: each argument, unknown, duplicate, malformed, `--m0-smoke`
  - `LatencyHistogram`: bucket edges at 999/1,000/99,999/100,000 µs, the rank rule, overflow, negatives, sparse export
  - `BoundedInputRecorder`: capacity and keep-first, totals continuing after full, reset, **zero bytes allocated per `Record`** (measured with `GC.GetAllocatedBytesForCurrentThread`)
  - `ShotTimingTracker`: pairing, post-draw after several resolutions, unresolved, pending overflow, rejections excluded from lag
  - `DiagnosticsSerializer`: round trip, rejection of unknown fields, a full buffer under 8 MiB
  - `DiagnosticsArchive`: names, pruning to 20, non-fatal failure, temp cleanup
  - `UnprotectedSession`
  - `RoundDiagnostics.Build` against a real `CompletedRound` from the adapter
  - architecture: ClientCore still references only System, Simulation and Protocol, and the Simulation source scan now also covers `client/instrumentation/**`
- **Smoke** (`tools/smoke.ps1`, now also in CI):
  - **S11:** with diagnostics injected at `Samples`, a round with injected clicks (inside and outside the arena) writes exactly one report. It parses, its shot counts equal the outcomes, `unresolved` is 0, and the input consistency check holds. With diagnostics off, no file is written.
  - **S12:** a spy `IProtectionSession` sees `Initialize` once, and `BeginRound`/`EndRound` once per round that reached Running. A countdown abort produces neither, and a throwing spy leaves practice working.
  - **S13:** with `OffDuringRounds`, `Input.UseAccumulatedInput` is false during Running and restored after the round and after leaving the screen.
- **Export:** both configs pass `export_windows.ps1`, including `check-export` and the exported smoke, locally and in CI.
- **Manual:** E1–E10, baseline runs B1–B4, and D9–D11 where hardware allows.
- **Done means:**
  - `pwsh tools/test.ps1` passes locally and in CI, with Simulation, Protocol, ClientCore and DevTools each at ≥ 80%
  - `pwsh tools/smoke.ps1` passes (S1–S13), and the CI `godot` job is green
  - both exports pass their checks; `--m0-smoke` still exits 0 from the editor and from both exports
  - `git diff main -- shared/Simulation shared/Protocol tests/fixtures` is empty
  - the clean-machine record closes M0 in the manifest
  - every R0/R1 report has a result; `performance_baseline.md` names the hardware and records each decision
  - the M7 documents are complete
  - each branch is one reviewed PR merged to `main`

## Decisions
| Question | Choice | Why |
|---|---|---|
| Piece C branches | C1 `feature/m6-exports` → C2 `feature/m6-baseline`; C3 `feature/r1-spikes` after C1, in parallel with C2; C4 `feature/m7-acceptance` last | One reviewed PR per unit. M6 is split because exports and instrumentation touch different files. C3 needs C1's PCK reader. |
| Export checks | C# `DevTools` under xUnit; PowerShell orchestrates | Testable and covered; metadata without loading code |
| Output file allowlist | An exact, reviewed path list per config, plus denied patterns | The pinned engine keeps the runtime file set stable, so any change shows up as a reviewed diff |
| PCK checks | Patterns, not an exact list | Exported scene names embed content hashes |
| Release symbols | Moved to `artifacts/symbols/<buildId>/` after export | A private symbol archive, byte-matched, with no second preset |
| Where shipped instrumentation lives | `ClientCore/Instrumentation` and `client/instrumentation` | `client/diagnostics` is compiled out of release |
| Where the protection seam lives | `ClientCore/Protection` | Engine-free and unit-tested. Supersedes the parent's `client/protection` home, as ClientCore did for the adapter. |
| Diagnostics switch | Launch argument, off by default | Reproducible; no settings schema or UI change |
| Recorder overflow | Keep the first 16,384 and count the rest; totals and intervals over all events | O(1), allocation-free, exact loss counts |
| Timestamps | `ISessionClock` for events, `Stopwatch` for durations | Same base as shot timestamps; the fake clock works in smoke |
| Render timestamp | `RenderingServer.FramePostDraw` | The parent's "render submission"; not photons |
| Tick rate | 120 Hz unchanged; 60/240 Hz benchmarked only | Rules changes are out of scope for piece C |
| Input accumulation | Godot default unless the B4 criterion is met | Assumes button positions aren't merged; B4 checks it |
| Clean machine | Windows Sandbox preferred, Hyper-V VM or another PC as fallback | Disposable, no host apps, offline by config |
| Godot in CI | New `godot` job: smoke, both exports, checks | Regression evidence for packaging; piece B deferred it to here |
| Spikes | `research/spikes`, outside solutions, CI and root props | Lab code never ships and never breaks the main build |
| Native boundary | C ABI with `LibraryImport`, no GDExtension | Parent §6.1; no engine objects are needed |
| PCK keys | Throwaway per run, fingerprint only | No secrets in the repo |
| Persisted schemas | Unchanged | History, settings and replays stay at v1 |
| Untestable manual rows | Stay "not tested"; M7 assigns them | Parent rule: never marked passed |

## Assumptions
- PRs #6 and #7 merge before C1 branches from `main`. If they haven't, C1 stacks on `feature/m5-persistence-hardening`, as M5 did on M4.
- With `dotnet/include_debug_symbols=true`, a release export also ships PDBs. A debug export on 2026-11-17 shipped the four `PrecisionArena.*.pdb` files.
- The exported executable honours `--headless`, `--log-file`, `--disable-vsync`, `--max-fps` and user arguments after `--`. M0 used `--headless` and `--log-file` this way.
- Without OpenGL 3.3, Windows Sandbox renders the Compatibility renderer through Godot's ANGLE (Direct3D 11) fallback. If it doesn't, the fallback environment applies.
- `RenderingServer.FramePostDraw` fires once per drawn frame, after viewports update.
- Godot's input accumulation merges only mouse motion. A button event keeps its own position and is delivered in the same frame. B4 checks this.
- The exported PCK holds `.cs` placeholders with no source text, and text scenes become binary with a `.remap` entry. The plan confirms both on a real export.
- The dev laptop is the reference machine, and the user supplies the mouse model and polling rate.
- The user installs the R1 prerequisites and enables Windows Sandbox. Both need admin rights, and Sandbox needs a reboot.

## Open Questions
None block writing the plan. Four are the user's call; the recommended option is listed first:
1. **Clean-machine environment.** Enable Windows Sandbox (Windows 11 Pro supports it), or use a Hyper-V VM or another PC.
2. **R1 prerequisites.** Install VS 2022 Build Tools with the C++ workload, plus CMake and SCons, before C3. Otherwise the spikes that need them end as "time-box exhausted".
3. **CI cost.** The `godot` job adds a few minutes per push on `windows-latest` once its cache is warm. The alternative is running it only on pushes to `main` and by manual dispatch.
4. **Mouse polling rate.** If the mouse software can't change the rate, D11 stays open for the handoff.

Two design choices are most worth a review before planning: shipped instrumentation in ClientCore behind a launch argument, and the exact output file allowlist.
