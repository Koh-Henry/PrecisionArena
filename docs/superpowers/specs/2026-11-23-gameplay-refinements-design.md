# Gameplay Refinements: Sensitivity, Two New Modes and Circle Cursors — Design
2026-11-23 · PrecisionArena · Status: draft

Builds on the Phase 1 specs: core (`2026-11-16-phase1-core-spec.md`), client (`2026-11-17-phase1-client-spec.md`) and export/acceptance (`2026-11-19-phase1-export-acceptance-spec.md`). Where this design differs from them, it wins for this work. It deliberately reverses two Phase 1 deferrals:
- `Phase_1_Development_Plan.md` §1.2 lists a "relative/FPS cursor mode" as out of scope for P1, and §3.4 says "use a native visible absolute pointer initially; a custom software cursor is a later presentation option". The client spec's non-goals also exclude a custom software cursor.
- This design brings in a game-drawn cursor driven by relative mouse movement. It is still a 2D cursor in the arena, not an FPS camera.

## Why
- **Sensitivity.** Most games let the player set sensitivity in the game. Here the only control is the mouse's DPI or Windows' pointer speed, which also changes every other game and the desktop. The player wants to tune this game on its own, without touching DPI.
- **New modes.** The existing Moving Click target only travels side to side. The player wants targets that move in any direction, and a harder "chaos" mode whose targets change speed and direction unpredictably.
- **Cursor.** The Windows arrow looks out of place. The player wants circle cursors in the spirit of rhythm-game cursors, with a choice of looks, an adjustable size, an optional trail, and room for more looks later, including the player's own image.
- **Why now.** The player wants this in before the performance baseline (export/acceptance spec, Task 7), so the baseline measures the game as it will be played.

## Goals
1. A sensitivity multiplier in Settings that scales raw mouse movement on the practice screen.
2. A new **Moving: any direction** mode: each target moves in a straight line at constant speed in a random direction, bouncing off the walls at the mirror angle.
3. A new **Chaos** mode: targets swerve smoothly toward new random headings and speeds, with occasional sudden snaps. Motion is always continuous. They bounce at the mirror angle, and each one stays until it is hit.
4. Three built-in circle cursor looks, an adjustable size and an optional trail, all chosen in Settings.
5. A cursor-look system where a new look is added without changing the rest of the game, plus a player-supplied image as one such look. Its appearance isn't guaranteed.
6. A regrouped Settings screen with a live cursor preview.
7. Every round stays deterministic, replayable and checkable, exactly as today.

## Non-goals
- No FPS-style camera, cm/360 conversion or importing sensitivity from other games.
- No tracking (hold-to-shoot) mode, and still only one target at a time.
- No change to how Static Click or Moving Click (side to side) behave, score or are recorded.
- No in-game tuning of chaos parameters. The values below are fixed for this version of the mode.
- No cursor animations beyond the trail, no sharing or downloading of cursor images, and no image formats other than PNG.
- No changes to networking, protection, exports tooling or the C2 instrumentation design beyond what the new input path requires (Instrumentation below).

## Anti-goals (failure even if it "works")
- Existing personal bests, history, saved replays or golden fixtures stop matching or stop loading.
- The mouse stays captured or hidden after leaving the practice screen, after Alt-Tab, or after a crash or quit path.
- The drawn cursor lags more than the unavoidable one frame: no smoothing, no interpolation, no extra queued frames.
- Windows pointer acceleration ("Enhance pointer precision") or pointer speed changes where shots land during a round.
- A bad or hostile cursor image crashes the game or corrupts settings.

