# ADR-0003: A .NET ranked server with a UDP round channel

- **Status:** Accepted
- **Date:** 2026-12-04

## Context
- The roadmap (§5.1) says to start ranked with a headless Godot server over ENet with DTLS. It allows a plain server over WSS if a network gate shows the cost is acceptable.
- The foundation spec chose a plain .NET server over WSS (approach A) on that condition, with the headless Godot server (approach B) as the fallback.
- The gate ran rounds over WSS and failed. When a packet is lost, TCP holds every message behind it. Late direction changes and clock jumps follow.

  | Profile | Accepted (pass) | Round time lost per round (pass) |
  |---|---|---|
  | A: 30 ms, 0% | 100% (≥ 99.9%) | 0.000 s (≤ 0.1 s) |
  | B: 100 ms, 1% | 99.779% (≥ 99.5%) | 1.114 s (≤ 0.5 s) |
  | C: 150 ms, 2% | 98.258% (≥ 99%) | 3.625 s (≤ 1 s) |

- The owner chose to keep approach A's server and move round messages to UDP, rather than build approach B or raise the budget.

## Decision
- **Server:** a .NET Kestrel server running the same `shared/Simulation` code as the game.
- **Sign-in and lobby:** WSS with a pinned self-signed certificate (SHA-256 of its public key).
- **Rounds:** over a UDP round channel.
  - DTLS 1.2 from BouncyCastle.Cryptography 2.7.0, with the same pinned key.
  - Every message is repeated until it is acknowledged, delivered once and in order.
  - A single-use token sent over WSS binds the channel to the signed-in connection.
  - If the channel can't be bound, rounds fall back to WSS. A pin mismatch never falls back.
- **Messages:** JSON, as before, with an engine-free round core.
- **Storage and Steam:** SQLite in plan 3 and Steamworks.NET in plan 2, as the foundation spec says.
  - The package pinned is `Steamworks.NET.AnyCPU` `[2026.165.3]` (Steamworks SDK 1.65), a contributor's fork: upstream publishes no NuGet package. The owner accepted it on 2026-12-11.
  - Its bundled Valve natives are excluded (`ExcludeAssets="native"`). `steam_api64.dll` and `libsteam_api.so` come from the SDK's `<redistributable_bin>`, and Linux's `steamclient.so` from SteamCMD app 1007 into `~/.steam/sdk64`.
  - Hashes and versions are in `docs/toolchain-manifest.md`; the checks that settled this are in `research/steam_check.md`.
- Approach B is not needed.

## Consequences
- **WSS result:** B and C fail the gate over WSS (table above).
- **Channel result:** all three profiles pass. B loses 0.049 s per round and C 0.266 s, with 100% of shots accepted. All 600 DTLS handshakes completed.
- **Firewall:** the server's UDP port (default 7443) opens as well as the WSS port.
- **Steam, ports and outbound access:** the Steam game server opens no inbound port of its own, only an ephemeral UDP socket and a loopback TCP listener. It needs outbound TCP 443 to Valve and Steam's web endpoints, and optionally 27018 (Valve pings) and 80 (an IPv6 check and an HTTP fetch). This wasn't tested with a deny-all inbound rule.
- **Steam, withdrawal:** Steam reports a cancelled ticket in about 1.2 s and a normal exit of the game in 3.3 to 3.6 s, though one normal exit in six wasn't reported within 10 min. It never reports a killed game, whose tickets stayed valid for at least 12 minutes. The server's own close handling ends such a session.
- **Stopping the server:** it can take up to 85 s, a 70 s drain plus 15 s. A service manager's or container's stop timeout must be longer than that, or the process is killed mid-drain.
- **Steam can't be reached:** nobody new signs in (`authFailed`), and players already signed in carry on. The server keeps retrying.
- **The game:** BouncyCastle's DLL joins the game's export and inventory from plan 4. NativeAOT compatibility needs checking if the game ever moves to it.
- **Rounds over WSS still count for the board.** Each round's record names its transport, `channel` or `wss`. The owner can reverse this.
- **Protocol:** the version goes from 1 to 2, because a game must understand `channelOffer`.
- **Cost:** a second transport to test and keep, and a dependency on a library whose DTLS has had handshake bugs with other implementations. The gate's handshake runs found and fixed two in how we use it.
- **Not yet shown:** behaviour under bursty loss on a real network. The manual check over the internet covers that.

### Steam client exit (2026-12-25)

In the [local operator checks](../phase_2_test_checklist.md#local-operator-results), closing the Steam desktop client twice left a round running through completion. The client now handles [SteamShutdown_t](https://partner.steamgames.com/doc/api/ISteamUtils#SteamShutdown_t) on the same pump that issues tickets. It stops issuing new tickets, fails pending requests and cancels the active handle while Steam is still reachable. The server still requires Steam's withdrawal callback to abort the round as `steamInvalid`. A forced process termination may provide no shutdown notice. No client-supplied reason can revoke another player's ticket.

## Links
- Foundation spec: `docs/superpowers/specs/2026-11-27-ranked-foundation-design.md`
- Round channel spec: `docs/superpowers/specs/2026-11-29-ranked-round-channel-design.md`
- Gate results: `docs/ranked-network-gate.md`
