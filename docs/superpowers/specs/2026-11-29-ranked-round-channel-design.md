# Ranked Round Channel: Design
2026-11-29 · PrecisionArena · Workstream P2 · Status: approved by the owner 2026-11-29

**Outcome, 2026-12-04:** built and gated. The channel passed all three gate profiles (see `docs/ranked-network-gate.md` and ADR-0003), so approach B and a larger WSS budget are no longer needed. The text below is the record of the decision as made.

This design amends the ranked foundation design (`2026-11-27-ranked-foundation-design.md`, "the foundation spec"). Where the two differ, this one wins. Approach A's server stays. What changes is how a round's messages travel: over UDP, encrypted with DTLS from an existing library, with every message repeated until it is acknowledged. WSS stays for sign-in, the lobby and the leaderboard, and carries rounds whenever UDP can't.

Items marked **(my call)** were decided while writing this up, not by the owner. Everything else was decided in the conversation of 2026-11-29.

## Why
- The network gate (foundation spec, "Testing and gates") ran rounds over WSS and failed:

  | Profile | Accepted (pass) | Round time lost per round (pass) |
  |---|---|---|
  | A: 30 ms, 0% | 100% (≥ 99.9%) | 0 s (≤ 0.1 s) |
  | B: 100 ms, 1% | 99.6% (≥ 99.5%) | 1.18 s (≤ 0.5 s) |
  | C: 150 ms, 2% | 98.4% (≥ 99%) | 3.19 s (≤ 1 s) |

- **The cause is TCP.** When a packet is lost, TCP waits 100–300 ms for a retransmit timer, and every message behind the lost one waits too. A held-up spawn makes the target's clock jump; a held-up direction change shows the target in the wrong place.
- **No client change fixes it.** Late direction changes alone cost 0.33, 0.54 and 0.59 s per round across three B runs, against a 0.5 s budget.
- The foundation spec allowed WSS only if the gate showed the cost was acceptable. The owner chose to keep approach A's server and move round messages to UDP with DTLS, instead of approach B (a headless Godot server) or a larger budget.

## Goals
1. Profiles B and C pass the gate with their profiles and budgets unchanged, with rounds on the channel.
2. A lost packet costs about one resend interval (17 ms), not a retransmit timer.
3. The channel is encrypted and checks the server the way WSS does: standard DTLS from an existing library, and the same pinned public key.
4. Only the game that signed in over WSS can use that player's channel.
5. A player whose network blocks UDP still plays, over WSS as today.
6. The round core, the timing rules, the game's session client and the replay stay as they are. Only the record gains a transport field.

## Non-goals
- DTLS 1.3, QUIC, and keeping a channel alive across an address change. If the game's address changes, the channel is lost, and so is the connection.
- Reconnecting, as in the foundation spec.
- Unreliable messages. Every message arrives once, in order.
- Changing timing rules v1 or the target-clock rules. The clock-jump rule stays as a safety net.
- Sign-in and the leaderboard over UDP.
- The game's display of which transport it is using. Plan 2 does that when it wires ranked into the game.

## Anti-goals
Any of these would make the work a failure even if the gate passes:
- **Homemade cryptography:** no cipher setup, key handover, nonce or replay scheme of our own. DTLS does all of it.
- **A pin mismatch that falls back silently:** if the channel presents a key other than the pinned one, the game must refuse it, never fall back to WSS.
- **A way onto a player's channel without their WSS sign-in.**
- **Server state for unchecked senders:** the server keeps no state for, and sends no more than one small reply to, a UDP sender that hasn't passed the DTLS cookie exchange.
- **A broken WSS-only path:** a round with the channel disabled or blocked must behave as it does today.

## Constraints
- **Library:** BouncyCastle.Cryptography, which is managed code under an MIT-style licence, for DTLS 1.2. The owner approved the new dependency by choosing this option. Its exact version is pinned at plan time and recorded in `docs/toolchain-manifest.md`.
- **Certificate:** the server certificate is ECDSA P-256, as in `TestCertificates` and the dev script. So the cipher suites are ECDHE-ECDSA with AES-GCM.
- **Game export:** when plan 2 wires ranked into the game, BouncyCastle's DLL joins the export allowlist and inventory.
- **NativeAOT:** if the game ever moves to NativeAOT, BouncyCastle's compatibility needs checking then.
- **Everything else from the foundation spec still holds:** .NET 10, engine-free shared code, a Windows-only game, a server that also runs on Linux, nothing installed without asking, and no binaries or keys committed.

