# R1 — NativeAOT feasibility

| Field | Value |
|---|---|
| Date / time box / time spent | 2026-12-25 / 1 day / about 0.5 h |
| Toolchain | Godot 4.7.2 .NET (ed1daf0bf), .NET SDK 10.0.403, runtime and ILCompiler 10.0.14, VS 2022 Build Tools 17.14.45 (MSVC 14.44.35207), Windows SDK 10.0.26100.0 |
| Build IDs | `20261225T200126Z` (AOT), `20261225T200241Z-jit` (ordinary), `20261225T200517Z-client` (the game), `20261225T200644Z` (libraries), all under `artifacts/spikes/` |
| Question | Does the pinned stack export a working NativeAOT build for Windows x64? Do bindings and the replay reader survive it? |
| Result | **passed** for the small test project, with two project settings and source-generated JSON. **The current game exports but does not run yet**: it stops at the menu. |

## Two different subjects

- **The test project** (`research/spikes/nativeaot`) is one scene that uses `PrecisionArena.Simulation` only. The spec's questions are answered on it.
- **The current game** also ships ClientCore, the ranked channel with BouncyCastle, and Steamworks.NET. It was exported once, from a copy, to see how far it gets. The test project's result says nothing about it.

## Test project

| Check | Ordinary export | NativeAOT export |
|---|---|---|
| Export | works | works, after the two fixes below |
| Exported property, signal, scene reload | OK | OK |
| Replay through the game's `ReplaySerializer` (reflection) | OK | **fails**: `Reflection-based serialization has been disabled` |
| The same with `JsonSerializerIsReflectionEnabledByDefault=true` | not needed | **fails**: `NotSupportedException` for `ReplayTerminal`'s converter |
| Replay through a source-generated copy of the settings | OK | OK |
| Files | 194 | 3 |
| Bytes, total | 195,843,340 | 129,089,488 |
| Bytes in `data_*/` | 86,468,412 | 19,714,560 |
| Process start to exit, median of 20 (min–max) | 461 ms (354–2,102) | 176 ms (163–642) |

Both replay rows used `static_zero_shots.json` and `chaos_mixed.json`. The timing alternated the two builds on an otherwise idle PC, headless, and left out each build's first launch (2,212 ms and 1,937 ms). The ordinary build's spread is wide, so read it as "roughly half a second against under a fifth".

### What it took

1. **`vswhere.exe` must be on PATH.** Visual Studio's `vcvarsall.bat` calls it by name. When it is missing, NativeAOT takes the error text for part of the linker's path and the link step fails. The scripts add the installer folder for their own process.
2. **`GodotSharp` and the game assembly must be kept whole** (`TrimmerRootAssembly`). Godot finds each class's native name by reflection, and trimming removes that field. The export succeeds and the game then fails with `native_name == StringName()`. `Godot.NET.Sdk` sets both for iOS, not for desktop.

Godot 4.7.2 exits 0 even when the AOT publish fails, and the reason is only in `%APPDATA%\Godot\mono\build_logs`. The script checks for `ERROR:` lines and copies that log into the run folder.

### Warnings

25 distinct warnings: 22 in GodotSharp and 3 in `ReplaySerializer` (one IL2026, two IL3050). By code: IL2026 ×5, IL2055, IL2059, IL2067, IL2070 ×5, IL2072 ×2, IL2075 ×7, IL3050 ×3. The GodotSharp ones cover paths this scene does not use, such as delegate serialization.

## Current game

| Check | Result |
|---|---|
| Export of a client copy with the two settings | works: 3 shipped files plus 6 PDBs, 39 distinct warnings, 27,198,976-byte game library |
| `--m0-smoke` | exit 0, `M2 OK` |
| Normal start with a practice history file | **fails**: `HistoryJson.Parse` throws, so `Main._Ready` never reaches the menu |

Four places in the shipped code read or write JSON by reflection: `ReplaySerializer`, `HistoryJson`, `DiagnosticsSerializer` and `RankedConfig`. The ranked message codec already uses a source-generated context and works.

### Phase 2 libraries

`research/spikes/nativeaot_libs` runs the game's own code in a console program. All five checks pass on both runtimes.

| Library | What ran under NativeAOT | Not covered |
|---|---|---|
| BouncyCastle.Cryptography 2.7.0 (ADR 0003 asked) | The round channel's DTLS 1.2 handshake with the pinned key, one record each way, and a wrong pin refused. No AOT warnings came from the package. | Real UDP, packet loss, long sessions |
| Steamworks.NET.AnyCPU 2026.165.3 | The login callback's struct copied out of native memory, and a native call reaching the loader | **A live Steam login.** The package finds Valve's DLL through `Assembly.Location`, which is empty under NativeAOT (IL3000), and its callback table raises IL2091 in the game export |

## Exposure

What an inspector still sees in the AOT library, against the ordinary export's readable IL:

- No managed metadata (`BSJB` header count 0), so `devtools inspect` and .NET decompilers have nothing to read.
- Some names remain as text: `SpikeMain`, `ReplayRunner`, `ReplaySerializer`, `AccuracyBasisPoints`. `RoundEngine` and `StaticClickV1` are gone. String literals stay readable.
- Exceptions still print full method names, as the game's failed start showed.
- The code is ordinary x64 machine code. It takes more effort to read and patch than IL, and nothing detects a patch.
- Godot also exports the native PDB (76,615,680 bytes) next to the library. It must never ship.

## Not tested

A visible window, a full practice or ranked round, frame times, memory, CI, and other PCs.

## Reproduce

The reflection failures above describe the original R1 reader. Since [the NativeAOT client work](nativeaot_client.md), both replay paths use generated metadata. The scene reports the shared `ReplaySerializer` result and requires the spike's own `ReplayJsonContext` to pass. `-ReflectionJson` changes the runtime default without changing either reader.

```powershell
$env:PRECISION_ARENA_GODOT = [Environment]::GetEnvironmentVariable('PRECISION_ARENA_GODOT', 'User')
pwsh research/spikes/nativeaot/run.ps1                  # NativeAOT export
pwsh research/spikes/nativeaot/run.ps1 -ReflectionJson  # enable JSON reflection by default
pwsh research/spikes/nativeaot/run.ps1 -Jit             # ordinary export of the same project
pwsh research/spikes/nativeaot_libs/run.ps1             # BouncyCastle, Steamworks.NET, ranked codec
pwsh research/spikes/nativeaot/run_client.ps1           # the current game
```

`run_client.ps1` gives its copy another project name, so it never opens the player's own `user://` data.

## Decision

The standard export stays the default. NativeAOT is a realistic option for P3 and the cheapest of the three to try next. Before P3 can rely on it:

1. Move the four JSON readers and writers to source generation, as `RankedCodec` already does. This also suits the ordinary build.
2. Prove a live Steam login and a complete ranked round in an AOT build.
3. Give `check-export` a rule set for the AOT file list, with the PDB forbidden. `export_windows.ps1` already stops on a publish error that Godot hides, but it also requires `PrecisionArena.Client.dll` in `data_*/`, which an AOT export does not have.
4. Repeat the performance baseline on an AOT build.