## Constraints
- Godot 4.7.2 .NET, Compatibility renderer, Windows 11 x64, .NET SDK 10.0.403. Engine-free logic stays in `shared/ClientCore` under its 80% line-coverage gate. Views never reference Simulation types (ArchitectureTests).
- The Simulation stays integer-only and platform-independent, with no floating point, no clock and no engine. Same inputs give byte-identical replays.
- Serializers stay strict: unknown fields rejected, versions checked.
- Performance targets from the export/acceptance spec still hold, including the new modes and the drawn cursor: frame P99 ≤ 6.94 ms at the 144 FPS target, and 120 Hz simulation per-tick P99 < 0.5 ms.
- The export allowlist (C1) is exact. Built-in looks are drawn in code and add no asset files. Player images live in user data, never in the export. If new scripts change the PCK listing, the allowlist and inventory expectations are updated in the same change.

## Approaches

**Cursor looks (the player picked A, with B as an extension).**
- **A. Drawn in code (chosen).** Each look is a small piece of code that draws itself, like targets today. Looks stay sharp at every size and window scale. A new look is one new file plus one entry in the list.
- **B. Image files.** Anyone can add a look, but images blur across sizes 16–96, each one changes the export allowlist, and trail and glow still need code. Decision: a player-supplied image becomes one more kind of look inside A's system (the Custom image look below). Its appearance is explicitly not guaranteed.

**Recording chaos motion (my call).**
- **Per-target motion seed (chosen).** When a target spawns, the round's generator draws a 64-bit seed for it. The simulation steps the motion tick by tick from that seed, so a replay stores only the seed.
- **Rejected: recording every change of heading in the replay.** Replays get larger, and the validator would have to check every segment for legal values.
- **Rejected: closed-form motion.** It can't express smooth steering.

**Reading the mouse (my call).** On the practice screen, the game captures the mouse (Godot `MouseMode.Captured`) and moves its own cursor by the relative movement times the sensitivity.
- **Rejected: warping the Windows pointer each event.** It fights Windows acceleration and the OS pointer update, and it isn't reliable.
- **Rejected: scaling absolute positions.** That can't express a multiplier at the arena edges.

## Design

### 1. Mouse takeover and sensitivity
- **Setting.** Sensitivity is a multiplier from 0.10 to 5.00 in steps of 0.01, default 1.00. It is stored as whole hundredths (10–500) to avoid rounding drift.
- **Movement.** Cursor delta in arena logical units = device movement × sensitivity. At 1.00, one count from the mouse moves the cursor one arena unit (one pixel at 1080p fullscreen). Because the unit is the arena, the same hand movement crosses the arena windowed or fullscreen.
- **Device movement must be raw counts**, unaffected by Windows pointer speed and acceleration. Godot's `InputEventMouseMotion.ScreenRelative` in captured mode is expected to give this on Windows, but **this must be verified before any capture work is built** (Testing, first item).
  - If the check fails, only the capture path pauses: capture, sensitivity and the drawn practice cursor. The plan comes back with alternatives for it.
  - Everything else proceeds: the new modes, looks, menu pointer, settings and their tests.
- **When the mouse is captured.** Only while the practice screen is showing (countdown and round). Menus, results, history and settings use the normal Windows pointer.
- **Where the cursor starts.** On entering the practice screen, the drawn cursor starts where the Windows pointer was, mapped into the arena. If the pointer was outside the arena, it starts at the centre of the playable area. On leaving by any path, the capture is released and the Windows pointer is placed at the drawn cursor's screen position.
- **Clamping.** The drawn cursor is clamped to the whole arena rectangle, HUD band included. Letterbox bars are unreachable. A press in the HUD band is ignored exactly as today, because `ArenaQuantizer` rejects it. No shot is queued, no miss is recorded and no feedback ring shows. It counts as ignored-outside-arena (checklist P4).
- **Shots** use the drawn cursor's position at the moment of the press, quantized by the existing `ArenaQuantizer`. Everything after that (shot queue, timing, decisions) is unchanged.
- **Focus loss.** Alt-Tab and focus loss still abort the round or cancel the countdown, exactly as today. The capture is released, and it is never re-taken until a new practice screen starts.
- **App exit.** Quitting or crashing out of the practice screen must leave the Windows pointer visible and free.
- **Bests.** Sensitivity does not split personal bests and is not part of the rules.

