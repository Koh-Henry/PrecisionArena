# R1 summary and proposed P3 scope

2026-12-25 · for the Phase 1 handoff ([#30](https://github.com/Koh-Henry/PrecisionArena/issues/30)) · **The scope below is a proposal. Nothing here is approved or started.**

## Results

| Experiment | Result | What it changes |
|---|---|---|
| [NativeAOT](nativeaot_feasibility.md) | **passed** on a small test project; the current game exports but stops before the menu | A realistic option. Four JSON readers and writers must move to source generation first. |
| [Native bridge](native_bridge.md) | **passed**; `/MD` on a clean PC not tested | A small C library built with `/MT` is enough. No engine module is needed. |
| [Custom templates and PCK encryption](custom_template_pck_coverage.md) | **passed** technically | Drop it from P3. It leaves all game code readable, and the pack holds nothing secret. |

## Recommendation

Write a full design for **NativeAOT plus a package integrity check**, and decide on the custom VM only after measuring those two.

- **NativeAOT** removes the readable .NET code in one step, cut the test project from 194 files to 3, and its median start time from 461 ms to 176 ms. No other option tested here covers the game's own code.
- **A package integrity check** gives the native library its first job. Today a changed DLL runs without any warning ([R0](export_inventory.md)). The roadmap's R1 also asks for a manifest and signing design, which these experiments did not cover.
- **The VM has nothing to protect yet.** The roadmap's first workload for it (§6.3) is an integrity or package-policy routine, which does not exist. Its gate also asks for an improvement over a simpler native version, so that version has to come first.

### What this will not do

It makes the client slower to read and change. It does not stop someone determined, and a patched checker can lie. It does nothing against aim automation that runs outside the game. The server still decides every ranked result, and protection status stays a claim, never proof of cheating.

## Proposed first stage

| Step | Work | Done when | Person-weeks |
|---|---|---|---:|
| 1. NativeAOT client | Source-generated JSON in `ReplaySerializer`, `HistoryJson`, `DiagnosticsSerializer` and `RankedConfig`; an AOT export; `check-export` rules for its file list, with PDBs forbidden | A live Steam login and a full ranked round work, replays match the golden files, and the performance baseline is repeated | 1–2 |
| 2. Package integrity | Design, then a signed list of shipped files, checked at start by a small `/MT` library behind `IProtectionSession` | Changed, missing and wrong-version files are reported; practice always works; the server records the status only as a claim | 2–3 |
| 3. Comparison | The same find-and-patch tasks on the ordinary, AOT, and AOT-plus-library builds | A written comparison of effort and cost, and a decision on the VM | 1–2 |

**Later, each needing its own approval:** the VM and module loader (R2), staged loading and build variation (R3), integrated hardening (R4).

**Left out:** PCK encryption, custom templates, an engine module and self-modifying code.

## Revised estimate

| | Roadmap | Now |
|---|---:|---|
| P3 first stage (above) | not split out | 4–7 person-weeks |
| All of P3 | 16–30+ | unchanged until the comparison in step 3 |

These are judgements, not measurements. The experiments took hours, but each stopped at "it can work". They say nothing about how long the VM would take. The largest unknown in the first stage is Steam login under NativeAOT: Steamworks.NET finds Valve's DLL through a path that is empty there. If that can't be solved, step 1 stops and the ordinary export stays.

## Still open

- `/MD` on a PC without the VC++ runtime. It only matters if the library is ever built that way.
- A visible window, a full round, frame times and memory under NativeAOT.
- Who holds the signing key for step 2, and where.
