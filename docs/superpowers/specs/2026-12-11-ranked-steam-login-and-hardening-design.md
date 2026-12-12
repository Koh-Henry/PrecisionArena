# Ranked Steam Login and Server Hardening (P2 plan 2): Design
2026-12-11 · PrecisionArena · Workstream P2 · Status: approved by the owner 2026-12-11

This design covers plan 2 of the ranked foundation. It builds on:
- the ranked foundation design, `2026-11-27-ranked-foundation-design.md` ("the foundation spec"), mainly its sections "Connection and login", "Steam", "Validation and limits", "Aborts", "The server" and "Threats this work addresses"
- the round channel design, `2026-11-29-ranked-round-channel-design.md` ("the channel spec")
- ADR-0003 (`docs/decisions/0003-ranked-server-dotnet-round-channel.md`)
- plan 1's split of P2 (`docs/superpowers/plans/2026-11-28-ranked-round-and-network-gate.md`, "Where this plan sits")

Where this design differs from those, it wins for plan 2. Everything they decided and this design doesn't mention still holds.

Items marked **(my call)** were decided while writing this up, not by the owner. Everything else was decided in the design conversation of 2026-12-11, or earlier in the specs above.

## Why
- Today's server signs nobody in. `Program.cs` wires `UnavailableIdentityVerifier`, which fails closed, and only the test assemblies can sign in, with `FakeIdentityVerifier`. Before any tester connects, the server must know who each player is, and it must stay within the foundation spec's limits whatever a client sends.
- Steam is the riskiest outside dependency left in P2. It is native code with its own callback model, it runs on test App ID 480, and it has to work on Windows and on Linux. Proving it end to end now, before the game screens (plan 4), keeps Steam's surprises apart from UI work.
- Plans 1 and 2 of the round work parked a list of hardening items here (listed in full below, so the builder needs nothing else).

## Goals
1. **Real sign-in.** The server proves each `hello`'s Steam ID with Steam's game-server API: `BeginAuthSession`, then a `ValidateAuthTicketResponse` of OK. If Steam can't answer, nobody signs in.
2. **A manual check of the real thing.** A dev command-line client signs in with the owner's running Steam client and plays one bot round against a server on the owner's PC. A second check runs that server under Linux (WSL).
3. **Game-side Steam code the game can reuse.** The code that starts Steam, gets a ticket and cancels it lives in shared code, so plan 4 wires it into the game unchanged.
4. **The rest of the limits and aborts** from the foundation spec are enforced: connection caps, one login per player (`replaced`), the server-wide round cap, message and shot rates, the blocked-player check, aborting when Steam withdraws a ticket, and the 70 s graceful shutdown.
5. **The parked hardening items** are fixed or covered by tests.
6. **A dev certificate script**, so the owner can run the real server locally.

