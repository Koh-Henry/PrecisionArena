---
name: Precision Arena
description: Neon Arcade UI for a Windows 2D aim trainer, built in Godot code on a fixed 1920×1080 logical canvas.
colors:
  signal-cyan: "#00E5FF"
  pulse-magenta: "#FF2FD6"
  target-ember: "#FF8C33"
  hit-green: "#6DFF9B"
  miss-red: "#FF4D6D"
  starlight: "#F2E9FF"
  dusk-lilac: "#A98FD0"
  signal-mist: "#BDF6FF"
  pure-white: "#FFFFFF"
  ink-violet: "#12001F"
  backdrop-violet: "#1D0533"
  backdrop-edge: "#07000D"
  range-black: "#06000B"
  strip-violet: "#140024"
  glow-base: "#14082A"
typography:
  countdown:
    fontFamily: "Orbitron"
    fontSize: "250px"
    fontWeight: 900
  score:
    fontFamily: "Orbitron"
    fontSize: "115px"
    fontWeight: 900
  title:
    fontFamily: "Orbitron"
    fontSize: "104px"
    fontWeight: 900
  heading:
    fontFamily: "Orbitron"
    fontSize: "56px"
    fontWeight: 700
  timer:
    fontFamily: "Orbitron"
    fontSize: "56px"
    fontWeight: 700
  button-primary:
    fontFamily: "Orbitron"
    fontSize: "38px"
    fontWeight: 700
  stat-value:
    fontFamily: "Orbitron"
    fontSize: "32px"
    fontWeight: 500
  countdown-caption:
    fontFamily: "Orbitron"
    fontSize: "26px"
    fontWeight: 500
  strip-title:
    fontFamily: "Orbitron"
    fontSize: "24px"
    fontWeight: 700
  badge:
    fontFamily: "Orbitron"
    fontSize: "22px"
    fontWeight: 500
  section:
    fontFamily: "Orbitron"
    fontSize: "20px"
    fontWeight: 500
    letterSpacing: "5px"
  table-header:
    fontFamily: "Orbitron"
    fontSize: "18px"
    fontWeight: 500
    letterSpacing: "2px"
  button:
    fontFamily: "Exo 2"
    fontSize: "28px"
    fontWeight: 600
  body:
    fontFamily: "Exo 2"
    fontSize: "24px"
    fontWeight: 400
  muted:
    fontFamily: "Exo 2"
    fontSize: "22px"
    fontWeight: 400
  tooltip:
    fontFamily: "Exo 2"
    fontSize: "20px"
    fontWeight: 400
  stat-caption:
    fontFamily: "Exo 2"
    fontSize: "18px"
    fontWeight: 400
rounded:
  track: "3px"
  row: "5px"
  badge: "6px"
  control: "7px"
  card: "8px"
  focus: "9px"
  panel: "10px"
  glow-panel: "12px"
spacing:
  row: "6px"
  tight: "10px"
  gap: "14px"
  group: "17px"
  inset: "19px"
  stack: "21px"
  row-inset: "24px"
  section: "29px"
  strip: "38px"
  panel-y: "42px"
  panel-x: "77px"
