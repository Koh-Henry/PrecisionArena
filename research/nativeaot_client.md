# NativeAOT in the Windows game

**[Phase 3 Step 1B](../docs/superpowers/specs/2026-12-25-nativeaot-client-design.md#step-1b-real-game-candidate) · Tested 2026-12-25 · Accepted by the owner 2026-12-26**

The owner accepted Step 1B with the results below. **The ordinary release remains the default.** NativeAOT remains an opt-in Windows x64 candidate. The [Step 2 research build](package_integrity.md) adds package integrity separately. Release selection remains open.

Both exports now open existing History, finish practice and play live Steam Ranked Chaos on both transports. All four completed replays verified after restart. Two checks failed. On Steam exit both games aborted without an award, but the server recorded `connectionLost` instead of `steamInvalid`. With VSync off, NativeAOT frame P99 rose 20% against a 5% limit. The [remaining checks](#remaining-checks) include clean Windows, physical input and Ranked timing.

## Reproduction and data compatibility

The [R1 game](nativeaot_feasibility.md) at `20261225T200517Z-client` still printed `M2 OK` and exited zero on both the binding probe and normal headless launch. With a private profile containing `{"schemaVersion":1,"summaries":[]}`, the latter logged a reflection-disabled exception in `HistoryJson.Parse` through `HistoryStore.Load`, `AppServices` and `Main._Ready`. It never got to the menu. The v1 test also failed with JSON reflection disabled before the fix.

- Both release profiles run [normal startup](../tools/playtest/Test-GameStartup.ps1) as well as the binding probe. The original checks required the post-load protection line, rejected logged errors and checked that the seeded file stayed intact. The [current package checks](../tools/playtest/README.md#package-checks) also require the menu to report one loaded v1 entry in the isolated profile. Rebuild older exports before repeating these checks. Visible gameplay separately verifies the menu.
- Four source-generated metadata contexts cover History, practice replays, diagnostics and Ranked config. The ClientCore and Simulation test hosts disable default JSON reflection. Typed enum converters preserve the wire names. `ReplaySerializer.CreateOptions()` remains available to the server. No schema, rules hash, protocol, authentication, protection claim or dependency lock change.
- The [fixture runner](spikes/nativeaot_contracts/run.ps1) exchanges exact bytes from ordinary to published NativeAOT and back. Run `20261225T222950Z` passed. A separate private exchange with pre-change R1 managed assemblies also passed in both directions. The native runner exercises the shared game code outside Godot. The packaged runs below cover the engine and live services.

| Contract | Evidence |
| --- | --- |
| History, 2 MiB | Valid v1 and v2, best retained, newer and invalid files, size limit, save and reopen. The packaged games also shared a disposable profile across rollback. |
| Replay, 4 MiB | All 12 supported goldens ran with zero mismatches. Decimal-string seeds and enum names retained. Four compact fixtures were compared with canonical indentation. Schema 99 was readable and refused by the runner. Both existing Ranked format 2 fixtures verified and round-tripped byte for byte in the server tests. |
| Diagnostics, 8 MiB | Schema 2 with and without samples round-tripped. Invalid and oversized inputs were rejected. DevTools read both real practice reports. |
| Ranked config, 4,096 bytes | Valid packaged endpoint, size, duplicate, unknown, malformed and invalid value cases. The package script supplies the expected host, port and pin alongside the build ID. A different valid endpoint fails the check. |

## What was built

Source base `feature/r1-spikes` at `125bd95` with the local Step 1B changes. To exercise the clean-build rule without staging the owner's work, a separate local repository with no remote under `artifacts/step1b-local/` recorded snapshot `c31577822d6879c342c4c590c23fb53f6cd32938`. That ID belongs only to the disposable snapshot. It includes the export and runtime changes. Additional test cases, the standalone fixture runner and this report stayed in the research worktree. The archives are local research evidence only.

Windows x64, Godot 4.7.2 .NET `ed1daf0bf`, stock templates, SDK 10.0.403, .NET and ILCompiler 10.0.14. The native release ZIP was **37.84% smaller**. Symbol storage increased substantially.

| Measured item | Ordinary release | NativeAOT release |
| --- | ---: | ---: |
| Preserved ID | `20261225T221552Z-c315778` | `20261225T221457Z-c315778` |
| Shipped export files | 200 | 3 |
| Unpacked bytes | 202,487,919 | 137,582,288 |
| Release ZIP bytes | 81,109,970 | 50,415,088 |
| Practice ZIP bytes | 81,112,732 | 50,417,849 |
| Local Ranked ZIP bytes | 81,266,178 | 50,571,296 |
| Private PDB bytes | 499,800 | 80,225,124 |

| Profile and archive | SHA-256 of the tested ZIP |
| --- | --- |
| Ordinary release | `e1329b37249b0b815f25b660c15e70a76a17fa6a48578f22df3cd32981fdd12f` |
| Ordinary practice | `b51aac3420aac65577bf03f3a201c8e7b1f3cf704c689b9c68509a472bba08bb` |
| Ordinary Ranked | `eb0be8710b878f7e352e301f495e3c112fa6b0dd976d79c213435f0a24cd7059` |
| NativeAOT release | `eb480235b1b2f780daf8eb1c306de9390d48ab41e65e22d13b8aec7e4bd455c3` |
| NativeAOT practice | `5610e818aef1bb3ed32024db23e897a756aa0e0a9ef038afbf232e32e8b61307` |
| NativeAOT Ranked | `4134cc41a5b17f3b0e4f2a0ee8a30ae7db4668e02184f77d3e2bac805f251720` |

The native export contains `PrecisionArena.exe` (109,408,768 bytes), `PrecisionArena.pck` (199,888) and `data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Client.dll` (27,973,632). The DLL is an AMD64 native image. The two repeat exports `20261225T223721Z-c315778` and `20261225T223812Z-c315778` also passed with the same sizes and distinct DLL hashes. Use the inventory for each build. The two repeats did not play the live rounds.

## Export and package checks

1. `-NativeAot` selects only the Windows x64 Release export. GodotSharp and the game assembly are rooted. The first real publish failed when the existing linker warnings were treated as errors. The console wrapper could also wait on stdin. The exporter closes stdin, checks the fresh game MSBuild log for native compilation and errors, checks Godot's log and inspects the output. Debug plus NativeAOT was refused with exit 2. Ordinary release and Debug (`20261225T222700Z-c315778`) still exported after NativeAOT.
2. [28 reviewed method and warning pairs](../tools/nativeaot_warnings.txt) remain visible. Twenty-two concern Godot's dynamic bridges, delegates, debugging or variant handling. Two concern Steamworks.NET assembly location and callback marshalling. Four cover the existing Ranked codec's options-based calls with a generated resolver. The migrated JSON paths produced no new diagnostics. Live tests exercise the common paths only. An unrecognized pair fails the native export.
3. The native checker requires the correct native EXE and DLL, the PCK, an exact inventory and a matching build ID. It verifies SHA-256 against a private build record and runs the release assembly checks on the six actual project DLL inputs from the linker response file. This preserves the release smoke, dependency, optimization and resource checks alongside pack inspection. These records are local build evidence. They provide no signature or runtime enforcement.
4. The clean control passed. Ten modified copies failed individually for a wrong build ID, changed library, managed library replacement, PDB, private map, test DLL, private key file, smoke source, extra DLL or unexpected text file. Unit tests also cover missing or mismatched inputs, smoke types, missing resources and the endpoint check.
5. Both profiles passed practice packaging and the local Ranked rehearsal with replacement and negative controls. Ranked adds the playtest instructions, diagnostics launcher, pinned Steam SDK DLL, App ID 480 file and endpoint. Each rehearsal preserved its practice ZIP. The exact tested branch predates the third-party notices change.
6. The local `origin/main` at `cd6e543` was four commits ahead on its side. To test the overlapping package changes, a disposable three-way merge of the affected files retained the notices and the newer smoke harness. Its 138 DevTools tests, smoke and NativeAOT Ranked rehearsal passed using the preserved native baseline. This did not change either checkout or rebuild the live client against that revision.

## What players saw

Both packages were extracted to private paths and launched from outside the game directory. Steam stayed open during the first gameplay comparison. The separate withdrawal tests below each started with an empty Board.

- **Local Practice.** Each game opened the menu and existing History, completed 60 seconds of Static Click with one deliberate miss and no replay mismatch, saved, and exited with code 0. The ordinary game displayed the native save and original 300-point best, then wrote another result. NativeAOT reopened all three summaries. The practice packages omitted the Steam SDK.
- **Ranked.** With SDK folders absent from the launch PATH and no App ID file in the working directory, each process loaded the packaged `steam_api64.dll`. Both used the existing certificate and public pin on a loopback host, OK-only Steam validation, protocol 3 and the unchanged `none` claim. The disposable Board showed the official result. Top 100 and Friends refreshed, including Steam name lookup. The Friends view had no other ranked friend.
- **Transport.** NativeAOT then ordinary completed one Chaos v1 round each on the Round channel. After a restart with the advertised UDP port unavailable before binding, ordinary then NativeAOT each completed a separate WSS round. Each recorded one deliberate miss. The server confirmed the transport for each round. A separate wrong-pin native copy stopped at the key mismatch with no admission. The next unmodified native launch succeeded.
- **Restart and cleanup.** Across three host processes there were five successful admissions and five disconnects. Two replays verified after the first stop. After the second restart NativeAOT saw its saved best and rank. The final server check recorded four completed rounds, zero aborted, four verified replays, zero failures and one eligible player. Practice History was byte-identical across Ranked play. The disposable database was removed. The owner's playtest data and certificate were left in place.

### Normal Steam exit failed the required classification

I repeated the same shutdown on both exported games during a live channel round. Each time Steam received its normal `-shutdown` command. Each game exited with code 0. On separate disposable databases the server recorded exactly one aborted round, **`connectionLost` instead of `steamInvalid`**, zero completions, zero eligible players and one successfully verified replay. The databases were removed. Each corresponding offline practice ZIP then ran a full Static Click round with Steam closed, saved, retained the 300-point best and exited 0. Steam was reopened both times. The ordinary game signed in after the first reopening.

The ordinary control exited within 296 ms of the shutdown request. The server disconnect was visible by 575 ms and Steam had exited by 4,437 ms. The [Phase 2 dev-client observation](../docs/phase_2_test_checklist.md#operator-retest) took 1.52 seconds. These timings are consistent with the socket closing before the server learns of a withdrawal. They do not establish whether or when the live game received the Steam callback. See the private `withdrawal-status.txt` and `control-exit-status.txt` counters.

The [window close handler](../client/app/Main.cs) awaits [coordinator disposal](../shared/ClientCore/Ranked/RankedCoordinator.cs). [Closing the connection](../shared/ClientCore/Ranked/RankedConnection.cs) requests ticket cancellation and disposes the transport. [SteamworksIdentity](../shared/ClientCore.Steam/SteamworksIdentity.cs) queues that request on its pump. A Steam shutdown callback can also cancel the ticket on the pump. Neither path waits for the remote verifier to observe cancellation.

The [server](../server/PrecisionArena.Server/Connections/PlayerConnection.Settlement.cs) uses the first close event to choose the abort reason. It [accepts withdrawal](../server/PrecisionArena.Server/Connections/PlayerConnection.cs) for a signed-in player only while the connection is ready. The [paired channel test](../tests/Ranked.IntegrationTests/ChannelRoundTests.cs) starts a real loopback round with a test verifier, waits for a target, then closes WSS. When the verifier reports `AuthTicketCanceled` first, the stored reason is `steamInvalid`. Without that callback it is `connectionLost`. Both records are aborted and pass replay audit. This isolates the server decision. The [live withdrawal requirement](../docs/decisions/0003-ranked-server-dotnet-round-channel.md#steam-client-exit-2026-12-25) still failed on both builds. A client-supplied reason cannot replace the server's evidence.

## Cost on the reference laptop

### Fullscreen comparison

The [full B1–B4 results](nativeaot_performance.md) cover 46 planned one-minute rounds across eight launches, including eight discarded warm-ups. The 38 measured rounds produced 912,197 frame intervals, 38 resolved shots and zero timing aborts, overflows or stalls over 50 ms. Two extra attempts were repeated and recorded separately. All 12 rounds with sample recording passed input consistency. One automated click per round cannot establish physical polling or input loss.

| Frame interval P99 | Ordinary | NativeAOT | Change |
| --- | ---: | ---: | ---: |
| B1 Static and Moving, each | 4.8 ms | 4.8 ms | 0% |
| B2 Moving, VSync off | 1.5 ms | 1.8 ms | **+20%** |
| B3 Moving, samples | 4.8 ms | 5.0 ms | +4.17% |
| B4 Moving, samples and accumulation off | 4.8 ms | 4.8 ms | 0% |

All groups met 6.94 ms. Only B2 exceeded the 5% relative limit. Omitting the second round on both builds still gave +13.3%. Turning off accumulation saved less than one tick in both builds. Keep the default.

NativeAOT reached the visible menu 296–1,509 ms sooner in the four fullscreen pairs. Observed peak working set was 30.25–32.38 MB lower. The fullscreen pairs stayed within the proposed startup and memory limits, with the ordinary game launched first each time.

### Earlier windowed spot check

Windows 11 build 26300, NVIDIA GeForce RTX 5070 Ti Laptop GPU, OpenGL 3, driver 591.91, 240 Hz, 1152 × 648 window, VSync enabled, no frame cap, default accumulation, timing diagnostics. **Exploratory only.** One Static Click round per build, NativeAOT first, no warm-up, background test activity, one automated input per round. Physical mouse polling and power mode were uncontrolled.

| Observed measure | Ordinary | NativeAOT |
| --- | ---: | ---: |
| Process start to first menu frame | 4,811 ms | 5,920 ms |
| Frame interval P50 / P95 / P99 | 4.2 / 4.4 / 4.7 ms | 4.2 / 4.4 / 4.7 ms |
| Longest frame interval | 8.932 ms | 6.566 ms |
| Process time P99 | 8.295 ms | 6.523 ms |
| Stalls over 50 ms / unresolved shots | 0 / 0 | 0 / 0 |
| Pump P99 / maximum | 50 / 7,054 µs | 50 / 333 µs |
| Single callback to decision / render submission | 1,767 / 3,721 µs | 182 / 3,948 µs |
| Working set at round end | 290,623,488 bytes | 329,748,480 bytes |

The observed startup increase exceeded the proposed limit by **109 ms**. The working set difference was 39,124,992 bytes at round end. This spot check measured neither peak nor steady-state cost. The samples cannot establish a latency distribution for physical input or a causal startup regression.

Separate alternating headless launches with the same synthetic History and `--quit-after 5` discarded one warm-up per game. Over 12 samples each, launch to exit medians were 456.5 ms ordinary (448.8–460.1) and 265.9 ms native (259.5–272.1). This omits visible rendering. The managed DevTools bench over 20 rounds after three warm-ups reported worst 120 Hz tick P99 300 ns, 30-tick pump P99 800 ns and the expected backlog abort. It measures shared simulation only.

## Repeat the checks

Use the [pinned toolchain](../docs/toolchain-manifest.md) plus MSVC x64 build tools with the Windows SDK. Set `PRECISION_ARENA_GODOT` to the .NET console executable. Run package rehearsals on a clean snapshot with the existing development certificate's public pin and the pinned Steam SDK. Keep all credentials, private symbols and logs local.

```powershell
pwsh tools/test.ps1 || $(throw 'Tests failed')
dotnet test tests/Ranked.IntegrationTests --filter FullyQualifiedName~Closing_wss_mid_channel_round || $(throw 'Channel test failed')
pwsh tools/smoke.ps1 || $(throw 'Smoke failed')
pwsh research/spikes/nativeaot_contracts/run.ps1 || $(throw 'NativeAOT contract checks failed')
pwsh tools/export_windows.ps1 -Configuration Release -NativeAot -Preserve || $(throw 'NativeAOT export failed')
$aot = (Get-Content artifacts/windows-x64-nativeaot.build-info.json -Raw | ConvertFrom-Json).buildId
pwsh tools/export_windows.ps1 -Configuration Release -Preserve || $(throw 'Release export failed')
$ordinary = (Get-Content artifacts/windows-x64-release.build-info.json -Raw | ConvertFrom-Json).buildId
foreach ($id in $aot, $ordinary) {
    pwsh tools/package_playtest.ps1 -BuildId $id || $(throw "Practice packaging failed for $id")
    pwsh tools/package_playtest.ps1 -Ranked -BuildId $id -ServerHost 127.0.0.1 -ServerPort 7443 -ServerPin $pin || $(throw "Ranked packaging failed for $id")
    pwsh tools/test_ranked_package.ps1 -BuildId $id -ServerPin $pin || $(throw "Rehearsal failed for $id")
}
pwsh tools/clean_machine.ps1 -BuildId $aot || $(throw 'Clean-machine preparation failed')
```

Windows locked restore and eight suites passed **1,967 tests** with two intentional fixture-writer skips. Coverage gates and the network gate build passed. The seven Linux CI suites on Ubuntu 26.04 under WSL passed **1,831 tests** with the same two skips. Linux used cached packages and a temporary ICU path. DevTools also passed 136 tests in Release on Windows. The Release server built and Godot smoke passed.

The final runs include both channel closure cases. In a separate negative control in a disposable Linux copy, withholding the verifier notification made exactly the withdrawal case fail with `connectionLost`. The original test file was restored before the full run.

The research worktree's ignored `artifacts/spikes/step1b/` holds the original failure, contamination reports, `windows-order.log`, `linux-order.log`, `smoke.log`, package and integration rehearsals, anonymous host counters, `windowed.md` and `startup-223224/times.csv`. The tested snapshot's `artifacts/baselines/<buildId>/` holds the release ZIP, `windows-x64-release.{build-info,inventory,check}.json` and private symbols. For NativeAOT, keep `symbols/native-inputs/native-build.json` and its inputs with the build. The latest export path can point to a later repeat. Match preserved IDs and hashes above.

## Remaining checks

1. **Clean Windows.** The harness prepared `artifacts/clean-machine/20261225T221457Z-c315778/sandbox.wsb` inside the snapshot. This host had no available Windows Sandbox or accessible clean VM. Run the isolated release check and the extracted practice ZIP on a clean Windows x64 installation without the development runtime. Verify a visible menu, History and a complete practice round with Steam closed. Check Ranked separately with Steam installed and the matching host.
2. **Steam exit.** Trace the timing of the window close, Steam shutdown callback, ticket cancellation and transport disposal in a disposable game build. Recheck against the [Phase 2 checklist](../docs/phase_2_test_checklist.md). Keep the server authoritative. No award and a verified abort passed on both profiles. The required withdrawal reason failed. Hosted acceptance and unlicensed-account cases remain separate.
3. **Performance.** Repeat B2 in reverse order under controlled background load to investigate the [relative regression](nativeaot_performance.md#frame-and-process-time). Check physical motion, polling and loss with a known mouse. The automated workload is complete. The [Ranked screen](../client/features/ranked/RankedRoundScreen.cs) disables practice diagnostics, so the four completed Ranked rounds provide no matched frame or input timing. Measure both transports separately with a local timing capture that leaves account data and input coordinates out.

Rollback uses the preserved compatible ordinary package. Keep the same player files, server policy and Board. No data migration is required.