## Approaches
These were weighed with the owner on 2026-11-29, after the gate failed:

| Option | Verdict |
|---|---|
| **UDP channel inside approach A, with DTLS 1.2 from BouncyCastle** | **Chosen.** Standard encryption, no native files, works on Windows 10, keeps the server built in plan 1. Its DTLS is reported to have had handshake bugs with other implementations, which matters less when both ends use it. The spike below checks it. |
| Approach B: a headless Godot server with ENet's DTLS | Still the fallback. It needs the same resend layer, plus a server rewrite, and Godot's DTLS is little used. |
| UDP with our own AES-GCM framing | Ruled out: homemade cryptography, an anti-goal. |
| QUIC streams | Ruled out: .NET's QUIC needs Windows 11 on the game's side, and a lost message still waits for QUIC's loss timer. |
| Two WSS connections carrying every message | Ruled out: the gate's loss is independent per packet, so it would flatter this; real losses come in bursts that hit both. |
| Sending direction changes ahead of time | Ruled out: it warns a cheating client of every change. It doesn't help spawns either. |
| Jumping the clock only when shots would be late | Ruled out: it moves the cost into charges, which the gate reports but doesn't count against the budget. |
| A larger budget on WSS | Not chosen. It stays possible if the channel fails its spike. |

## How it fits together

```mermaid
sequenceDiagram
    participant G as Game
    participant S as Ranked server
    G->>S: WSS: hello (unchanged)
    S-->>G: WSS: welcome (unchanged)
    S-->>G: WSS: channelOffer {port, token}
    G->>S: UDP: DTLS 1.2 handshake (cookie, then the pinned key checked)
    G->>S: channel: bind {token}
    S-->>G: channel: bound
    G->>S: channel: startRound
    S-->>G: channel: roundStarting, targetSpawned, targetChanged, shotDecided, roundEnded, ping
    G->>S: channel: shot, stopRound, pong
    G->>S: WSS: leaderboard (still WSS)
```

## Which messages travel where
- **Always WSS:** `hello`, `welcome`, `channelOffer`, `leaderboard`, `leaderboardPage`, and an `error` that closes the connection.
- **On the channel once it's bound:**
  - `bind` and `bound`;
  - everything about rounds: `startRound`, `roundStarting`, `targetSpawned`, `targetChanged`, `shot`, `shotDecided`, `stopRound` and `roundEnded`;
  - `ping` and `pong`;
  - an `error` that answers a round request, such as `busy`.
- **No channel:** everything goes over WSS, as today.
- **`leaderboard` on the channel** is a `protocolViolation`. The ranked storage spec (`2026-12-23-ranked-storage-design.md`) has the leaderboard messages.

**Rules (my calls):**
- **One path at a time.** A connection uses WSS for rounds until it switches to the channel (see Binding), and the channel from then on.
  - A round message on the path not in use is a protocol violation.
- **Pings travel on the path in use.** RTT_est therefore measures the path the round's messages take.
  - A `pong` is matched by its ping id, whichever way it arrives, so pings in flight at the switch are still answered.
- **WSS stays watched.** Once the connection has switched, the WSS connection carries almost nothing.
  - The server turns on WebSocket keep-alive: ping frames every 5 s, and the connection closes after 15 s without an answer.
  - That way a dead TCP connection is noticed.

## Binding (my calls)
- **The offer:** right after `welcome`, if the channel is enabled, the server sends `channelOffer` with:
  - the UDP port;
  - a token of 32 random bytes as 64 lowercase hex characters.
  - The token belongs to that WSS connection. It is single-use and valid for 10 s.
- **The game's side:**
  - It runs a DTLS handshake to the same host on that port.
  - It checks the server's certificate with the same SHA-256 public-key pin as WSS (`CertificatePin`).
  - It then sends `bind {token}` as the channel's first message.
- **The server's side:** it matches the token to the WSS connection it was given to, and sends `bound`.
  - The token decides, not the address: the UDP address may differ from the WSS one, for example over IPv4 and IPv6.
