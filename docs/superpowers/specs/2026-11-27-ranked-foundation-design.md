# Ranked Foundation (Phase 2): Design
2026-11-27 · PrecisionArena · Workstream P2 · Status: approved

This design builds on the roadmap (`Precision_Arena_Development_Plan_v0.1.md` §3, §5 and §9) and on the Phase 1 specs:
- core: `2026-11-16-phase1-core-spec.md`
- client: `2026-11-17-phase1-client-spec.md`
- export and acceptance: `2026-11-19-phase1-export-acceptance-spec.md`
- gameplay refinements, which defines Chaos: `2026-11-23-gameplay-refinements-design.md`

Where this design differs from the roadmap, it wins for P2. It changes one roadmap default. §5.1 says to start with a headless Godot server, but this design uses a plain .NET server: WSS for sign-in and the lobby, and a UDP round channel (DTLS) for rounds (see Approaches). ADR-0003 records the change.

The ranked storage spec (`2026-12-23-ranked-storage-design.md`, "the storage spec") settles storage, the board and the admin commands. Where the two differ, the storage spec wins.

Items marked **(my call)** were decided while writing this up, not by the owner. Everything else was decided in the design conversation. "The game" means the Godot client.

## Why
- Phase 1 only has Local Practice. The player's own machine decides every score, so a score means nothing to anyone else. The owner wants scores that can be compared between players: a server decides them and a leaderboard shows them.
- P2 is the foundation. It sets the trust boundaries, the timing model and the storage that the later workstreams build on: protection (P3), client anti-cheat (P4) and detection (P5). The roadmap says to start P2 once the pure simulation exists, and it does.
- No release is planned. Success is the owner and a few invited testers playing ranked rounds end to end on a server the owner runs.

## Goals
1. A player signed in to Steam opens Ranked, plays a Chaos round against the server and gets an official result and a rank.
2. The server decides every shot, the round clock and the score. Nothing the game claims becomes part of an official result. Only shots, judged by the server, can.
3. Honest players get fair timing whatever their ping, up to a cap. The time between a hit and the next target appearing on their screen isn't counted.
4. Seeds and future targets never leave the server, and no player can predict where later targets will spawn.
5. The connection is encrypted, and the game checks the server's certificate.
6. Official results are written once. A leaderboard shows the top 100, the player's own rank and their Steam friends' entries.
7. Every round is stored with its replay, completed or aborted. An audit command reproduces every completed round exactly.
8. The server runs on the owner's Windows PC and on a small Linux cloud server.
9. Local Practice behaves exactly as before: offline, and Steam isn't needed.

## Non-goals
- Other ranked modes, custom rules in ranked, seasons, or more than one live board.
- Players watching or downloading replays (maybe later).
- Enforcing protection or anti-cheat (P3 and P4), and uploading input evidence. Input samples stay local, as the glossary requires.
- Matchmaking, multiplayer, spectating and chat.
- Our own accounts or sign-up, and any login other than Steam.
- A public release, our own Steam App ID, a store page, Steam leaderboards, achievements or the overlay.
- Reconnecting to a round that's already running. A disconnect aborts the round.
- A website, an HTTP leaderboard API or a web admin page.
- More than one server, regions, or a database server.
- Players deleting their own data. The owner can delete a player's data with an admin command when asked.

## Anti-goals
Any of these would make the work a failure even if ranked technically works:
- A modified game can raise a ranked result by claiming a score, a hit or a time.
- Ranked breaks or slows Local Practice, or practice comes to need Steam or a network.
- The owner's home network is exposed to testers.
- Secrets end up in the repo or the game: certificate private keys, round keys or Steam's native files.
- Homemade cryptography or a homemade login.
- When Steam can't be reached, the server lets people in anyway. It must fail closed: no Steam check, no ranked.

## Constraints
- The toolchain is pinned: .NET SDK 10.0.403 (`global.json`) and Godot 4.7.2 .NET for the game. The game is Windows-only.
- Shared code stays engine-free. P2 may add to `shared/Simulation`, `shared/Protocol` and `shared/ClientCore`. It must not change practice behaviour or existing DTO shapes, and every golden fixture must keep passing.
- Ranked uses the `chaos_click_v1` values unchanged: 120 ticks/s, 7200 ticks, radius 32 and Chaos motion.
- Steam runs on the test App ID 480 (Spacewar). There's no App ID of our own.
- Money: a server of about $5–10 a month once testers come. Until then, the owner's own PC.
- Nothing is installed or rented without asking first. That includes a cloud server, SteamCMD and a network emulator.
- No binaries, keys or engine source are committed.
- Commits are small, in Conventional Commits form.

## Decisions made in the design conversation
- **Who can play:** anyone who signs in with Steam. Ranked is Chaos only, with the standard preset.
- **Login:** an existing account, not our own sign-up ("difficult to maintain good security by building our own sign up"). Steam was chosen, on test App ID 480 for now.
- **Fairness (option 3):** the clock stops between hit confirmation and the next target reaching the screen. That stop is capped by the ping the server measures, and recorded. Shots are judged against where the target was on the player's screen, within a limit.
- **Leaderboard:**
  - There's one board for ranked Chaos v1, with no seasons. A rules change starts a new board.
  - A player's entry is their best completed round. Attempts are unlimited apart from a limit on how fast rounds start, and every round is stored unless its save fails.
  - The game shows the top 100, the player's own rank and their Steam friends' entries.
  - An aborted round gets no score but is still recorded.
  - Replays stay on the server for audits. Players can't view them in P2.