### 2. Cursor looks, size and trail
- **Built-in looks.** These match the approved mockups:

  | Id | Name | Look |
  |---|---|---|
  | `ring` (default) | Clean ring | White ring about 3 px wide with a dark edge (black at 75% opacity, about 5 px total), and a white aim dot about 2.5 px in radius |
  | `glow` | Soft glow | Radial-gradient disc: faint white centre (10%), pinkish-white body (28% at 72% radius), bright white rim (95% at 88%), fading out at the edge, plus the white aim dot |
  | `accent` | Accent ring | Cyan ring (`#40E0FF`) about 3 px wide with a soft cyan halo, and a cyan aim dot |

  Line widths and the aim dot are in screen pixels, so they stay crisp. The diameter is in arena units, so the cursor keeps its size relative to the targets.
- **Size.** The diameter runs from 16 to 96 arena units in steps of 4, default 40.
- **Trail.** Off by default. When on, it draws fading copies of the look along the cursor's positions from the last 120 ms. Copies scale from 60% to 100% of the size and fade from 0% up to 25% opacity, newest strongest. It appears on the practice screen only.
- **Drawing.** The cursor is drawn above the arena, HUD and feedback. It updates on every motion event and draws at the latest position each frame, with no smoothing.
- **Extensibility.** A look is one self-contained unit with an id, a display name and a draw routine for a given centre, diameter and opacity. Looks are registered in one ordered list, and Settings stores the id.
  - Adding a look means adding one unit and one list entry. Nothing else changes.
  - If a saved id isn't in the list, the game uses `ring`, and the existing "settings reset" message names the field.
- **Custom image look** (`custom`, "Custom image"):
  - **Choosing a file.** Settings has a **Choose image…** button that opens the native file dialog. PNG only.
  - **Checks.** The file must be at most 1 MiB, decode as PNG, and be 16 to 512 px on each side. A rejected file shows a one-line reason, and the previous choice stays.
  - **Storage.** An accepted file is copied to `<data>/cursors/custom.png`, replacing any earlier one. It is never read from its original location again.
  - **Drawing.** The image is centred on the aim point and scaled so its longer side equals the cursor size. The trail and menu pointer use the same image.
  - **No guarantee.** Settings shows under the look: "Custom images may look blurry or off at some sizes."
  - **Missing or broken file.** If the stored file is missing or fails to decode at startup, the game falls back to `ring` with a message. The setting keeps `custom`, so replacing the file restores the look.

### 3. Menu pointer
On every screen except practice, the Windows pointer shows the chosen look as a hardware cursor image, so there's no added lag and Windows' own speed applies. It has no trail, and its hotspot is at the centre.
- **Size.** The image is the cursor size times the current window scale, capped at 128 px.
- **When it changes.** It's set at startup from the saved settings, and regenerated when the cursor settings or the window size change.
- **Fallback.** If a hardware cursor image can't be set, the normal arrow is used. Nothing breaks.

### 4. Moving: any direction mode
- **Spawning and motion.** Targets spawn at a random legal position, as today, and pick a direction uniformly from a fixed table of directions. They move in a straight line at 240 units/s, the same speed as Moving Click, accurate to within 1%.
- **Bouncing.** At each wall, the target reflects at the mirror angle, which is each axis reflecting independently within `TargetBounds`. Motion stays closed-form per axis, like Moving Click's.
- **Lifetime.** Targets last 120 ticks (1 s) by default, and custom practice may change radius and lifetime, as today.

