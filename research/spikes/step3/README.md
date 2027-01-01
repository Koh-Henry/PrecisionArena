# Run the Step 3 comparison

Read the [frozen protocol](../../step3_protocol.md) before scheduling a review or taking measurements. The [baseline report](../../step3_baseline.md) identifies the measured commits and any limitations. Keep all generated files under ignored `artifacts/` on a private Windows x64 machine. They include unreleased game copies, paths, diagnostics, test data and timing records.

## Prepare matched exports

Use PowerShell 7.5+, CPython 3.10+, the [pinned toolchain](../../../docs/toolchain-manifest.md), stock Windows templates, the x64 C++ tools and a clean worktree. Set `PRECISION_ARENA_GODOT` and `PRECISION_ARENA_STEAMWORKS` as for the [playtest scripts](../../../tools/playtest/README.md). Use the existing local development certificate. Replacing it invalidates the loopback packages. Never use hosted endpoints, production keys or a shared database.

Run from the worktree root. Use a new directory for each batch. The example assumes that the certificate lives in this worktree. With a separate build worktree, pass the existing absolute certificate directory and keep both the build records and their original ZIP paths available.

~~~powershell
$lab = 'research/spikes/step3'
$cert = (Resolve-Path 'artifacts/dev-certificate').Path
$batch = Join-Path $PWD ('artifacts/spikes/step3/' + [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'"))
dotnet restore PrecisionArena.sln --locked-mode
dotnet build tools/DevTools -c Release --no-restore
dotnet build server/PrecisionArena.Server -c Release --no-restore
python -B -m unittest discover -s $lab
pwsh -NoProfile -File "$lab/build.ps1" -Set Review -Output "$batch/review"
pwsh -NoProfile -File "$lab/build.ps1" -Set Cost -CertificateDirectory $cert -Output "$batch/cost"
pwsh -NoProfile -File "$lab/build.ps1" -Set Control -Output "$batch/control"
~~~

Stop on any failed command. For a Ranked run, stage the [server SDK library](../../../docs/toolchain-manifest.md#steamworks) from `$env:PRECISION_ARENA_STEAMWORKS/win64/steam_api64.dll` alongside the server under `server/PrecisionArena.Server/bin/Release/net10.0/`. The driver checks the SHA-256 of that library and all three packaged copies. No driver starts or closes the Steam client.

`build.ps1` preserves one build per label, checks its identity and the playtest archive checksum, then records size and elapsed time including verification and packaging. O is ordinary, A is NativeAOT, N is signed NativeAOT with the native policy. N uses a different ephemeral test key for each build. All three sets have distinct purposes.

- **Review** creates six offline packages. Only these internal builds include the synthetic table command. N uses the existing authenticated loader. O and A call the same managed reference.
- **Cost** creates three internal Ranked packages targeting `127.0.0.1:7443`. Only these builds understand `PA_COST_RUN`. They generate game-local input and collect measurements. There is no desktop automation.
- **Control** produces regular offline packages. They have neither study feature. Their process time includes 120 headless iterations and exit. Never compare that duration directly with time to the menu.

## Coordinate the offline reviews

~~~powershell
python -B "$lab/study.py" prepare "$batch/review" "$batch/panels"
~~~

The coordinator checks six complete runtime tables before preparing two automated and two human folders. Only give each participant their own folder, beginning with [REVIEW.md](REVIEW.md). Keep the keys, preflight directory, other kits, source and results out of sight. Use the same tools and instructions for everyone. Have each participant record any prior knowledge before starting. Do not publish or send a kit through a public channel.

The console keeps state on disk and uses a monotonic clock across invocations. Stay on one machine without rebooting or suspending. Time includes tool calls. At the cap, submit the current attempt and record the timeout. Preserve failed attempts and partial sessions. The local clock and answer isolation rely on cooperation. The procedure cannot establish what an uncooperative participant inspected. Keep notes between releases. The revised sampler reserves six distinct clean inputs for predictions and draws all damaged cases without replacement within a kit.

Score completed folders locally with the original key in their parent folder.

~~~powershell
python -B "$lab/study.py" score "$batch/panels/auto1"
python -B "$lab/study.py" score "$batch/panels/auto2"
# After independent participants have finished
python -B "$lab/study.py" score "$batch/panels/human1"
python -B "$lab/study.py" score "$batch/panels/human2"
~~~

Each change requires agreement between the runtime check saved as `runtime_ok` and the independent reference. Disagreement is `inconclusive`. A missing or non-boolean verdict, including one absent from an older record, is `missing`. Either result makes the affected pairs inconclusive. Preserve the original records without filling in verdicts.

`threshold` describes a single elapsed-time ratio. Apply the full decision rule in the protocol, including alternative routes and prior knowledge. Keep human and automated outcomes separate.

## Background checks

All commands below are headless. Launch profiles and working directories are isolated. A run never replaces an existing results directory. Prepare the Release tools first.

~~~powershell
python -B "$lab/cost.py" startup "$batch/cost" "$batch/startup"
python -B "$lab/report.py" startup "$batch/startup"
python -B "$lab/cost.py" control "$batch/control" "$batch/untouched"
python -B "$lab/report.py" control "$batch/untouched"
python -B "$lab/cost.py" single "$batch/cost" "$batch/single"
python -B "$lab/report.py" single "$batch/single"
~~~

The optional live rehearsal uses Steam authentication with a signed-in test account, free loopback TCP/UDP 7443 and a new temporary host per transport. It takes about 20 minutes. Only the game and server use Steam. The WSS run exercises the existing pre-bind fallback. The host counts sign-ins and releases in memory, then checks the committed protocol, build, terminal state, transport and claim before replay verification. Keep only aggregated audit counts. The temporary store is removed on exit.

~~~powershell
python -B "$lab/cost.py" ranked "$batch/cost" "$batch/ranked" --certificate "$cert/ranked-dev.pfx"
python -B "$lab/report.py" ranked "$batch/ranked"
~~~

## Reserved foreground run

The default and `-PlanOnly` check the files, public pin, SDK hashes, power and schedule offline. Neither starts a game or host.

~~~powershell
pwsh -NoProfile -File "$lab/run-foreground.ps1" -Source "$batch/cost" -CertificateDirectory $cert -PlanOnly
~~~

Reserve the reference laptop uninterrupted for about 100 minutes. Use AC, Turbo, the RTX 5070 Ti Laptop GPU and 2560 × 1600 at 240 Hz. Record the display driver and any overlays or capture tools. Finish all other load tests. Leave Steam signed in and free both 7443 ports. Only after the owner makes the desktop available, use the same command with `-Run` in place of `-PlanOnly`. Avoid mouse movement, focus changes and Escape. No script changes power settings, steals focus back or disables physical input.

The runner creates a fresh `artifacts/spikes/step3/foreground-<UTC>` directory, starts 18 fullscreen clients in order and checks 87 rounds. Each launch discards one warm-up. The 69 measured rounds include 57 practice and 12 Ranked rounds. The driver stops on invalid evidence. Preserve the partial directory and record the interruption, including focus losses and any repeats. Use a fresh directory for a repeat. Keep the original results even if a later attempt is faster.

The report compares A/O, N/A and N/O within each block of three launches. It checks the largest paired increase for menu time (1,000 ms), settled memory, startup peak and, where sampled, whole-session peak (50,000,000 bytes each). It reports stage and touched-frame P99 against 500 µs. The touched-frame series retains the complete lifecycle, including warm-up hooks. The separate begin and end measurements exclude warm-ups.

`results.json` holds initialization and stage timings. Each foreground launch also records Windows working set and peak to date every second in `memory.csv`. The peak includes the warm-up and ends at the last poll before exit. `baseline.md` contains pooled frame distributions, stalls, pump, input, render, allocation, GC and working-set details. `summary.json` checks the measured copies against originals and independently merges frame buckets. It scores the absolute and relative frame gates separately only in foreground mode. Read the scores even after a successful run. Completion verifies the data, and a budget miss remains a miss. The synthetic click cannot measure physical polling, device loss or screen presentation.
