# NativeAOT and ordinary Windows gameplay performance

**2026-12-25 · [Step 1B](nativeaot_client.md) · Local Practice**
Both builds met the 144 FPS target in every measured group. NativeAOT matched the ordinary release at 4.8 ms frame P99 in both primary modes. **The VSync-off run missed the 5% relative limit.** Its frame P99 rose by 20%. All 38 measured clicks resolved. Physical mouse performance remains unverified.

## What ran

The [preserved practice ZIPs and SHA-256 hashes](nativeaot_client.md#what-was-built) are from the same source snapshot. The ordinary build was `20261225T221552Z-c315778` and NativeAOT was `20261225T221457Z-c315778`. Both ran on the reference laptop on AC power with the Turbo plan, Windows 11 build 26300, Core Ultra 9 275HX, NVIDIA GeForce RTX 5070 Ti Laptop GPU and driver 591.91. The game reported OpenGL 3, Godot 4.7.2 stable, .NET 10.0.14, fullscreen 2560 × 1600 at 240 Hz, no FPS cap, sensitivity 1.00, ring cursor and no trail.

For each [baseline configuration](../docs/superpowers/specs/2026-11-19-phase1-export-acceptance-spec.md#performance-and-input-baseline-researchperformance_baselinemd), the ordinary game ran first, then NativeAOT. Each of eight launches used its own extraction, working directory and isolated profile with identical synthetic History. Each exited with code 0. One automated centre click per 60-second round kept the gameplay load light and comparable. Aim, physical mouse polling, motion delivery and hardware input loss were outside this run.

| Run | Arguments after the executable, excluding log path | Discarded warm-up per build | Measured per build |
| --- | --- | --- | --- |
| B1 primary | `--fullscreen -- --diagnostics` | 1 Static | 5 Static, 5 Moving |
| B2 VSync off | `--fullscreen --disable-vsync -- --diagnostics` | 1 Moving | 3 Moving |
| B3 recorder | `--fullscreen -- --diagnostics=samples` | 1 Moving | 3 Moving |
| B4 accumulation off | `--fullscreen -- --diagnostics=samples --input-accumulation=off-during-rounds` | 1 Moving | 3 Moving |

Moving means side-to-side. Of 48 raw attempts, **46 completed the planned workload** including eight warm-ups. Two extra B1 NativeAOT Moving reports remain in the raw data. At 23:12:17 UTC the game aborted with `focusLoss` after 1,909 frame intervals. At 23:22:32 UTC a round completed without automation sending a click. Both were repeated in the same launch. The analysis excludes those two attempts and the eight warm-ups. Process peaks include the entire launch.

## Frame and process time

[DevTools](../tools/DevTools/Bench/BaselineReport.cs) pools histogram counts within each group. Percentiles use the upper boundary of the first bucket reaching the requested rank, capped by the exact maximum. Each process series has one more observation per round than its frame intervals. All 38 selected files matched the originals byte for byte. A separate calculation over the original buckets reproduced all 20 frame and process P99 values.

| Run | Build | Rounds | Intervals | Frame P50 / P95 / P99 / max (ms) | Process P50 / P95 / P99 / max (ms) |
| --- | --- | ---: | ---: | --- | --- |
| B1 Static | Ordinary | 5 | 71,135 | 4.2 / 4.7 / 4.8 / 7.283 | 4.9 / 6.1 / 6.4 / 7.251 |
| B1 Static | NativeAOT | 5 | 71,127 | 4.2 / 4.7 / 4.8 / 7.107 | 4.9 / 6.2 / 6.5 / 6.511 |
| B1 Moving | Ordinary | 5 | 71,292 | 4.2 / 4.7 / 4.8 / 7.197 | 4.9 / 6.1 / 6.3 / 6.895 |
| B1 Moving | NativeAOT | 5 | 71,333 | 4.2 / 4.7 / 4.8 / 16.525 | 4.9 / 6.1 / 6.5 / 12.716 |
| B2 Moving | Ordinary | 3 | 234,566 | 0.74 / 1.1 / 1.5 / 7.824 | 2.3 / 6.3 / 7.2 / 7.297 |
| B2 Moving | NativeAOT | 3 | 221,950 | 0.77 / 1.2 / 1.8 / 8.66 | 2.3 / 6 / 6.8 / 7.074 |
| B3 Moving | Ordinary | 3 | 42,705 | 4.2 / 4.7 / 4.8 / 7.073 | 4.8 / 5.8 / 6.225 / 6.225 |
| B3 Moving | NativeAOT | 3 | 42,707 | 4.2 / 4.7 / 5 / 13.858 | 4.9 / 5.9 / 6.4 / 7.554 |
| B4 Moving | Ordinary | 3 | 42,677 | 4.2 / 4.7 / 4.8 / 6.475 | 4.9 / 6 / 6.4 / 6.431 |
| B4 Moving | NativeAOT | 3 | 42,705 | 4.2 / 4.7 / 4.8 / 7.351 | 4.8 / 6.1 / 6.358 / 6.358 |

Across **912,197 frame intervals** there were zero stalls over 50 ms, zero over 250 ms and zero timing aborts. The longest interval was 16.525 ms on native B1 Moving. The [Phase 3 limits](../docs/superpowers/specs/2026-12-25-phase3-protection-design.md#performance-and-compatibility) apply to frame P99. All five comparisons met 6.94 ms. B1 Static, B1 Moving and B4 were unchanged. B3 increased by 4.17%. B3 minus B1 Moving process P99 was −0.075 ms ordinary and −0.100 ms native. These small differences do not establish a recorder speedup.

**B2 missed the relative target.** With VSync off, P99 rose from 1.5 to 1.8 ms (+0.3 ms, +20%). The three ordinary round P99s were 1.5, 1.5 and 1.4 ms. NativeAOT recorded 1.5, 2.1 and 1.8 ms. Another window was visible over the second native result. That round completed with its shot resolved and no focus abort, so the main comparison includes it.

To check sensitivity I re-pooled the histograms after omitting the same round number from both groups, once for each position. Ordinary stayed at 1.5 ms in all three comparisons. NativeAOT measured 2.0, 1.7 and 1.8 ms respectively. Even omitting round two left a 13.3% increase. This is a reproducible calculation on one pair of launches. A repeat in reverse order would help separate build effects from background load and changes in clock speed. The local analysis is in `b2-sensitivity-20261225T233624Z/sensitivity.md`.

## Input and simulation

All 38 measured shots reached a decision and render submission. Each round reported zero rejected, unresolved, pending-overflow and outstanding post-draw shots. B1 and B2 used timing diagnostics only. In the 12 B3 and B4 rounds the input consistency check passed each time. The recorder counted 12 presses, 12 releases, zero motion events and zero drops. With no motion samples there is no polling interval distribution. The mouse model and rate are unknown. The 125, 500 and 1,000 Hz physical tests remain open.

The next two tables combine modes within each launch. Both callback columns show P50 / P99 from the game input callback in microseconds. Render submission ends at post-draw. These measurements exclude the device and display. Each group has only 3 shots, or 10 for B1, so the shot P99 reflects the slowest observed shot. Presented lag P50, P99 and maximum were equal in each group.

| Launch | Pump P50 / P99 / max (µs) | Pumps advancing 0 / 1 / 2 ticks | To decision (µs) | To submission (µs) | Lag (ticks) | Render CPU / GPU P99 (µs) |
| --- | --- | --- | --- | --- | ---: | --- |
| B1 ordinary | 10 / 40 / 6010 | 70,447 / 71,990 / 0 | 100 / 193 | 4000 / 4518 | 1 | 540 / 3900 |
| B1 NativeAOT | 20 / 50 / 11530 | 70,482 / 71,986 / 2 | 80 / 126 | 4000 / 4520 | 1 | 570 / 3800 |
| B2 ordinary | 10 / 50 / 5269 | 212,972 / 21,597 / 0 | 100 / 110 | 1092 / 1092 | 1 | 520 / 640 |
| B2 NativeAOT | 10 / 70 / 5741 | 200,356 / 21,597 / 0 | 80 / 82 | 890 / 1057 | 1 | 520 / 670 |
| B3 ordinary | 10 / 50 / 1092 | 21,111 / 21,597 / 0 | 180 / 341 | 3800 / 3928 | 1 | 640 / 3900 |
| B3 NativeAOT | 20 / 60 / 996 | 21,117 / 21,589 / 4 | 90 / 137 | 3927 / 3927 | 0 | 690 / 3900 |
| B4 ordinary | 10 / 40 / 1315 | 21,083 / 21,597 / 0 | 220 / 282 | 3867 / 3867 | 1 | 580 / 4100 |
| B4 NativeAOT | 20 / 50 / 1206 | 21,111 / 21,597 / 0 | 80 / 107 | 4000 / 4057 | 1 | 600 / 4100 |

**Keep default accumulation.** Disabling it lowered decision P99 by only 59 µs ordinary and 30 µs native, well below one 8,333 µs tick. Presented lag stayed at one tick ordinary and went from zero to one native. No pump advanced more than two ticks. The separate managed simulation bench in the [game report](nativeaot_client.md#earlier-windowed-spot-check) supports retaining 120 Hz and the current catch-up limits. It recorded worst tick P99 of 300 / 300 / 200 ns at 60 / 120 / 240 Hz respectively, with Chaos included only at 120 Hz.

## Startup and working set

[Startup](../client/app/Main.cs) runs from process start to the first process frame with the menu active. It is one observation per launch. Peak is the highest Windows process peak working set reported by the one-second monitor. The median and maximum at measured round ends describe warmed memory use. They cannot establish a long-term plateau. MB means 1,000,000 bytes. Collection counts and main-thread allocation are the maximum per-round deltas.

| Launch | Menu (ms) | Peak (MB) | End median (MB) | End max (MB) | Gen 0 / Gen 2 | Allocated (bytes) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| B1 ordinary | 5,838 | 373.60 | 372.08 | 373.16 | 1 / 0 | 2,275,192 |
| B1 NativeAOT | 5,151 | 343.36 | 340.72 | 343.34 | 1 / 0 | 2,675,064 |
| B2 ordinary | 6,234 | 369.01 | 363.53 | 368.63 | 1 / 0 | 4,355,328 |
| B2 NativeAOT | 5,165 | 337.39 | 336.91 | 337.06 | 1 / 0 | 4,496,008 |
| B3 ordinary | 6,806 | 367.85 | 364.26 | 367.22 | 0 / 0 | 2,276,960 |
| B3 NativeAOT | 5,297 | 335.57 | 332.17 | 335.09 | 0 / 0 | 2,295,928 |
| B4 ordinary | 5,704 | 368.24 | 364.19 | 367.37 | 0 / 0 | 2,276,832 |
| B4 NativeAOT | 5,408 | 335.86 | 332.20 | 335.09 | 0 / 0 | 2,293,992 |

NativeAOT reached the menu 687, 1,069, 1,509 and 296 ms sooner for B1 through B4, respectively. The peak was 30.25–32.38 MB lower and the median round-end working set 26.62–32.09 MB lower. All four fullscreen pairs were inside the proposed +1 s and +50 MB limits. The [earlier windowed launch](nativeaot_client.md#earlier-windowed-spot-check) exceeded the startup limit by 109 ms in a different test order and under background load. The fullscreen results did not reproduce that miss. Repeated cold launches in both orders would be needed to generalize.

## Recheck the evidence

The local research worktree keeps `artifacts/spikes/step1b/` outside Git. Each `perf-B*-*` directory holds the original game log, memory CSV and private profile. The local `run-fullscreen.ps1` launched B2–B4. `collect-fullscreen.ps1` checks the eight sets, leaves raw reports intact and copies the measured files into a new directory. The verified output is `pair-summary-20261225T235704Z/baseline.md`. To regenerate that report from the selected files, run from the research worktree after building DevTools in Release.

```powershell
$pair = 'artifacts/spikes/step1b/pair-summary-20261225T235704Z'
dotnet tools/DevTools/bin/Release/net10.0/PrecisionArena.DevTools.dll baseline-report "$pair/input" --out "$pair/recheck.md"
```

Both builds completed the same [Ranked Chaos workload](nativeaot_client.md#what-players-saw) on two transports. The [Ranked screen](../client/features/ranked/RankedRoundScreen.cs) runs with practice diagnostics disabled. The four official results and verified replays establish gameplay correctness. They contain no comparable per-frame or shot-latency distributions. No additional runtime protection was introduced or timed in this step.
