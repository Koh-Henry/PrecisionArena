# Ranked network gate: results

The gate is described in the foundation spec ("Testing and gates") and the round channel spec. It runs a bot through a packet-level emulator for 20 rounds per profile. It ran twice on the same build: once with rounds over WSS (TCP), once with rounds over the round channel (UDP with DTLS). Profiles and budgets are the same for both.

## Setup
| Item | Value |
|---|---|
| Date | 2026-12-04 |
| Machine | Windows 11 Pro build 26200, x64 (ASUS ROG Strix SCAR 16, Intel Core Ultra 9 275HX) |
| Server and emulator | WSL2 Ubuntu, kernel 6.18.33.1-microsoft-standard-WSL2; `tc netem` on WSL's loopback, run as root by `tools/network_gate.sh` |
| Commit | `bf9150d` (the handshake results were taken at `8a1b09e`) |
| Rounds | 20 per profile, the bot as in plan 1, acquisition times drawn from 250-600 ms |

| Profile | RTT / loss / jitter | netem arguments |
|---|---|---|
| A | 30 ms / 0% / ±5 ms | `delay 15ms 2.5ms distribution normal loss 0%` |
| B | 100 ms / 1% / ±10 ms | `delay 50ms 5ms distribution normal loss 1%` |
| C | 150 ms / 2% / ±15 ms | `delay 75ms 7.5ms distribution normal loss 2%` |

Budgets: A at least 99.9% accepted and at most 0.1 s of round time lost per round; B at least 99.5% and at most 0.5 s; C at least 99% and at most 1 s.

## Results

### DTLS handshakes
200 per profile. A profile passes when every handshake completes within 5 s.

| Profile | Completed | p50 | p95 | Max | Result |
|---|---|---|---|---|---|
| A | 200/200 | 98 ms | 109 ms | 198 ms | pass |
| B | 200/200 | 315 ms | 563 ms | 2,075 ms | pass |
| C | 200/200 | 476 ms | 799 ms | 1,259 ms | pass |

### Rounds over WSS (`--transport wss`)
| Profile | Accepted | Lost mean | Lost max | Clock jumps (s/round) | Charged mean | RTT p50 / p95 | Shot age p50 / p95 / max (ticks) | Late rejections | Result |
|---|---|---|---|---|---|---|---|---|---|
| A | 100% | 0.000 s | 0.000 s | 0 (0) | 0.000 s | 30 / 36 ms | 6 / 7 / 8 | 0 | pass |
| B | 99.779% | 1.114 s | 2.225 s | 149 (0.712) | 0.352 s | 101 / 142 ms | 15 / 16 / 84 | 2 | fail (lost) |
| C | 98.258% | 3.625 s | 5.342 s | 514 (1.975) | 3.818 s | 153 / 337 ms | 21 / 35 / 177 | 17 | fail (accepted, lost) |

### Rounds over the round channel
| Profile | Accepted | Lost mean | Lost max | Clock jumps (s/round) | Charged mean | RTT p50 / p95 | Shot age p50 / p95 / max (ticks) | Late rejections | Other-transport rounds | Result |
|---|---|---|---|---|---|---|---|---|---|---|
| A | 100% | 0.000 s | 0.000 s | 0 (0) | 0.000 s | 30 / 36 ms | 6 / 7 / 8 | 0 | 0 | pass |
| B | 100% | 0.049 s | 0.117 s | 41 (0.048) | 0.000 s | 100 / 113 ms | 15 / 16 / 18 | 0 | 0 | pass |
| C | 100% | 0.266 s | 0.408 s | 206 (0.246) | 2.692 s | 150 / 168 ms | 20 / 23 / 26 | 0 | 0 | pass |

Every run had 0 audit failures, 20 of 20 records stored, 0 failed rounds, and the emulator applied. "Other-transport rounds" counts rounds that ran on a different transport than the one asked for; it is 0 throughout.

