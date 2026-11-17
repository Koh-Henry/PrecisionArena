# Toolchain manifest (M0)

Recorded 2026-11-08 on the macOS dev machine. **M0 is not complete**: the Windows clean-machine run has not been done (see "Remaining").

## Host

| Item | Value |
|---|---|
| OS / arch | macOS 27.0.1, arm64 (Apple M3) |
| .NET SDK | 10.0.403 (user-local `~/.dotnet`, installed via `dotnet-install.sh`; Homebrew cask needs sudo) |
| .NET runtime | Microsoft.NETCore.App 10.0.14 |
| Target framework | `net10.0` |
| Godot editor | 4.7.2.stable.mono.official.ed1daf0bf (macOS universal), `~/Applications/Godot_mono.app` |
| `Godot.NET.Sdk` | 4.7.2 (resolved by the client csproj; the matching nupkg also ships inside the editor at `Contents/Resources/GodotSharp/Tools/nupkgs`) |
| Renderer | Compatibility (`gl_compatibility`) |
| PowerShell | 7.6.9 (`~/.powershell`) — not yet used; scripts are M1 |
| Env | `PRECISION_ARENA_GODOT` -> editor binary; `DOTNET_ROOT`, `PATH` in `~/.zshrc` |
| SDK pin | `global.json`: 10.0.403, `allowPrerelease:false`, `rollForward:disable` |

## Downloaded artifacts

SHA-256 computed locally after download. **Not compared against the publisher's checksum file.**

| Artifact | Source | SHA-256 |
|---|---|---|
| `godot.zip` (Godot_v4.7.2-stable_mono_macos.universal.zip) | github.com/godotengine/godot-builds, tag 4.7.2-stable | `8af3977b60d2c59802f7c8ff1914b3ca02a5e294f7381fc1104ee777e33cbbd8` |
| `tpl.tpz` (Godot_v4.7.2-stable_mono_export_templates.tpz) | same release | `92f8681e349ef1f90891b792da95e3b2b0bd1ed610b78018c58feb2d87e15a9d` |
| `pwsh.tgz` (powershell-7.6.9-osx-arm64.tar.gz) | github.com/PowerShell/PowerShell | `a1c7e98ac403da4be5ba75c1c5855af272de7787a91d478c4267466fe58fc1af` |
| .NET SDK 10.0.403 | dot.net/v1/dotnet-install.sh, channel 10.0 | not recorded (script-managed) |

Files are kept in `~/godot-dl/`. Templates installed to `~/Library/Application Support/Godot/export_templates/4.7.2.stable.mono/` (includes `windows_{debug,release}_x86_64[_console].exe`).

## Projects

- `shared/Simulation/PrecisionArena.Simulation.csproj` — `Microsoft.NET.Sdk`, no Godot reference, no packages. Contains only `M0Probe` (replaced by real rules in M2).
- `client/PrecisionArena.Client.csproj` — `Godot.NET.Sdk/4.7.2`, one `ProjectReference` to Simulation. `Main.cs` has an `[Export]` property, a `[Signal]`, and calls `M0Probe.Add`.

## Results (macOS)

| Step | Command | Result |
|---|---|---|
| Restore + build | `dotnet build client/PrecisionArena.Client.csproj` | Succeeded, 0 warnings, 0 errors |
| Import | `Godot --headless --path client --import` | Completed |
| Run (headless) | `Godot --headless --path client -- --m0-smoke` | Exit 0; `M0 OK: library sum=42, runtime=10.0.14, os=macOS`; signal received |
| Run (windowed) | `Godot --path client -- --m0-smoke` | Exit 0; Compatibility renderer on OpenGL 4.1 / Metal (Apple M3); `M0 OK` printed |
| Unit tests | — | None exist yet; xUnit arrives in M1 |

## Windows x64 debug export

Command: `Godot --headless --path client --export-debug "Windows Desktop" ../artifacts/windows-x64-debug/PrecisionArena.exe`

Result: exit 0, 197 files, 181 MB, in `artifacts/windows-x64-debug/` (git-ignored). Includes `PrecisionArena.Simulation.dll`, `PrecisionArena.Client.dll`, `GodotSharp.dll`, and a bundled .NET 10 runtime (`coreclr.dll`, `hostfxr.dll`, `System.*.dll`), so no separately installed runtime should be needed. That last point is unproven until run on Windows.

| File | SHA-256 |
|---|---|
| `PrecisionArena.exe` | `d275675752772545e6e348a6573348a336b9f5a4940ed195ce51a8f0e3f3bf04` |
| `PrecisionArena.pck` | `8cc990c6526fcb01a87db2b7c568e665d12cfc70dca0f9be3e3fec6d297b635f` |
| `data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Client.dll` | `219c35b69aec7c79e0e1c2c11e08ba09d9fe23941655c83400f4639553c49bf9` |
| `data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Simulation.dll` | `573967e47506af269f3f2e5f2fdd9c719f56d508a1426179c723f4fab9e39a82` |

## Windows x64 release export (M0 review, 2026-11-16)

Command: `Godot --headless --path client --export-release "Windows Desktop" ../artifacts/windows-x64-release/PrecisionArena.exe`

Result: exit 0, no errors, 196 files, 187 MB, in `artifacts/windows-x64-release/` (git-ignored). It has no console wrapper. `PrecisionArena.Simulation.dll` and the bundled .NET runtime are included. **Not yet run on Windows.**

| File | SHA-256 |
|---|---|
| `PrecisionArena.exe` | `2f726a87096a02136cce145cd166d68e96e693e6fd97cfa4a47b013ee272b9ef` |
| `PrecisionArena.pck` | `8cc990c6526fcb01a87db2b7c568e665d12cfc70dca0f9be3e3fec6d297b635f` |
| `data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Client.dll` | `5dd65da4ec4a8dcfbad5f2a6ac60562d5582f8f640f0bd6c4bcfda149d67684e` |
| `data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Simulation.dll` | `36503d090baf3b67b5961482d3c3307de5c497e9d84003237ef29c5c9f8e3802` |

The M0 review also mapped the client's solution `Release` configurations to `ExportRelease`, the only release configuration Godot.NET.Sdk defines. Before this they built as `Debug`. `dotnet build client/PrecisionArena.Client.sln -c Release` succeeds.

## Deviations from the plan

1. **`client/PrecisionArena.Client.sln` added.** Godot's C# exporter refuses to export unless a `.sln` named after the project sits beside `project.godot`; the first export produced no assemblies without it. The plan's root `PrecisionArena.sln` is deferred to M1, which should decide whether both coexist.
2. `Directory.Build.props`, `.editorconfig`, `.gitattributes`, lock files and `packages.lock.json` are M1; not created.
3. Mac-side only: the plan's scripts are PowerShell for Windows; commands above were run by hand.

## Remaining for M0 acceptance

- [ ] Run the exported build on a **Windows x64 machine without the editor, SDK or .NET runtime**: copy the whole output folder, run `PrecisionArena.console.exe -- --m0-smoke`, expect `M0 OK` and exit code 0. Record Windows version and result here.
- [ ] Compare download hashes to the publisher's checksums.
- [x] Windows x64 release export from macOS (see above). Running it on Windows is still pending, together with the debug build.
