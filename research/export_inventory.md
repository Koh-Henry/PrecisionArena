# R0 — Export inventory and exposure

| Field | Value |
|---|---|
| Date / time box / time spent | 2026-11-22 / 0.5 day / about 1.5 h |
| Toolchain | Godot 4.7.2 .NET (ed1daf0bf), .NET SDK 10.0.403, runtime 10.0.14 |
| Build IDs | debug `20261122T064002Z-50796b8`, release `20261122T064035Z-50796b8` (`artifacts/baselines/`) |
| Question | What does an ordinary export ship and expose, and which routines need protection? |
| Result | partial — demonstration 1 and visible launches pending (user) |

## Inventory
| Config | Files | Bytes | Zip SHA-256 | PCK entries | PCK flags |
|---|---|---|---|---|---|
| debug | 201 | 190,198,681 | `0c01c138e59dc099aeb8d3f5d11e97162b779a62b7e2cd4e3bddb93e1e6c7119` | 29 | `0x2` |
| release | 196 | 195,989,317 | `7b71448840241964ecdecd07526a139991747c9bd4f9c933b77e06173b229124` | 29 | `0x2` |

Origins: `PrecisionArena.exe` (+ debug's console wrapper) is the Godot template; `PrecisionArena.pck` holds the scene, project settings, icon, caches and 1-byte script placeholders; `data_…/` holds our four assemblies, `GodotSharp.dll`, deps/runtimeconfig and the bundled .NET 10 runtime.

Both PCKs are format 4, engine 4.7.2, 7,252 bytes, file base 112, directory at 5,248. 21 of the 29 entries are `.cs` placeholders, each 1 byte. Both builds are from a clean tree (not `-dirty`) and both passed `check-export` and the exported `--m0-smoke`.

## What is exposed
- Managed IL with full type, member and string metadata in all four `PrecisionArena.*.dll` (`devtools inspect` on the release assemblies: Client 74 types and 13 `res://` script paths, ClientCore 48 types, Protocol 11 types, Simulation 39 types; the last three contain no `res://` paths). All four report optimizations enabled; they are not obfuscated, so every type name (for example `RulesetHash`, `ReplayValidator`, `HistoryStore`) is readable.
- The PCK is unencrypted (flags `0x2`); every entry is listed by path. Scripts are placeholders, but the scene and `project.binary` (783 bytes, magic `ECFG`) are readable.
- PDBs: debug ships four; release ships none (kept in `artifacts/symbols/<id>/` and under `artifacts/baselines/<id>/symbols/`).

## Tamper demonstrations
| Demonstration | Expected | Observed |
|---|---|---|
| Fake personal best in `practice_history_v1.json` | Accepted (editable practice data) | pending (user) |
| One byte flipped in `PrecisionArena.ClientCore.dll` (copy) | Crash, load failure or silent acceptance | headless: exit 0, `M2 OK` with the unchanged ruleset hash `ec6769ea…056c`, no warning (silent acceptance); visible launch pending (user). Flipped offset 36096 of 72192 (0xD4 to 0x2B) |
| One byte flipped in the PCK's `project.binary` (copy) | Crash, load failure or silent acceptance | headless: exit 0, `M2 OK`; stderr only `Unicode parsing error … Invalid UTF-8 leading byte (8b)`, no integrity error (silent acceptance); visible launch pending (user). Flipped offset 4855 (file base 112 + entry offset 4352 + 391, 0x74 to 0x8B) |

Method: copies of `artifacts/windows-x64-release` under a scratchpad folder (deleted afterwards), run with `--headless --log-file <file> -- --m0-smoke`, killed after 60 s (neither run hit the limit). The release folder itself was never modified. The single flipped byte in the DLL may sit in data the smoke path never executes, so acceptance there shows the absence of an integrity check, not that the code is unaffected.

## Decision
Phase 1 protects no routine: everything client-side is untrusted, and practice is labelled unverified. Candidates carried to R1 and the P3 handoff: session-gated evidence (scores that count only through a server session), integrity of shipped assemblies and the PCK (hash or signature checked at start), and an `IProtectionSession` that reports truthfully when nothing is protecting. AOT viability: see `nativeaot_feasibility.md`.