components:
  button:
    backgroundColor: "#1B0F30"
    textColor: "{colors.signal-mist}"
    typography: "{typography.button}"
    rounded: "{rounded.control}"
    padding: "17px 29px"
    height: "56px"
    width: "220px"
  button-hover:
    textColor: "{colors.pure-white}"
  button-pressed:
    textColor: "{colors.pure-white}"
  button-disabled:
    textColor: "rgba(189, 246, 255, 0.4)"
  button-primary:
    textColor: "{colors.ink-violet}"
    typography: "{typography.button-primary}"
    rounded: "{rounded.control}"
    padding: "21px 96px"
  field:
    backgroundColor: "rgba(255, 255, 255, 0.05)"
    textColor: "{colors.starlight}"
    typography: "{typography.body}"
    rounded: "{rounded.control}"
    padding: "10px 17px"
  popup-menu:
    backgroundColor: "{colors.strip-violet}"
    textColor: "{colors.starlight}"
    typography: "{typography.body}"
    rounded: "{rounded.control}"
    padding: "8px"
  panel:
    backgroundColor: "rgba(255, 255, 255, 0.035)"
    textColor: "{colors.starlight}"
    rounded: "{rounded.panel}"
    padding: "14px 19px"
  glow-panel:
    backgroundColor: "#1C1131"
    textColor: "{colors.starlight}"
    rounded: "{rounded.glow-panel}"
    padding: "42px 77px"
  best-card:
    backgroundColor: "rgba(0, 229, 255, 0.05)"
    rounded: "{rounded.card}"
    padding: "10px 24px"
  badge:
    backgroundColor: "#131537"
    textColor: "{colors.signal-cyan}"
    typography: "{typography.badge}"
    rounded: "{rounded.badge}"
    padding: "8px 19px"
  hud-strip:
    backgroundColor: "rgba(20, 0, 36, 0.92)"
    padding: "0 38px"
    height: "96px"
  table-header:
    backgroundColor: "rgba(255, 47, 214, 0.08)"
    textColor: "{colors.pulse-magenta}"
    typography: "{typography.table-header}"
    padding: "6px 24px"
  row-stripe:
    backgroundColor: "rgba(255, 255, 255, 0.025)"
    textColor: "{colors.starlight}"
    typography: "{typography.body}"
    padding: "6px 24px"
  target:
    backgroundColor: "{colors.target-ember}"
---

# Design System: Precision Arena

All sizes in this file are logical units on the fixed 1920×1080 canvas, written as px. At the default 1280×720 window one unit is two-thirds of a screen pixel; at 2560×1440 it is a third larger. The system lives in code: palette in `client/theme/NeonPalette.cs`, fonts in `client/theme/NeonFonts.cs`, every control style and type role in `client/theme/NeonTheme.cs`.

## Overview

**Creative North Star: "The Midnight Range"**

A shooting range after dark, run like an arcade. During a round the field goes nearly black and only what you aim at is lit: the ember target, your cursor, and the brief rings that say hit or miss. Everything around the round carries arcade-cabinet energy instead: a cyan-to-magenta title, glowing type, big Orbitron numerals, and a score that lands like an event.

Both halves share one material, light on deep violet. Nothing has a drop shadow or a solid surface in the ordinary sense. Controls are thin lit outlines over near-black, panels are faint washes with a glowing edge, and emphasis comes from brighter light rather than more paint. The look stays precise: balanced on the screen's centre line to within one unit, legible at the smallest window, and cheap enough to keep the round at full frame rate.

The system rejects four looks by name. It rejects Godot's default grey controls, which it replaced. It rejects gamer RGB clutter: rainbow lighting, angular esports chrome, stacked badges and everything glowing at once. It rejects glow strong enough to blur text or compete with the target. And it rejects flat app UI that reads like a settings panel rather than a game.

**Key Characteristics:**
- Light on deep violet: glow instead of shadow.
- Two signals on controls: cyan at rest, magenta when chosen or focused.
- The ember orange belongs to the target alone.
- Orbitron for what you read at a glance, Exo 2 for what you read.
- Lights down during a round, lights up between rounds.
- Every screen balanced on the centre line at x = 960.

## Colors

Two neon signals and one ember, burning on a violet night.

