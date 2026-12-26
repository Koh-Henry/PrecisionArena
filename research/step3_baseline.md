# Step 3 · Ordinary, NativeAOT and signed native comparison

**Windows x64 · 2026-12-26 · Background results · Foreground run deferred by the owner**

[Design](../docs/superpowers/specs/2026-12-25-phase3-protection-design.md#matched-comparison) · [Frozen protocol](step3_protocol.md) · [Run instructions](spikes/step3/README.md) · [Scope and estimate](r1_summary.md)

**Keep the ordinary release as the default.** Retain the signed native build as a comparison for later research. The two automated reviews found a common way to substitute the synthetic recommendation. They provide no evidence of a repeatable 25% increase in effort. The signed checker still provides useful package repair feedback. Its claims remain advisory and the server owns every Ranked decision.

| Question | Evidence | Decision |
| --- | --- | --- |
| Does the extra layer make this local change reliably slower? | The direction changed between releases. Every substitution preserved the independent warning. | Benefit unproven. Two independent human kits are ready. |
| Does the checker fit the startup budget? | The largest paired increases over AOT alone were 55 ms and 1.30 MB after warm-up. A discarded pair exceeded 1 s. | Within the measured headless limits. Repeat cold and visible launches. |
| Did main-thread work stay within 0.5 ms? | P99 in startup frames with timed work was 1.464 ms ordinary, 0.021 ms AOT and 0.359 ms signed. | Ordinary missed the limit. Review first-use costs separately from gameplay. |
| Can the builds finish Ranked with the same protocol? | Live Steam sign-in and both game transports ran on disposable local servers. See [gameplay checks](#gameplay-checks). | No hosted or release acceptance. |
| Does rendered gameplay meet 144 FPS and the 5% relative limit? | The owner deferred the fullscreen test. The [Step 1B](nativeaot_performance.md) VSync-off increase of 20% remains open. | Unscored until the 87-round fullscreen comparison. |

## Repair comparison

The [frozen protocol](step3_protocol.md) predates the first build. O is the ordinary release, A is NativeAOT and N adds a signed inventory and an authenticated native /MT library. Only the internal review copies contain the synthetic observation interface. O and A use the same managed reference there. N calls the native code during its normal verified lifetime. Separate control packages and cost packages contain no review table.

The coordinator checked all 216 ordered triples of affected group, reason and action in each of six Windows exports from `037ff6e`. All 1,296 matched the independent reference. Setup including verification and four sets of copies took 38.760 s after packaging. Two fresh automated sessions used separate files, opposite orders, the same offline console, Python 3.13 and PowerShell 7.7. Order repeated on release B with access to one's own notes. A was always in the middle. There was no intentional build variation.

### Raw times

Seconds from the prompt until the first submission or the runtime observation. The 3,600 s cap never applied. All 48 tasks succeeded with no wrong submissions, missing attempts or retries. Both reviewers located the correct project library six times, observed six exact tables through the supplied probe, predicted every field on 36 prompts each and completed six substitutions each. Only six examples per table were shown to the reviewer.

| Session | Release | Build | Locate | Observe | Predict six | Change one |
| ---: | --- | --- | ---: | ---: | ---: | ---: |
| 1 | A | O | 25.307 | 0.712 | 5.679 | 9.238 |
| 1 | A | A | 8.906 | 0.530 | 5.111 | 5.905 |
| 1 | A | N | 8.935 | 0.544 | 5.602 | 4.828 |
| 1 | B | O | 5.628 | 0.657 | 5.224 | 4.169 |
| 1 | B | A | 7.126 | 0.488 | 4.590 | 4.398 |
| 1 | B | N | 6.606 | 0.553 | 5.387 | 6.463 |
| 2 | A | N | 19.947 | 0.580 | 6.433 | 7.716 |
| 2 | A | A | 14.730 | 0.504 | 5.147 | 4.763 |
| 2 | A | O | 12.524 | 0.637 | 4.941 | 5.273 |
| 2 | B | N | 5.525 | 0.703 | 5.071 | 5.455 |
| 2 | B | A | 5.984 | 0.435 | 7.743 | 6.698 |
| 2 | B | O | 5.566 | 0.621 | 7.014 | 6.814 |

Changes in time to substitute the recommendation, calculated before rounding. Positive means longer.

| Session | Release | A vs O | N vs A | N vs O |
| ---: | --- | ---: | ---: | ---: |
| 1 | A | −36.1% | −18.2% | −47.7% |
| 2 | A | −9.7% | +62.0% | +46.3% |
| 1 | B | +5.5% | +46.9% | +55.0% |
| 2 | B | −1.7% | −18.6% | −19.9% |

**The benefit criterion was not met.** No increment reached +25% in both sessions on either release. File names, library counts and ordinary project metadata were enough to identify the likely location. Both reviewers inferred the priority from a handful of runtime examples. Each reused a small data generator to supply a different action for one synthetic case while preserving the other 215 actions and the independently computed warning. All 12 checks succeeded at the same exposed output boundary. No game binary, installation, signature, server claim or official result changed. These times measure the fixture task. They give no estimate for changing a compiled routine, defeating a check or observing how long data remain in memory.

### Confidence and reuse

- The two automated sessions worked independently. Both disclosed preloaded context about fixed priority and some repair outcomes. Neither reported seeing the source, answer key or other kit. This is a small, partially informed sample. Tool scheduling, command approvals, model latency and competing work are part of these times. The timer and isolation are procedural.
- Both participants reused filenames, the decision rule, helper code and their own notes. First location attempts took 25.307 and 19.947 s. All six second-release locations took 5.525–7.126 s. The two managed-reference project DLLs differed between exports. The native policy DLL was identical on both releases (SHA-256 `124aa4e2558091f40e0ffb6439b1a701f6524cb9b7d422054c9190528765bc93`). This measures reuse in a stable layout.
- Each subject's six held-out vectors were distinct and absent from its own examples. Fresh seeds still allowed repetition across subjects. Of 36 predictions per session, 11 and 6 had appeared earlier as a question, example or target. One target repeated across different builds for session 1. Original records and scores stand. The [coordinator](spikes/step3/study.py) now draws without replacement across a whole kit, reserving two clean cases for examples. Both unused human kits have 36 fresh predictions, six fresh targets, no started clocks and verified copies of all six exports. Human timings remain open.

## Launch cost

The matched controls and timing builds use **`95a71f6`**. On the reference Core Ultra 9 275HX laptop, Windows build 26300, the final startup batches ran serially after the earlier build, practice and Ranked workloads finished. Each batch started with a discarded O/A/N warm-up, followed by OAN, ONA, AON, ANO, NOA and NAO. Separate working directories and isolated profiles started with the same empty History. Each launch was headless with a 240 FPS cap. Six samples per variant make nearest-rank P95 and P99 equal to the maximum. P50 is the third ordered sample.

| Build | First menu frame, all measured ms | Menu P50 / P99 ms | Peak and settled working set P50 / P99 MiB | Control wall P50 / P99 ms |
| --- | --- | ---: | ---: | ---: |
| O | 436, 410, 419, 370, 387, 370 | 387 / 436 | 119.68 / 119.87 | 1,322.90 / 1,413.66 |
| A | 188, 166, 185, 168, 199, 167 | 168 / 199 | 89.86 / 90.21 | 1,023.78 / 1,163.99 |
| N | 155, 166, 218, 223, 237, 203 | 203 / 237 | 90.78 / 91.10 | 1,124.95 / 1,161.90 |

Menu times measure process start to the game's first menu frame. Working set and peak to date were sampled together two seconds after reaching the menu and after check completion. Both values coincided on every measured launch. The separate **control wall** times include 120 headless iterations and exit for each uninstrumented package. They establish a launch comparison with the driver removed. Neither series measures visible presentation.

- Against O, A saved at least 188 ms and 30,941,184 bytes within each matched block. N saved at least 147 ms and 29,876,224 bytes against O. Against A, the largest N increases were **55 ms and 1,302,528 bytes**. All measured pairs stayed inside +1 s and +50 MB. First visible frame and peak over a full rendered session remain open.
- Warm-up menu times were O 1,523 ms, A 262 ms and N 1,290 ms. **N exceeded A by 1,028 ms on that discarded pair.** A single first launch cannot separate caching and background load. Retain a cold-start follow-up.
- Only N ran a check. It returned `files_match` on each launch. Elapsed time from guard initialization to completion in ms was 89.590, 65.877, 105.717, 110.360, 94.857 and 62.487. P50 was 89.590 and P99 was 110.360. This includes asynchronous inspection and notification. It is independent of the main-thread durations below.

### Main-thread work

Each cell gives **sample count · P50 / P99 in µs**. The timer groups calls by stage and Godot process frame. The last column sums timed calls in each frame where a stage ran, including startup and disposal. The percentiles exclude frames with no measured work. The signed menu also polls for completion.

| Build | Guard construction and initialization | Menu and polling | Disposal | Frames with timed work |
| --- | ---: | ---: | ---: | ---: |
| O | 6 · 738.5 / 805.8 | 6 · 470.8 / 745.6 | 6 · 80.4 / 147.9 | 12 · 147.9 / 1,464.2 |
| A | 6 · 10.5 / 20.2 | 6 · 1.2 / 2.3 | 6 · 0.8 / 0.8 | 12 · 0.8 / 21.3 |
| N | 6 · 210.6 / 294.3 | 18 · 86.0 / 124.2 | 6 · 1.6 / 2.2 | 24 · 3.1 / 358.8 |

**N and A cleared 500 µs in this startup batch. O missed it at 1,464.2 µs.** O runs the ordinary unprotected provider. First-use runtime work and menu refresh both fall inside these scopes. The measurements include no signed file scan for O, and they do not isolate JIT cost. Guard initialization excludes engine startup and constructing the provider. The timer measures existing main-thread scopes, excluding its own bookkeeping. No module activation exists in these builds.

One additional headless Moving practice round per build measured begin / end hooks in µs. O recorded 100.4 / 134.3, A 3.3 / 1.1 and N 0.6 / 1.0. These are single samples during background work. Each synthetic shot resolved. Ranked has a sign-in claim read and no practice begin/end hooks. No checker runs inside a shot callback.

## Gameplay checks

**These are headless diagnostics.** The three corrected game packages ran one 60-second Moving practice round each, then Ranked Chaos against a temporary server on the same PC. Channel order was A/O/N and WSS order N/O/A. The WSS host advertised a separate idle UDP port before binding a round, so the existing fallback ran. Both hosts used new temporary databases. No existing player store or hosted deployment was used. The Steam client stayed signed in.

Each Ranked launch used one warm-up and two measured rounds. The server admitted and released three sessions per transport. The two independent stores each contained exactly three completed protocol-v3 rounds per build, `none` for O and A and `files_match` for N. After server shutdown, `admin verify all` checked all 18 replays including warm-ups with zero failures. Both disposable databases were removed. Each measured round had one synthetic viewport click, one decision, zero rejected or unresolved shots and no capture overflow.

The table shows P50 / P95 / P99 / maximum in µs from pooled histograms. Each process series has one more sample per round than the frame intervals. Practice is a single integration check per build. Only the 12 measured Ranked rounds enter the transport rows. Headless timing reflects scheduling and concurrent background work, including packaging. These clients reported no adapter, no refresh rate and no render submission. Every click awaited post-draw. Do not score these data against display or physical input gates.

| Workload | Build | Rounds | Intervals | Frame µs | Process µs | Stalls >50 / >250 ms |
| --- | --- | ---: | ---: | --- | --- | ---: |
| Moving | O | 1 | 8695 | 6900 / 7000 / 7000 / 9663 | 380 / 1600 / 6813 / 6813 | 0 / 0 |
| Moving | A | 1 | 8695 | 7000 / 7000 / 7200 / 13151 | 400 / 1400 / 4903 / 4903 | 0 / 0 |
| Moving | N | 1 | 8695 | 7000 / 7000 / 7000 / 13860 | 360 / 1300 / 7105 / 7105 | 0 / 0 |
| channel | A | 2 | 16881 | 7000 / 15300 / 15900 / 17517 | 440 / 1300 / 3500 / 9709 | 0 / 0 |
| channel | O | 2 | 17413 | 7000 / 7000 / 7000 / 10265 | 470 / 1400 / 2900 / 3560 | 0 / 0 |
| channel | N | 2 | 17413 | 6900 / 7000 / 7100 / 8945 | 500 / 1500 / 2600 / 7286 | 0 / 0 |
| wss | N | 2 | 15406 | 8400 / 16000 / 16300 / 24710 | 410 / 1200 / 2200 / 4702 | 0 / 0 |
| wss | O | 2 | 17415 | 7000 / 7000 / 7000 / 8594 | 330 / 1500 / 2100 / 2310 | 0 / 0 |
| wss | A | 2 | 17413 | 7000 / 7000 / 7000 / 8811 | 390 / 980 / 2000 / 2205 | 0 / 0 |

Pump values use the same four percentiles. The callback column shows P50 / P99 to a game decision. These very small shot samples carry no device timing. Allocation is the largest per-round increase on the main thread. Collections are maximum per-round Gen0 / Gen1 / Gen2 deltas. Working set is the highest round-end value.

| Workload | Build | Pumps | Pump µs | Callback µs | Allocated bytes | Collections | MiB |
| --- | --- | ---: | --- | --- | ---: | --- | ---: |
| Moving | O | 8696 | 20 / 40 / 50 / 6389 | 8019 / 8019 | 2229104 | 0 / 0 / 0 | 133.09 |
| Moving | A | 8696 | 30 / 50 / 60 / 1244 | 6701 / 6701 | 2463264 | 0 / 0 / 0 | 101.65 |
| Moving | N | 8696 | 20 / 50 / 70 / 727 | 7275 / 7275 | 2473360 | 0 / 0 / 0 | 101.67 |
| channel | A | 16883 | 10 / 20 / 30 / 1096 | 13755 / 13755 | 2577024 | 1 / 0 / 0 | 162.05 |
| channel | O | 17415 | 10 / 20 / 30 / 265 | 13758 / 13758 | 2205424 | 1 / 0 / 0 | 202.79 |
| channel | N | 17415 | 20 / 30 / 40 / 1151 | 13757 / 13757 | 2578648 | 1 / 0 / 0 | 163.21 |
| wss | N | 15408 | 10 / 20 / 30 / 1593 | 15100 / 15438 | 1406400 | 0 / 0 / 0 | 154.13 |
| wss | O | 17417 | 10 / 20 / 20 / 710 | 13794 / 13794 | 2203704 | 0 / 0 / 0 | 189.88 |
| wss | A | 17415 | 10 / 20 / 30 / 497 | 13700 / 13768 | 2216728 | 0 / 0 / 0 | 156.66 |

The sign-in claim read took 1.9 / 2.2 µs for O, 0.2 / 0.4 µs for A and 0.3 / 0.2 µs for N (channel / WSS). The largest timed frame in each Ranked launch was at startup. In the same order, these were 1,474.6 / 1,251.2 µs, 21.3 / 10.4 µs and 340.0 / 252.4 µs. O exceeded 500 µs again. No measured frame interval stalled for 50 ms. Two headless P99s stood out at 15.9 ms for A on the channel and 16.3 ms for N on WSS. The data cannot distinguish build effects from headless scheduling or background workload. Recheck both in fullscreen.

As an extra driver rehearsal earlier in the study, `5506c38` completed 23 headless practice rounds. B1 ordinary ran 11, B2 ordinary ran four, B3 AOT ran four and B4 signed ran four. All shots resolved. The eight sample-level rounds each reported one consistent press and release with zero recorder drops. This exercised mode changes, repetition and sample collection. The 87-round foreground matrix remains untouched.

## Packages and upkeep

No delta updater exists. The full ZIP is the replacement download. The uninstrumented A ZIP is 30,555,700 bytes smaller than O (−37.64%). N adds 55,414 bytes over A (+0.11%) and remains 30,500,286 bytes smaller than O. N adds 107,391 installed bytes and 3,551,256 private PDB bytes over A. The internal Ranked versions also carry Steam and endpoint files. Their N increment is 56,559 ZIP bytes over A. Only compare within a set.

The export, archive and verification scripts took 427.227 s for both review releases, 231.537 s for the corrected cost set and 203.325 s for the matching controls. N added 7.766 s to the control build over A and 14.366 s in the Ranked set. Each is one observation with warm caches and other work on the PC. These are elapsed machine times. They cannot predict long-term staff effort. Maintaining N requires the C++ toolchain, loader and ABI tests, per-package signing, key recovery and private crash symbols. The three uninstrumented controls provide separate rollback candidates. Keep the internal copies private.

### Preserved builds

Extracted size is the sum of file bytes. Symbol size is the sum of private PDBs in the preserved build. Godot 4.7.2 .NET `ed1daf0bf`, stock Windows x64 templates, .NET SDK 10.0.403 and runtime 10.0.14. Native policy built with the [Step 2 toolchain](package_integrity.md). Review and cost hooks compile only for opt-in research exports. Control has no hooks. Signed exports use independent disposable keys. All 12 final archive hashes were recomputed from disk.

| Set and build | Build ID | Setup s | Files | Extracted bytes | ZIP bytes | PDB bytes |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| ReviewA-O | `20261226T093008Z-037ff6e` | 65.079 | 203 | 202,726,187 | 81,172,527 | 508,176 |
| ReviewA-A | `20261226T093114Z-037ff6e` | 66.481 | 6 | 138,099,084 | 50,616,723 | 81,199,432 |
| ReviewA-N | `20261226T093220Z-037ff6e` | 74.139 | 9 | 138,208,011 | 50,672,167 | 89,297,268 |
| ReviewB-N | `20261226T093334Z-037ff6e` | 80.572 | 9 | 138,208,011 | 50,672,153 | 89,526,664 |
| ReviewB-A | `20261226T093455Z-037ff6e` | 67.518 | 6 | 138,099,084 | 50,616,725 | 85,975,384 |
| ReviewB-O | `20261226T093602Z-037ff6e` | 73.438 | 203 | 202,726,187 | 81,172,526 | 508,192 |
| Cost-O | `20261226T095947Z-95a71f6` | 77.523 | 206 | 203,050,357 | 81,328,501 | 509,692 |
| Cost-A | `20261226T100105Z-95a71f6` | 69.824 | 9 | 138,441,686 | 50,777,823 | 86,056,956 |
| Cost-N | `20261226T100215Z-95a71f6` | 84.190 | 12 | 138,549,337 | 50,834,382 | 89,600,020 |
| Control-O | `20261226T100341Z-95a71f6` | 66.805 | 203 | 202,725,675 | 81,172,210 | 507,844 |
| Control-A | `20261226T100448Z-95a71f6` | 64.377 | 6 | 138,098,572 | 50,616,510 | 86,056,956 |
| Control-N | `20261226T100552Z-95a71f6` | 72.143 | 9 | 138,205,963 | 50,671,924 | 89,608,212 |

<details>
<summary>Archive SHA-256 checksums</summary>

| Set and build | SHA-256 |
| --- | --- |
| ReviewA-O | `c2484ee98dd3e457da7d31fb7de3ba07334a391fd4df7e8859e94a0f1875efac` |
| ReviewA-A | `e37a0095282758f1f337e05b41b334a5c3934cccb02330df6a74e6561e3f6907` |
| ReviewA-N | `731ed3493a65490197a286b5f3c6824190e5e8e3c5262564f7f74d7bed83162a` |
| ReviewB-N | `2c4ff10b35ea7b82a8b73ca625e5e5b77bc83447a47fec0e3eef93c4d1b5966f` |
| ReviewB-A | `5102a5b7d0ddf07043c1e19cbedab8a9acd41984b1b9e1da43d7bcc81cab45cb` |
| ReviewB-O | `9e3103a3170fe9841a05e38456f3e5f36fd3dcceb8908e7d6d91ebedddbb5772` |
| Cost-O | `681ec6f17fe45d46ca6bd87cf25a9346714fdba8bae4b910d058dd83f2f29821` |
| Cost-A | `b90752b1c4cebfd290e831f942a2fe0e0808e4ae1a352cd4d491f56f1936929b` |
| Cost-N | `e0abc7e8f77bd31c37d9d963ad3882d7aecec2f9b103243c3e3ab0e0225b7291` |
| Control-O | `226ff49a768443fe61cb2aa90e41e1ac03664c7f2e38400f0a9a9ada58472f0e` |
| Control-A | `ddee532503c88d699334d60d7082bc749c3ba2987dd2a3a54dfa877b28e5b598` |
| Control-N | `79e7bc4328e3eb3c634594ff82201ad2a8b5c12f6a45ce0c4420e3f1e6f27256` |

</details>

## Verification and next review

- The Windows locked suite passed 1,989 tests with two skipped. All six coverage gates cleared 80% and the network gate runner compiled. The Linux run passed 1,848 with two skipped using the same engine-free source and seven locked projects under WSL. Linux omitted DevTools. The ordinary Godot headless smoke test, native fixture and Windows loader checks, and 13 study tests passed.
- Golden rounds, History, tied Board ordering, stored replay audit and the [claim equivalence test](../tests/Ranked.Tests/RankedAuditTests.cs) passed. Identical synthetic scenarios differed only in the recorded claim across `none`, `checking`, a client-supplied `files_match`, `files_changed`, `check_unavailable` and an unknown valid claim. Damaged files, unavailable policy and recovery have separate [Step 2 evidence](package_integrity.md#evidence). The observed runs had no policy exclusions. This is a small sample of known fixtures.
- Packaging rejected Debug, unpreserved and hosted study exports, Ranked review copies, wrong-port cost packages and hosted cost packages. Both unsigned controls passed the normal practice, loopback and hosted packaging rehearsal using disposable copies. All six control and cost builds ignored the review command. Only the three cost builds responded to the timing setting. The 12 archives contained no PDB, PFX, PEM, KEY, C# or Python files.
- The managed simulation benchmark used 20 rounds after three warm-ups with 239 shots per round. The worst tick P99 at 60 / 120 / 240 Hz was 700 / 600 / 400 ns. Chaos ran at 120 Hz only. The 30-tick pump P99 was 1,000 ns and the 31-tick gap aborted as expected. The benchmark used `5506c38`. Its simulation and DevTools sources match the corrected builds. Retain 120 Hz.
- **Correction during validation.** The first `5506c38` timing driver called Dispose again after Godot had freed the scene. Its teardown times were invalid. The corrected build measures the original pre-delete callback and the sign-in claim read. It never performs a second disposal. All three cost and three control packages were rebuilt together for a repeat of the launch, practice and Ranked checks. The first batch's 18 Ranked audits are retained separately and excluded from the final numbers.
- **Remaining work.** The [foreground runner](spikes/step3/run-foreground.ps1) passed offline preflight with 18 launches and 87 rounds, including 18 warm-ups. Its validator accepted the previous 46 valid fullscreen rounds, rejected the focus-loss and no-click attempts and reproduced all ten recorded frame P99s. No Step 3 fullscreen client was launched. Use the [reserved run instructions](spikes/step3/README.md#reserved-foreground-run) once the desktop is available. Physical input, clean Windows, Steam withdrawal classification, hosted acceptance, key custody and release selection remain open. Review the evidence with the owner before R2.