- **Hosting:** develop and test on the owner's PC, with a server that also runs on Linux. Move it to a small Linux cloud server when testers are invited, so the home network never faces them.
- **Build approach:** A, a plain .NET server using WSS for sign-in and the lobby and a UDP round channel (DTLS) for rounds (below).

## Approaches
**A. A plain .NET server: secure WebSocket (WSS) for sign-in and the lobby, a UDP round channel (DTLS) for rounds. Chosen.**
- The server is an ordinary .NET program that runs the same `shared/Simulation` code as the game.
- Encryption is standard TLS on WSS. The round channel uses DTLS.
- Ranked becomes another `ISessionClient` in `shared/ClientCore`, so tests run the real client against the real server inside `dotnet test`.
- The Linux build is a single `dotnet publish`.
- **Downside:** WSS runs over TCP, so one lost packet holds up the messages behind it for about a round trip. The roadmap (§5.1) allows WSS only if the network gate shows the cost is acceptable.
- **The gate result (2026-12-04):** rounds over WSS failed profiles B and C on round time lost (B 1.114 s against 0.5 s, C 3.625 s against 1 s). See `docs/ranked-network-gate.md`.
- **The round channel:** approach A's server stays. Sign-in and the lobby stay on WSS, and a ranked round's messages move to a UDP channel encrypted with DTLS 1.2 (BouncyCastle.Cryptography), repeated until acknowledged, with WSS as the fallback. The channel passes all three profiles. The round channel spec, `2026-11-29-ranked-round-channel-design.md`, has the design, and where it differs from this spec it wins. ADR-0003 records the decision.

**B. A headless Godot server over encrypted ENet (DTLS). The roadmap's default.**
- It uses UDP, so a lost packet holds nothing else up.
- **Downsides:**
  - Godot's DTLS mode is little used, and the roadmap itself wants a working spike before ranked.
  - Any peer can call any RPC that's open to clients, so every handler must check who's calling.
  - Tests need two Godot instances running.
  - A Linux server means another Godot export, and those report success even when their build step fails (seen in the R1 spikes).
- B is no longer needed: the round channel passed the gate.

**Ruled out:**
- Our own encryption over UDP, for the same reason as our own sign-up.
- A Godot server over WebSocket, which carries Godot's overhead and TCP's downside.
- QUIC, because .NET doesn't expose the unreliable datagrams that would help here. (The round channel spec rules it out again for other reasons.)

## How it fits together

```mermaid
sequenceDiagram
    participant G as Game (RankedSessionClient)
    participant S as Ranked server
    participant V as Steam
    G->>S: TLS + WebSocket (certificate pin checked)
    G->>S: hello {protocol, build, protection status, steamId, ticket}
    S->>V: BeginAuthSession(ticket, steamId)
    V-->>S: ValidateAuthTicketResponse OK
    S-->>G: welcome {board, timing rules, your best and rank}
    S-->>G: channelOffer {port, token} (WSS)
    G->>S: UDP: DTLS 1.2 handshake (cookie, then the pinned key checked)
    G->>S: bind {token} (channel)
    S-->>G: bound (channel)
    G->>S: startRound
    S-->>G: roundStarting {roundId, countdown 3 s}
    S-->>G: targetSpawned {target 1, state}
    S-->>G: targetChanged {target 1, at tick t, state} (each direction change)
    G->>S: shot {target 1, target tick, x, y, sequence}
    S-->>G: shotDecided {hit}, then targetSpawned {target 2}
    S-->>G: roundEnded {official result, rank}
```

From `channelOffer` on, the round messages travel on the channel once it is bound (every message from `startRound` down to `roundEnded`, plus `ping` and `pong`), and on WSS if the channel can't be bound. Sign-in and the leaderboard always use WSS. The round channel spec has the binding rules and which messages go where.

## The ranked round

### Round time and wall time
In practice, round time and wall time are the same 60 seconds. In ranked they differ. Round time counts only while a target is on the player's screen.

After a hit, the game needs about one round trip to learn where the next target is, and that wait isn't counted. Every ranked round has 7200 ticks of round time, but its wall time is 60 s plus roughly one ping per hit.

Scoring runs through the existing `RoundSimulation`, unchanged, in round ticks. Each hit scores 100, the next target spawns on the tick after a hit, a tick takes only one shot, sequences must increase, and shots count only inside the playable rectangle.

The start is timed by the server. It sends `roundStarting` and spawns the first target 3 s later. The game shows the countdown from the moment `roundStarting` arrives.

### Target clocks
Each target has its own clock, counted in ticks. It reads 0 when the target reaches the player's screen.

- **Server:** target k spawns at server wall tick S_k. At wall tick w, its server clock reads w − S_k. The server keeps wall time with a monotonic clock.
- **Game:** when the spawn message arrives, the game waits the render margin M, then shows the target and starts its clock at 0. The clock advances at 120 ticks/s by the local monotonic clock. The game therefore shows each target about one-way latency + M behind the server, with no clock synchronisation needed.
- **Round ticks:** target k occupies round ticks B_k + its clock. B_1 = 0. After a hit at clock h on target k, B_(k+1) = B_k + h + 1, the existing tick-after-a-hit rule.

### Shots
A shot names its target and the target clock of the frame the player fired on: target id, target tick t, x, y and sequence. The game turns the input callback timestamp into a tick the same way practice does. The server then works through these checks in order:

1. The round id must be the connection's active round, and the sequence must be greater than the last one.
2. The target id must be the server's active target. A shot at a target that was already hit, or doesn't exist yet, is rejected as stale.
3. t must not be before the target's start tick (see "Older shots" below), or the shot is rejected as not shown. The shot's **age** is the target's server clock when the shot arrived, minus t. An age below 1 is rejected as future, and an age above MaxAge (60 ticks, 0.5 s) is rejected as late. A shot whose round tick B_k + t is 7200 or later is rejected as after the end.
4. Otherwise the shot goes to `RoundSimulation` at round tick B_k + t. The simulation decides hit or miss against the server's own copy of the target at that tick.

Shots rejected in steps 1–3 never reach the simulation, so they don't appear in the round's `ReplayRecord`. The ranked envelope records them with their reasons (see Replay and audit).

The target id only says which clock t is measured on. It never proves a hit, because the hit test is the server's (roadmap §5.3). Arrival is timestamped when the message comes off the socket, not when the server gets round to processing it.

### Compensation window W
W = min(RTT_est + M + J, Cap), in ticks:
- RTT_est is the round trip the server measures.
- M is the game's render margin.
- J is a jitter tolerance.

An honest shot's age is about one round trip plus M, so it fits inside W.

**Older shots (my call, added while planning).** An earlier draft rejected every shot older than W. That would have locked out every player whose round trip is above about 115 ms, because all of their shots would be older than the Cap. Instead, W limits how much time a hit can win, not which shots count:
- A shot older than W but not older than MaxAge is still judged at its own tick t.
- If it hits, the excess, age − W, is charged to the round clock. The next target's clock starts at that **start tick** instead of 0, so the target appears that many ticks into its life and those ticks count as round time.
- A miss is never charged, because a late miss gains nothing.

So a player above the Cap loses about (their round trip + M − Cap) per hit, as intended. The cheater bound is unchanged: backdating a hit past W costs exactly as much round time as it wins.

**Timing rules v1 (my call):**

| Value | Proposed | Notes |
|---|---|---|
| M, render margin | 2 ticks (17 ms) | how far behind the spawn message the game shows a target |
| J, jitter tolerance | 2 ticks | |
| Cap | 18 ticks (150 ms) | full fairness for round trips up to about 115 ms |
| MaxAge | 60 ticks (500 ms) | older shots are rejected as late |
| RTT_est | largest of the last 8 ping samples | the server pings 4 times a second, so the estimate rises at once and falls within 2 s |

These values are versioned together as the timing rules, recorded in every round and part of the board's key.

The game answers pings from its network task, not its frame loop, so frame time never inflates the measured round trip.

### The uncounted gap
After a hit on target k, the server spawns target k+1 at the wall tick A when it processes the hit. On the player's screen, the wall time from the hit to target k+1 appearing is about the age of the hit shot, and W bounds that age.

Round time skips the gap, because B_(k+1) continues from the hit tick. Any part of the gap beyond W is charged back through the next target's start tick (above). The credit per hit is therefore at most W: the clock stops between hit confirmation and the next target reaching the screen, capped by measured ping.

```
wall time ─────────────────────────────────────────────────────────────►
server  : ...target k moving......│A: hit processed, target k+1 spawns ....
player  : ...target k... HIT at h │ (no target, clock holds) │ target k+1 appears
round t : ───── counts ─────────► │ ─────── not counted ──── │ ───── counts ────►
                                    gap ≈ age of the hit shot ≤ W
```

**What a cheater can gain.** An honest game gains nothing by having lag or by faking it.

A modified game that also delays its own replies, so it looks slower than it is, can stretch W up to the Cap. It can then aim at what it already sees and claim it fired earlier. With a 150 ms cap and a real 30 ms ping, that's roughly 100 ms per target.

Three things contain this:
- The Cap bounds the gain.
- Every shot records its age and the W used, so audits can see it.
- Spotting modified games belongs to P4 and P5.

The owner can lower the Cap: the gain shrinks, and players above it lose a little time per target.

### Round end
Round time reaches 7200 when the active target's clock reads 7200 − B_k.
1. The server waits min(RTT_est + M + J, MaxAge) longer for shots still in flight. That's W without the Cap, so a player above the Cap doesn't lose their last shots.
2. It advances the simulation to 7200, which completes the round.
3. It stores the round, then sends `roundEnded` with `newBest` and `rank`. If the save fails, it sends `internalError` instead and closes the connection.

Meanwhile the game shows "Waiting for the official result".

If a late-arriving hit moves the end (B_(k+1) < 7200), the round simply goes on. A `targetSpawned` after the game's local end means the round continues, and the game follows it.

### What the game is told about targets
The game is never told the seed, the round key or a future spawn.
- **At spawn:** the target id, B_k, its start tick (0 unless a charge applies) and the Chaos state at that start tick (position, velocity and desired velocity, as Q8 integers).
- **At each direction change or snap:** the target tick it happens on and the new state.
- **In between:** Chaos motion is deterministic. It steers toward the desired velocity and bounces off the walls, with no random draws, so the game steps it locally with the shared `ChaosMotion` code. The game never needs the change timer. Today that works by constructing `ChaosMotion` from a state whose timer can't reach zero; the builder may add a clearer API to Simulation.
- **What it reveals:** the game learns each change about M before showing it. The desired velocity also shows where the target is steering until the next change, at most 60 ticks. The roadmap accepts that current trajectory data reveals near-future motion (§5.2).

