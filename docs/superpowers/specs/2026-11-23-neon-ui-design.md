# Neon Arcade UI — Design
2026-11-23 · PrecisionArena · Status: draft

Builds on the gameplay refinements design (`2026-11-23-gameplay-refinements-design.md`) and lands on the same branch, `feature/gameplay-refinements`, after it. It changes how the game looks, not how it plays.

## Why
- After the gameplay playtest, the player wants the game to look finished. Every screen today uses Godot's default controls on a grey background, with font sizes set one control at a time and no shared style.
- Two things are wrong beyond the plain look:
  - **Things aren't really centred.** The in-round timer and the 3-2-1 countdown are placed at fixed pixel spots, with their left edge near the middle, so they sit left of centre. Settings has a wide label column that pushes the form right. History stretches edge to edge and is left-aligned. The player asked for the UI to be "actually centred this time".
  - **Styling one control at a time** (`AddThemeFontSizeOverride` everywhere) makes the look inconsistent and slow to change. The installed Godot skills (`godot-ui-control`, `game-ui-ux`) warn against exactly this.

## Decisions the player made
- **Look:** Neon Arcade (the approved browser mockups `ui-styles.html` and `neon-all.html`) on every screen: deep purple background, cyan and magenta glow, Orbitron for titles and numbers, Exo 2 for text, and a faint cyan grid in the play area.
- **Layout per screen** is as mocked up and approved (§ Screens below). Content must be truly centred.
- **Target colour:** A, Orange glow (today's orange, `#FF8C33`, with a white outline and a soft orange glow). The implementation must allow a target-colour choice in Settings to be added later, without exposing it now.
- **How:** approach A. One shared theme built in code, applied to the whole game.

## Goals
1. One Neon theme, built in code, that styles every button, toggle, dropdown, popup menu, text box, slider, checkbox, scroll bar, list and panel in the game. Screens contain no per-control style overrides except a deliberate exception (Constraints).
2. Every screen restyled and laid out to match the approved mockups, with content centred on the screen's vertical centre line.
3. An automated check that fails if any screen's content drifts off-centre or off-screen. Screenshots of every screen at 1280×720 and 2560×1440 for the player to review.
4. A target-look registry, like the cursor looks, with Orange glow as its only entry.

## Non-goals
- No gameplay, simulation, scoring, replay or settings-model changes. No new settings, including the target colour (only the hook for it).
- No new screens or navigation changes. No animated screen transitions or animated backgrounds. A brighter glow on hover and focus is the only motion.
- No gamepad or keyboard navigation work beyond a visible focus style.
- No change to the three cursor looks or the custom image, which already suit the style.
- No change to sounds.

## Anti-goals (failure even if it "works")
- Anything visibly off-centre, or text clipped or overflowing at 1280×720 (the smallest supported window) or at 2560×1440.
- Glow that makes text harder to read, or that costs frame time. The 144 FPS target (frame P99 ≤ 6.94 ms) must still hold.
- Losing any existing smoke coverage, or breaking the export checks.
- Orange targets becoming harder to see: the arena grid must stay faint.

## Constraints
- **Platform:** Godot 4.7.2 .NET with the Compatibility renderer, Windows 11 x64.
- **Stretch:** `canvas_items` stretch with aspect `keep` and a 1920×1080 base (the simulation's arena coordinates). Keep these. Because of them, layouts are measured in fixed 1920×1080 logical units at every window size, and real windows add letterbox bars.
- **UI in code:** screens stay built in code (`client/features/**`), as today. No `.tscn` layouts or hand-written `.tres` themes.
- **Theme source:** the theme is applied once at the root (`GetTree().Root.Theme`) so every screen inherits it.
  - Per-control overrides are allowed only for one-off typographic roles (title, big score, countdown, timer), and those roles are defined once in the theme as named type variations (Godot `ThemeTypeVariation`). Screens set `ThemeTypeVariation = "TitleLabel"` and so on, never raw font sizes or colours.
- **Fonts:** Orbitron and Exo 2 are bundled as font files under `client/assets/fonts/`, from the google/fonts repository at a pinned commit, with SHA-256 recorded.
  - Both are under the SIL Open Font License 1.1, and the OFL text must ship with the game.
  - The export output file list (`tools/export_allowlist.json`) is exact. Fonts go inside the PCK, which is checked by patterns, so the list itself does not change.
  - Any `res://` path in the client DLL must name a real PCK entry, with exact case.
- **Performance:** no per-frame allocations added to the round. Static decoration (the arena grid, panel glow) is drawn once and cached by the canvas; nothing redraws every frame unless it changes.
- **Smoke:** the smoke harness keeps every existing scenario's intent. Public members the smoke uses (`MainMenu.ModeButtons`, `StartButton`, `HistoryScreen.Filter`, `Entries`, `Hud.ScoreText`, `CountdownText`, the SettingsScreen controls, and so on) stay, or are replaced with an equivalent and the smoke updated.
- **Godot skills:** the `godot-ui-control` and `game-ui-ux` skills in the installed awesome-gamedev-agent-skills plugin (`~/.claude/plugins/marketplaces/awesome-gamedev-agent-skills/skills/{godot/godot-ui-control,disciplines/game-ui-ux,godot/godot-shaders}`) are the implementation references. Follow them: one Theme, containers and anchors rather than fixed positions, verification by layout check and screenshots.

## Approaches
- **A. One shared theme built in code (chosen).** A single `NeonTheme` source holds the palette, fonts, StyleBoxes and type variations, and builds a Godot `Theme` at startup. This fits a codebase where every screen is code-built, keeps all the values in one reviewable file, and makes a colour change a one-line edit.
- **B. A `.tres` theme edited in Godot's theme editor.** Rejected: the project never uses the editor, and hand-written theme resources are long and fragile to review.
- **Status quo: per-control overrides.** Rejected: it is the cause of today's inconsistency, and the Godot skill warns against it.

## Design

### 1. Palette and type (the single source)
- **Background:** a radial gradient from `#1D0533` at the centre (at 50% across, 40% down) to `#07000D` at the edges. It's drawn by a full-screen backdrop behind every non-practice screen.
- **Practice:**
  - **Arena:** `#06000B`, with grid lines in cyan at 6% opacity every 77 logical units.
  - **Top strip:** `#140024` at 92% opacity, with a 2 px magenta bottom border and a soft magenta glow beneath it.
- **Colours:**
  - **Accents:** cyan `#00E5FF` and magenta `#FF2FD6`.
  - **Text:** body `#F2E9FF` and muted `#A98FD0`. Button text `#BDF6FF`.
  - **Feedback:** hit flash `#6DFF9B` and miss flash `#FF4D6D`, both with glow.
- **Type:**
  - **Fonts:** Orbitron (weights 500, 700 and 900) for titles, headings, numbers, primary buttons and the timer. Exo 2 (weights 400, 600 and 700) for everything else.
  - **Font files:** google/fonts ships both as variable `[wght]` fonts. Ship one variable file per family, and get the weights through `FontVariation` resources built in code (`VariationOpentype` with `wght`). Variable-font rendering runs in Godot's text server, so the Compatibility renderer does not affect it. The SHA-256 list covers the shipped files: the two `.ttf` files and the two OFL texts.
  - **Sizes and roles:** sizes follow the mockups, measured in 1920-wide logical units (for example, title ≈ 104, timer ≈ 56, countdown ≈ 250, big score ≈ 115, body 22–28). They are defined once as type variations: `TitleLabel`, `HeadingLabel`, `SectionLabel`, `MutedLabel`, `StatValue`, `StatCaption`, `TimerLabel`, `CountdownLabel`, `ScoreLabel`, `BadgeLabel`, `PrimaryButton`.
  - **Text-size floor: 18 logical units** (about 12 px at 1280×720). Mockup sizes below 18 (stat captions, table header, hints) are raised to 18, and layouts adapt.
- **Letterbox bars:** set the project's default clear colour (`rendering/environment/defaults/default_clear_color`) to `#07000D`, so the bars at non-16:9 window sizes match the backdrop instead of showing grey.
- **Glow:**
  - **Panels and buttons:** `StyleBoxFlat` shadows (`ShadowColor`, `ShadowSize`) plus border colour.
  - **Text:** font outline and shadow colours.
  - **Title:** the cyan-to-magenta gradient uses a small CanvasItem shader on the title label (see the `godot-shaders` skill), with its code inline in C# so no extra file is needed.
- **Controls:**
  - **Button:** nearly transparent fill, a 2 px cyan border at 55%, and an inner cyan glow.
    - **Hover/focus:** a brighter border and glow. The focus style differs from hover (a magenta outline) so keyboard focus is visible.
    - **Pressed/selected toggle:** a magenta border with magenta glow.
    - **Primary (Start, Retry):** a cyan-to-magenta gradient fill with dark text.
  - **Others:** OptionButton, its popup menu, LineEdit, CheckBox, HSlider (cyan glowing grabber on a cyan track at 25%), ScrollBar and ItemList or table rows all follow the same palette.

### 2. Screens (as in the approved mockups)
- **Main menu.**
  - A centred column: gradient title, the four mode toggles in one row, the custom-practice note in muted text, the primary Start button, and a row of History, Settings and Quit.
  - Startup and error messages appear centred under the column, wrapped at 900 units.
- **Practice: top strip.** A three-part strip whose middle part is exactly centred.
  - **Size:** the strip is exactly `ArenaLayout.HudHeight` (96 units) tall; that constant is not changed.
  - **Centring:** the left and right parts take equal widths, so the timer's centre lands on 960.
  - **Glow:** the glow under the strip extends at most 12 units into the arena. Target circles never come closer than 16 units below the strip (the arena padding), so the glow can't cover a target.
  - **Left:** "PRACTICE" in cyan Orbitron, with a label under it in muted text. The label is the mode's short name (`PracticeModes.ShortName`) for presets, or `DisplayFormat`'s configuration text for custom practice (for example "Chaos · r=40, until hit"). `PracticeScreen` sets it once through a new `Hud.SetMode(string)`. `Hud.Apply` is unchanged.
  - **Centre:** the timer.
  - **Right:** four stats (Score, Accuracy, Hits, Misses), each a value with a caption.
  - **Time bar:** a new 6 px cyan-to-magenta glowing bar along the strip's bottom edge. It shrinks with the remaining round time (full during the countdown).
- **Practice: countdown.** A large glowing number centred on the screen (960, 540), with "GET READY" in cyan Orbitron under it.
- **Practice: arena and targets.**
  - The faint grid on the arena.
  - Targets drawn by the selected target look (§3), with Orange glow the default.
  - Hit and miss flashes as glowing rings that grow and fade, using the colours in §1. Timing and positions are unchanged.
- **Results.**
  - **Layout:** one centred glowing panel. From top to bottom:
    - the heading ("Round complete" or "Round aborted: <reason>");
    - the big score with a "SCORE" caption;
    - a 3×2 stat grid (Hits, Misses, Expired, Accuracy, Median, Mean);
    - a "NEW PERSONAL BEST" badge;
    - "Local Practice — unverified";
    - the Retry (primary) and Menu buttons.
  - **Record line:** the existing record line (saved, not saved, and why) stays as muted text under the badge, or in its place when no best was set.
- **Settings.**
  - **Sections:** a centred "Settings" heading and the four approved sections (PRACTICE, MOUSE & CURSOR, DISPLAY & SOUND, DATA). Each section has a centred magenta heading.
  - **Rows:** each row's label is right-aligned and its control left-aligned, either side of the screen's centre line, so the form is balanced on the centre. The label and control columns are forced to equal widths, so the line between them sits on 960.
  - **Rest:** the preview, Choose image…, notes and Back follow the same rule. All existing behaviour and public controls stay.
  - **Fit:** the whole screen fits in 1080 units with no scrolling, at the mockup's density.
    - **Budget:** themed rows of about 36–40 units, tight row gaps, and the text floor above.
    - **If it still doesn't fit:** reduce spacing first, then shrink the preview. Never scroll, and never drop the notes.
  - **File picker:** the Choose image… file dialog stays the native Windows dialog (Task 11's `UseNativeDialog`). It is not themed and is outside the screenshots.
- **History.** A centred column up to 1380 units wide:
  - **Top:** the heading, then the mode filter (centred).
  - **Personal bests:** one card per configuration that has one (score in Orbitron, configuration label under it). Cards wrap in rows (`HFlowContainer`), centred.
  - **Table:** a scrollable table of rounds, centred text, with columns When, Mode, Result (aborted rounds show their reason in pink), Score, Accuracy and Hit / Miss. The scroll area is fixed-height so the Back button stays on screen.

### 3. Target looks (the hook for a future colour setting)
- `ITargetLook` (`Id`, `DisplayName`, `Draw(CanvasItem canvas, Vector2 centre, float radius, float pixel)`) and a `TargetLooks` registry (`DefaultId = "orange"`, `All`, `Ids`, `Resolve(id)`, unknown → default), in `client/features/practice/target/`. It mirrors the cursor-look registry.
- `TargetView` resolves the look once and draws through it. The radius is the rule's mathematical radius, unchanged, so the hit area is untouched.
- **Orange glow:** fill `#FF8C33`, a white 2 px outline, and a soft orange glow built from a few concentric low-alpha circles, cheap and drawn once per redraw.
- **Adding the setting later** means one new `PracticeSettings` field plus a dropdown row. There is no settings field now.

### 4. Centring check and screenshots
- **The check.** A smoke scenario visits every screen in its normal state: menu, countdown, a running round, results, settings and history (with entries).
  - At each screen it fails if:
    - the screen's content root (the centred column or panel) has its horizontal centre more than 1 logical unit from 960;
    - the timer or countdown label's centre is more than 1 unit from its target (x 960 for the timer; (960, 540) for the countdown);
    - on Settings, the line between the label and control columns is more than 1 unit from 960;
    - any visible Control's rectangle lies partly outside 0–1920 × 0–1080. Children of scroll containers are exempt, and their container is checked instead.
  - Because the stretch base is fixed, this holds at every window size.
- **Screenshots.** `tools/ui_screenshots.ps1` runs the smoke harness windowed (not headless) in a capture mode at 1280×720 and 2560×1440. It visits the same screens and saves each viewport image to `artifacts/ui/<size>/<screen>.png` for the player to review. Capture uses a temporary data directory seeded with a few sample history entries, so History and Results aren't empty.

### 5. Testing
- **ClientCore:** unit tests for any new pure helpers, for example the time-bar fraction (remaining ticks ÷ round ticks, clamped 0–1, full during the countdown).
- **Smoke:** every existing scenario passes, plus the centring scenario (§4) and a scenario checking:
  - the root theme is applied (a screen's Button resolves the Neon normal StyleBox);
  - both fonts load from `res://assets/fonts/`;
  - `TargetLooks.Resolve("nope").Id == "orange"`.
- **Exports:** both configurations reach EXPORT PASS, the release PCK contains the fonts and the OFL text, and no `res://` literal is dangling.
- **Manual (checklist rows):**
  - Every screen at 1280×720 windowed and fullscreen, checked against the mockups: legibility, glow, centring.
  - Hover and focus styles.
  - A round with diagnostics on, so the next baseline confirms the frame budget.

## Left to the builder
- Exact pixel values within the mockup's intent (spacing, glow radii, outline sizes), tuned so they look right in Godot.
- How the theme source is split (one `NeonTheme.cs`, or a palette plus a builder), as long as the palette lives in one place.
- Whether the History table is an `ItemList` with columns or a container grid, as long as the smoke can still count rows.
- How the capture mode is triggered inside the smoke harness (an argument or environment variable), as long as the shipped client has no capture code (the harness lives in `res://diagnostics`, which the export excludes).

## Calls I made (for review)
1. **Theme scope:** the theme is applied at the root, and the only per-screen styling is through named type variations.
2. **Fonts and licence:** Orbitron and Exo 2 come from google/fonts at a pinned commit, and the OFL text ships inside the game.
3. **Time bar:** the bar under the top strip is new (it was in the approved mockup) and shrinks with remaining time.
4. **Countdown position:** the countdown is centred on the whole screen (960, 540), not on the play area below the top strip.
5. **History layout:** History shows personal-best cards for every configuration that has a best, wrapping in rows, and the table scrolls.
6. **Centring tolerance:** the check allows 1 logical unit, with screenshots at 1280×720 and 2560×1440.
7. **Motion and input:** glow brightening on hover and focus is the only motion; there is no gamepad or keyboard navigation work.
8. **Text floor:** the smallest text is 18 logical units; smaller mockup sizes are raised to it.
9. **Settings fit:** Settings fits on one screen without scrolling, and the line between its label and control columns sits exactly on the centre.
10. **Strip label:** the practice strip's second line shows the mode name, or the custom configuration text for custom practice.
11. **Strip size:** the strip keeps today's 96-unit height, and its glow stays clear of targets.
12. **Font files:** variable font files with weights set in code, from google/fonts.
13. **Letterbox colour:** the bars at non-16:9 window sizes are dark purple (`#07000D`), not grey.
14. **File picker:** the Choose image… dialog stays the native Windows one, unthemed.

## Reference mockups
The approved mockups are committed under `docs/superpowers/specs/2026-11-23-neon-ui-mockups/`:
- `neon-all.html`: every screen in Neon, with a centre-line toggle.
- `target-colors.html`: target colour A was chosen.
- `ui-styles.html`: the four style options; B was chosen.

They are fragments made for the brainstorming viewer, but the screen styles inside them are self-contained. Their CSS holds the exact colours and proportions (sizes in `cqw` = 1/100 of the 1920-unit width, so 1 cqw = 19.2 logical units).
