# Ranked Chaos in the Godot client

Phase 2 · Plan 4A · 2026-12-21 · Draft for owner review

This is the player-facing part of P2 plan 4. It uses the [storage and leaderboard contract](2026-12-21-ranked-storage-and-board-design.md), [ranked foundation](2026-11-27-ranked-foundation-design.md), [round channel](2026-11-29-ranked-round-channel-design.md), [Steam sign-in](2026-12-11-ranked-steam-login-and-hardening-design.md) and [Neon UI](2026-11-23-neon-ui-design.md). The [interactive preview](2026-12-21-ranked-godot-mockups/ranked.html) works directly from a checkout. Its sample data and screen selectors are for review only.

## What the player gets

A Steam player can open Ranked from the existing Windows game, see a best and global rank, browse Top 100 and Friends, play the server's fixed Chaos v1 round and see a saved official result. The same player can launch Local Practice with the network unplugged, no Steam installation and no server configuration. The owner will play live rounds after automated checks. This work prepares that build.

The owner chose **side by side**, with player details and Play on the left, standings on the right, and **save first**. Everything described below beyond those choices and the existing approved designs is proposed for review.

### Approaches

- **Side by side, selected.** The primary action stays next to the player's best and rank as the table scrolls. Long names have less space, so constrain names to one line and ellipsize.
- **Full width, also shown in the preview.** A summary strip above a wider table leaves more space for names. The owner preferred the separate play area. Ship one layout.
- **Shared arena components with separate screen owners, proposed.** Reuse the existing input, pointer, target, audio and HUD views. Give Ranked its own lobby, round and result screens. Swapping only the session inside `PracticeScreen` would retain practice recording, local restart assumptions and a controller that disposes the session when its screen leaves. Duplicating the whole arena would risk differences in aiming and timing.

### Boundaries

Keep Godot 4.7.2 .NET, GL Compatibility, .NET SDK 10.0.403 and the existing 1920×1080 logical arena. Keep the four practice modes, custom rules, history, bests, replay archive, settings, local diagnostics and unverified labeling intact. No remote scores in local history, no local score imports, no uploaded input samples, no protection enforcement and no claims that signing in proves fair play.

Do not add matchmaking, extra ranked modes, seasons, social invitations, an admin UI, a storefront or a public release. Linux deployment, the pre-TLS connection limit, operating procedures and external tester acceptance remain the later hosting portion of plan 4. Do not expose the owner's PC or send anyone a package as part of these tasks.

## Player flow

### Menu and sign-in

Preserve the existing centred mode toggles and custom note. Label the primary action **Start practice**. Put an outlined **Ranked** beside it. History, Settings and Quit stay below. Ranked ignores the selected practice mode and custom values. A missing library, bad endpoint or absent Steam account cannot prevent startup or practice.

Only opening Ranked reads its endpoint, starts Steam and requests a session ticket. Show “Signing in…” and an immediately usable **Main menu**. Cancel any previous attempt when leaving. Retry creates a new connection after the old ticket is cancelled. A failed or cancelled attempt must never route a menu or a practice round into Ranked later.

Map typed failures to short, safe messages. Distinguish missing configuration, missing Steam files, Steam closed or signed out, server unreachable, authentication unavailable, server full, blocked, replaced, server stopping, version mismatch and server key mismatch. For a version mismatch say “Your game is out of date.” For a pin mismatch stop the connection with “The server key doesn’t match this build.” Never offer a bypass. Give the player Retry where it helps and a route back to the main menu. Do not show raw socket errors, server diagnostic text, file paths or ticket data.

### Lobby

```text
        Ranked                      Leaderboard          [Top 100] [Friends]
         CHAOS                      Rank   Player            Score    Misses
     ● Aster   42 ms                   1   Nova              8,200         3
                                       2   glasswing         7,600         6
  YOUR BEST    GLOBAL RANK             3   Lyra              7,300         5
    6,800          #6                  …
                                       6   Aster  YOU        6,800         8
   [ Play Ranked Chaos ]               7   Rook              6,800        10
       ← Main menu                  16 players ranked              ↻ Refresh
```

- Centre the pair as a unit. Keep the left column, headings, tabs and footer fixed. Scroll only the rows. Use the approved Orbitron / Exo 2 type, gradient primary action, cyan active-player highlight with a visible **YOU** marker, magenta selected tab and keyboard focus outline. Keep the 18 logical unit type floor. Check 1280×720 and 2560×1440 including long names and four-digit ranks.
- Show the Steam persona, round-trip ping in milliseconds (a dash until sampled), and `welcome.best` immediately. For a player without a result, show dashes with “Complete a round to get ranked.” Keep the left summary visible even when the player is outside the top 100. Open on Top 100. Refresh on entry, tab switch, request and return from a round. No polling.
- Use the WSS query and page limits in plan 3. Keep one request active. Coalesce repeated refreshes to one request for the last selected tab. During loading label the selected view, keep Main menu available and prevent a start until the outstanding query is settled. After 5 s without a complete response close that attempt and offer reconnect. Never show mixed or partial rankings. A complete page set replaces both the rows and the player's summary including transition to no entry.
- On Friends only, read immediate Steam friends, exclude self, deduplicate, sort by numeric ID and take the first 250. Say “Showing 250 of N friends” if truncated. Keep global ranks. Display “No ranked rounds yet” for an empty Top 100, “No friends have ranked yet” for empty standings and “Steam friends unavailable” for lookup failure. A failed social lookup leaves Top 100 and Play usable.
- Resolve names locally through Steam, including a bounded request for uncached non-friends. Show a stable fallback such as “Player · 4821” from the ID suffix if unknown. Render names as literal single-line text, suppress control characters, ellipsize long text and keep scores aligned. Late name updates must match the same Steam ID and active view. Never send names or save a friends list. Keep both tabs operable by mouse and keyboard, with focus visible and a usable Back action.