- **The switch happens when the game acknowledges `bound`.** That's when the connection's rounds and pings move to the channel.
  - A datagram's acknowledgement is handled before its messages. So a `startRound` that rides with that acknowledgement already counts as on the channel.
  - The game uses the channel from the moment it receives `bound`.
  - Once the game has stopped trying, it ignores the channel. It therefore never acknowledges a late `bound`, and the server never switches a connection the game has given up on.
  - The server drops any session that hasn't switched within 10 s of the offer.
- **A wrong, expired or reused token:** the server drops that DTLS session. Nothing changes on the WSS connection.
- **Any message other than `bind` before binding:** the server drops the session.
- **A pin mismatch on the channel:** the game closes the whole connection with the same certificate error as a WSS pin mismatch. There's no fallback.
- **No `bound` within 5 s of `channelOffer`** (UDP blocked, or the handshake lost):
  - The game stops trying and plays over WSS for the rest of that sign-in. It doesn't retry.
  - The game starts no round until the channel is bound or it has stopped trying.
- **A `bind` while a round is running** is refused: the server drops the session.
- **The channel and the connection end together.**
  - When the WSS connection closes, the channel closes.
  - When the channel is lost, the connection is lost: the round is aborted as `connectionLost`, as a disconnect is today.
  - The 3 s pong timeout already covers a silent channel, because pongs travel on it.

## Delivery: repeat until acknowledged (my calls for the numbers)
- **What a datagram carries.** Each datagram is one DTLS record, holding:
  - the highest sequence the sender has received in order from its peer (the acknowledgement);
  - every message the sender hasn't yet seen acknowledged, oldest first, as many as fit in 1,200 bytes. That stays under common path MTUs, so nothing is fragmented.
- **What a message carries:**
  - its own sequence number, counting from 0 in each direction on each channel;
  - the existing JSON payload, unchanged: the same codec, validators and nesting limit.
  - The builder chooses the small binary framing around the messages, and the protocol tests pin it.
- **Sending.** A new message goes out in a datagram at once. While anything is unacknowledged, the sender sends a datagram every 2 ticks (about 17 ms).
- **Acknowledging.** A side that receives new messages acknowledges them within one interval. The acknowledgement rides on its own data when it has some.
- **Receiving.** Messages are delivered exactly once, in sequence order. Duplicates are dropped, and up to 64 messages that arrive out of order are held until the gap fills.
- **Times.** A message's arrival time is that of its first copy, on both sides. Shot ages and the render margin therefore see the earliest arrival.
- **Limits:**
  - More than 64 unacknowledged messages means the peer stopped reading, and the connection is lost, like an outbox overflow.
  - One message is at most 1,100 bytes. Every round message is far smaller; the builder confirms the largest, `roundEnded`.
  - A bound peer sending more than 250 datagrams a second is a protocol violation.
  - The foundation spec's message-rate limits count delivered messages, not copies.
- **Cost.** Measured at round message rates, about 100-150 datagrams a second each way while something is unacknowledged, under the 250 limit.

## DTLS (my calls)
- **Protocol:** DTLS 1.2 only.
  - Cipher suites: `TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256` and `TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384`.
  - No renegotiation, and replay protection on.
- **Server:**
  - It uses the same certificate and private key as WSS.
  - Cookie exchange (HelloVerifyRequest) is required, so a spoofed address gets one small reply and no state.
  - It listens on one UDP socket on the WSS listen address, with sessions keyed by the game's address and port.
  - It drops handshakes that don't finish within 5 s and sessions not bound within 10 s.
  - It allows at most 64 sessions, and 4 per IP address, matching the connection limits.
- **Game:** one DTLS session per sign-in.
- **Driving the library:** BouncyCastle's DTLS calls block, one session at a time. The builder chooses how to drive them. With at most 64 sessions, a thread each is acceptable.

## Configuration (my calls)
- `Ranked:ChannelEnabled`, default true. When false, there's no offer and everything uses WSS.
- `Ranked:ChannelPort`, default the WSS port number (7443), on UDP.

## Messages added
| Direction | Type | Fields | Travels on |
|---|---|---|---|
| server → game | `channelOffer` | port, token (64 lowercase hex) | WSS, right after `welcome` |
| game → server | `bind` | token | the channel, first message |
| server → game | `bound` | none | the channel |

