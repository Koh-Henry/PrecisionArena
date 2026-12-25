# Phase 2 manual test checklist (ranked Steam login and storage)

Manual checks from `docs/superpowers/specs/2026-12-11-ranked-steam-login-and-hardening-design.md` that the automated suites can't cover. The Steam ID of the owner's account is written `<owner>`.

For S1 to S4, S7 and S10 to S12 use the loopback setup below with a separate disposable database. Keep automated scores and block checks out of the owner’s playtest standings. Wait for "Steam game server logged on" and run `dotnet run --project tools/RankedDevClient -- [--pin <hex>]`. Reuse the existing certificate so the package pin stays valid.

Setup for S6 and S9 on Linux: publish the server for `linux-x64` (self-contained) to `artifacts/server-linux` without touching the lock file, as `tools/network_gate.ps1` does. Run it in WSL Ubuntu as the normal user, with SteamCMD's `steamclient.so` in `~/.steam/sdk64/` and the same dev certificate. Run the dev client on Windows with `--host <WSL address>`. Select a separate absolute Linux path for `Ranked__DatabasePath`.

For S10 to S12, use a second shell with the same disposable `Ranked__DatabasePath` and run `dotnet run --no-build --project server/PrecisionArena.Server -- admin <command>`. See [ranked administration](ranked-admin.md) for details.

