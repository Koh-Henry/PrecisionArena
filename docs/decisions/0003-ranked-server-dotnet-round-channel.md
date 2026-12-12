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
- **The game:** BouncyCastle's DLL joins the game's export and inventory from plan 4. NativeAOT compatibility needs checking if the game ever moves to it.
- **Rounds over WSS still count for the board.** Each round's record names its transport, `channel` or `wss`. The owner can reverse this.
- **Protocol:** the version goes from 1 to 2, because a game must understand `channelOffer`.
- **Cost:** a second transport to test and keep, and a dependency on a library whose DTLS has had handshake bugs with other implementations. The gate's handshake runs found and fixed two in how we use it.
- **Not yet shown:** behaviour under bursty loss on a real network. The manual check over the internet covers that.

## Links
- Foundation spec: `docs/superpowers/specs/2026-11-27-ranked-foundation-design.md`
- Round channel spec: `docs/superpowers/specs/2026-11-29-ranked-round-channel-design.md`
- Gate results: `docs/ranked-network-gate.md`