## Non-goals
- **Game wiring:** the Ranked screen, `ranked_server.json`, the game reference to the new Steam project, and `steam_api64.dll`, `steam_appid.txt` and BouncyCastle in the export allowlist and inventory. All plan 4.
- **Storage:** SQLite, the board, replay storage and the admin commands, including `block` and `unblock`. All plan 3.
- **Deploying:** the Linux publish, the runbook, the deploy script, the cloud server, and IPv6 dual-stack listening. All plan 4. (The WSL check in goal 2 runs a build by hand; it isn't the deploy path.)
- **`research/threat_model.md`'s Phase 2 section.** Plan 4, as plan 1 set out. This plan only corrects the threat tables in the two specs (see "Docs this work updates").
- Steam's web API ticket check, our own App ID, and anything that needs a publisher key.
- Real Steam in CI. Steam needs a signed-in desktop client, so CI keeps the fake, and the real thing is a manual check.
- Defending against a distributed flood.

## Anti-goals
Any of these would make the work a failure even if sign-in works:
- **A server binary that can sign anyone in without Steam:** no config switch, command-line flag or environment variable skips Steam. The fake verifier stays in test assemblies only, as now.
- **Signing people in when Steam can't be reached.**
- **Practice that needs Steam or a network.** Steam starts only when ranked code asks for it. `ClientCore` and the game stay free of the Steam package; only the new Steam project references it.
- **Secrets or Steam's native files in the repo, or tickets, keys or round keys in a log.**
- **Hardening that trips on honest play:** a rate limit or per-source limit that closes an honest client playing at the gate's network profiles, including the bursts the channel's resends produce after a stall.
- **A hello that can throw a signed-in player off** without a ticket Steam accepts for that player.

## Constraints
- **Toolchain:** pinned as before (.NET SDK 10.0.403, `net10.0`, `Directory.Build.props` with warnings as errors). Steam runs on App ID 480.
- **Installs:** nothing is installed or downloaded onto the owner's machines without asking first. That includes SteamCMD (on Windows or in WSL), the Steamworks SDK and its redistributable files.
- **Steam's native files** (`steam_api64.dll`, `libsteam_api.so`, and on Linux `steamclient.so`) come from Valve's own distribution: the Steamworks SDK download (it needs a Steam login, so the owner fetches it) or SteamCMD's "Steamworks SDK Redist" (app 1007). They live in a git-ignored folder, and their source, version and SHA-256 go in `docs/toolchain-manifest.md`.
- **Shared code** stays engine-free. Existing DTO shapes and every golden fixture stay unchanged, and the protocol version stays 2 (my call: nothing in this plan changes a message).
- **Commits:** small, in Conventional Commits form.

## Decisions made in the design conversation
- **The manual sign-in check is a dev command-line client** (option 1 of three). It signs in through the owner's running Steam and plays one bot round. The game-side Steam code goes into shared code that plan 4 reuses. Rejected: a temporary debug button in the game (UI that plan 4 throws away), and leaving real Steam to plan 4 (Steam's surprises would arrive mixed in with screen work).
- **The Steam library is Steamworks.NET** (approach A below), on both ends. The first milestone checks it before anything is built on it; if the check fails, the fallback is Facepunch.Steamworks.
- **The package is the fork's `Steamworks.NET.AnyCPU`, pinned to exactly 2026.165.3** (owner, 2026-12-11, after the Steam check). Locked restore pins its contents; every reference sets `ExcludeAssets="native"` so its bundled native files never ship; updates are reviewed by hand.
- **A ticket names no recipient while ranked runs on App ID 480.** Since Steamworks SDK 1.57 a ticket can name the system meant to check it. Naming the server's IP address was rejected, because local runs dial 127.0.0.1 while Steam sees the public address, so they'd need a dev override. Naming the game server's Steam ID was rejected too: an anonymous game server gets a new ID on every start, so the game would need a new message before `hello`, which means protocol version 3. What naming no one leaves open is recorded under Threats. It closes when ranked moves to its own App ID.

## Approaches
The choice was which library talks to Steam, on the game side and on the server.

| Option | Trade-offs | Verdict |
|---|---|---|
| **A. Steamworks.NET** | A thin wrapper that matches Valve's API call for call, so Valve's documentation applies directly. Covers the player's ticket and the game-server check. Its one-assembly .NET build is published as `Steamworks.NET.AnyCPU` (2026.165.3: Steamworks SDK 1.65, `net10.0`, Windows and Linux). The Steam check found that a contributor's fork publishes it (`Akarinnnnn/Steamworks.NET.AnyCPU`, NuGet owner `Fa_ge`); the project itself publishes no package. The foundation spec and ADR-0003 already name it. Costs: one maintainer outside the project, the classic `Steamworks.NET` package is stale, the package bundles Valve's native files (we exclude them and take Valve's own, see Constraints), and we run Steam's callback loop ourselves. | **Chosen.** |
| B. Facepunch.Steamworks | A friendlier, event-driven API (`SteamServer.Init`, `BeginAuthSession`, an auth-change event). Costs: it targets .NET Standard 2.0, it's built around one global Steam instance per process, its native package can lag Valve's SDK, and it changes ADR-0003. | Fallback if A fails its check. |
| C. Our own bindings to Valve's C API | About ten functions, no third-party wrapper. Costs: we own callback dispatch and struct layouts, where small mistakes fail silently, and that's plumbing to maintain. | Rejected. |