### 5. Chaos mode
These are the approved "Mix" demo's values, fixed for this version of the mode:
- **Spawning.** A random legal position, a random initial velocity, a random desired velocity, and a change timer of 18–60 ticks (0.15–0.5 s), all drawn uniformly.
- **Speeds.** Each new velocity has a uniformly random direction and a speed of 60–720 units/s.
- **Each tick:**
  - When the timer runs out, the target draws a new desired velocity and a new timer. With probability 1/3 the velocity snaps to the desired one at once; otherwise it keeps steering.
  - Steering moves the velocity toward the desired velocity by at most 20 units/s per tick (2400 units/s²) as a vector.
  - The target then moves by its velocity.
  - **Bounce:** if it would cross a bound, its position is mirrored back inside. Both that axis's velocity and desired-velocity components are set to point away from the wall, so it doesn't hug the wall.
  - **One mirror is always enough.** The smallest legal span is 824 units (the playable height of 984 minus 2 × (radius 64 + padding 16)), far larger than the 6-unit maximum step per tick. The builder asserts this rather than handling a double bounce.
- **Speed limits.** Speed never exceeds 720 units/s. It may pass below 60 briefly while steering, for example when reversing.
- **Lifetime.** A chaos target stays until it's hit, so it never expires within the round, and only one is up at a time. The next target spawns on the tick after a hit, as today.
- **Results and bests.** Scoring is unchanged: score = 100 × hits, plus accuracy and median/mean acquisition time. The personal best is the highest score, as in the other modes; the 60 s round bounds it. Chaos rounds report zero expired targets, and acquisition time can be long.
- **Custom practice** may change only the radius. The lifetime setting doesn't apply to Chaos.
- **Randomness.** Each target's motion seed is drawn from the round's generator at spawn. A separate `PracticeRngV1` seeded with it drives that target's swerves.

### 6. Modes, rules, records and versions

| Menu name | Mode | Preset id | Motion | Lifetime | Custom practice |
|---|---|---|---|---|---|
| Static Click | Static (0) | `static_click_v1` | none | 120 | radius, lifetime |
| Moving Click (side to side) | Moving (1) | `moving_click_v1` | unchanged | 120 | radius, lifetime |
| Moving: any direction | MovingAny (2) | `moving_any_click_v1` | straight line | 120 | radius, lifetime |
| Chaos | Chaos (3) | `chaos_click_v1` | chaos | whole round (7200) | radius |

- **Unchanged.** `Ruleset`'s shape and the canonical hash form stay as they are, so both existing preset hashes and every saved best keep matching.
- **New presets.** `moving_any_click_v1` = (1, MovingAny, 120, 7200, 32, 120, 240). `chaos_click_v1` = (1, Chaos, 120, 7200, 32, 7200, 720), where `MoveSpeed` carries the top speed. The other chaos values in §5 are fixed constants of the mode. Changing them later means a new preset id or version. Both new hashes are pinned in tests.
- **Validation.**
  - `RulesetValidator` accepts the new modes. MovingAny follows Moving's speed rules.
  - `PayloadLimits` accepts the two new preset ids, and custom rules accept modes 0–3.
  - `ProtocolVersion` stays 1, because the change is additive.
- **Snapshots** already carry `Cx` and `Cy`. The session must report the moving Y, and the snapshot-change key must include Y as well as X.
- **Replays** record what the new modes need per target: the direction for MovingAny and the motion seed for Chaos.
  - Every existing golden fixture and every saved replay still loads and verifies unchanged.
  - A new-mode replay is rejected cleanly, as unsupported, by a build that doesn't know it.
  - How the version numbers express this is the builder's call (Left to the builder).
- **Bests and history.** Personal bests stay per mode and rules hash, as today, so each new mode gets its own. History and results show the menu names above.
- **Chaos and the lifetime value.**
  - **Requests.** Building a Chaos request ignores the lifetime setting. Chaos is custom practice exactly when the radius differs from 32.
  - **History records** store a Chaos round's real lifetime of 7200. History validation accepts 60–360 for the other modes and exactly the round duration for Chaos, along with the new mode strings and preset ids.
  - **Labels.** The menu, HUD and history describe a custom Chaos round as "r=<radius>, until hit" instead of a lifetime in seconds.