Messages arrive in order. If one is held up by packet loss, the game keeps stepping the motion it knows, which stays exact unless the delayed message was a change. When a late change arrives, the game jumps to the correct state. The network gate measures how often that costs a player a hit.

### Hit feedback
- When the game's own copy says hit (same integer state, same geometry), it shows the hit at once, hides the target and waits for the next spawn. Clicks while no target is shown aren't sent (my call).
- The server's decision is final:
  - If it says miss, the game shows the target again at its current clock.
  - If it says hit and the game thought miss, the game drops the target and waits for the next spawn.
- Only numbers from the server go on the result screen.

### Targets come from a keyed generator (my call)
Practice targets come from SplitMix64, which the code labels "Not for security use". Someone who sees a few spawn positions could work out the seed and predict every later spawn. Ranked targets are generated differently:
- For each round, the server draws a 256-bit round key from the operating system's cryptographic generator.
- Target k's spawn position and motion seed come from HMAC-SHA256(round key, k). The builder fixes the byte layout and the bounded-draw method, and pins test vectors.
- Each target then moves with the existing `ChaosMotion` and its motion seed, so ranked motion behaves exactly like practice Chaos.
- **Residual risk:** within one target, the revealed steering values come from SplitMix64 seeded by that target's motion seed. Recovering that seed from them during a target's life, usually under a second, isn't practical. This is recorded as an accepted risk.
- The generator and every round key exist only in server assemblies.

## Connection and login
1. **Connection:** TLS 1.2 or later (1.3 preferred) to `wss://<host>:<port>/ranked/v1`. The game checks the server certificate against a pinned SHA-256 of its public key, taken from its ranked server config, and refuses to connect if it differs.
   - **(my call)** A pinned self-signed certificate needs no domain and no certificate authority. When there's a public release, it switches to a CA-issued certificate.
2. **Hello:** within 5 s, the game sends `hello`: protocol version, build id, protection status, Steam ID and session ticket.
3. **Checks:**
   - The protocol version must match the server's.
   - The server calls `BeginAuthSession(ticket, steamId)` on the Steam game-server API and waits up to 10 s for a `ValidateAuthTicketResponse` of OK.
   - Blocked players are refused.
4. **Welcome:** the server sends `welcome`. From then on, the connection is that Steam ID. No later message names the player.
5. **Close:** when the connection closes, the server calls `EndAuthSession` and the game cancels its ticket.

### Steam (my calls)
- **Library:** Steamworks.NET on both ends. It's a thin C# wrapper over Valve's API, including the game-server API. At plan time the builder confirms that the pinned version works with .NET 10 and with the game-server API on Windows and Linux, and records the choice in ADR-0003.
- **The game:** it starts Steam only when the player first opens Ranked, so practice never depends on Steam.
  - Dev and tester builds ship `steam_appid.txt` (480) and `steam_api64.dll` next to the executable, and the export allowlist and inventory gain both.
  - Any signed-in Steam account may play, including limited accounts. Owning the app means nothing on 480.
- **The server:**
  - It starts the Steam game server in authentication mode, logs on anonymously and is never advertised in Steam's server list (`SetAdvertiseServerActive(false)`), so its address isn't published.
  - Its native Steam files come from SteamCMD's "Steamworks SDK Redist" (app 1007) on that machine and are never committed.
- **Not in P2:** Steam's web check (`ISteamUserAuth/AuthenticateUserTicket`) needs a publisher key for our own App ID.
- **Fail closed:** if Steam can't be reached, nobody signs in. A later report from Steam that a session ticket is no longer valid aborts that player's round.

## Messages
- Messages are JSON text frames, one per frame, with a `type` discriminator. On the round channel the same JSON travels inside the channel's datagrams (see the round channel spec, "Delivery").
- They're serialized with source-generated `System.Text.Json`, and unknown members are rejected.
- A frame is at most 4 KB, and nesting at most 4 levels deep.
- The DTOs live in `shared/Protocol` as new files, each with a `PayloadLimits` validator in the style of the existing ones.
- Positions and velocities are integers.