**(my call)** The protocol version goes from 1 to 2, because a game must understand `channelOffer`. The ranked storage spec later raised it to 3, for `leaderboard`.

## Records and the board (my calls)
- **The record:** each round's envelope records which transport it ran on, `channel` or `wss`. The builder decides whether that raises the envelope's `FormatVersion`. The ranked golden fixtures follow.
- **The board:** rounds over WSS still count. A player there only loses round time to TCP; they gain nothing. The owner can reverse this.

## The game's side
- **The transport:** a new transport behind `IRankedTransport` owns the WSS transport and the channel, and routes each message by its type.
  - It handles `channelOffer`, `bind` and `bound` itself.
  - It holds back a `startRound` until the channel is bound or it has stopped trying.
- **What stays the same:** `RankedConnection` and `RankedSessionClient` don't change. Pings are still answered on the network task.
- **The bot:** the gate's bot uses the new transport.

## Threats (changes to the foundation spec's table)
| Threat | Control | What's left |
|---|---|---|
| Reading or changing traffic | TLS on WSS and DTLS on the channel, both checked against the pinned key | the private key on the server |
| Using someone else's channel | a single-use, 10 s token, sent only over their TLS connection and bound to it | a broken TLS session |
| Spoofed UDP and amplification | the DTLS cookie exchange before any state or large reply | none |
| UDP floods | datagram rate and session limits; unauthenticated datagrams dropped by DTLS; only records DTLS authenticates count toward the rate limit; at most 10 datagrams a second per address before the cookie exchange | a determined distributed attack (out of scope); **one host spoofing a player's address**, which can starve that player's channel until the round is lost; spoofed source addresses, a shared public address and IPv6 cost only the channel (the foundation spec has them) |
| Replayed datagrams | DTLS replay protection; duplicate sequences dropped | a hello captured from an earlier session can end that one session (see the foundation spec) |

## Testing and gates
- **The spike, the first milestone, before anything else is built:**
  - BouncyCastle DTLS 1.2 between a .NET 10 game side and server side, on Windows and in WSL.
  - The pin check, both accepting and refusing.
  - The cookie exchange.
  - Handshakes completing under profile C's loss.
  - If it fails, stop and report. Approach B and a revised budget are the options left.
- **Unit tests for the delivery layer,** on a simulated lossy link that is deterministic:
  - delivery in order, exactly once;
  - duplicates dropped;
  - a lost datagram recovered within one interval;
  - the out-of-order hold;
  - the 64-message limit;
  - acknowledgements riding on data;
  - a malformed datagram treated as a protocol violation.
- **Integration tests:**
  - a full round on the channel;
  - fallback with the channel disabled, and with UDP dropped;
  - a wrong pin on the channel closing the connection;
  - bad, expired and reused tokens;
  - a `bound` that arrives after the game gave up, which leaves the connection on WSS;
  - `bind` refused mid-round;
  - a round message on the wrong transport;
  - channel silence aborting the round;
  - WSS closing taking the channel with it.
- **Hostile clients:**
  - datagram floods and oversized datagrams;
  - handshake spam from many ports;
  - replayed datagrams.
  - The official result never rises.
- **The network gate:**
  - Same profiles, budgets and emulator, run over the channel.
  - `--transport wss` reproduces the TCP baseline.
  - Each report names its transport.
  - The Linux CI job runs the channel integration tests.

## Docs this work updates
- **The foundation spec:**
  - Approaches (A gains the channel; the gate result is the reason);
  - "How it fits together", Messages, the limits table, Threats, and Testing and gates;
  - Hosting: the firewall opens the UDP port as well as the WSS port.
- **ADR-0003:** records approach A with the round channel. It gives both gate results: WSS, which failed, and the channel's.
- **`docs/ranked-network-gate.md`:** both runs.
- **`GLOSSARY.md`:** adds **Round channel**, the DTLS-encrypted UDP path that a ranked round's messages take once it's bound.
- **`docs/toolchain-manifest.md`:** the BouncyCastle version.
- **Plan 1's Task 14 waits for this work.** It then records the decision with the channel's gate result.

## Left to the builder
- The binary framing of a datagram.
- How to drive BouncyCastle's blocking DTLS calls.
- Whether the record's transport field raises `FormatVersion`.
- The exact BouncyCastle version.
- Class and file names, and the order of the work after the spike.