- **History file version.** The history file's schema version goes to 2 once the new modes can appear in it, and version 1 files still load. An older build then reports the newer file as unsupported, as it does today, instead of treating it as corrupt and setting it aside.
- **Menu.** The menu's mode row shows all four modes, and the default-mode setting lists all four.

### 7. Settings screen and persistence
- **Layout.** This is the approved mockup: a centred "Settings" title and four labelled sections. Rows marked NEW are additions.
  ```
  PRACTICE           Default mode [4 modes ▾]   Target radius [slider] 32   Target lifetime [slider] 1.0 s
  MOUSE & CURSOR     Sensitivity [slider][1.00]   Cursor style [Clean ring ▾] (Choose image… when Custom)
                     Cursor size [slider] 40   Cursor trail [ ]   Preview: the cursor over a target
  DISPLAY & SOUND    Fullscreen [ ]   Volume [slider] 80%
  DATA               Save replays (last 20) [ ]
                     "Changing radius or lifetime makes a custom configuration with its own personal bests."
                     [Back]
  ```
  - **Sensitivity** has a slider plus a number box. Typed values are clamped to 0.10–5.00 and rounded to 0.01.
  - **Target lifetime.** When the default mode is Chaos, a note says "Chaos targets stay until hit".
- **Preview.** It shows the chosen look, size and trail over a sample target. It follows the mouse while the pointer is over it, and otherwise holds still.
- **Applying changes.** Settings apply and save on leaving the screen, as today. The menu pointer updates at that point.
- **Persistence.** New `settings.cfg` keys, with missing keys taking their defaults:
  - `[mouse] sensitivity_hundredths` (10–500, default 100)
  - `[cursor] style` (string id, default `ring`)
  - `[cursor] size` (16–96 in steps of 4, default 40)
  - `[cursor] trail` (bool, default false)

  `PracticeSettings.Normalize` resets out-of-range values and unknown style ids, and reports them in the existing message.

### 8. Instrumentation, bench and baseline
- **Diagnostics.** With the mouse captured, event positions no longer mean anything. At the samples level the input evidence tap still records one sample per motion, press or release event, each with that event's callback timestamp, so timing stays comparable with C2. Only the position field changes: it becomes the drawn cursor's arena position after that event is applied. Diagnostics reports also record the sensitivity, the look id and whether the trail is on, so baseline runs can be interpreted. Report schemas change version accordingly. The accumulation option (`--input-accumulation`) still applies.
- **Bench.** The DevTools simulation bench adds MovingAny and Chaos cases, and the 120 Hz per-tick P99 < 0.5 ms budget must hold for both.
- **Baseline.** The export/acceptance Task 7 runs (B1–B4, Static and Moving) are measured on a build from this branch with default cursor settings. Extra Chaos rounds are optional.

### 9. Testing
1. **First: confirm raw counts** (manual, before the capture work). In captured mode on this Windows machine, check that the same physical mouse movement gives the same motion totals with Windows pointer speed at 6/11 and at 10/11, and with "Enhance pointer precision" on and off. If it doesn't, pause the capture path and report (§1).
2. **Simulation.**
   - **MovingAny:** closed form equals a tick-stepped reference, positions stay in bounds over many seeds, the mirror angle holds at each wall, and speed is within 1%.
   - **Chaos:** the same seed gives the same path, positions stay in bounds, speed never exceeds 720, the snap share is about 1/3 over many changes, and targets never expire.
   - **Replays:** round-trip and runner tests for both modes, plus new golden fixtures for each. All existing fixtures stay byte-identical, and the new preset hashes are pinned.
3. **Protocol.** The new ids and modes are accepted, and out-of-range modes are rejected, with an invalid-payload fixture.
4. **ClientCore:**
   - The sensitivity and clamp maths sits in a pure, engine-free unit: scaling, clamping, start mapping, and the screen position on release.
   - Settings normalization for the new keys, with fallback for unknown style ids.
   - The custom image's size and dimension rules, as pure logic.
   - Catalog and request building for the new modes, including Chaos custom practice changing radius only.