### Primary
- **Signal Cyan** (#00E5FF): the resting state of everything interactive, including button and field borders (55%), the slider track (25%) and fill (70%), scroll grabbers, check marks and the text caret. It also colours screen headings, the strip title, the countdown caption, badges and best cards, and it is the left end of every gradient.
- **Pulse Magenta** (#FF2FD6): what is chosen or focused, including the pressed toggle, the focus ring, a focused field, a dragged scroll grabber and the list cursor. It also colours section and table-header labels and the glow behind the title and big numerals, and it is the right end of every gradient.

### Secondary
- **Target Ember** (#FF8C33): the target's fill, with a white outline and a soft orange glow. It reads at 8.9:1 against the arena floor.

### Tertiary
- **Hit Green** (#6DFF9B): the feedback ring for a hit.
- **Miss Red** (#FF4D6D): the feedback ring for a miss, and the reason text on an aborted round in Results and History.

### Neutral
- **Starlight** (#F2E9FF): body text, field text and list text (about 16:1 on the backdrop).
- **Dusk Lilac** (#A98FD0): muted text, captions and notes, and the ring for a rejected shot (6.7:1 on the backdrop).
- **Signal Mist** (#BDF6FF): resting text on outlined buttons.
- **Pure White** (#FFFFFF): button text on hover and press, and the timer, countdown, score and stat numerals.
- **Ink Violet** (#12001F): text on the gradient primary button, at 6.3:1 or better across the whole gradient, and selected text in fields.
- **Backdrop Violet** (#1D0533) to **Backdrop Edge** (#07000D): the radial gradient behind every screen outside a round, centred 50% across and 40% down. Backdrop Edge also fills the letterbox bars.
- **Range Black** (#06000B): the arena floor, under Signal Cyan grid lines at 6% every 77 units.
- **Strip Violet** (#140024): the HUD strip at 92% opacity, and the opaque dropdown panel.
- **Glow Base** (#14082A): the dark that a glowing box's translucent fill is composited onto, so a 3% white button fill renders as #1B0F30.

### Named Rules
**The Ember Is the Target Rule.** Orange appears on the target and nowhere else. No orange buttons, badges, highlights or decoration, so the eye never has a second orange thing to check.

**The Two Signals Rule.** On controls, cyan means at rest or available and magenta means chosen or focused. A new control state picks one of the two by that meaning. It never introduces a third accent.

**The Faint Grid Rule.** The arena grid stays at 6% cyan. If a change makes the grid noticeable at a glance, it is too bright.

## Typography

**Display Font:** Orbitron (variable; weights 500, 700 and 900 in use). Wide and geometric, with scoreboard character, it sets anything read at a glance: titles, headings, numerals, the primary action and short uppercase labels.

**Body Font:** Exo 2 (variable; weights 400 and 600 in use). A squared-off sans that matches Orbitron's geometry but stays readable in sentences, it sets labels, buttons, fields, lists, notes and table cells.

Both fonts are bundled under the SIL OFL 1.1 from google/fonts at a pinned commit (`client/assets/fonts/FONTS.md`), and their weights are set in code through `FontVariation`. There is no fallback stack, so the smoke test fails if either font doesn't load.

### Hierarchy
- **Countdown** (Orbitron 900, 250): the 3-2-1 digit, centred on (960, 540) with a magenta glow.
- **Score** (Orbitron 900, 115): the big score on Results.
- **Title** (Orbitron 900, 104): the main-menu title, filled cyan to magenta.
- **Heading** (Orbitron 700, 56): screen headings in Signal Cyan with a cyan glow.
- **Timer** (Orbitron 700, 56): the round timer in white with a cyan glow, centred on x = 960.
- **Primary action** (Orbitron 700, 38): the gradient button's label in Ink Violet.
- **Stat value** (Orbitron 500, 32): HUD stats, result stats and best-card scores, in white with a magenta glow.
- **Countdown caption** (Orbitron 500, 26): "GET READY" in Signal Cyan.
- **Strip title** (Orbitron 700, 24): "PRACTICE" in Signal Cyan.
- **Badge** (Orbitron 500, 22): "NEW PERSONAL BEST" in Signal Cyan.
- **Section** (Orbitron 500, 20, 5 units of extra glyph spacing): uppercase Settings section labels in Pulse Magenta.
- **Table header** (Orbitron 500, 18, 2 units of extra glyph spacing): History column labels in Pulse Magenta.
- **Button** (Exo 2 600, 28): outlined buttons, mode toggles and dropdowns.
- **Body** (Exo 2 400, 24): the default label, fields, check boxes, dropdown items and table cells.
- **Muted** (Exo 2 400, 22): Dusk Lilac notes and the mode line in the strip. Lists also use 22.
- **Tooltip** (Exo 2 400, 20): tooltips and dropdown separators.
- **Stat caption** (Exo 2 400, 18): captions under stat values. This is the floor.

### Named Rules
**The 18-Unit Floor Rule.** No text is set below 18 logical units, about 12 screen pixels at 1280×720. A mockup that goes smaller is raised to 18, and the layout adapts.

**The Glance Numbers Rule.** Numbers read in passing (the timer, countdown, score, stat values and best-card scores) are Orbitron. Numbers read deliberately, in table cells and sentences, stay Exo 2.

## Layout

- **Canvas:** every screen is laid out on 1920×1080 logical units at any window size (`canvas_items` stretch with `keep` aspect). The default window is 1280×720, and non-16:9 windows get letterbox bars in Backdrop Edge. There are no breakpoints; the fixed canvas replaces responsive layout. Every screen is checked at 1280×720 and 2560×1440.
- **Centre line:** each screen's content column or panel is centred on x = 960 within 1 unit, and no visible control may cross the canvas edge. A smoke check enforces both. The timer sits on x = 960 and the countdown on (960, 540).
- **Arena:** the top 96 units are the HUD band, and the playable rectangle is below it. The grid step is 77 units. Targets never come closer than 16 units below the strip.
- **Main menu:** a centred column with 29 units between groups and 17 between items in a row (the four mode toggles; History, Settings and Quit). Free text wraps at 900.
- **Results:** one glow panel. Items are 21 apart, and the 3×2 stat grid has 173-unit cells spaced 29 across and 17 down.
- **Settings:** two 440-unit columns that meet exactly at x = 960, with labels right-aligned and controls left-aligned. Rows are 6 apart and sections 18 apart, and the whole screen fits in 1080 with no scrolling.
- **History:** a column up to 1380 wide with 14-unit gaps and a 40-unit margin. Personal-best cards wrap and scroll beyond 200 tall. The table scrolls at a fixed 300 so Back stays on screen.
- **Spacing rhythm:** 6, 10, 14, 17, 21, 29, 38, steps of roughly 1.3×, taken from the approved mockups' proportions. Large panels use 42 by 77.

## Elevation & Depth

There are no drop shadows. Depth is light: a box glows from its edge, text glows from its outline, and brighter means closer to your hand. Every glow is a Godot `StyleBoxFlat` shadow or font-shadow outline with zero offset, except the HUD strip's, which is pushed 4 units down. Outside a round the layers run backdrop gradient, then faint panels, then glowing controls. In a round they run arena floor and grid, then target, feedback rings, cursor and strip.

**Shadow Vocabulary**
- **Control at rest:** Signal Cyan at 25%, size 6.
- **Control hover:** Signal Cyan at 45%, size 10.
- **Control pressed:** Pulse Magenta at 60%, size 14.
- **Dropdown panel:** Signal Cyan at 25%, size 8.
- **Badge:** Signal Cyan at 40%, size 8.
- **Glow panel:** Pulse Magenta at 25%, size 38.
- **HUD strip:** Pulse Magenta at 35%, size 8, offset 4 down, so it reaches 12 units into the arena.
- **Primary ring:** a glow baked into the button texture, 12 units wide, cyan to magenta, fading from 55% with a squared falloff.
- **Text glow:** title in Pulse Magenta at 55%, outline 10. Heading in Signal Cyan at 50%, outline 8. Timer in Signal Cyan at 60%, outline 8. Countdown and score in Pulse Magenta at 60%, outline 10. Stat values in Pulse Magenta at 60%, outline 6.

### Named Rules
**The Opaque Glow Rule.** A `StyleBoxFlat` draws its shadow under the whole box, so a glowing box gets an opaque fill: its tint composited onto Glow Base (#14082A). A translucent fill with a glow would tint its own interior.

**The Lights-Down Rule.** The only interface motion is a control brightening on hover and focus. There are no animated backgrounds and no screen transitions. In a round, the only moving light is the target, the cursor, the feedback rings and the time bar.

## Shapes

Everything you press or read is a softly rounded rectangle. Slider tracks use radius 3. List rows and scroll bars use 5, and badges and lists 6. Buttons, fields and dropdowns use 7, best cards 8, plain panels 10 and the Results panel 12. The focus ring uses radius 9 and sits 3 units outside a radius-7 control, so it follows the same curve.

Bands that run edge to edge are square: the HUD strip, the table header and row stripes. Circles belong to the range: the target, cursors, feedback rings and the slider grabber. Interactive things get 2-unit borders and passive panels and lists get 1-unit borders. The check box is the one square mark (22 units, 2-unit border).

## Components

Every component comes from the one theme that `NeonTheme.Apply` merges into Godot's default theme at startup. Screens pick a role with `ThemeTypeVariation` and build layouts in code with the helpers in `client/app/Ui.cs`.

### Buttons
A lit outline that brightens as you reach for it.
- **Outlined button** (Button, OptionButton, MenuButton and the mode toggles): fill #1B0F30 (3% white on Glow Base) with a 2-unit Signal Cyan border at 55% and the resting cyan glow. Radius 7, padding 17 by 29, minimum 220 by 56. Text is Exo 2 600 at 28 in Signal Mist.
  - **Hover:** the border rises to 90% and the glow to hover. Text turns white.
  - **Pressed or selected toggle:** a Pulse Magenta border with the pressed glow. Text is white.
  - **Focus:** a separate Pulse Magenta ring, 2 units wide, radius 9, 3 units outside the button, drawn over whichever state applies. Keyboard focus therefore always looks different from hover.
  - **Disabled:** the border falls to 22% cyan, with no glow and text at 40%.
- **Primary button** (`PrimaryButton`): a 9-slice texture with a radius-7 body filled cyan to magenta across its middle, inside the baked primary ring. The ring is drawn outside the control's rectangle, so layout ignores it. Text is Orbitron 700 at 38 in Ink Violet, with padding 21 by 96. Hover brightens it by 1.18×, press darkens it to 0.8×, and disabled drops to 40% (text 50%). It appears once per screen: Start on the menu, Retry on Results.

### Toggles and check boxes
- **Mode toggles** are outlined buttons in one button group. The selected mode wears the pressed state.
- **Check box:** no box behind the label, just a 22-unit Signal Cyan square with a 2-unit border, filled 3 units inside the border when checked, and 40% when disabled. The label is Exo 2 400 at 24 in Starlight, 14 units from the box, and focus uses the button's ring.

### Inputs
- **Text field:** fill 5% white with a 2-unit Signal Cyan border at 55%, radius 7, padding 10 by 17. Text is Exo 2 400 at 24 in Starlight, with a Signal Cyan caret, a 75% cyan selection with Ink Violet text, and placeholders in Dusk Lilac at 70%. Focus turns the border Pulse Magenta. Read-only drops the border to 25% and the text to Dusk Lilac.
- **Slider:** a 6-unit track in Signal Cyan at 25%, filled at 70%, radius 3. The grabber is an 18-unit Signal Cyan disc that brightens toward white on hover and drops to 40% when disabled.
- **Dropdown panel:** opaque Strip Violet with a 2-unit Signal Cyan border at 55%, the dropdown glow, radius 7 and padding 8. A hovered item gets 20% cyan at radius 5, separators are 2-unit lines at 30% cyan, and items are 8 apart.
- **Scroll bar:** the track is 5% white (8% when focused). The grabber is cyan at 55%, then 85% on hover and Pulse Magenta while dragged, radius 5.

### Panels and cards
- **Panel** (plain PanelContainer): 3.5% white with a 1-unit Pulse Magenta border at 35%, radius 10, padding 14 by 19, and no glow.
- **Glow panel** (Results): fill #1C1131 with a 2-unit Pulse Magenta border at 60%, the glow-panel glow, radius 12 and padding 42 by 77.
- **Best card:** 5% Signal Cyan fill with a 2-unit cyan border at 45%, radius 8, padding 10 by 24. It holds a stat value over a stat caption.
- **Badge:** fill #131537 (6% cyan on Glow Base) with a 2-unit Signal Cyan border and the badge glow, radius 6, padding 8 by 19. Text is Orbitron 500 at 22 in Signal Cyan.

### Tables and lists
- **History table:** a square header band in 8% Pulse Magenta carrying table-header labels. Rows alternate a 2.5% white stripe with a plain row, inset 24 and padded 6 vertically. Cells are Body text, centred, and aborted reasons are in Miss Red.
- **Item list:** a 3% white panel with a 1-unit Signal Cyan border at 30%, radius 6. A selected row is 20% cyan, a focused selection adds a 2-unit Pulse Magenta border, and the cursor row has a magenta outline.

### HUD strip (signature)
The scoreboard over the range. It is 96 units tall, in Strip Violet at 92%, with a 2-unit Pulse Magenta bottom border and the strip glow. It has three parts, and the left and right share the width equally so the centre timer lands on x = 960. The left holds the strip title over the muted mode line. The right holds four stat pairs (Score, Accuracy, Hits, Misses) 38 apart, each a stat value over a stat caption. A 6-unit cyan-to-magenta time bar runs along the strip's bottom edge. It shrinks with the time remaining and stays full during the countdown.

### Gradient title (signature)
Orbitron 900 at 104. A canvas_item shader on the label fills it cyan to magenta from left to right. A transparent copy behind it carries the magenta glow. It appears on the main menu only.

### Countdown
The countdown digit is centred on the whole screen at (960, 540), with "GET READY" hanging just below it.

### Target (signature)
A Target Ember disc at the ruleset's radius, with a 2-unit white outline and four glow rings at 1.45, 1.30, 1.15 and 1.00 times the radius (alpha 0.06, 0.10, 0.16 and 0.25). The hit area is the rule radius only, so the glow outside it never counts. Looks come from the `TargetLooks` registry (default `orange`) so a colour setting can be added later.

### Shot feedback
A white ring appears at the click point and is recoloured Hit Green, Miss Red or Dusk Lilac (rejected) when the decision arrives. It starts at radius 10, grows 0.8 units per 60 Hz frame, fades linearly over 0.35 s and has a 2-unit stroke. At most 32 are alive at once.

### Cursor looks
- **Clean ring:** a white ring with a dark outline and an aim dot.
- **Soft glow:** a radial white-pink glow with a bright rim.
- **Accent ring:** a #40E0FF ring with two translucent halos.
- **Custom:** a PNG the player supplies, with no look guarantee.

Size and an optional trail come from Settings. Looks come from the `CursorLooks` registry.

## Do's and Don'ts

### Do:
- **Do** pick a look through a `NeonTheme` type variation (for example `ThemeTypeVariation = NeonTheme.HeadingLabel`), and list any new role in `NeonTheme.Variations` so the smoke test checks it.
- **Do** keep every colour in `NeonPalette`, so a colour change is a one-line edit.
- **Do** centre each screen's content on x = 960 within 1 unit, and use `SetAnchorsAndOffsetsPreset` rather than `SetAnchorsPreset`, which keeps stale offsets.
- **Do** keep text at 18 units or larger, and check every screen at 1280×720 and 2560×1440.
- **Do** give any glowing box an opaque fill composited onto Glow Base (#14082A).
- **Do** use one gradient primary button per screen, labelled in Orbitron 700 at 38 in Ink Violet.
- **Do** draw static decoration (the arena floor, grid and panel glow) once and let the canvas cache it.
- **Do** keep the arena grid at Signal Cyan 6% every 77 units, and keep the strip's glow within 12 units of the arena.

### Don't:
- **Don't** set fonts, font sizes or colours on individual controls (`AddThemeFontSizeOverride`, raw `Color` values in screens). Spacing constants are the only per-screen overrides.
- **Don't** use Target Ember (#FF8C33) for anything but the target.
- **Don't** add a third accent beside Signal Cyan and Pulse Magenta, or swap their meanings on controls.
- **Don't** drift back toward Godot's default grey controls.
- **Don't** add gamer RGB clutter: rainbow lighting, angular esports chrome, stacked badges or everything glowing at once.
- **Don't** let glow blur text or compete with the target. If a glow makes a label harder to read, reduce it.
- **Don't** build flat app UI, with plain cards and flat buttons that read like a settings app.
- **Don't** animate backgrounds or screen transitions, or redraw static decoration every frame.
- **Don't** hand-write `.tscn` layouts or `.tres` themes. The theme and screens are built in code.
