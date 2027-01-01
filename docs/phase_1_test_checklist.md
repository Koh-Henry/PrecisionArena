# Phase 1 manual test checklist (M5)

Manual checks from `Phase_1_Development_Plan.md` §7.1 that the automated suites can't cover. `pwsh tools/test.ps1` covers engine-free logic. `pwsh tools/smoke.ps1` covers scene flow, focus, persistence, and window-pixel mapping at five window sizes (S1–S9). The rows below need a person, a real window and real hardware.

Record the hardware for every run. A row the available hardware can't exercise is marked **not tested**, never passed.

## Run record

| Field | Value |
|---|---|
| Date | 2026-11-17 |
| Commit | `c5138a0` (`feature/m5-persistence-hardening`) |
| Build | editor run (`Godot --path client`) |
| Machine | ASUS ROG Strix SCAR 16 (G635LR): Intel Core Ultra 9 275HX; NVIDIA GeForce RTX 5070 Ti Laptop GPU (driver 32.0.15.9191) plus Intel Graphics (driver 32.0.101.8826); 32 GB RAM |
| OS | Windows 11 Pro, build 26200 |
| Monitors | one built-in 16" panel (BOE NE160QDM-NM8), 2560×1600 at 240 Hz, 150% scaling |
| Mouse | external mouse; model and polling rate not recorded |

## Play

| ID | Check | Expected | Result |
|---|---|---|---|
| P1 | Play Static Click from menu to results | Countdown 3-2-1 with ticks and a "go" tone; target visible; hit and miss feedback and sounds; results show score, accuracy and acquisition | pass |
| P2 | Play Moving Click from menu to results | Target moves smoothly and reflects at the walls; it never leaves the arena | pass |
| P3 | Hold the left button down | One shot per press; holding does not autofire | pass |
| P4 | Move the cursor into the HUD band and click | No shot, no feedback ring | pass |
| P5 | Press R during countdown and during a round | A new countdown starts; no results screen | pass |
| P6 | Press Escape during a round | Back to the menu; History lists the round as aborted (left for the menu) | pass |
| P7 | Retry from results, and Menu → Start | The initiating click is never a shot | pass |

## Focus, display and input

| ID | Check | Expected | Result |
|---|---|---|---|
| D1 | Alt-Tab during a round | Results: "Round aborted: focus lost" | pass |
| D2 | Alt-Tab during the countdown | Menu: "Round cancelled: focus lost." | pass |
| D3 | F11 during a round | Ignored; the round continues | pass |
| D4 | F11 in the menu, then relaunch | Toggles fullscreen; the setting persists | pass |
| D5 | Drag the window title bar during a round | Round aborts (stall over 250 ms, or the window changed size) | pass |
| D6 | Win+Arrow snap or maximise during a round | Results: "the window changed size" | pass |
| D7 | Resize the window between rounds, then play | Arena letterboxes at 16:9; clicks hit where the cursor is | pass |
| D8 | Windows scaling 100% / 150% / 200% | Same as D7 at each scale; note which scales were tested | pass at 100%, 150% and 200% |
| D9 | 720p, 1080p, 1440p, 4K, ultrawide (or the nearest available) | Same as D7; letterbox bars never fire shots | not tested by hand: only the built-in 2560×1600 panel was used (smoke S9 covers five window sizes headless) |
| D10 | Multi-monitor: move the window to the other monitor between rounds | Plays normally; moving it during a round aborts | not tested: no second monitor connected |
| D11 | Mouse polling rates 125 / 500 / 1000 Hz where available | Every press produces exactly one outcome (feedback ring recolours) | not tested: polling rate not changed |
| D12 | In Settings, tick and untick Fullscreen, press F11, then Back | The window switches as soon as the box is ticked; F11 flips the box too; Back keeps whatever the box shows | pass (commit `7ecb9f8`) |

## Persistence

