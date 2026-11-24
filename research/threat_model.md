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
