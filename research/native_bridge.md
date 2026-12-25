# R1 — Native bridge

| Field | Value |
|---|---|
| Date / time box / time spent | 2026-12-25 / 1 day / about 0.5 h |
| Toolchain | MSVC 14.44.35207 (VS 2022 Build Tools 17.14.45), Windows SDK 10.0.26100.0, .NET SDK 10.0.403, runtime 10.0.14, Godot 4.7.2 .NET (ed1daf0bf) |
| Build IDs | `artifacts/spikes/native_bridge/`, built 2026-12-25 from the sources in this branch |
| Question | Can the game call a small versioned C library safely, and does a Godot export carry it? |
| Result | **passed**. The `/MD` build on a PC without the VC++ runtime is **not tested**: Windows Sandbox is not enabled and no clean PC was available. |

## The boundary

- `extern "C"`, x64 `__cdecl`, fixed-width arguments, called through source-generated `LibraryImport`.
- The caller owns every buffer. Nothing is allocated, kept or called back, and no string crosses.
- `pa_bridge_abi_version` returns 1. The game side refuses any other version.
- `pa_bridge_checksum` returns 0, −1 (null pointer) or −2 (negative length), and writes its result only on 0.
- A spike-only `IProtectionSession` reports `missing`, `load failed` or `abi mismatch` and never crashes the game.

## Results

| Case | Expected | Observed |
|---|---|---|
| `mt` (static CRT) | active, four checks pass, exit 0 | as expected |
| `md` (dynamic CRT), this PC | loads, because the VC++ runtime 14.51.36247.0 is installed | active, four checks pass, exit 0 |
| `md`, clean PC | `load failed` | **not tested** |
| `v2` (ABI 2) | `abi mismatch`, exit 3 | as expected |
| Missing file | `missing`, exit 3 | as expected |
| A file that is not a DLL | `load failed`, exit 3 | as expected |
| Harness compiled with NativeAOT: `mt`, `v2`, missing | the same three results | as expected |
| Godot export copies the DLL | open question | yes: it lands in `data_NativeBridgeGodot_windows_x86_64/`, beside the game assembly |
| Exported scene | active, exit 0 | as expected; with the DLL removed, `missing`, exit 3 |

Dependencies from `dumpbin /dependents`:

| Build | Size | Needs |
|---|---:|---|
| `mt`, `v2` | 102,912 bytes | `KERNEL32.dll` |
| `md` | 9,216 bytes | `KERNEL32.dll`, `VCRUNTIME140.dll`, `api-ms-win-crt-runtime-l1-1-0.dll` |

The export carries the DLL because the project lists it as a `None` item with `CopyToPublishDirectory`. Nothing else is needed.

## Limits

- **The version check is about compatibility, not trust.** Any DLL that returns 1 is accepted, so a swapped file would load. A real component needs a signature or hash check, and the game's managed code that performs it can itself be patched.
- Passing `PublishAot` on the command line reaches `shared/`, where `RankedCodec`'s IL2026 and IL3050 warnings are errors. The spike uses its own switch, `SpikeAot`.

## Reproduce

```powershell
pwsh research/spikes/native_bridge/build.ps1
dotnet run --project research/spikes/native_bridge/managed -- artifacts/spikes/native_bridge/mt/pa_bridge.dll
dotnet publish research/spikes/native_bridge/managed -c Release -r win-x64 --self-contained -o artifacts/spikes/native_bridge/harness
```

The harness compiled with NativeAOT, which needs `vswhere.exe` on PATH:

```powershell
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
dotnet publish research/spikes/native_bridge/managed -c Release -r win-x64 -p:SpikeAot=true -o artifacts/spikes/native_bridge/harness-aot
```

The Godot export, after `build.ps1`:

```powershell
$env:PRECISION_ARENA_GODOT = [Environment]::GetEnvironmentVariable('PRECISION_ARENA_GODOT', 'User')
$out = (New-Item -ItemType Directory -Force artifacts/spikes/native_bridge/godot-export).FullName
& $env:PRECISION_ARENA_GODOT --headless --path research/spikes/native_bridge/godot --import
& $env:PRECISION_ARENA_GODOT --headless --path research/spikes/native_bridge/godot --export-release 'Windows Desktop' "$out/NativeBridgeGodot.exe"
(Start-Process "$out/NativeBridgeGodot.exe" -ArgumentList '--headless' -Wait -PassThru).ExitCode   # 0; delete data_*/pa_bridge.dll and it is 3
```

To close the `/MD` row, copy `harness/`, `mt/` and `md/` from `artifacts/spikes/native_bridge/` to a PC without the VC++ runtime, or into Windows Sandbox. Run `NativeBridgeHarness.exe` on each DLL. `/MT` should pass and `/MD` should report `load failed`.

## Decision

A small C library is enough for P3's first native routines. Nothing here justifies an engine module, which would add a custom engine build to every release. Build it with `/MT`, so players need no VC++ installer. What the library should do is a design question for P3: it can hide and slow down, and the server still has to decide what counts.
