# Playtest packages

`pwsh tools/package_playtest.ps1` builds a Windows practice zip. It works offline without the Steam SDK.

- With no arguments, the script exports a fresh release build of the current commit (`export_windows.ps1 -Configuration Release -Preserve`). The working tree must be clean so feedback maps to a commit.
- Use `-BuildId <id>` to package an existing preserved build from `artifacts/baselines/<id>/`.
- Use `-Force` to replace the selected mode's package for that build once validation passes.

The practice zip is `artifacts/playtest/<buildId>/PrecisionArena-Playtest-<sha7>.zip`. Each mode leaves a `.sha256` checksum and an extracted copy beside the zip.

## Opt-in NativeAOT research build

The ordinary release remains the default. For [Step 1B](../../research/nativeaot_client.md), install the MSVC x64 build tools and Windows SDK. Use the preserved Windows x64 Release build ID for both package modes.

```powershell
pwsh tools/export_windows.ps1 -Configuration Release -NativeAot -Preserve
$build = (Get-Content artifacts/windows-x64-nativeaot.build-info.json -Raw | ConvertFrom-Json).buildId
pwsh tools/package_playtest.ps1 -BuildId $build
```

Use this same `$build` with the Ranked commands below. The native and ordinary exports have separate output folders. Keep the publish log, symbols, managed linker inputs and build record private. Recheck a native export with `tools/inventory_export.ps1 -Path artifacts/windows-x64-nativeaot -Configuration NativeAot -BuildId $build -NativeInputs "artifacts/baselines/$build/symbols/native-inputs"`. For rollback, select the compatible ordinary release ID.

## Local Ranked playtest

Use a matching game and server build. Set `PRECISION_ARENA_STEAMWORKS` to the [pinned Valve SDK](../../docs/toolchain-manifest.md#steamworks) `redistributable_bin` directory. Reuse the public pin for the server's existing development certificate. Keep the PFX, database and logs private.

```powershell
# After a clean Release export with -Preserve
$build = (Get-Content artifacts/windows-x64-release.build-info.json -Raw | ConvertFrom-Json).buildId
$pin = (Get-Content artifacts/dev-certificate/pin.txt -Raw).Trim()
pwsh tools/package_playtest.ps1 -BuildId $build
pwsh tools/package_playtest.ps1 -Ranked -BuildId $build -ServerHost 127.0.0.1 -ServerPort 7443 -ServerPin $pin
pwsh tools/test_ranked_package.ps1 -BuildId $build -ServerPin $pin
```

The separate archive is `artifacts/ranked-playtest/<buildId>/PrecisionArena-Ranked-Playtest-<sha7>.zip`. All three endpoint switches are required with `-Ranked`. The host must be a bare DNS name or IPv4 address. Use a port from 1 to 65535 and the 64-character lowercase public key pin.

Keep the local Ranked build for the [owner checks](../../docs/phase_2_test_checklist.md#packaged-ranked-chaos).

## Hosted Ranked playtest

Follow the [server runbook](../../docs/ranked-server-runbook.md#activate-or-roll-back) for restricted operator sign-in. Record results in the [Live Steam acceptance checklist](../../docs/phase_2_test_checklist.md#live-steam-acceptance). Wait for owner approval before sharing the zip.

Use the same SDK setup and set `$build` to the preserved Windows Release ID from the server's clean commit. Set `$dns` to the server's approved DNS name or IPv4 address and `$pin` to its public key pin. Keep the server's private key, database and logs out of the package.

```powershell
pwsh tools/package_playtest.ps1 -Ranked -Hosted -BuildId $build -ServerHost $dns -ServerPort 7443 -ServerPin $pin
```

The zip is `artifacts/hosted-playtest/<buildId>/PrecisionArena-Hosted-<sha7>.zip`. Hosted mode requires `-Ranked` and rejects localhost, loopback and wildcard addresses. `-Force` with both switches replaces only the hosted package. Keep it private. A change to the server's public key requires a new package.

Before extracting, run `Get-FileHash <zip> -Algorithm SHA256` in PowerShell and compare the hash with the organizer's checksum. Stop on a mismatch. Use **Extract All**, sign in to Steam and launch `PrecisionArena.exe`. Choose **Ranked** → **Play Ranked Chaos**. After an official result, **Refresh** the board and compare **Top 100** and **Friends**. Other players can see standings. The host retains Steam IDs, results and replays.

## Package checks

For an offline rehearsal use the preserved release ID and run `pwsh tools/test_ranked_package.ps1 -BuildId $build -ServerPin ('a' * 64)`. Require `RANKED REHEARSAL PASS`. Use that test pin only for the rehearsal.

The rehearsal builds all three modes inside a disposable copy. It replaces local Ranked and then hosted Ranked, checking that the other zips stay intact. The hosted fixture uses `arena.example.test`. Packaging launches the game headless without signing in or playing a round.

Each mode includes the exported game, a mode-specific `HOW-TO-PLAYTEST.txt` with the build ID and `Run with diagnostics.bat`. The script converts both support files to Windows line endings.

Ranked adds only `steam_api64.dll`, `steam_appid.txt` (480) and `ranked_server.json` beside the executable. DevTools checks all game files against the preserved archive, verifies the native SHA-256 and App ID, and uses the game's parser to validate the endpoint and build ID. The script compares the archived endpoint with the requested one.

All modes require a clean release with a passing export report and matching archive SHA-256. The required files sit at the zip root so Explorer's “Extract All” creates just one folder. The deepest extracted path under Downloads must fit in 220 characters with a 20-character Windows user name.

The packaged game must start headless without errors and print `M2 OK`. The script exits nonzero on failure and prints `PLAYTEST PASS <buildId>` on success.