5. **Smoke.**
   - Existing scenarios keep their intent, placing the drawn cursor through a test hook instead of window-pixel clicks. S9's window-size matrix becomes a check that the drawn cursor maps to the same logical points at each size.
   - New scenarios:
     - Practice captures the mouse and releases it on every exit path (results, Escape, restart, focus loss, display change).
     - A shot lands at the drawn cursor.
     - Sensitivity scales movement.
     - Each look draws without errors, including the custom image fallback.
     - A round of each new mode completes.
6. **Manual checklist (`docs/phase_1_test_checklist.md`):**
   - Sensitivity: at 0.5, 1 and 2, the same hand movement covers proportional distances.
   - Windows acceleration has no effect in rounds.
   - Alt-Tab frees the mouse.
   - The menu pointer shows the chosen look.
   - Each look, at sizes 16, 40 and 96, windowed and fullscreen.
   - The trail on and off.
   - The custom image: valid, oversized, wrong format and corrupt files.
   - Play rows for both new modes, including Chaos bounces and no expiry.
   - The cursor's lag feels acceptable compared with the Windows pointer.

### 10. Branch and order of work
- **Branch.** This work is on `feature/gameplay-refinements`, cut from the C2 head `696b592` (`feature/m6-baseline`), because it touches the same client files C2 changed.
- **PR order.** PR #14 (C1) merges first, then the C2 PR, then this branch. Each is rebased onto `main` once the one before it merges.
- **C2 changes.** C2's PR goes out without its Task 7 baseline write-up. Task 7 runs after this branch lands, on its build, and is committed as its own small change.

## Left to the builder
- Fixed-point precision, the direction-table size (at least 64 directions), integer square root or normalization, and the generator's draw order for the new modes. All must be exact, platform-independent and pinned by tests.
- How the version identifiers and replay schema express the new per-target fields, within the constraints in §6.
- Where the drawn-cursor node and the look units live in `client/`, the exact shape of the look interface, and how a code-drawn look is turned into the hardware pointer image.
- The smoke test hook for placing the drawn cursor.
- Which file-dialog API to use, as long as it's the native Windows dialog.
- Exact colours and widths may be tuned slightly to look right in Godot, as long as they stay true to the mockups.

## Calls I made (for review)
1. **Default values.** Sensitivity 0.10–5.00, default 1.00, stored as hundredths. Cursor size 16–96 in steps of 4, default 40. Trail off. Default look Clean ring.
2. **Units.** Sensitivity and cursor size are measured in arena units, so they behave the same windowed and fullscreen.
3. **Clamping.** The drawn cursor is clamped to the whole arena, HUD band included, and HUD clicks are still not shots.
4. **Menu pointer.** It shows the chosen look as a hardware cursor (no lag, no trail, capped at 128 px).
5. **Custom image.** I read "make B possible if the player wants to upload their own cursor" as building the Custom image look now. It takes PNG only, at most 1 MiB and 16–512 px per side, copied into user data, with a "may look off" note.
6. **Recording.** Chaos motion is recorded as a per-target seed. Moving: any direction uses a fixed direction table.
7. **Rules.** The `Ruleset` shape and hash form are unchanged. Chaos tuning values are constants of the mode, and `MoveSpeed` carries the top speed. The new preset ids are `moving_any_click_v1` and `chaos_click_v1`.
8. **Protocol.** `ProtocolVersion` stays 1.
9. **Diagnostics.** Reports record the drawn cursor's position and the cursor settings.
10. **Order of work.** The branch is stacked on C2. C2's PR goes without the baseline write-up, and the baseline runs on this branch's build.
11. **Chaos scoring.** It uses the same formula as the other modes, and the best is the highest score.
12. **Chaos records.** Rounds store their real lifetime (7200). Chaos is custom only when the radius changes. The history file goes to schema version 2 and still reads version 1.
13. **If the raw-counts check fails,** only the capture path pauses. The rest of the work goes ahead.
