# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

**Primary: shooter players training their aim.** People who play FPS games and want short, focused mouse-aim practice, plus a rank they can trust. They sit at a Windows gaming PC with a mouse, often a high-refresh monitor, and a sensitivity already tuned for other games. In-game sensitivity exists so they don't have to change mouse DPI for this game.

Today the people actually playing are the owner and invited playtesters who receive Windows packages. No other audience is confirmed.

## Product Purpose

Precision Arena is a Windows 2D mouse aim trainer. The player clicks circular targets on a fixed arena in timed 60-second rounds and gets a result: score, hits, misses, expired targets, accuracy and acquisition times.

- **Local Practice** runs offline with no Steam and no server, in four modes (Static, Moving, Moving: any direction, Chaos) plus custom practice (player-chosen target radius or lifetime). It keeps local history, personal bests and replays. Its results are always labelled unverified and can never become ranked.
- **Ranked** signs in through Steam and plays the server's fixed Chaos v1 round. The server saves an official result, and the player sees their best and global rank on one board with Top 100 and Friends views.

Success means practice that feels responsive and honest, and ranked results that players can trust because only the server produces them.

The project has a second, engineering goal: measuring how much layered client protection and anti-cheat raise the cost of analysing or modifying the game. That goal shapes the architecture. It is not something screens or copy promote.

## Positioning

Lean on two claims, both confirmed by the owner:

1. **Ranked scores can't be faked.** The server owns the clock, the targets and every shot decision. Target positions come from a per-round key that is never sent to the game. Only official results reach the board. Nothing the game claims, imports or uploads becomes a ranked score.
2. **Fast, focused 2D drills.** No 3D and no setup: launch, pick a mode, play a round, see the result.

**The limit on claim 1 is binding.** "Can't be faked" means a score can't be forged or edited. It does not mean the game is cheat-free. An aim bot that plays within the rules can still produce valid shots. Never claim that Steam sign-in, the protection status or any client check proves fair play.

## Operating Context

- Windows 11 x64, mouse only (the input category is always mouse). Window sizes from 1280×720 up to 2560×1440 and beyond, letterboxed to 16:9. Performance targets are 144 FPS with frame P99 ≤ 6.94 ms. The reference panel is 240 Hz.
- Ranked needs Steam running and a reachable server. Practice needs neither, and a ranked failure must never block startup or practice.
- Builds reach players as Windows playtest zips: a flat zip with `HOW-TO-PLAYTEST.txt` and `Run with diagnostics.bat`. The exe is unsigned, so SmartScreen warns on first launch.
- Screen design is approved as HTML mockups under `docs/superpowers/specs/*-mockups/` and then built in code as Godot Control UI. Screenshots of the real game at 1280×720 and 2560×1440 check the result.
- The owner approves each spec, plan, push and merge. Manual checks live in `docs/phase_1_test_checklist.md` and `docs/phase_2_test_checklist.md`.

## Capabilities and Constraints

- **Engine:** Godot 4.7.2 .NET with C#, the GL Compatibility renderer and .NET SDK 10.0.403. Screens are built in code under `client/features/`, with no `.tscn` layouts or hand-written `.tres` themes. One theme is applied at the root.
- **Platform note:** `web` above is the closest value this design tool accepts. The product is a Godot desktop game, not a website. Browser-only tooling (live mode, `detect`) applies to the HTML mockups only, never to the shipped game.
- **Arena:** a fixed 1920×1080 logical field using `canvas_items` stretch with aspect `keep`. The top 96 logical units are the HUD band, and clicks there never become shots. Layout is measured in logical units at every window size.
- **Practice features:** four modes, custom practice, history, personal bests, replay archive, local opt-in diagnostics, and settings for sensitivity, cursor look (Clean ring, Soft glow, Accent ring or a player-supplied PNG), cursor size and trail, display and sound.
- **Ranked scope:** Chaos v1 only, one board, no seasons. Out of scope for now: matchmaking, more ranked modes, seasons, social invites, an admin UI and a storefront.
- **UI performance:** UI must add no per-frame allocations during a round, and glow or decoration must not cost frame time.
- **Terminology:** use the terms in `GLOSSARY.md`. Say round (not game or match), shot (not click), result (with score as one field of it), acquisition time (not reaction time), personal best (not high score), board (not season or ladder) and official result.
- **Open decisions:** the release path is undecided, between a public Steam release with its own App ID and closed playtests only. Ranked uses Steam's test App ID 480 for now. A target-colour setting has a code hook but isn't exposed.

## Brand Commitments

- **Name:** Precision Arena.
- **Voice, established in approved specs:** short, plain, literal messages that say what happened and what to do next ("Your game is out of date.", "Couldn't save this round"). Never show raw socket errors, server diagnostics, file paths or ticket data. No hype.
- **Honest labelling:** practice results are marked unverified. "Ranked — official" appears only for a server-confirmed result. An uncertain outcome says "Result unconfirmed" and never guesses success or failure.
- **Incumbent visual identity:** the Neon Arcade UI, approved on 2026-11-23 and specified in `docs/superpowers/specs/2026-11-23-neon-ui-design.md`. Visual details belong in DESIGN.md, not here.

## Evidence on Hand

- Approved mockups: `docs/superpowers/specs/2026-11-23-neon-ui-mockups/` and `docs/superpowers/specs/2026-12-21-ranked-godot-mockups/ranked.html`. The player names and scores in them are sample data for review only.
- Game screenshots are produced by `tools/ui_screenshots.ps1` into `artifacts/ui/`, which git ignores.
- Bundled fonts under `client/assets/fonts/`, with their OFL licence.
- One external playtest (2026-11-24). Its feedback changed how packages are built.
- **Absent, so never fabricate any of these:** testimonials, reviews, player counts, usage numbers, real leaderboard data, prices or store claims. No live players beyond the owner have played ranked yet.

## Product Principles

1. **The server's word is the only ranked truth.** Never present a client claim as an official result.
2. **Label honestly.** Practice is unverified, an unconfirmed result stays unconfirmed, and nothing claims to prove fair play.
3. **Practice always works.** Offline, with no Steam and no server. Ranked failures never get in its way.
4. **Get to aiming fast.** Keep the steps from launch to the first target few and obvious.
5. **Responsiveness comes first.** Nothing in the interface may cost input latency or frame time.

## Accessibility & Inclusion

- The smallest supported window is 1280×720. Text never goes below 18 logical units. Content is centred and never clipped or overflowing at 1280×720 or 2560×1440.
- Menus work with mouse and keyboard, and keyboard focus is always visible. Gamepad navigation is not in scope.
- Legitimate assistive input software can generate synthetic mouse events. It must never be treated or described as evidence of cheating.
- No formal accessibility standard (such as a WCAG level) has been set.
