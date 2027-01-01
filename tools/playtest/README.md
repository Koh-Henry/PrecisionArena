# Playtest packages

`pwsh tools/package_playtest.ps1` builds a Windows practice zip. It works offline without the Steam SDK.

- With no arguments, the script exports a fresh release build of the current commit (`export_windows.ps1 -Configuration Release -Preserve`). Packaging requires a clean tree. Git must report both the commit and the working tree status, including untracked files even when local Git settings hide them.
- Use `-BuildId <id>` to package an existing preserved build from `artifacts/baselines/<id>/`.
- Use `-Force` to replace the selected mode's package for that build once validation passes. The publisher renames the old directory first and restores it if moving the replacement fails.

The practice zip is `artifacts/playtest/<buildId>/PrecisionArena-Playtest-<sha7>.zip`. Each mode leaves a `.sha256` checksum and an extracted copy beside the zip.

Run the examples as PowerShell 7 scripts from the repository root. Stop on any failure. For each successful package, record the **zip path and SHA-256** printed under `PLAYTEST PASS <buildId>`. A repeated build ID can leave an earlier archive on disk. `RANKED REHEARSAL PASS` covers temporary copies only and cannot establish which archive is ready to distribute.

## Opt-in NativeAOT research build

The ordinary release remains the default. For [Step 1B](../../research/nativeaot_client.md), install the MSVC x64 build tools and Windows SDK. Use the preserved Windows x64 Release build ID for both package modes.

```powershell
pwsh tools/export_windows.ps1 -Configuration Release -NativeAot -Preserve || $(throw 'NativeAOT export failed')
$build = (Get-Content artifacts/windows-x64-nativeaot.build-info.json -Raw | ConvertFrom-Json).buildId
pwsh tools/package_playtest.ps1 -BuildId $build || $(throw 'Practice packaging failed')
```

Use this same `$build` with the Ranked commands below. The native and ordinary exports have separate output folders. Keep the publish log, symbols, managed linker inputs and build record private. Recheck a native export with `tools/inventory_export.ps1 -Path artifacts/windows-x64-nativeaot -Configuration NativeAot -BuildId $build -NativeInputs "artifacts/baselines/$build/symbols/native-inputs"`. For rollback, select the compatible ordinary release ID.

## Signed research packages

The [Step 2 report](../../research/package_integrity.md) describes the fixed Windows x64 layout and the limits of this check. Use a clean research checkout and the same prerequisites as for NativeAOT. Each command exports a separate build. The signing key exists in the running PowerShell process only. Keep these private test packages separate from release distribution.

~~~powershell
pwsh tools/package_integrity.ps1 || $(throw 'Signed practice packaging failed')
pwsh tools/package_integrity.ps1 -Ranked -ServerHost 127.0.0.1 -ServerPort 7443 -ServerPin $pin || $(throw 'Signed Ranked packaging failed')
pwsh tools/package_integrity.ps1 -Ranked -Hosted -ServerHost arena.example.test -ServerPort 7443 -ServerPin $pin || $(throw 'Signed hosted packaging failed')
~~~

For Ranked use the SDK and public certificate pin described below. The reserved hosted example tests packaging without a live service. Use only the approved host and matching pin for an actual playtest. Select a package by the build ID printed after `PLAYTEST PASS`. Archives include the manifest and detached signature. The neighbouring SHA-256 file covers the completed archive.

~~~powershell
pwsh tools/test_policy.ps1 || $(throw 'Policy checks failed')
pwsh tools/test_integrity_package.ps1 -BuildId $build || $(throw 'Signed package rehearsal failed')
~~~

The first command builds local test libraries and exercises the client loader. It requires a PowerShell runtime that can load .NET 10 assemblies. Set `$build` to the selected signed build ID for the second command. Keep the matching baseline, DevTools Release build and Ranked SDK available. The rehearsal requires the replacement signer to be rejected with exit 3 and checks that the archive and checksum are byte-identical. It then damages disposable copies and verifies menu startup and recovery.

If the game reports changed files, verify the organizer's archive checksum and extract the entire known-good ZIP into a new empty directory. Preserve History and settings. When the executable cannot start, use the same recovery process. To change the endpoint, signer or a shipped file, export a new build. Roll back using a complete compatible package.

## Local Ranked playtest

