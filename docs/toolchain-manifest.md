# Toolchain manifest (M0)

Recorded 2026-11-08 on the macOS dev machine; Windows host and publisher checksums added in piece C. **M0 is not complete** until the clean-machine run (C1 Task 7).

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
| PowerShell | 7.6.9 (`~/.powershell`), used by `tools/*.ps1` |
| Env | `PRECISION_ARENA_GODOT` -> editor binary; `DOTNET_ROOT`, `PATH` in `~/.zshrc` |
| SDK pin | `global.json`: 10.0.403, `allowPrerelease:false`, `rollForward:disable` |

## Host (Windows, since 2026-11-17)

| Item | Value |
|---|---|
| OS / arch | Windows 11 Pro build 26200, x64 (ASUS ROG Strix SCAR 16, Intel Core Ultra 9 275HX) |
| .NET SDK / runtime | 10.0.403 / Microsoft.NETCore.App 10.0.14 |
| Godot editor | 4.7.2.stable.mono.official.ed1daf0bf, `E:\DevTools\GODOT\4.7.2-dotnet\` (byte-identical to the published zip: console exe `2445d009…`, editor exe `45336315…`) |
| PowerShell | 7.7.0 for `tools/*.ps1`; Windows PowerShell 5.1.26100 for the clean-machine checker |
| Env | `PRECISION_ARENA_GODOT` (user level) → the console editor; CI sets it from `tools/install_godot.ps1` |

## Publisher checksums (Windows archives)

`pwsh tools/install_godot.ps1 … -CheckPublisherSums` on 2026-11-22: both archives match `SHA512-SUMS.txt` from the `4.7.2-stable` release.

| Archive | SHA-256 (pinned in `tools/godot-pins.json`) | SHA-512 (publisher) |
|---|---|---|
| `Godot_v4.7.2-stable_mono_win64.zip` | `a2a48473a7414c5f19fab690518caebb738c09ef9601f6bd2388676a7f53b3c0` | `79229fd1…3d0367757` (match) |
| `Godot_v4.7.2-stable_mono_export_templates.tpz` | `92f8681e349ef1f90891b792da95e3b2b0bd1ed610b78018c58feb2d87e15a9d` | `bb5c41d7…e2ff6bd5a` (match) |

## Downloaded artifacts

SHA-256 computed locally after download. **Not compared against the publisher's checksum file.** The Windows archives were later compared (see "Publisher checksums" above); the artifacts below, including the macOS archive, remain uncompared.

| Artifact | Source | SHA-256 |
|---|---|---|
| `godot.zip` (Godot_v4.7.2-stable_mono_macos.universal.zip) | github.com/godotengine/godot-builds, tag 4.7.2-stable | `8af3977b60d2c59802f7c8ff1914b3ca02a5e294f7381fc1104ee777e33cbbd8` |
| `tpl.tpz` (Godot_v4.7.2-stable_mono_export_templates.tpz) | same release | `92f8681e349ef1f90891b792da95e3b2b0bd1ed610b78018c58feb2d87e15a9d` |
| `pwsh.tgz` (powershell-7.6.9-osx-arm64.tar.gz) | github.com/PowerShell/PowerShell | `a1c7e98ac403da4be5ba75c1c5855af272de7787a91d478c4267466fe58fc1af` |
| .NET SDK 10.0.403 | dot.net/v1/dotnet-install.sh, channel 10.0 | not recorded (script-managed) |

Files are kept in `~/godot-dl/`. Templates installed to `~/Library/Application Support/Godot/export_templates/4.7.2.stable.mono/` (includes `windows_{debug,release}_x86_64[_console].exe`).

## Projects

`PrecisionArena.sln` holds the projects below. All use `Microsoft.NET.Sdk` and `net10.0` unless noted. Package versions are the exact pins in each `.csproj`.

- `shared/Simulation` — the engine-free rules, targets, scoring and replays. No packages.
- `shared/Protocol` — the engine-free session and ranked messages. No packages.
- `shared/ClientCore` — the game's engine-free session, settings, persistence and ranked client logic. References Simulation and Protocol.
- `shared/ClientCore.Channel` — the game's side of the round channel. References ClientCore and Protocol; `BouncyCastle.Cryptography` 2.7.0.
- `shared/ClientCore.Steam` — the game's Steam adapter. References ClientCore; `Steamworks.NET.AnyCPU` 2026.165.3.
- `client/PrecisionArena.Client.csproj` — `Godot.NET.Sdk/4.7.2`, referencing the five `shared/` libraries.
- `server/PrecisionArena.Ranked` — engine-free ranked rounds, board and replay audit. References Simulation.
- `server/PrecisionArena.Server` — the ranked server, `Microsoft.NET.Sdk.Web`. References Ranked and Protocol; `BouncyCastle.Cryptography` 2.7.0, `Microsoft.Data.Sqlite` 10.0.16, `Steamworks.NET.AnyCPU` 2026.165.3.
- `tools/DevTools` — command-line export checks, inspection, benchmark and baseline report.
- `tools/RankedBot` — a bot that plays ranked rounds. `tools/RankedDevClient` — a command-line client that plays them through Steam.
- `tests/Simulation.Tests`, `tests/Protocol.Tests`, `tests/ClientCore.Tests`, `tests/ClientCore.Steam.Tests`, `tests/DevTools.Tests`, `tests/Ranked.Tests`, `tests/Server.Tests`, `tests/Ranked.IntegrationTests` — xUnit test projects, each with the four packages listed under "M1 packages".
- `tests/Ranked.TestSupport` (shared ranked test helpers), `tests/Ranked.NetworkGate` (the network gate run), `tests/DevTools.Fixtures/FakeClient` and `FakeGodotSharp` (stand-in assemblies for the DevTools tests).

`research/spikes/steam_check/SteamCheck.csproj` is a research spike outside the solution.

## Results (macOS)

| Step | Command | Result |
|---|---|---|
| Restore + build | `dotnet build client/PrecisionArena.Client.csproj` | Succeeded, 0 warnings, 0 errors |
| Import | `Godot --headless --path client --import` | Completed |
| Run (headless) | `Godot --headless --path client -- --m0-smoke` | Exit 0; `M0 OK: library sum=42, runtime=10.0.14, os=macOS`; signal received |
| Run (windowed) | `Godot --path client -- --m0-smoke` | Exit 0; Compatibility renderer on OpenGL 4.1 / Metal (Apple M3); `M0 OK` printed |
| Unit tests (M1) | `pwsh tools/test.ps1` | Exit 0; Simulation 3 passed and Protocol 3 passed, both at 100% line coverage (gate is 80%, and it fails at zero measured lines) |
| Locked restore (M1) | `dotnet restore PrecisionArena.sln --locked-mode` | Passes, including after a Godot export |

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

## M1 packages

These versions were resolved with `dotnet add package` on 2026-11-16 and pinned exactly as `[x.y.z]`.

| Package | Version | Projects |
|---|---|---|
| `Microsoft.NET.Test.Sdk` | 18.12.0 | Simulation.Tests, Protocol.Tests |
| `xunit` | 2.9.3 | Simulation.Tests, Protocol.Tests |
| `xunit.runner.visualstudio` | 4.0.1 | Simulation.Tests, Protocol.Tests |
| `coverlet.msbuild` | 10.1.1 | Simulation.Tests, Protocol.Tests |

## Restore and test gates

The eight test projects, Server, RankedDevClient, ClientCore.Channel and ClientCore.Steam commit `packages.lock.json`. The default `pwsh tools/test.ps1` restores the solution with `--locked-mode`. The Linux CI job uses `pwsh tools/test.ps1 -LinuxCI` to restore each of its seven test projects in locked mode and run them without coverage.

The Godot client uses the pinned `Godot.NET.Sdk/4.7.2` without a project lock file. Debug adds `GodotSharpEditor` and Windows export adds the `win-x64` runtime identifier, so one portable lock would fail with NU1004. ClientCore.Channel and ClientCore.Steam use separate, locked `packages.win-x64.lock.json` files for that export.

Every test invocation needs a fresh TRX with at least one executed test. The default command checks 80% line coverage separately for Simulation, Protocol, ClientCore, ClientCore.Steam, DevTools, Ranked and ClientCore.Channel. The complete Server and Ranked integration suites run without instrumentation. The Channel report comes from a second run of `ChannelTransportTests` against a loopback server, excluding the latency measurement. Count those cases only once when reporting suite totals.

The Windows job also runs `pwsh tools/test_playtest_checks.ps1` with disposable package fixtures. RankedDevClient and Ranked.NetworkGate are compile checks. Live Steam sign-in and the [network gate with traffic shaping](ranked-network-gate.md) require separate runs.

## Ranked server (P2)

| Item | Value |
|---|---|
| ASP.NET Core shared framework | `Microsoft.AspNetCore.App`, part of the pinned SDK 10.0.403; no separate install |
| `BouncyCastle.Cryptography` | 2.7.0, for DTLS 1.2 on the round channel (server and game) |
| `Microsoft.Data.Sqlite` | `[10.0.16]` for the ranked server only, with native SQLite locked in `packages.lock.json` |
| Server publish | self-contained `linux-x64` (`dotnet publish`), run as a systemd service |
| Network gate emulator | WSL2 Ubuntu, kernel 6.18.33.1-microsoft-standard-WSL2, with iproute2 `tc netem` on loopback, run as root by `tools/network_gate.sh` (2026-12-04) |

## Steamworks

| Item | Value |
|---|---|
| Package | `Steamworks.NET.AnyCPU` `[2026.165.3]` (Steamworks SDK 1.65, `net10.0`), `ExcludeAssets="native"` |
| Why a fork | The package is Akarinnnnn's fork of Steamworks.NET (NuGet owner `Fa_ge`); upstream publishes no NuGet package of its own. The owner accepted it on 2026-12-11. It is built in public CI from a tagged commit |
| Package natives | The package bundles Valve's natives under `runtimes/<rid>/native/`. They are excluded and never ship; `tools/steamworks/Steamworks.Natives.targets` copies the SDK's files instead, and does nothing when `PRECISION_ARENA_STEAMWORKS` is unset |
| Steamworks SDK | 1.65, `steamworks_sdk_165.zip`, SHA-256 `8c42792e09100988e31e3dc069de2eb1bc60702a0445bb37298ba0c54067c202`. `PRECISION_ARENA_STEAMWORKS` points at its `<redistributable_bin>` folder |
| `win64/steam_api64.dll` | 319,128 bytes, SHA-256 `e6d9bafb9a41e42fba7b21553db49f8719027af3f0deb23ff86cfc44d60e776d` |
| `linux64/libsteam_api.so` | 385,840 bytes, SHA-256 `eb2dd015b84177cf4f4326fe578aab375fd8931bbbd719c7492420d9777007fe` |
| Linux `steamclient.so` | From SteamCMD app 1007 ("Steamworks SDK Redist"), buildid `25329704`, 46,728,928 bytes, SHA-256 `1a99f39637a505ce2dbfec697dafa118c2d1b8df7dea1412557e2d5ad0a2c7d4`, placed in `~/.steam/sdk64/` |
| SteamCMD | Installed in the owner's WSL Ubuntu; its installer `steamcmd_linux.tar.gz` has SHA-256 `cebf0046bfd08cf45da6bc094ae47aa39ebf4155e5ede41373b579b8f1071e7c` |
| Windows game server | Runs off the installed Steam client's `steamclient64.dll`, `tier0_s64.dll` and `vstdlib_s64.dll`; only `steam_api64.dll` is copied |

The checks behind these are in `research/steam_check.md`.

## Deviations from the plan

1. **`client/PrecisionArena.Client.sln` added.** Godot's C# exporter refuses to export unless a `.sln` named after the project sits beside `project.godot`; the first export produced no assemblies without it. The plan's root `PrecisionArena.sln` is deferred to M1, which should decide whether both coexist.
2. M1 added `Directory.Build.props`, `.editorconfig`, `.gitattributes`, and a root `PrecisionArena.sln`. The root solution coexists with `client/PrecisionArena.Client.sln`, which Godot export requires. In both solutions the client's `Release` maps to `ExportRelease`.
3. The M0 commands above were run by hand. Since M1 the same checks run through `tools/build.ps1` and `tools/test.ps1`, under `pwsh` on macOS and in Windows CI.

## Remaining for M0 acceptance

- [ ] Run the exported build on a **Windows x64 machine without the editor, SDK or .NET runtime**: copy the whole output folder, run `PrecisionArena.console.exe -- --m0-smoke`, expect `M0 OK` and exit code 0. Record Windows version and result here.
- [x] Compare download hashes to the publisher's checksums. — matched; see "Publisher checksums".
- [x] Windows x64 release export from macOS (see above). Running it on Windows is still pending, together with the debug build.
