# Phase 2 manual test checklist (ranked Steam login)

Manual checks from `docs/superpowers/specs/2026-12-11-ranked-steam-login-and-hardening-design.md` that the automated suites can't cover. The Steam ID of the owner's account is written `<owner>`.

Setup for S1 to S4 and S7: `pwsh tools/dev_certificate.ps1`, set `Ranked__CertificatePath` as it prints, start the server with `dotnet run --project server/PrecisionArena.Server` and wait for "Steam game server logged on". Then run `dotnet run --project tools/RankedDevClient -- [--pin <hex>]`.

| Row | Check | Expected | Result |
|---|---|---|---|
| S1 | The real server on the owner's PC, the dev client with Steam running | Signs in as the owner's Steam ID, plays a round on the channel, gets an official result | pass (2026-12-11). Output: `Steam: signed in as <owner>`, then `Round 1: channel, score 14000, hits 140, misses 0`, exit 0. The server logged `Player <owner> signed in` and `switched to the round channel`. |
| S2 | The dev client with Steam not running | A clear "Steam isn't running" message; the server sees no connection | pending: owner |
| S3 | The server unable to reach Steam (for example with its outbound traffic blocked) | Sign-in refused with `authFailed`; nobody gets in | pending: owner |
| S4 | A second dev client with the same account during a round | The first is told `replaced`, its round is aborted, and the second plays | pass (2026-12-11). The first client (`--rounds 3`) was in round 1 on the channel when a second client started. The first printed `Error: replaced: signed in elsewhere` and exited 3, with no round 2 or 3. If its round's `roundEnded` arrives before the error, it prints `Error: replaced: the round was aborted` instead, also exit 3. The second printed `Round 1: channel, score 14000, hits 140, misses 0`, exit 0. The server logged `Player <owner> signed in again: the earlier connection is replaced`, then `disconnected: replaced: signed in elsewhere`. Steam answers a second genuine ticket with `DuplicateRequest` (Steam check, item 6), so the verifier's supersede path ran. The first client cancelled its ticket as it closed, and that didn't withdraw the second client's session. |
| S5 | Quit Steam on the client during a round | The server aborts the round as `SteamInvalid` within the time the spike measured | |
| S6 | The server under WSL Ubuntu, the dev client on Windows | As S1 | |
| S7 | The dev client with a wrong pin | Refused before sign-in, with a pin-mismatch message | pass (2026-12-11). `--pin 00`: `Steam: signed in as <owner>`, then `Error: pin: the server's key does not match the pin`, exit 3. The server logged no sign-in for it. |
| S8 | The owner's account on its first Spacewar run (done during the Steam check) | Steam checks the ticket, and the account signs in as S1 | |