### Ranked round

```text
 RANKED                         35.52                 3,000    88.23%    30     4
 Chaos · 42 ms                                        SCORE   ACCURACY   HITS   MISSES
 ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
                               [arena]
```

- Start one `chaos_click_v1` request on the ready connection, with no custom rules. Ignore double clicks. Use the shared mouse mapping and `ShotRequestFactory`. Only the server's decisions change counters. Local hit prediction may hide a target until reconciliation. The server owns target generation, scoring, clock and terminal state.
- Reuse the existing HUD band of 96 logical units and centred timer, grid, orange target, cursor settings, countdown and sounds. Show **RANKED**, Chaos and ping at left. The countdown uses the received `roundStarting.countdownMs` and monotonic receipt time for display. The practice HUD expects negative countdown ticks, whereas the current ranked session supplies zero. Derive a presentation-only countdown and do not enable input on a local timer. Wait for the first server target.
- Follow the ranked snapshot tick and hold the timer while no target is shown. On `Finalizing` hide the target, stop accepting shots and show **Waiting for the official result**. A late server target may return the session to Running. Remove the waiting overlay and resume normal play. Never turn a locally expired timer into a result.
- Keep the practice key bindings. Ignore F11 during preparation, countdown, running and finalization. A focus loss, display change or Escape while preparing or playing releases the pointer and requests one stop with the matching reason. Return to Ranked with an explanation. Restart waits for the old round to settle before another start. Do not immediately discard a stop made before the round ID arrives. Do not lose an already queued completed result. During finalization, release the pointer on focus loss, keep awaiting confirmation and suppress restart. Always allow an explicit exit to menu without claiming a result.

- Remember the first focus loss or display change while finalizing, even if focus returns. A committed result may still arrive. If a late target instead resumes play, send the matching stop once, keep the pointer released and decline all further shots. Clear the interruption on settlement. Only an uninterrupted return to Running can recapture input.

### Results and uncertain outcomes

```text
                   RANKED — OFFICIAL
                    Round complete
                        7,400
                         SCORE
          NEW PERSONAL BEST    Global rank #3
             74           5           0
            HITS        MISSES     EXPIRED
           93.67%       575 ms      616 ms
          ACCURACY      MEDIAN       MEAN
        [ Play again ] [ Leaderboard ] [ Menu ]
```

| Event | What the player sees and what happens next |
|---|---|
| Matching committed completion | One **Ranked — official** result. Show the round score and six statistics from the result. Show the server's `newBest` badge only when true and the best's global rank when present. No best means no invented rank. Play again starts a new fixed Chaos round. Leaderboard reloads the board. Menu leaves Ranked. |
| Server abort | Explain the reason in the lobby, with no badge or official completion screen. Keep a valid prior best. A replaced, withdrawn or closed session needs fresh sign-in. |
| Confirmed `saveFailed` | “Couldn’t save this round” and “The server couldn’t save your result. This round won’t count toward your best.” No score, rank or retry of the write. Back to Ranked signs in again. Menu always works. |
| `saveUnconfirmed`, connection lost while waiting, or no reply after 10 s in finalization | “Result unconfirmed” and “Reconnect to check your best and rank.” Close the old connection before reconnecting. Do not declare success or failure or resubmit a round. A refreshed best alone cannot prove the outcome of a particular round. |
| Confirmed completion followed by a shutdown or disconnect | Keep the delivered result on screen. Reconnect only when the player requests another online action. |

Drain already received messages for the attempt before deciding what to show. A matching completion or abort wins over a close in the same batch. While waiting for the official result, a closing reason such as `replaced`, `authFailed` or `serverShutdown` without that terminal reply means **Result unconfirmed**. Show the specific reason beneath it. If still playing, stop input and explain the specific interruption instead of a generic close. Never display a stale round's score after starting another.

An incoming `leaderboardBusy` settles only the matching lookup. Preserve the last complete board for that tab or its empty placeholder, show “Leaderboard busy. Try Refresh.” and allow another request. It never aborts a round.

## Ownership and dependencies

