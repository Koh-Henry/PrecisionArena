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
| P4 | Click the HUD band and outside the arena | No shot, no feedback ring | pass |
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