## Verdict
- **WSS fails the gate.** Profile B loses 1.114 s of round time per round against a 0.5 s budget. Profile C accepts 98.258% against 99% and loses 3.625 s against 1 s. TCP head-of-line blocking is the cause. It was the same before the clock-jump fix (plan 1 ruling R16): B accepted 91-97%, then 99.6% with 1.18 s lost; C 98.4% with 3.19 s lost. Late direction changes alone cost 0.33-0.59 s per B round over three runs.
- **The round channel passes all three profiles.** B loses 0.049 s per round (budget 0.5 s) and C 0.266 s (budget 1 s), with every shot accepted.
- **Rounds run on the channel.** The decision is in ADR-0003.

## Profile B with plan 2's limits
Plan 2 added rate limits, connection caps and a limit on unverified channel datagrams. Profile B ran again over the channel to check that they don't trip an honest player.

| Item | Value |
|---|---|
| Date | 2026-12-12 |
| Commit | `0b6492f` |
| Machine and emulator | As in Setup, the same kernel; Windows is now build 26300 |
| Rounds | 20, over the round channel |

| Run | Accepted | Lost mean | Lost max | Clock jumps (s/round) | Charged mean | RTT p50 / p95 | Shot age p50 / p95 / max (ticks) | Late rejections | Other-transport rounds | Result |
|---|---|---|---|---|---|---|---|---|---|---|
| B, plan 2's limits | 100% (2,767 of 2,767) | 0.056 s | 0.108 s | 46 (0.054) | 0.002 s | 100 / 113 ms | 15 / 16 / 18 | 0 | 0 | pass |
| B, 2026-12-04 (above) | 100% | 0.049 s | 0.117 s | 41 (0.048) | 0.000 s | 100 / 113 ms | 15 / 16 / 18 | 0 | 0 | pass |

- The run had 0 audit failures, 20 of 20 records stored, 0 failed rounds, and no connection closed with `rateLimited`. It is within the budget, and close to the earlier run.
- **Two limits were raised, both per address,** because every bot is on 127.0.0.1: connections per address (4 to 64) and unverified channel datagrams per address (10 to 640 a second). Every other limit was at its default.

## How the handshake reached 200 of 200
The first run (at `13f90f4`) was A 200/200 (p50 355 ms, p95 1,844 ms, max 2,849 ms), B 199/200 and C 199/200. Two causes were found:
- **Port reuse.** A disposed game link left its server session open. A later link on the same local port had its new ClientHello sent to the stale session. 16 of 1,000 handshakes timed out, matching random port collisions. Fixed as RFC 6347 §4.2.8 says: a cookie-verified ClientHello at an established endpoint replaces the session (`3f1a8fa`). After this alone, A and B were 200/200 and C 198/200.
- **Reordered handshake records.** Netem's jitter reorders back-to-back datagrams. BouncyCastle sends one record per datagram and drops a next-epoch record that arrives early (Finished before ChangeCipherSpec), so flights were resent at 250, 500 and 1,000 ms. Without jitter, A was p50 93 ms and p95 97 ms. Fixed with a handshake-only reorder buffer in both UDP transports, holding an early record for up to 30 ms (`3217b6b`, `89dbbbf`). RFC 6347 allows buffering next-epoch records.

## Notes
- **Charges come from the Cap, not the transport.** C's RTT is above what Cap 18 covers (about 115 ms), so C is charged on every hit. Charges are reported but don't count against the budget.
- **Clock jumps count as round time lost** (plan 1 ruling R16).
- **Netem's jitter reorders packets on loopback.** The channel's handshake reorder buffer absorbs it. The delivery layer already handles reordering of messages.
- **Channel datagram rate.** At round message rates it measured about 100-150 datagrams a second each way in a simulation of the delivery layer, not the "about 60" the channel spec first estimated. It is still under the 250 a second limit.
- **Loopback is not the internet.** Loss here is independent per packet. Real losses come in bursts. The manual check with a tester over the internet (foundation spec) is still needed.
