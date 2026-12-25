# Phase 1 threat model

Scoped from `Precision_Arena_Development_Plan_v0.1.md` §3 to what Phase 1 ships: an offline, local practice client.

## Assets
| Asset | Phase 1 control | Remaining limitation |
|---|---|---|
| Practice scores, history and bests | Strict, size-limited parsing; labelled "Local Practice — unverified" | Editable by the player by design (R0 demonstration 1) |
| Replays and diagnostics files | Strict parsing; opt-in; local only | Editable; never trusted as evidence |
| Shipped binaries (exe, PCK, assemblies) | Checked at build time (`check-export`) | No runtime integrity check (R0 demonstration 2) |
| Rules and scoring code | Engine-free, deterministic, golden fixtures | Readable IL; a patched client can score anything locally |
| Release hygiene (no harness, tests, sources, credentials, PDBs) | `check-export` in CI | Covers our outputs only |

## The practice attacker
Has the shipped files and full control of the machine: can read and patch files, assemblies and memory, attach debuggers, change the clock and automate input. Phase 1 does not try to stop this; it keeps the boundaries that later work needs.

## Trust rules
- Everything client-side is untrusted: scores, replays, diagnostics, protection status.
- No client value becomes an official result; ranked play starts on a server (P2).
- `IProtectionSession` status is not proof; `Unprotected` is the truthful Phase 1 state.
- Mouse samples are personal data: opt-in, local, never uploaded.

## R0 observations
Full evidence is in [export_inventory.md](export_inventory.md). Summary of what was measured on builds `20261122T064002Z-50796b8` (debug) and `20261122T064035Z-50796b8` (release):
- The debug export is 201 files and 190.2 MB, the release export 196 files and 196.0 MB; both PCKs are unencrypted (flags `0x2`, 29 entries, 21 one-byte `.cs` placeholders).
- All four `PrecisionArena.*.dll` expose their full type metadata (172 types in total, 13 `res://` script paths in the Client). Release ships no PDBs.
- Flipping one byte in `PrecisionArena.ClientCore.dll` or in the PCK's `project.binary` (on copies) did not stop the exported build: the headless smoke still exited 0. There is no runtime integrity check. Caveat: the flipped DLL byte may sit in code the smoke run never executes, so this shows the absence of an integrity check, not that such damage is harmless.
- The fake personal best demonstration and the visible launches are pending (user).

## Phase 2 · Hosted Ranked Chaos

The [hosted server](../docs/ranked-server-runbook.md) owns the clock, targets, shot decisions, scores and durable board. Treat installed clients, copied packages and all internet peers as untrusted. Local Practice stays offline and separate.

- **Identity and admission.** A forwarded build can reach the same host. Any eligible unblocked account may play. Shared test App ID 480 tickets prove neither private membership nor fair play. Require an explicit Steam `OK`, withdraw a rejected session and apply the block list. Names, build IDs and supplied friend IDs convey no authority. Friends filters standings only.
- **Connections.** Pin the host key on WSS and DTLS. A mismatch stops play. Only pre-bind channel unavailability allows a WSS round. Direct IPv4 limits count a shared NAT as one peer address, so several legitimate users behind it can consume each other's places. Reserve up to 8 TCP sockets per address and 96 total before TLS, with a 10-second handshake limit. WebSockets have separate limits of 4 per address and 64 total.
- **Capacity.** Bound unverified UDP traffic, message and shot rates, round starts, simultaneous rounds (32), leaderboard reads (2) and queued saves. Keep a 1 GiB disk reserve for active rounds. Distributed traffic, connection churn and storage or bandwidth exhaustion can still deny service on a small VM. Monitor the host and close game ingress if necessary.
- **Results and privacy.** Only a confirmed server commit earns an official result. Other players can see standings. The host retains Steam IDs, moderation data and private replays containing round keys and judged inputs. Protect the SQLite files, backups, logs and off-host copies. Keep raw mouse diagnostics local. Restrict SSH and administration to the operator. A compromised host or key can defeat these controls. Preserve the key and board outside releases, refuse missing or unrecognized storage and prevent restores that reverse moderation or erasure. Follow [ranked administration](../docs/ranked-admin.md).