## How it fits together
```
shared/
└── ClientCore.Steam/          # new: Steamworks.NET on the game side (ISteamIdentity)
server/
└── PrecisionArena.Server/
    └── Identity/              # new: the Steam game-server verifier, the block list
tools/
├── RankedDevClient/           # new: the dev command-line client (my call on name and place)
└── dev_certificate.ps1        # new: the dev certificate script
```

**Boundaries:**
- `shared/ClientCore.Steam` follows `ClientCore.Channel`'s pattern. It's the only game-side project that references Steamworks.NET. `ClientCore`, `Protocol`, `Simulation` and the game don't reference it in this plan, and architecture tests check that, like the existing `GetReferencedAssemblies` tests. Plan 4 adds the game's reference.
- The server references Steamworks.NET from `PrecisionArena.Server` only. `PrecisionArena.Ranked` stays free of it.
- No test, in CI or locally, loads Steam's native files. Each side puts its handful of Steam calls behind a small seam (the builder shapes it), so the logic around Steam is unit-tested with a fake, and only the seam's real implementation is checked by hand.

### The game side: `ClientCore.Steam`
- An `ISteamIdentity` implementation that starts Steam on first use, never earlier. Starting Steam can fail for clear reasons (Steam not running, no native file, the wrong App ID), and each one is reported as a typed reason the dev client prints and the game will show in plan 4.
- It never calls `SteamAPI.RestartAppIfNecessary` (my call): on App ID 480 that would relaunch the process through Steam.
- **Tickets:** it asks Steam for a session ticket that names no recipient (see the decisions above). If Steam's "ticket ready" callback (`GetAuthSessionTicketResponse_t`) must arrive before the ticket is valid, `ISteamIdentity.GetTicket` becomes asynchronous; `ClientCore` may change for this. The first milestone settles it. The ticket is cancelled when the connection closes, as `RankedConnection` already does.
- **Callbacks:** Steam's callbacks are pumped so that both a console app and, in plan 4, the Godot game can drive them. Whether the project owns a pump thread or exposes a call for the host's loop is the builder's call.
- Its line coverage is exempt from the 80% rule for the seam's real implementation only (my call), since that code can't run without Steam.

