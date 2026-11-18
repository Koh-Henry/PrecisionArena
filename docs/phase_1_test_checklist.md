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
| S5 | Corrupt `settings.cfg` by hand, then relaunch twice | First launch: "a copy was kept and defaults are used"; second launch: no settings warning; one `settings.cfg.corrupt-*` file | |