Use a matching game and server build. Set `PRECISION_ARENA_STEAMWORKS` to the [pinned Valve SDK](../../docs/toolchain-manifest.md#steamworks) `redistributable_bin` directory. Reuse the public pin for the server's existing development certificate. Keep the PFX, database and logs private.

```powershell
# After a clean Release export with -Preserve
$build = (Get-Content artifacts/windows-x64-release.build-info.json -Raw | ConvertFrom-Json).buildId
$pin = (Get-Content artifacts/dev-certificate/pin.txt -Raw).Trim()
pwsh tools/package_playtest.ps1 -BuildId $build || $(throw 'Practice packaging failed')
pwsh tools/package_playtest.ps1 -Ranked -BuildId $build -ServerHost 127.0.0.1 -ServerPort 7443 -ServerPin $pin || $(throw 'Ranked packaging failed')
pwsh tools/test_ranked_package.ps1 -BuildId $build -ServerPin $pin || $(throw 'Disposable rehearsal failed')
```

The separate archive is `artifacts/ranked-playtest/<buildId>/PrecisionArena-Ranked-Playtest-<sha7>.zip`. All three endpoint switches are required with `-Ranked`. The host must be a bare DNS name or IPv4 address. Use a port from 1 to 65535 and the 64-character lowercase public key pin.

Keep the local Ranked build for the [owner checks](../../docs/phase_2_test_checklist.md#packaged-ranked-chaos).

## Hosted Ranked playtest

Follow the [server runbook](../../docs/ranked-server-runbook.md#activate-or-roll-back) for restricted operator sign-in. Record results in the [Live Steam acceptance checklist](../../docs/phase_2_test_checklist.md#live-steam-acceptance). Wait for owner approval before sharing the zip.

Use the same SDK setup and set `$build` to the preserved Windows Release ID from the server's clean commit. Set `$dns` to the server's approved DNS name or IPv4 address and `$pin` to its public key pin. Keep the server's private key, database and logs out of the package.

```powershell
pwsh tools/package_playtest.ps1 -Ranked -Hosted -BuildId $build -ServerHost $dns -ServerPort 7443 -ServerPin $pin || $(throw 'Hosted packaging failed')
```

The zip is `artifacts/hosted-playtest/<buildId>/PrecisionArena-Hosted-<sha7>.zip`. Hosted mode requires `-Ranked` and rejects localhost, loopback and wildcard addresses. `-Force` with both switches replaces only the hosted package. Keep it private. A change to the server's public key requires a new package.

Before extracting, run `Get-FileHash <zip> -Algorithm SHA256` in PowerShell and compare the hash with the organizer's checksum. Stop on a mismatch. Use **Extract All**, sign in to Steam and launch `PrecisionArena.exe`. Choose **Ranked** → **Play Ranked Chaos**. After an official result, **Refresh** the board and compare **Top 100** and **Friends**. Other players can see standings. The host retains Steam IDs, results and replays.

## Package checks

Run `pwsh tools/test_playtest_checks.ps1` on Windows for synthetic checks of startup, profile isolation, Git failures, forced publication rollback and wrong-signer handling. It uses the Windows .NET Framework C# compiler for a small stand-in executable and requires no game export, Steam SDK or service.

For an offline rehearsal use the preserved release ID and run `pwsh tools/test_ranked_package.ps1 -BuildId $build -ServerPin ('a' * 64)`. Require `RANKED REHEARSAL PASS`. Use that test pin only for the rehearsal.

The rehearsal builds all three modes inside a disposable copy. It replaces local Ranked and then hosted Ranked, checking that the other zips stay intact. The hosted fixture uses `arena.example.test`. Packaging launches the game headless without signing in or playing a round.

Each mode includes the exported game, a mode-specific `HOW-TO-PLAYTEST.txt` with the build ID and `Run with diagnostics.bat`. The script converts both support files to Windows line endings.

Ranked adds `steam_api64.dll`, `steam_appid.txt` (480) and `ranked_server.json` beside the executable. DevTools checks all game files against the preserved archive, verifies the native SHA-256 and App ID, and uses the game's parser to compare the archived host, port, pin and build ID with the request. Packaging also rejects local and wildcard addresses for hosted builds. The rehearsal independently reads each archived selection.

All modes require a clean release with a passing export report and matching archive SHA-256. The required files sit at the zip root so Explorer's “Extract All” creates just one folder. The deepest extracted path under Downloads must fit in 220 characters with a 20-character Windows user name.

Normal startup runs headless with a 60-second deadline and a fresh profile for both application-data variables. The game checks `user://` against `PA_STARTUP_DATA_DIRECTORY` before opening settings or History. Each run must print `M2 OK` and the expected protection status, log no errors, load the [frozen v1 entry](history-v1.json) and leave its bytes intact. The menu must report `PA menu history v1 count=1`. Only an intact Ranked package must also print the exact line `PA Ranked menu ready v1`. If a preserved export predates the required signals, create a new export from the matching sources.

## Internal Step 3 packages

The [comparison runner](../../research/spikes/step3/README.md) explicitly selects preserved study copies. These go to separate `internal-playtest` and `internal-ranked-playtest` directories with an `INTERNAL-` filename prefix. Review copies are offline. Ranked cost copies are restricted to the disposable host at `127.0.0.1:7443`. Keep them out of playtester distribution. Normal packaging and the default release stay unchanged.