### The dev client: `tools/RankedDevClient`
- A console app that references `ClientCore`, `ClientCore.Channel` and `ClientCore.Steam`. It's a dev tool: it is never part of a game export.
- **What it does:** start Steam, sign in to a given server with a given pin, play rounds with the network gate's bot (default one), print each step and exit non-zero on any failure. The steps printed: the Steam ID signed in as, the transport the round ran on, the official result, and any error code.
- **Options (my call):** the server address (default `wss://127.0.0.1:7443/ranked/v1`), the pin (default read from the dev certificate script's output), the number of rounds, and WSS only.
- The bot currently builds its own fake identity (`RankedBot` in `tests/Ranked.TestSupport`). The builder lets it take an `ISteamIdentity` and decides where the shared bot code lives, so the dev tool needn't depend on a test assembly if that can be avoided cheaply.
- `steam_appid.txt` with `480` is committed next to the project and copied to its output (my call: it's a public test ID, not a secret). The native `steam_api64.dll` is copied from the git-ignored native folder when it's there; without it, the build still succeeds and the client refuses to start Steam with a clear message.

### The server: the Steam verifier
- **Startup:**
  - It starts the Steam game server in authentication mode for App ID 480, logs on anonymously, and calls `SetAdvertiseServerActive(false)`, so it's never listed.
  - It must not open an inbound port beyond the WSS and channel ports. The first milestone confirms this (for example by Steam's shared-socket query port) and records the outbound traffic Steam needs, for plan 4's firewall notes.
  - If Steam's library can't start at all (a missing native file, say), the server exits with a clear message and a non-zero code (my call). There's no way to run the real server without Steam.
  - If it starts but can't log on, or Steam's servers drop the connection later, the server keeps running, keeps retrying, and refuses new sign-ins with `authFailed` in the meantime. Players already signed in carry on (my call); only Steam withdrawing a ticket (below) ends them.
- **Threading:** every Steam call runs on one thread, the one that pumps the game server's callbacks (my call: the simplest safe rule for a native API whose thread safety isn't documented per call).
- **Verifying a `hello`:** `BeginAuthSession(ticket, steamId)`; an immediate failure is `Rejected`. Then it waits for that Steam ID's `ValidateAuthTicketResponse`: OK is `Accepted`, anything else is `Rejected`, and no answer within the existing 10 s is `Unavailable`. The connection already turns each of these into `authFailed`.
- **Accounts without Spacewar:** the foundation spec lets any signed-in Steam account play, and owning the app means nothing on 480. So if Steam answers "no license" (`NoLicenseOrExpired`) for an account that has never run Spacewar, that answer counts as `Accepted` on App ID 480 (my call, following the foundation spec). This holds only if the Steam check confirms that this answer still means Steam checked the ticket and the Steam ID. If it doesn't, stop and bring it back. The exception is tied to App ID 480 in code, so it goes away with our own App ID.
- **Ending:** `EndAuthSession` when the connection closes. A verification that's cancelled or finishes after its connection closed must still end its Steam session. This fixes the leak plan 1 parked: today an `Accepted` that arrives after close leaves `_accepted` false, so `End` is skipped. `IIdentityVerifier`'s documentation says so.
- **Steam withdrawing a ticket:** a later `ValidateAuthTicketResponse` that isn't OK, for a player who is signed in, closes that connection with `authFailed` and aborts any round with `SteamInvalid` (the abort reason already exists). Examples: the ticket was cancelled, the player logged in elsewhere, or Steam lost them. `IIdentityVerifier` gains a way to report this; the builder shapes it. Reports for a connection that's already closing are ignored.
- **Blocked players:** after Steam accepts, the server checks a block list and refuses a blocked Steam ID with `blocked`. In this plan the list is a seam with an empty implementation (my call). Plan 3 backs it with the database and the `block`/`unblock` commands.

### One login per player
- A second sign-in for a Steam ID that's already signed in replaces the first: the old connection gets `replaced` and its round is aborted as `Replaced`. Replacement happens only after Steam accepts the new ticket.
- **A Steam constraint to design around:** Steam's `BeginAuthSession` refuses a second ticket for a Steam ID that already has an open auth session (`DuplicateRequest`). The first milestone checks Steam's actual behaviour. The builder then designs the replacement so that:
  - only a ticket Steam accepts for that player can replace their connection
  - a refused or bogus second ticket leaves the signed-in player playing
  - whatever can't be guaranteed goes into the threat table as a residual

### Limits and aborts still to build
From the foundation spec's limits table, with the numbers unchanged:

| Check | Rule | On failure |
|---|---|---|
| Connections | at most 64 open, at most 4 per IP address, counting connections that are still signing in | accept, send `busy`, close (my call: the game gets a reason instead of a failed upgrade) |
| Rounds | at most 32 running on the server | `startRound` answered with `busy` |
| Message rate | at most 40 messages a second per connection, counting delivered messages on either path, not copies | `rateLimited`, close, round aborted as `ProtocolViolation` (my call: the code says why; the spec's table said `protocolViolation`) |
| Shot rate | at most 20 of those are shots | as above |
| Shots per round | at most 1,500 (my call: about 20 a second over a 63 s round, as a backstop on replay size) | as above |
| Blocked | the block list, after Steam accepts | `blocked`, close |
| Steam withdraws a ticket | see above | `authFailed`, close, round aborted as `SteamInvalid` |

- How the rates are measured (a sliding window or a token bucket) is the builder's call. The gate profiles' honest bot, with the channel's resend bursts, must never trip them: the integration and gate runs keep the limits on.
- Tests and the network gate may raise the limits through options where they need more connections from one address. The defaults are the numbers above.

### Graceful shutdown
- Today, stopping the server closes every connection at once with `serverShutdown`. That changes to the foundation spec's rule:
  - no new connections or sign-ins, and `startRound` is refused (with `serverShutdown`, my call)
  - connections without a round are closed with `serverShutdown` right away (my call)
  - running rounds play out for up to 70 s; any still running then are aborted with `serverShutdown`
- The host's shutdown timeout is raised above 70 s, so .NET's default of 30 s doesn't cut the drain short. This works for Ctrl+C on Windows and SIGTERM on Linux.
- When a round ends on the channel during the drain, its connection closes once the game has acknowledged the round's end, or after 2 s. A lost datagram is resent meanwhile.
- What's left: a round that ended within about one round trip before the stop can still lose its result screen. The round is stored either way.

### The stats log
Once a minute the server logs the counts the foundation spec lists: connections, sign-in failures, rounds started, completed and aborted, late rejections, and RTT p50 and p95. A test checks that no log line holds a ticket, a key or a round key.

### Parked items this plan takes on
From plan 1:
- Prune the server's map of pings in flight. A client that answers only some pings grows it today. Entries older than about 10 s can go, because the 3 s pong rule closes an honest client well before then.
- Clamp the `rttMs` the server reports to the protocol's limit of 60,000.
- `Outbox.TryPost` refuses everything after its first overflow, so a stream closed after an overflow stays a strict prefix of what was posted.
- `CloseReason` gains an explicit `replaced` → `RankedAbortReason.Replaced` arm.
- A test for the overflow-close path: a fake WebSocket whose `SendAsync` never completes.
- On Windows, the server process opts out of timer-resolution throttling (`SetProcessInformation` with `PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION`).

From the channel work:
- **A per-source limit on unauthenticated datagrams** before a session exists: handshakes and hellos, at most about 10 a second per IP address (my call on the number; the builder tunes it against the honest handshake's resends). Excess datagrams are dropped without a reply. This bounds what one source can cost the listener thread.
- The listener's receive loop backs off when it keeps hitting socket errors other than a reset, instead of spinning.
- **Hostile channel tests:** oversized datagrams, handshake spam from many ports, the 64-session cap and the 4-per-address cap.
- **Two residuals stay, and the threat tables say so:**
  - A captured hello from an earlier session, replayed from the same address and port, still passes the cookie check (BouncyCastle's cookies never rotate). It needs a capture plus port reuse, and the worst it does is end that one session.
  - One host spoofing a player's address can starve that player's channel until the round is lost. Per-source limits bound the server's cost but can't tell the spoofer from the player.
- Three other limits of the per-source limit cost a player only the channel, not the round: one host spoofing many source addresses keeps new addresses off the channel, players behind one public address share the limit, and IPv6 is counted per full address. The player carries on over WSS.

## Threats (changes to the foundation spec's table)
| Threat | Control | What's left |
|---|---|---|
| Playing as someone else | Steam's game-server API checks the session ticket; the Steam ID comes from the connection only; one login per player, and only a ticket Steam accepts replaces it; a corrupted ticket naming a signed-in player is refused and doesn't end their Steam session (checked) | a stolen Steam account; **on App ID 480 only**, a ticket the player handed to another developer's 480 game server can be forwarded to ours, because tickets name no recipient (closes with our own App ID); a ticket whose game was killed stayed valid for at least 12 minutes in the Steam check, so a forwarded ticket works at least that long; another account's genuine ticket under a signed-in player's ID was refused when that player had no open session, but it wasn't checked with one open |
| Steam can't be reached | fail closed: nobody new signs in; players already in carry on | none |
| A player Steam has withdrawn | the connection closes and the round is aborted as `SteamInvalid` | a killed game is never reported by Steam (nothing in 10 min 44 s), so only the server's own close ends it; a cancelled ticket is reported in about 1.2 s and a normal exit in 3.3 to 3.6 s, but one normal exit wasn't reported in 10 min; a player who signs in a second time with their own stale ticket can end their first Steam session, so the second sign-in is refused and the first connection plays on, but a later withdrawal never reaches it (from reading the code and a unit test, not checked against Steam) |
| Flooding connections or messages | the connection caps, rate limits and per-round shot cap; the per-source limit on unauthenticated datagrams | a determined distributed attack (out of scope); the caps count a connection only once its WebSocket request arrives, so a host that opens TLS connections and sends nothing isn't counted, and plan 4 adds a per-address cap ahead of TLS before the server gets a public address |
| UDP floods | as the channel spec, plus the per-source limit | a distributed attack; **one host spoofing a player's address**, which can starve that player's channel until the round is lost; also three cases where the player carries on over WSS: one host spoofing about 1,024 source addresses a second keeps new addresses off the channel, players behind one public address share the 10 unverified datagrams a second, and IPv6 is counted per full address, so it needs another look before the server listens on IPv6 |
| Replayed datagrams | DTLS replay protection; duplicate sequences dropped | **a hello captured from an earlier session**, replayed from the same address and port, still passes the cookie check and can end that one session |

## Testing and gates
- **The first milestone is a stop point: the Steam check.** Before anything is built on Steamworks.NET, a spike settles:
  1. who publishes `Steamworks.NET.AnyCPU`, and which version to pin (found: a contributor's fork; the owner accepted it, see Decisions)
  2. where the native files come from (see Constraints), with the owner's go-ahead for any download or install
  3. a .NET 10 console app on Windows gets a ticket through the owner's running Steam, and a game server on the same PC accepts it
  4. the same game-server check under Linux, in the owner's WSL Ubuntu (this needs SteamCMD's app 1007 there, so ask first)
  5. whether a ticket must wait for Steam's "ticket ready" callback, and that the game server accepts a ticket that names no recipient
  6. how `BeginAuthSession` treats a second ticket for a signed-in Steam ID
  7. that the game server opens no inbound port of its own, and what outbound access it needs
  8. roughly how long Steam takes to report a withdrawn ticket (cancelled, or the Steam client quit), for the manual check below
  9. what Steam answers for an account that has never run Spacewar, and whether a "no license" answer still means the ticket and Steam ID were checked. The owner's own account has never run Spacewar (owner, 2026-12-11), so item 9 is checked on the very first run that starts Steam as App ID 480, before anything else does.

  If any of 1, 3, 4, the no-recipient part of 5, or 9 fails, stop and bring the findings back. Facepunch.Steamworks is the fallback, and switching needs the owner's say.
- **Unit tests:** the verifier's logic against a fake of the Steam seam: accepted, "no license" on 480 accepted, rejected, the timeout, a cancelled verification ending its session, an accept after close ending its session, a later withdrawal, and Steam disconnected. Also the game-side identity's start-up failures and ticket handling against a fake, the rate and shot counters, the connection counters, and the block-list check.
- **Integration (`Ranked.IntegrationTests`, fake Steam):** the cases the foundation spec lists that don't exist yet:
  - a second login replacing the first, including a refused second ticket leaving the first playing
  - a full server (64 connections, and 4 from one address)
  - 32 rounds and a 33rd refused with `busy`
  - message and shot floods closed with `rateLimited`
  - a blocked player
  - a ticket withdrawn mid-round
  - the 70 s drain: a round finishing during it, and one cut off at the end (the drain time comes from options, so the test needn't wait 70 s)

  Plus the hostile channel tests above. The full-round, gate and replay tests keep passing with every limit on.
- **The network gate** (`tools/network_gate.ps1`): re-run profile B over the channel after the limits land, to show they cost honest play nothing. The result goes in `docs/ranked-network-gate.md`.
- **Manual checks:** this plan starts `docs/phase_2_test_checklist.md` with its own rows; plan 4 adds the rest.

  | Row | Check | Expected |
  |---|---|---|
  | S1 | The real server on the owner's PC, the dev client with Steam running | Signs in as the owner's Steam ID, plays a round on the channel, gets an official result |
  | S2 | The dev client with Steam not running | A clear "Steam isn't running" message; the server sees no connection |
  | S3 | The server unable to reach Steam (for example with its outbound traffic blocked) | Sign-in refused with `authFailed`; nobody gets in |
  | S4 | A second dev client with the same account during a round | The first is told `replaced`, its round is aborted, and the second plays |
  | S5 | Quit Steam on the client during a round | The server aborts the round as `SteamInvalid` within the time the spike measured |
  | S6 | The server under WSL Ubuntu, the dev client on Windows | As S1 |
  | S7 | The dev client with a wrong pin | Refused before sign-in, with a pin-mismatch message |
  | S8 | The owner's account on its first Spacewar run (done during the Steam check) | Steam checks the ticket, and the account signs in as S1 |
- **Coverage:** the 80% line rule in `tools/test.ps1` extends to the new projects, except the Steam seams' real implementations (above) and the dev client's console entry point.

## Suggested milestones (the builder may reorder after the first)
1. **The Steam check** (stop point, above).
2. **The server verifier:** Steam start-up, verification, ending sessions, withdrawal, the block-list seam, and the dev certificate script.
3. **`ClientCore.Steam` and the dev client**, then manual rows S1–S3 and S7.
4. **Limits:** connection caps, `replaced` (then S4), the round cap, the rates, the per-round shot cap.
5. **Shutdown and housekeeping:** the 70 s drain, the stats log, and the parked plan 1 items.
6. **Channel hardening:** the per-source limit, the receive-loop backoff and the hostile channel tests, then the gate re-run.
7. **Linux and docs:** S5, S6 and S8, then the docs below.

## The dev certificate script
`tools/dev_certificate.ps1` makes an ECDSA P-256 self-signed certificate, valid for a year (my call), in the git-ignored `artifacts/dev-certificate/`. It writes the PFX and a `pin.txt` with the pin in the format `CertificatePin` expects. It also prints how to point the server at the PFX (`Ranked__CertificatePath`). Running it again replaces both files. Writing the pin into the game's `ranked_server.json` waits for plan 4.

## Left to the builder
- The shapes of the Steam seams, the withdrawal report on `IIdentityVerifier`, and the block-list interface.
- The callback pump on each side (rate, thread, and how the game's loop drives it in plan 4).
- How rates are measured, and the exact per-source number, within the rules above.
- How replacement works around `DuplicateRequest`, within the rules above.
- The dev client's argument names and output format, and where the shared bot code lives.
- Where the git-ignored native folder lives and how builds find it (an environment variable, like `PRECISION_ARENA_GODOT`, would match the project's habit).
- Log field names for the stats line.

## Docs this work updates
- **ADR-0003:** the Steamworks.NET package actually pinned (and why), the native files' source, and the Steam check's findings.
- **`docs/toolchain-manifest.md`:** Steamworks.NET's package and version, the Steamworks SDK version, the native files' source and SHA-256, and SteamCMD if it was installed.
- **The foundation spec:**
  - its threat table, brought in line with the Threats section above (the App ID 480 residual, the replacement residual if any, and the two channel residuals)
  - the limits table: `rateLimited` for rate breaches
  - the small fixes parked for it: the status line still says "draft", and "Encryption is standard TLS" should add "on WSS"
- **The channel spec's threat table:** the same two residuals.
- **`GLOSSARY.md`:** **Block list**, if the builder keeps that name.
- **`docs/phase_2_test_checklist.md`:** new, with rows S1–S8.
- **`docs/ranked-network-gate.md`:** the profile B re-run with the limits on.