| ID | Check | Expected | Result |
|---|---|---|---|
| S1 | Change radius and lifetime, play, then check History | Shown as custom practice with its own personal best | pass |
| S2 | Make `%APPDATA%\Godot\app_userdata\Precision Arena\` read-only, then finish a round | Results show "Not saved: …"; the game keeps running | pass |
| S3 | Corrupt `practice_history_v1.json` by hand, then relaunch | Menu says the last good copy was restored; a `.corrupt-*` copy exists | pass |
| S4 | Turn on Save replays and finish a round | A file appears under `replays\`; at most 20 are kept | pass |
| S5 | Corrupt `settings.cfg` by hand, then relaunch twice | First launch: "a copy was kept and defaults are used"; second launch: no settings warning; one `settings.cfg.corrupt-*` file | pass |

## Gameplay refinements

| ID | Check | Expected | Result |
|---|---|---|---|
| G0 | Raw mouse check: run `research/mouse_probe` per its README and record the totals and verdict there | All four captured totals within 5%; visible fast/slow differ in Run A | |
| G1 | Sensitivity 0.5, 1.0 and 2.0: move the same 10 cm | The cursor covers about half, one and two times the distance | |
| G2 | Toggle "Enhance pointer precision", then play a round | No change in where the cursor goes | |
| G3 | Alt-Tab during a round and during the countdown | Round aborts or cancels as before; the Windows pointer is free and visible | |
| G4 | Each look at sizes 16, 40 and 96, windowed and fullscreen | Crisp, centred aim dot; size relative to targets unchanged | |
| G5 | Trail on and off | Trail follows only in practice; off by default | |
| G6 | Custom image: a good PNG, a 600 px PNG, a renamed .jpg, a corrupt file | Good one shows; others show a reason and keep the previous look | |
| G7 | Menu pointer | Shows the chosen look in menus with no trail | |
| G8 | Play Moving: any direction | Straight lines in every direction, mirror bounces, 1 s lifetime | |
| G9 | Play Chaos | Smooth swerves with occasional snaps; bounces; a target stays until hit | |
| G10 | Drawn-cursor lag | Feels acceptable compared with the Windows pointer | |
| G11 | Settings preview: hover it, then leave by Escape, Back and Alt-Tab | The Windows pointer is visible again each time | |

## Clean-machine procedure

Closes M0. The exported release build must run where no editor, SDK or separately installed .NET exists.

1. On the dev machine: `pwsh tools/export_windows.ps1 -Configuration Release -Preserve`, note the build ID, then `pwsh tools/clean_machine.ps1 -BuildId <id>`.
2. **Windows Sandbox (preferred):** open `artifacts\clean-machine\<id>\sandbox.wsb`. The build folder is mapped read-only at `C:\PA-Input`, the evidence folder writable at `C:\PA-Evidence`, and networking is off. `check.ps1` starts in a PowerShell window by itself.
   **Hyper-V VM or another PC:** copy `input\` there and run `powershell -ExecutionPolicy Bypass -File check.ps1 -InputDir <copy> -EvidenceDir <folder>`. Disconnect the network first.
3. `check.ps1` (Windows PowerShell 5.1):
   - verifies the zip hash
   - checks for a clean environment without an editor or separately installed .NET
   - extracts into a new `C:\PA Test With Spaces-<random>\` directory and prints the path. An explicit `-Target` must be a new folder.
   - runs the headless `--m0-smoke`, from the install folder and from another working directory
   - writes `check-results.txt` and exits nonzero on a failed row. For a developer-only run, `-DeveloperRehearsal` marks E1 as a rehearsal and still enforces all checksum, extraction and smoke checks.
4. After the checker prints the play command, play the rows below. Then run `check.ps1 -Collect` to copy the game's log, history and settings into the evidence folder, and save a screenshot there.
5. If the Sandbox can't render at all, the headless rows still count for E1–E3; play E4–E8 in a VM or on another PC and say so here. A missing runtime fails packaging: never fix it by installing .NET. Don't diagnose a missing GL driver as a missing runtime.

## Exported build

### Run record

| Field | Value |
|---|---|
| Date | |
| Build ID / zip SHA-256 | |
| Environment | Windows Sandbox / Hyper-V VM / other PC; OS build |
| GPU seen / rendering driver | from `check.ps1` and the game log (`opengl3` or ANGLE) |

| ID | Check | Expected | Result |
|---|---|---|---|
| E1 | Clean environment | No editor, SDK or modern .NET (`check.ps1` E1) | |
| E2 | Hash and path | Zip hash matches; extracted to a path with spaces (`check.ps1` E2) | |
| E3 | Headless smoke | Exit 0 and `M2 OK` (`check.ps1` E3) | |
| E4 | Both modes, visibly | Static and Moving play from menu to results | |
| E5 | Persistence | Restart, Escape and a settings change, then quit and relaunch: history and settings persist | |
| E6 | Working directory | Run `Set-Location C:\` and repeat the printed play command. `check.ps1` E6-headless also passes | |
| E7 | Offline | Runs with networking off throughout | |
| E8 | Renderer | Adapter and rendering driver recorded from the log | |
| E9 | Debug export (dev machine) | `PrecisionArena.console.exe` shows console output; E3 and E4 pass | |
| E10 | Release export (dev machine) | P1, P2, P5, P6, D1 and D4 re-run on `artifacts\windows-x64-release\PrecisionArena.exe` | |

## Neon UI

Capture the screenshots with `pwsh tools/ui_screenshots.ps1` (opens a window briefly).

| ID | Check | Expected | Result |
|---|---|---|---|
| U1 | Review `artifacts/ui/1280x720/*.png` and `artifacts/ui/2560x1440/*.png` against the mockups | Same look; nothing clipped; centred | |
| U2 | Every screen at 1280×720 windowed and fullscreen | Text legible; glow doesn't blur text; letterbox bars dark purple | |
| U3 | Hover and Tab focus on menu buttons | Hover brightens the glow; focus shows a magenta outline distinct from hover | |
| U4 | Play a round with `-- --diagnostics` | Frame P99 still within 6.94 ms (record in the next baseline) | |
| U5 | Orange targets on the grid, moving and Chaos | Targets stand out; the grid stays faint | |