| Row | Check | Expected | Result |
|---|---|---|---|
| S1 | The real server on the owner's PC, the dev client with Steam running | Signs in as the owner's Steam ID, plays a round on the channel, gets an official result | pass (2026-12-11). Output: `Steam: signed in as <owner>`, then `Round 1: channel, score 14000, hits 140, misses 0`, exit 0. The server logged `Player <owner> signed in` and `switched to the round channel`. |
| S2 | The dev client with Steam not running | A clear "Steam isn't running" message; the server sees no connection | pass (2026-12-25 UTC). With Steam closed, the dev client reported `Steam isn't running` and exited 2 on both attempts. The server saw no new sign-in. |
| S3 | The server unable to reach Steam (for example with its outbound traffic blocked) | Sign-in refused with `authFailed`; nobody gets in | pass (2026-12-25 UTC). The Windows client obtained a real Steam identity. A Linux server with only loopback networking refused the pinned WSS sign-in with `authFailed`. Zero players and zero rounds. |
| S4 | A second dev client with the same account during a round | The first is told `replaced`, its round is aborted, and the second plays | pass (2026-12-11). The first client (`--rounds 3`) was in round 1 on the channel when a second client started. The first printed `Error: replaced: signed in elsewhere` and exited 3, with no round 2 or 3. If its round's `roundEnded` arrives before the error, it prints `Error: replaced: the round was aborted` instead, also exit 3. The second printed `Round 1: channel, score 14000, hits 140, misses 0`, exit 0. The server logged `Player <owner> signed in again: the earlier connection is replaced`, then `disconnected: replaced: signed in elsewhere`. Steam answers a second genuine ticket with `DuplicateRequest` (Steam check, item 6), so the verifier's supersede path ran. The first client cancelled its ticket as it closed, and that didn't withdraw the second client's session. |
| S5 | Quit Steam on the client during a round | The server aborts the round as `SteamInvalid` within the time the spike measured | pass on retest (2026-12-25 UTC). Two normal Steam exits during channel play each produced one verified `steamInvalid` abort. No aborted round earned a rank. See the [operator results](#local-operator-results) for the original failures and [retest](#operator-retest). |
| S6 | The server under WSL Ubuntu, the dev client on Windows | As S1 | pass (2026-12-12). Output: `Steam: signed in as <owner>`, then `Round 1: channel, score 14000, hits 140, misses 0`, exit 0. The server ran as a normal user and logged `Steam game server logged on`, `Player <owner> signed in` and `switched to the round channel`. Windows reached it on the WSL address over TCP and UDP, with no change to the network or the firewall. |
| S7 | The dev client with a wrong pin | Refused before sign-in, with a pin-mismatch message | pass (2026-12-11). `--pin 00`: `Steam: signed in as <owner>`, then `Error: pin: the server's key does not match the pin`, exit 3. The server logged no sign-in for it. |
| S8 | The owner's account on its first Spacewar run (done during the Steam check) | Steam checks the ticket, and the account signs in as S1 | pass for the owner's account (2026-12-11; `research/steam_check.md`, item 9). On the first ticket check, the genuine ticket answered `k_EAuthSessionResponseOK` and a corrupted copy was refused with `InvalidTicket`. The same account then signed in as S1. **Not checked: an account without the Spacewar (App ID 480) license.** The owner's account already held it before Spacewar ever ran, so this row doesn't show what Steam answers without it. That becomes a check for plan 4's testers. |
| S9 | Stop the real server during a round (Ctrl+C on Windows, SIGTERM on Linux) | The round plays to its end and the client prints its official result. The server then closes the connection, logs the end of the drain with 0 rounds cut off, and exits. | pass (2026-12-12, at `44fc37c`). Each signal was sent about 10 s after sign-in, and each round ran its full length. The client printed `Round 1: channel, score 14000, hits 140, misses 0` (`wss` with `--wss-only`) and exited 0. The server logged `The shutdown drain has ended: 0 rounds were cut off` and exited 0.<br>**Linux, SIGTERM to the server process:** 3 of 3 runs on the channel and 1 of 1 with `--wss-only`. The server exited 56 s after the signal.<br>**Windows, a real Ctrl+C in the server's own console:** 2 of 2 runs on the channel and 1 of 1 with `--wss-only`. The server exited 55 to 56 s after the signal.<br>The first run, earlier that day, lost the result on the channel in 5 of 5 tries; `44fc37c` fixed it. |
| S10 | Play a round. Compare `admin stats` before and after a clean restart on the same database. Run `admin verify --all`. | The player and completed round counts stay the same. All replays verify. | pass (2026-12-25 UTC). Before and after a guarded restart the board held one player, two completions, zero aborts and two replays. Both verification runs reported `checked=2 failed=0`. |
| S11 | Run `admin block <owner>` during the first of two dev client rounds. After the refusal, run `admin unblock <owner>` and sign in again. | The running round finishes. The next sign-in gets `blocked`. Unblocking restores access. | pass (2026-12-25 UTC). The active channel round saved 14,000 points with no eligible best while blocked. The next sign-in returned `blocked`. Unblocking restored the eligible best and the next sign-in reached the channel. |
| S12 | Run `admin backup <path>` during play and repeat with the same path. Keep the copy private. | The first backup verifies. The round finishes. The second backup refuses to replace the file. | pass (2026-12-25 UTC). A live backup verified. A second attempt exited 1 and left the checksum unchanged. The active round finished at 13,700 points. The snapshot and its isolated restore each had one completed round and one verified replay. |

## Packaged Ranked Chaos

Owner only, on one Windows PC. Use the [Ranked playtest](../tools/playtest/README.md#local-ranked-playtest) built for `127.0.0.1:7443`. Verify its checksum and extract the full zip. Keep Steam signed in. Use the matching server commit and Steam server runtime. Keep the server on loopback and reuse the certificate that supplied the package pin. **Do not regenerate it.**

Run these commands from the repository root in PowerShell. Pick a new database filename for the first run. Keep that same path for the restart.

```powershell
$env:Ranked__CertificatePath = (Resolve-Path artifacts/dev-certificate/ranked-dev.pfx).Path
$env:Ranked__DatabasePath = Join-Path $PWD 'artifacts/owner-ranked-playtest.sqlite'
$env:Ranked__ListenAddress = '127.0.0.1'
$env:Ranked__Port = '7443'
dotnet run --project server/PrecisionArena.Server
```

Wait for "Steam game server logged on". Launch the extracted `PrecisionArena.exe` and note the current practice History and personal bests before choosing Ranked.

| Row | Owner action | Expected | Result |
|---|---|---|---|
| G1 | Choose **Ranked** with Steam running. | The signed-in persona appears. A fresh database has no best or rank. A returning player sees their saved best and rank if eligible. | [ ] |
| G2 | Choose **Play Ranked Chaos**, score some hits and finish a round. | **Ranked — official** shows the score, statistics and global rank. Expect a new best on a first eligible finish or an improvement. Record the result and current best. | [ ] |
| G3 | Choose **Leaderboard** and refresh Top 100. | The highlighted **YOU** entry and left summary agree with the current personal best and rank. | [ ] |
| G4 | Complete another round with a lower score. | The official score is lower, with no new best badge. The existing best and its global rank remain on the board if the other standings have not changed. | [ ] |
| G5 | Return to the menu, stop the server with Ctrl+C and wait for exit. Repeat the server command in the same shell and sign in again. | The saved best and rank return at sign-in and after refreshing the board. | [ ] |
| G6 | Compare **Top 100** and **Friends**. | Friends shows only ranked Steam friends with their global ranks, or the empty friends message if none have played. Top 100 still shows your score. | [ ] |
| G7 | Close the server and Steam, relaunch offline, and check History before playing a practice round. | Ranked rounds left practice history and bests unchanged. **Start practice** works offline and only the new practice round adds a local result. | [ ] |

Keep S2, S3 and S5 separate. An account without the App ID 480 license and the later internet tester run also need their own checks. These local rows cover neither.

## Live Steam acceptance

Start with the local candidate. Rental, installation, deployment and distribution each require separate owner approval. Keep bots, forced failures and moderation tests off the human board. Only a real two-player internet run can pass the Internet and Compare rows.

| Row | Done | Action | Pass condition | Evidence |
| --- | --- | --- | --- | --- |
| L1 · Candidate | [x] | From one clean commit run `pwsh tools/test.ps1`, the [Linux CI job](../.github/workflows/ci.yml) (`test-linux`), `pwsh tools/smoke.ps1` and `pwsh tools/export_windows.ps1 -Configuration Debug`. Follow the [runbook](ranked-server-runbook.md#match-the-windows-export-and-linux-publish) for `pwsh tools/export_windows.ps1 -Configuration Release -Preserve` and read `$build` from `artifacts/windows-x64-release.build-info.json`. Repeat the [package](../tools/playtest/README.md#package-checks), deploy, publish, service, release and [backup](ranked-server-runbook.md#rehearse-backups-locally) rehearsals for that build. | Every suite runs tests with zero failures. Require `SMOKE PASS`, passing Debug and Release export reports, matching server inventory and every rehearsal passing. | 2026-12-25 UTC · `20261225T033651Z-c93caab`<br>Windows 1,955 and Ubuntu WSL 1,822 passed. Ubuntu ran the seven Linux CI projects with locked restores from an offline cache and NuGet audit disabled. Each had 0 failures and 2 fixture writers skipped. Smoke passed with 5 ObjectDB instances leaked at exit. Both exports and all local rehearsals passed, including simulated SSH and rollback. Restore checks verified 2, 2 and 1 replays with 0 failures.<br>Preserved Windows Release zip SHA-256 `290d5daaec068826fbd62c6fb6d3cf9b7744992cb9f6be34884325761a52145d`<br>Linux `release.json` SHA-256 `bb9987a0ee28ebfa3032bc4125eb283b1852efa0648e85c4170c5b49328715a0` (345/345 files verified). |
| L2 · Operator | [x] | On disposable data try a wrong key, server down, Steam closed, Steam unreachable by the server, blocking and ticket withdrawal. Rehearse a failed update, shutdown during play, restart with and without the database and [restore](ranked-admin.md#back-up-and-rehearse-a-restore). | Sign-in fails safely, withdrawal aborts active play and offline practice works. Rollback preserves the board. Drain refuses new starts and saves a timely finish. A missing store stops startup. After a clean restart and isolated restore, counts match the respective source and every replay verifies. Pre-erasure snapshots stay ineligible. | pass after fixes (2026-12-25 UTC). See the [initial local checks](#local-operator-results) and [operator retest](#operator-retest). |
| L3 · Endpoint | [ ] | With approval, check host, any DNS A record, TCP and UDP 7443, advertised UDP port, release commit and public key pin. Set `$dns` and `$pin` from the verified host, never the fixture. Follow [restricted activation](ranked-server-runbook.md#activate-or-roll-back), building the [hosted zip](../tools/playtest/README.md#hosted-ranked-playtest) for that endpoint. | Require `PLAYTEST PASS`, matching zip SHA-256, a fresh board at first setup and successful operator Steam sign-in through the pinned package. Close access on readiness failure. | |
| L4 · Internet | [ ] | After sharing approval, use the same checked zip on two Windows PCs on different networks. Use distinct Steam accounts in each other's first 250 queried immediate friends. Stagger starts so rounds overlap. Separately reconnect with UDP unavailable before binding and play again. | Both players hit targets and finish independently with official results. Confirm the remote friend's `channel` and the separate counted `wss` round from the stored `rounds.transport` values. Never downgrade after binding. | |
| L5 · Compare | [ ] | After both saves, both players refresh **Top 100** and **Friends**. Retry with a lower score, then improve. Play while one friend is offline. Restart the server cleanly, reconnect both players and refresh again. | Scores, misses, global ranks and personal summaries agree. Friends excludes self and retains global ranks. The lower retry keeps the best, the improvement replaces it and the offline friend's best stays visible. Both bests survive restart, practice history is unchanged and `admin verify all` reports zero failures. | |
| L6 · Isolation | [ ] | Configure a separate, empty disposable board. Drop one active connection while the other player finishes. Check `admin stats` and `admin verify all`. In a separate trial lose a completion acknowledgement, then reconnect without resubmitting. | One abort, one completion and both replays verified. The lost acknowledgement leaves the result unconfirmed with no official award. Reconnect to the lobby. Check the round ID privately for at most one stored round. | |

**L1 follow-up · 2026-12-25 UTC · `20261225T040243Z-6095b3d`**

Windows passed 1,955 tests and Ubuntu WSL passed 1,822 across seven Linux CI projects with locked restores from an offline cache and NuGet audit disabled. Each had 0 failures and 2 intentional fixture-writer skips. `SMOKE PASS` with 2 ObjectDB instances leaked at exit. Debug and Release exports, packaging, simulated SSH deployment, local publish and staging passed. 345/345 files matched the same clean commit. The startup guard and backup rotation passed, as did simulated activation, rollback and reboots during moderation and erasure. Isolated restores verified 2, 2 and 1 replays with 0 failures.

- Preserved Windows Release zip (local) SHA-256 `f5539e101570363c2f51c2a95b9425601675058698b9285011414918d5a0328b`
- Linux `release.json` SHA-256 `fe2b006522818fb93ab3d2a9db20052ffbc9f7207ffcb0adc68bac044872767b`

Complete S2, S3, S5, S10–S12 and G1–G7 only with their own evidence. Leave the unlicensed S8 case open unless observed.

Record only build ID, checksum, date, transport, approximate ping, stalls or input symptoms, anonymized score comparisons and verification totals. Pause rollout for unexplained sign-in or standings differences, failed replay checks or an unverified release.

### Local operator results

The first run on 2026-12-25 UTC used the Windows dev client and a real Steam account on separate disposable boards. The server and client sources matched candidate `20261225T040243Z-6095b3d`. The operator checks did not exercise the manual packaged-game or internet rows.

- **Sign-in and withdrawal.** With the server stopped, the client reported `connectionFailed`. A wrong pin failed before sign-in and left the board empty. A temporary dev client called `CancelTicket()` during a channel round. Steam reported `AuthTicketCanceled` and the client received the abort in about 1.3 s. The server saved `steamInvalid`, verified the replay and awarded no rank. Before the fix, quitting Steam twice let both channel rounds finish with 14,000 points. In both cases the dev client printed the result and exited 1. In the timed run Steam had closed about 48 seconds before the finish.
- **Shutdown and recovery.** During shutdown a new client received `serverShutdown`. The active round finished with an official result and the server exited cleanly. A missing database prevented startup and remained absent. With simulated service controls, failed activation and rollback preserved a copy of the live snapshot byte for byte. Its replay verified. The interrupted erasure rehearsal left no earlier snapshot eligible.
- **Practice.** With Steam closed, the Godot practice checks reached `SMOKE PASS` but the process crashed in `GodotObject.Finalize()` during shutdown. The same failure occurred with Steam open, including a direct PowerShell run.

### Operator retest

2026-12-25 UTC · `20261225T071734Z-747f4ee`

- **Steam exit.** The [client cancels the ticket on Steam shutdown](decisions/0003-ranked-server-dotnet-round-channel.md#steam-client-exit-2026-12-25). On the final run, a normal channel round saved 14,000 points. During the next round the server received the withdrawal 1.52 s after the quit request. The prior score stayed eligible. One completion, one `steamInvalid` abort and both replays verified with zero failures.
- **Practice.** With Steam closed, the dev client refused sign-in. The headless practice test reached `SMOKE PASS` and exited 0. That run and three consecutive verbose runs with Steam open reported no leaked instances or unsafe references.
- **Release.** Windows passed 1,957 tests and Ubuntu WSL passed 1,824 across seven Linux CI projects with locked restores from an offline cache and NuGet audit disabled. Each had zero failures and two intentional skips. Debug and Release exports, package checks, simulated SSH, local staging, service, rollback and recovery rehearsals passed. All 345 server files matched. L3–L6 and the manual packaged-game checks remain open.

| Local artifact | SHA-256 |
| --- | --- |
| Preserved Windows Release | `06413ef6a9d90c22acca7783c09713c37f7159b96544f64c5ce5ee90743c3d18` |
| Linux `release.json` | `aa1074abd14ab3320853416dfe557a20f573615a0fdc11232d8c3e778a11c86e` |
| Windows Ranked loopback zip | `e04e27afc273c2c6bdfe8a6e34e364cd81f521fe22aad0e1f17b760d487f9a5c` |
