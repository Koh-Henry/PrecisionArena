# Playtest packages

`pwsh tools/package_playtest.ps1` builds a Windows practice zip. It works offline without the Steam SDK.

- With no arguments, the script exports a fresh release build of the current commit (`export_windows.ps1 -Configuration Release -Preserve`). The working tree must be clean so feedback maps to a commit.
- Use `-BuildId <id>` to package an existing preserved build from `artifacts/baselines/<id>/`.
- Use `-Force` to replace the selected mode's package for that build once validation passes.

The practice zip is `artifacts/playtest/<buildId>/PrecisionArena-Playtest-<sha7>.zip`. Both modes leave a `.sha256` checksum and an extracted copy beside the zip.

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

The rehearsal runs both modes and replaces only Ranked inside a disposable copy. Packaging launches the game headless without signing in or playing a round. Keep the Ranked build local for the [owner checks](../../docs/phase_2_test_checklist.md#packaged-ranked-chaos).

## Package checks

Both modes include the exported game, a mode-specific `HOW-TO-PLAYTEST.txt` with the build ID and `Run with diagnostics.bat`. The script converts both support files to Windows line endings.

Ranked adds only `steam_api64.dll`, `steam_appid.txt` (480) and `ranked_server.json` beside the executable. DevTools checks all game files against the preserved archive, verifies the native SHA-256 and App ID, and uses the game's parser to validate the endpoint and build ID. The script compares the archived endpoint with the requested one.

Both modes require a clean release with a passing export report and matching archive SHA-256. The required files sit at the zip root so Explorer's “Extract All” creates just one folder. The deepest extracted path under Downloads must fit in 220 characters with a 20-character Windows user name.

The packaged game must start headless without errors and print `M2 OK`. The script exits nonzero on failure and prints `PLAYTEST PASS <buildId>` on success.
