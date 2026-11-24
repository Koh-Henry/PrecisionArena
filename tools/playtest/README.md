# Playtest packages

`pwsh tools/package_playtest.ps1` builds a zip to send to external playtesters:

- **With no arguments:** it exports a fresh release build of the current commit (`export_windows.ps1 -Configuration Release -Preserve`). The working tree must be clean, so tester feedback always maps to a commit.
- **`-BuildId <id>`:** packages an existing preserved build from `artifacts/baselines/<id>/` instead.
- **`-Force`:** replaces an existing package for the same build.

The result lands in `artifacts/playtest/<buildId>/`:
- `PrecisionArena-Playtest-<sha7>.zip` to send;
- its `.sha256` checksum;
- the unzipped folder, for a local try.

The script exits non-zero with `PLAYTEST FAIL: …` when any check fails, and prints `PLAYTEST PASS <buildId>` when all of them pass.

**What goes in the zip** (at its root, no top folder):
- the game;
- `HOW-TO-PLAYTEST.txt` (from this folder, with the build ID filled in);
- `Run with diagnostics.bat`.

**Checks before you send it:**
- The build must be a clean release build, and its export zip must match the recorded SHA-256.
- The required files must sit at the zip's root.
- The deepest path after Explorer's "Extract All" into Downloads must be at most 220 characters, assuming a 20-character user name. Windows' limit is 260.
- The packaged game must start headless without errors.

**Why there's no top folder:** a tester once couldn't launch the game, with "Windows cannot access the specified device, path, or file". Explorer's "Extract All" had nested the zip's own top folder inside another, and the extra level pushed paths past Windows' limit.

**Editing the files:** edit the guide or the launcher here; the script converts them to Windows line endings when packaging.