- An application-owned Ranked coordinator survives the deferred transitions between lobby, round and results. It owns the ranked connection and transport, the session and Steam lifetime. Give the frame loop a single consumer of each message. Demultiplex lobby pages before `RankedSessionClient.Pump` can discard them. Keep ping replies on the existing network path. Marshal UI changes to the main thread, reject stale completions using an attempt ID, unsubscribe view callbacks on exit and dispose resources once on leaving Ranked or quitting.
- Keep the existing `ISessionClient` and `SessionResultDto` for common session events. Retain `roundEnded.newBest` and `rank` as ranked-only metadata keyed by round ID before raising Completed. Clear it on new start. The practice result and recorder never receive ranked events.
- Give a local stop a distinct pending state until its matching terminal reply or a start refusal. Keep pumping through a pending stop. A confirmed server completion racing a stop takes precedence over automatic restart. If the user explicitly left Ranked, dispose the connection and suppress later navigation. Bound the stop wait at 10 s and offer reconnect on timeout. Keep the existing behavior for bot callers that rely on suppressed local abort results.
- Use the existing `ChannelRankedTransport`, `RankedConnection` and `SteamworksIdentity`. Extend the Steam adapter for persona and friend calls on its existing pump, keeping engine-free interfaces in ClientCore. The game references the two adapter projects. Core, Protocol and Simulation stay free of Steam, DTLS package and Godot dependencies. Keep the fakes in tests and the development-only smoke harness, outside release builds.
- Keep native or network work away from input callbacks and the frame loop. Start Steam lazily, keep only one live identity at a time, cancel the ticket before shutting Steam down and discard late callbacks. Release captured input and restore accumulated-input settings on every exit, including failure. Keep the existing protection status a client claim. Never upload diagnostics or input samples.

## Configuration and delivery

- A ranked Windows package has `ranked_server.json` beside the executable. Read relative to the executable, independent of working directory. Strict UTF-8 JSON, at most 4,096 bytes, exactly `host`, `port`, `pin` and `buildId`. Reject duplicates, unknown members, non-integer ports, empty values and invalid input before acquiring a ticket. Host is a bare DNS name or IPv4 address, port 1–65535, pin exactly 64 lowercase hex characters for the public key, build ID 1–64 printable ASCII characters. Do not take a URL, credentials or arbitrary path. Dual-stack addressing stays with hosting.
- For an editor run, use the ignored development configuration under `artifacts/dev-certificate/`, generated alongside the PFX and pin by `tools/dev_certificate.ps1`. Its host is `127.0.0.1`, port 7443 and build ID `dev`. No fallback from a missing or invalid packaged configuration to another host. No certificate bypass or embedded secret.
- Keep ordinary Windows debug/release exports and CI workable without Valve's native files. Update the managed export inventory and strict allowlist for both adapters, the pinned managed Steamworks dependency and BouncyCastle. Confirm actual filenames against the export inventory. Never add a wildcard for arbitrary DLLs. Change architecture assertions deliberately so only the game composition layer gains the adapter references.
- Add an explicit ranked option to `tools/package_playtest.ps1`. Stage the verified release archive and include the declared endpoint and its pin, the preserved build ID, `steam_appid.txt` containing 480 and the Valve SDK's pinned `win64/steam_api64.dll` from `PRECISION_ARENA_STEAMWORKS`. Verify the [manifest hash](../../toolchain-manifest.md) and exact final contents, the existing archive and path checks, launch smoke and checksum. Keep ranked and practice packages distinct. Never distribute the PFX, Steam tickets, database, logs, private config or server files. Fail a ranked package clearly if a prerequisite is missing. Preserve the current practice packaging command.
- Use the existing Neon theme and local fonts. The preview toolbar, sample players and layout selection are absent from the game. Screenshots at both approved sizes check the actual game separately from the preview.

## Acceptance

**Automated first.** Add engine-free tests for both tabs, full-size paging, sign-in cancellation, delayed replies, missing names, a lost connection after commit, saved-result metadata, pending stops, countdown, local finalization followed by a new target, and error handling. Exercise the real server with test identities and temporary SQLite storage in integration tests. Run the existing Windows and Linux suites. Extend the Godot smoke harness with scripted offline inputs and a fake ranked boundary for these screens. Verify no Steam or network access at startup, unchanged local history, focus and pointer cleanup, navigation after a failed sign-in and one active pump after retries. Run the Windows smoke, export checks, layout checks and package validation where prerequisites are present. Report unavailable checks explicitly.

**Owner at the end.** Add unchecked rows to [the manual checklist](../../phase_2_test_checklist.md) for real Steam and a packaged Windows build. Play a first ranked round, confirm the saved score and board, play a lower score, check persistence after a server restart, compare Top 100 and Friends, then verify practice offline. Keep S2, S3, S5, an account without the App ID 480 license and the eventual internet tester run separate. Do not mark a live check passed from a fake or mockup.

## Builder discretion

Use the existing Godot code-built screens, deferred scene routing and Neon theme. Choose the internal scene helpers, focus order within groups and exact spacing during planning. Preserve the chosen side-by-side composition, data ownership and messages. Hosting details and public exposure are outside this design.