| Direction | Type | Fields | When |
|---|---|---|---|
| game → server | `hello` | protocolVersion, buildId, protectionStatus, steamId, ticket (hex, ≤ 1024 bytes) | first message, once |
| game → server | `startRound` | none | from the lobby |
| game → server | `shot` | roundId, sequence, targetId, targetTick, x, y | during a round |
| game → server | `stopRound` | roundId, reason (restart, menu, focusLoss, displayChange) | ends the round as aborted |
| game → server | `pong` | pingId | answer to each `ping` |
| game → server | `leaderboard` | requestId, kind (top or friends), offset (0, 25, 50 or 75), friendIds (≤ 25) | lobby only, on WSS |
| server → game | `welcome` | steamId, serverVersion, boardId, timing rules, best (score, misses, rank) or none | after the Steam check |
| server → game | `roundStarting` | roundId, countdownMs (3000), rulesHash | after `startRound` |
| server → game | `targetSpawned` | roundId, targetId, roundTick (B_k), startTick, state | at each spawn |
| server → game | `targetChanged` | roundId, targetId, targetTick, state | at each direction change or snap |
| server → game | `shotDecided` | roundId, sequence, status (hit, miss, rejected), reason, targetId, hits, misses | for every shot |
| server → game | `roundEnded` | roundId, terminal (completed or aborted), abortReason, score, hits, misses, accuracy, acquisition stats, newBest, rank | once per round |
| server → game | `ping` | pingId, rttMs (the server's current estimate, so the game can show the ping) | 4 times a second |
| server → game | `leaderboardPage` | requestId, entries (≤ 25: rank, steamId, score, misses, achievedUtcMs), yourEntry, refused (none, busy, rateLimited or unavailable) | answer to `leaderboard` |
| server → game | `error` | code, message | before closing, or for refused requests |
| server → game | `channelOffer` | port, token (64 lowercase hex) | WSS, right after `welcome` |
| game → server | `bind` | token | the channel, first message |
| server → game | `bound` | none | the channel |

The protocol version goes from 1 to 2, because a game must understand `channelOffer`, and then to 3, because a version 2 server would close the connection on `leaderboard`. The round channel spec says which messages travel on WSS and which on the channel.

Error codes form a fixed list: `authFailed`, `versionMismatch`, `blocked`, `busy`, `replaced`, `protocolViolation`, `rateLimited`, `serverShutdown`, `internalError`. A refused `leaderboard` is answered in `leaderboardPage`'s `refused`, never with `error`.

The game never sends a score, hit flag or elapsed time, and no message has a field for one.

The game still raises `SessionResultDto` through `ISessionClient.Completed`. Its `Origin` validator is extended to allow `Ranked` alongside `LocalPractice`, and only values from the server's `roundEnded` fill a ranked result.

## Validation and limits (my calls for the numbers)
| Check | Rule | On failure |
|---|---|---|
| Handshake | `hello` within 5 s; Steam answer within 10 s | close |
| Connections | at most 64 open; at most 4 per IP address; both count connections still signing in | `busy`, close |
| One per player | a new login replaces the old connection | old round aborted (`replaced`) |
| Rounds | one active round per connection; at most 32 at once on the server | `busy` |
| Round starts | per Steam ID: 10 quick starts, then one every 3 s | `busy`, no round |
| Free disk | at least 1 GB free on the database's disk (`MinFreeDiskMb`) | `startRound` gets `busy` |
| Leaderboard | lobby only and WSS only; one request at a time; at most 15 a second | refused `busy` or `rateLimited`, the connection stays; on the channel, `protocolViolation` |
| Rate | at most 40 messages/s per connection, of which at most 20 are shots | `rateLimited`, close, round aborted |
| Shots per round | at most 1,500 | `rateLimited`, close, round aborted |
| Size | frame ≤ 4 KB; ticket ≤ 1024 bytes; at most 25 friend IDs a request | `protocolViolation`, close |
| Liveness | a `pong` at least every 3 s | connection lost, round aborted |
| Shape | every field range-checked; unknown `type` or member, null where not allowed | `protocolViolation`, close, round aborted |
| Shots | the order in "Shots" above, then `RoundSimulation`'s own rules | decision `rejected` with a reason; score and accuracy unchanged |

| Channel offer | `channelOffer` token: 32 random bytes, single use, valid 10 s, tied to its WSS connection | wrong, expired or reused: drop the DTLS session |
| Channel handshake | DTLS handshake within 5 s; the first message must be `bind`; the session switches to the channel within 10 s of the offer | drop the session |
| Channel sessions | at most 64, and 4 per IP address | refuse |
| Channel, before the cookie exchange | at most 10 datagrams a second per IP address; at most 1,024 addresses tracked at once | dropped, no reply |
| Channel datagrams | one DTLS record each; at most 1,200 bytes; a message at most 1,100 bytes; at most 250 a second from a bound peer | `protocolViolation`, connection lost, round aborted |
| Channel delivery | more than 64 unacknowledged messages, or a malformed datagram | connection lost, round aborted |
| Transport | a round message on the path not in use; `bind` during a round | `protocolViolation` or drop the session |
| Liveness (WSS) | WebSocket keep-alive pings every 5 s; closes after 15 s without an answer | connection lost |

The game should never send a malformed message, so the server closes the connection rather than skipping one (my call). Every rejection is recorded with its reason. The message-rate limits count delivered messages, not copies.

## Aborts
A round is aborted when any of these happens:
- the game sends `stopRound` (restart, menu, focus loss or display change)
- the connection drops or stops answering pings
- the player logs in somewhere else (`replaced`)
- the game breaks a protocol rule or a rate limit
- the server shuts down
- Steam reports that the player's session is no longer valid

An aborted round has no score but is stored with its replay, including one aborted during the countdown. If that save fails, it is only logged.

On shutdown, the server takes no new rounds and lets running rounds finish, for up to 70 s, before it exits. Rounds still running then are aborted with `serverShutdown`.

## Results, board and storage
**Official result:** the server's `RoundSimulation` result, plus what only the server knows: the timing record and the round key.

**Board (my calls):**
- There's one board, keyed by the `chaos_click_v1` rules hash, the ranked generator version and the timing rules version. Changing any of them starts a new board. Old boards stay stored but aren't shown.
- A player's entry is their best completed round that hasn't been invalidated: highest score, then fewest misses, with the round stored first winning a full tie. This is the same order as a personal best.
- A player's rank is 1 + the number of players whose entry beats theirs. Blocked players and invalidated rounds don't appear.
- There are three queries:
  - the top 100, read in pages of 25
  - the player's own entry and rank
  - friends: the game sends friend Steam IDs from its own Steam client, at most 25 a request (up to ten requests for 250 friends), and the server returns the entries those players have
- The server stores no names. The game shows Steam persona names from its Steam client, so the server holds less personal data and never trusts a name sent by the game (my call).

**Storage (my calls):**
- Everything lives in one SQLite file (`Microsoft.Data.Sqlite`, WAL mode).
- The tables are `players` (Steam ID, first seen, blocked flag and reason), `rounds` (one row per round: status, result fields, claims, replay hash, invalidated flag and reason), `replays` and `boards`. The builder finalises columns and indexes.
- A round's row and replay are written in one transaction when the round ends. They are never rewritten. The only later changes are the invalidated flag and reason, which the owner sets and can undo, and `forget`, which deletes a player's rounds.
- The database stores no IP addresses. Logs may contain them, kept as long as the host's journal keeps logs.

## Replay and audit
A ranked replay has two parts:
- **The round itself:** the existing `ReplayRecord`, in round ticks. It's an event-based Chaos replay: targets with spawn ticks and motion seeds, the shots passed to the simulation, the terminal and the result. The existing `ReplayRunner` runs it.
- **A ranked envelope:**
  - format version, round id, Steam ID, board id, round key, generator version and timing rules
  - every ping sample, with send and receive times in µs
  - each target's wall spawn tick
  - every shot received: arrival time in µs, age, the W used, and whether it was passed on or rejected (with the reason)
  - the game's claims (build id, protection status, protocol version) and any abort details

**Storage:** each replay is stored as gzip-compressed JSON. The round row holds a SHA-256 of the canonical serialized bytes. The server hashes its own serialization, which covers the core spec's rule to re-serialize before hashing.

**Audit (`admin verify`)** works through these steps:
1. Pin `chaos_click_v1` and the round's board.
2. Require a round key. There's no seed-less ranked replay.
3. Regenerate every target from the round key and compare.
4. Re-apply the recorded timing decisions, without re-estimating clocks (roadmap §5.4).
5. Run `ReplayRunner`, and compare its result with the stored one.

The mismatch list is capped at 100 entries.

This covers the core spec's P2 handoff:
- the ruleset is pinned
- the seed is server-issued
- the mismatch list is capped
- bytes are re-serialized before hashing

**Rule:** ranked never accepts a replay from the game, so the per-upload limits in that handoff have nothing to guard. Replays stay on the server in P2.

## The game
- **`RankedSessionClient : ISessionClient`** (in `shared/ClientCore`) does the work of a ranked round:
  - it runs the transport (`ClientWebSocket`, checking the pin in its certificate callback)
  - it handles the protocol, the target clocks, local Chaos stepping and provisional hit feedback
  - it maps the existing `ShotRequest` (callback timestamp, last snapshot id) onto a target id and target tick, using the frames it produced itself
  - it raises `StateChanged`, `ShotResolved`, `Completed` and `Failed` from `Pump`, like `LocalPracticeSession`, so the round screen hardly changes

  Lobby work (connecting, signing in, the leaderboard) sits outside `ISessionClient`, for example in a connection object both use. That split is the builder's.
- **`ISteamIdentity`** is a ClientCore interface: Steam ID, get ticket, cancel ticket, friend IDs, persona name. The Steamworks.NET implementation lives in `client/`, so ClientCore stays free of native Steam code and tests use a fake.
- **Ranked server config (my call):** `ranked_server.json` next to the executable holds the host, port and certificate pin, and is parsed strictly. The tester packaging step writes it. Dev builds default to localhost with the dev certificate's pin.
- **Screens** follow the Neon UI design (`2026-11-23-neon-ui-design.md`):
  - **Main menu:** gains Ranked.
  - **Ranked screen:** status, a Play button, the player's best and rank, and the leaderboard with Top 100 and Friends tabs.
  - **The round:** the same arena and HUD. The round clock shows round time and visibly holds during gaps. There's a RANKED tag and the ping.
  - **Result:** "Waiting for the official result" until `roundEnded`, then the official result labelled "Ranked — official". Practice keeps "Local Practice — unverified".

```
┌ RANKED · Chaos ──────────────────────────────── ping 42 ms ┐
│ Signed in as <persona>              Your best 4,300 · #12  │
│                                                            │
│                  [  PLAY RANKED CHAOS  ]                   │
│                                                            │
│  Top 100 │ Friends                                         │
│    1  <persona>        6,100                               │
│    2  <persona>        5,900                               │
│   ...                                                      │
│   12  you              4,300                               │
└────────────────────────────────────────────────────────────┘
status lines: Steam isn't running · Can't reach the ranked server ·
Your game is out of date · Signing in… · Server is full · Blocked
```

## The server
```
server/
├── PrecisionArena.Ranked/    # engine-free: ranked round (target clocks, window, gap, end),
│                             # keyed generator, replay envelope, audit, board ordering
└── PrecisionArena.Server/    # host: Kestrel + WSS, connections and limits, Steam login,
                              # SQLite store, admin commands
tests/
├── Ranked.Tests/             # PrecisionArena.Ranked units
├── Server.Tests/             # host, store, limits; Steam behind a fake
└── Ranked.IntegrationTests/  # real server in-process + RankedSessionClient, fake Steam
```

**Boundaries:**
- The server references `shared/Simulation` and `shared/Protocol`, never ClientCore.
- Nothing in `shared/` or `client/` references a server project. Architecture tests check this, like the existing `GetReferencedAssemblies` tests.
- The fake Steam verifier exists only in test assemblies. The server binary has no way to skip Steam.

**Running it:**
- One process hosts every round.
- Config comes from `appsettings.json` plus environment variables:
  - listen address and port (default 7443, my call)
  - certificate path, outside the repo
  - database path (required, and absolute)
  - the limits
- **Admin commands (my call):** they're in the same binary and run on the server machine against the database. There's no remote admin API.
  - `verify` (one round or all)
  - `invalidate <round> <reason>`, or `invalidate <round> --undo`
  - `block <steamId> [reason]` / `unblock <steamId>`
  - `forget <steamId> --yes`
  - `backup <path>` (SQLite online backup)
  - `stats`
- **Logs** are structured, to stdout. They never contain tickets, keys or round keys. Once a minute the server logs connections, sign-in failures, rounds started, completed and aborted, late rejections, and RTT p50 and p95.

## Hosting and deploy
- **Development:** server and game run on the owner's PC. A script makes the dev certificate in a git-ignored folder and writes its pin into the dev `ranked_server.json`.
- **Testers:** a small Linux cloud server the owner rents (Ubuntu LTS, 1 vCPU, 1 GB). The runbook, `docs/ranked-server-runbook.md`, covers:
  - creating the service user
  - SteamCMD and the Steamworks SDK Redist
  - the firewall (SSH, the WSS port and the UDP port of the round channel)
  - making the certificate
  - installing the self-contained `linux-x64` publish as a systemd service
  - daily backups on a timer, keeping 14
  - updating with a graceful restart
  - reading the logs

  A deploy script publishes from Windows and copies the build over SSH. The owner rents and sets up the server; nothing in this design does that without asking.
- **The home network:** testers only ever get the cloud server's config.

## Threats this work addresses
| Threat | Control | What's left |
|---|---|---|
| Playing as someone else | Steam's game-server API checks the session ticket; the Steam ID comes from the connection only; one login per player, and only a ticket Steam accepts replaces it; a corrupted ticket naming a signed-in player is refused and doesn't end their Steam session (checked) | a stolen Steam account; **on App ID 480 only**, a ticket the player handed to another developer's 480 game server can be forwarded to ours, because tickets name no recipient (closes with our own App ID); a ticket whose game was killed stayed valid for at least 12 minutes in the Steam check, so a forwarded ticket works at least that long; another account's genuine ticket under a signed-in player's ID was refused when that player had no open session, but it wasn't checked with one open |
| Steam can't be reached | fail closed: nobody new signs in; players already in carry on | none |
| A player Steam has withdrawn | the connection closes and the round is aborted as `SteamInvalid` | a killed game is never reported by Steam (nothing in 10 min 44 s), so only the server's own close ends it; a cancelled ticket is reported in about 1.2 s and a normal exit in 3.3 to 3.6 s, but one normal exit wasn't reported in 10 min; a player who signs in a second time with their own stale ticket can end their first Steam session, so the second sign-in is refused and the first connection plays on, but a later withdrawal never reaches it (from reading the code and a unit test, not checked against Steam) |
| Claiming a score, hit or time | the server computes everything; no message has a field for it | none in P2's scope |
| Learning the seed | never sent; per-target values from a keyed cryptographic generator | steering within one target (above) |
| Backdating shots | age must fit W, which is bounded by measured ping and the Cap; age and W are recorded | a modified game faking lag gains up to the Cap minus its real ping per target |
| Reading or changing traffic | TLS on WSS and DTLS on the round channel, both checked against the pinned key | the private key on the server |
| Using someone else's channel | a single-use, 10 s token, sent only over their TLS connection and bound to it | a broken TLS session |
| Spoofed UDP and amplification | the DTLS cookie exchange before any state or large reply | none |
| UDP floods | datagram rate and session limits; unauthenticated datagrams dropped by DTLS; only records DTLS authenticates count toward the rate limit; at most 10 datagrams a second per address before the cookie exchange | a distributed attack; **one host spoofing a player's address**, which can starve that player's channel until the round is lost; also three cases where the player carries on over WSS: one host spoofing about 1,024 source addresses a second keeps new addresses off the channel, players behind one public address share the 10 unverified datagrams a second, and IPv6 is counted per full address, so it needs another look before the server listens on IPv6 |
| Replayed datagrams | DTLS replay protection; duplicate sequences dropped | **a hello captured from an earlier session**, replayed from the same address and port, still passes the cookie check and can end that one session |
| Flooding or malformed input | the limits table, including the connection caps, rate limits and per-round shot cap; strict parsing; bounded queues | a determined distributed attack (out of scope); the caps count a connection only once its WebSocket request arrives, so a host that opens TLS connections and sends nothing isn't counted, and plan 4 adds a per-address cap ahead of TLS before the server gets a public address |
| Tampering with stored results | the database is server-only; admin runs locally; one write per round; a replay hash per round | someone with shell access to the server |
| Aimbots, macros, modified games | none in P2: protection status and build id are recorded as claims | P3, P4 and P5 |

## Testing and gates
- **Unit tests (`Ranked.Tests`):**
  - window and age arithmetic
  - round-tick mapping and the gap
  - round end, including a late hit that moves it
  - generator test vectors
  - board ordering and ties
  - envelope round-trips
  - the audit catching each kind of tampering: a changed shot, a changed target, a changed timing decision, a missing round key
- **Protocol tests:** each new DTO's validator, covering nulls, ranges, sizes and unknown members. Existing protocol and golden-fixture tests keep passing untouched, except the one that asserts `Origin = "Ranked"` is refused. That rule is the one this design changes, so that test changes with it.
- **Integration (`Ranked.IntegrationTests`):** loopback TLS with a test certificate, fake Steam, and a scripted bot driving `RankedSessionClient`. Cases:
  - a full round
  - stop, disconnect, replaced, malformed and rate-limited
  - late, future and stale shots
  - a second login
  - a full server (`busy`)
  - the leaderboard
  - results surviving a server restart
- **Hostile clients (roadmap §9 step 9):** a client that claims scores, sends future or stale target ticks, uses another player's round id, sends huge frames or floods. The official result never rises: it stays the same or the round is aborted.
- **Replay gate:**
  - Every completed round from the integration runs reproduces exactly under `admin verify`, and so does a committed set of ranked golden fixtures.
  - This must hold on both Windows and Linux (roadmap §5.4). CI gains a Linux job for the engine-free and server tests.
- **Round channel tests:** the delivery layer on a simulated lossy link, integration tests for binding, fallback and a wrong pin, and hostile clients for UDP floods and replays. The round channel spec lists them. The Linux CI job runs the channel integration tests.
- **Network gate, the first milestone, before anything is built on the transport.** It ran twice, over WSS and over the round channel, with the same profiles, budgets and emulator; each report names its transport (`--transport wss` reproduces the TCP baseline). WSS failed B and C and the channel passed all three (`docs/ranked-network-gate.md`).
  - **The bot:** it fires at the target as the game shows it, with acquisition times drawn from 250–600 ms, through a packet-level network emulator, for 20 rounds per profile.
  - **"Round time lost"** is round time during which the game showed the target somewhere other than the server's position (a late change), plus any jumps of the target clock. Start-tick charges come from the Cap, not from the transport, so the gate reports them separately and they don't count against the budget.

  | Profile | RTT | Loss | Jitter | Pass |
  |---|---|---|---|---|
  | A | 30 ms | 0% | ±5 ms | ≥ 99.9% of bot hits accepted; ≤ 0.1 s round time lost per round |
  | B | 100 ms | 1% | ±10 ms | ≥ 99.5% accepted; ≤ 0.5 s lost |
  | C | 150 ms | 2% | ±15 ms | ≥ 99% accepted; ≤ 1 s lost |

  - **Budget:** the roadmap sets no network budget, so these numbers are proposals, to revise once measured.
  - **If profile B fails:** stop and bring the numbers back before building further. This is what happened over WSS, and the round channel followed.
  - **Emulator:** tc netem on Linux (the cloud server or WSL2) or clumsy on Windows. Both need installing, so ask first.
- **Manual checks** (a new `docs/phase_2_test_checklist.md`):
  - real Steam sign-in on the owner's PC
  - a tester over the internet against the cloud server
  - the Friends tab
  - Steam not running
  - the server down
  - a wrong certificate pin
  - practice still working with the network unplugged
- **Coverage:** the 80% line rule in `tools/test.ps1` extends to the new engine-free projects.

## Suggested milestones (the builder may reorder)
1. **Transport and network gate:** a server skeleton (Kestrel, WSS, certificate pin), `hello` and ping, a target feed with a fake login, the bot and the emulator runs. This is a stop point.
2. **The authoritative ranked round:** the generator, target clocks, window, gap and round end, plus `RankedSessionClient`, integration tests and hostile-client tests.
3. **Steam login** on both ends, the dev setup and a manual sign-in check.
4. **Storage:** the board, replays, audit and admin commands.
5. **Game screens:** the Ranked screen, the in-round HUD, the result screen and the leaderboard.
6. **Linux and acceptance:**
   - the CI job, the Linux publish, the runbook and the deploy script
   - tester acceptance
   - ADR-0003, the glossary and the threat model

The roadmap estimates P2 at 5–8 person-weeks.

## Left to the builder
- Exact DTO field names, JSON casing and how the `state` object is spelled.
- The HMAC byte layout, the bounded-draw method and the test vectors.
- How the server drives time: one 120 Hz loop for all rounds, or timers.
- The SQLite schema details, indexes and migration approach.
- How lobby work and round work divide in ClientCore.
- Dev certificate tooling, the certificate's lifetime and key type (ECDSA P-256 suggested).
- The emulator choice, the bot's design and the gate's reporting format.
- Reconciliation details for the rare case where the game and the server disagree on a hit.
- How ranked abort reasons map onto `RoundSimulation`'s `AbortReason`: the nearest value goes to the simulation, and the exact ranked reason goes to the envelope.

## Docs this work updates
- **ADR-0003** in `docs/decisions/`. Piece C's M7 reserves 0001 and 0002. It records the plain .NET server with the round channel instead of the headless Godot server, with Steamworks.NET and SQLite. It gives both gate results.
- **`GLOSSARY.md`:**
  - Update **Ranked**.
  - Add **Round channel**, **Ranked round**, **Round time** (as against wall time), **Target clock**, **Compensation window**, **Start tick**, **Uncounted gap**, **Board**, **Official result** and **Round key**.
- **`research/threat_model.md`:** a P2 section based on the threat table above.
- **`docs/toolchain-manifest.md`:** the new packages (BouncyCastle.Cryptography 2.7.0 among them), SteamCMD and the emulator.
