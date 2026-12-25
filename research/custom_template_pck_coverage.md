# R1 — Custom .NET templates and PCK encryption coverage

| Field | Value |
|---|---|
| Date / time box / time spent | 2026-12-25 / 2 days / about 1 h |
| Toolchain | Godot `4.7.2-stable` (ed1daf0bf) built from source, MSVC 14.44.35207 (VS 2022 Build Tools 17.14.45), Windows SDK 10.0.26100.0, Python 3.13.5, SCons 4.11.1, .NET SDK 10.0.403 |
| Build IDs | `20261225T201802Z` (full build and matrix), `20261225T203704Z` (`-ExportOnly`, the numbers below), under `artifacts/spikes/custom_templates/` |
| Question | Can we build matching .NET templates, and what does PCK encryption actually cover? |
| Result | **passed**: the templates build and run the game, and encryption works as documented. It covers little that matters here. |

## Build

| Step | Time on this 24-core PC |
|---|---:|
| .NET editor, from nothing | 9 min |
| Editor again, after only the key changed | 1 min |
| Glue and managed assemblies | about 1 min |
| `template_debug` | 8 min |
| `template_release` | 6 min |
| The five exports, launches and inventories | about 3 min |

The source folder grows to 9.1 GB. The first full run stopped after the editor because the script passed `--godot-output-dir` as two arguments; that is fixed.

Commands, options and the matrix steps are in [recipe.md](spikes/custom_templates/recipe.md). The build leaves out Direct3D 12, AccessKit and the ANGLE libraries, so these are not drop-in replacements for the official templates.

Templates (SHA-256): debug `3445082d60315faf3ce542ab4b261ca7b95acfcdc74738ccd991a8d57081009b`, release `645b977ff0d6bd27bd9b1c28209c750dc826b0b1a6665b09db317883f6df189c`.

## Matrix

Every export used `encrypt_pck=true` and `encryption_include_filters="*"`. All exports finished without errors, including those with the wrong key: **the exporter does not notice that the key and the template disagree.**

| `encrypt_directory` | Key | Game starts (`M2 OK`) | What the inventory sees in the PCK | Files outside the PCK |
|---|---|---|---|---:|
| false | template's | yes, exit 0 | 61 entries, all 61 encrypted, **all paths readable** | 205 |
| false | wrong | no | the same | 205 |
| true | template's | yes, exit 0 | nothing: `the directory is encrypted (pack flags 0x3)` | 205 |
| true | wrong | no | nothing | 205 |
| true, .NET files embedded | template's | yes, exit 0 | nothing | 1 |

With a wrong key the game prints this, opens a message box and waits:

```text
ERROR: The MD5 sum of the decrypted file does not match the expected value. It could be that the file is corrupt, or that the provided decryption key is invalid.
```

Key fingerprints (SHA-256 of the hex text): template `decca0708bc9989a1632db457097d8e5b312407914eced9b8bbbda7d5f47947a`, wrong `1ecca35a830c390d889a4929b7e48c7f78b9954732a986f6b02b38aa6078739d`. The first run used another wrong key, `4f1b7f25f2418368a2a855ef9f909e7a23eaf5b2562ad211e50329425f8470ba`, with the same results.

## What stays unencrypted

An ordinary encrypted export leaves 205 files readable: `PrecisionArena.exe` and 204 files (93,301,215 bytes) in `data_PrecisionArena.Client_windows_x86_64/`.

| Files | Count | Bytes |
|---|---:|---:|
| `PrecisionArena.Client.dll`, `.ClientCore.dll`, `.ClientCore.Channel.dll`, `.ClientCore.Steam.dll`, `.Protocol.dll`, `.Simulation.dll` | 6 | 744,960 |
| Their PDBs (the project's own export script removes these) | 6 | 581,184 |
| `PrecisionArena.Client.deps.json`, `PrecisionArena.Client.runtimeconfig.json` | 2 | 32,703 |
| `GodotSharp.dll`, `BouncyCastle.Cryptography.dll`, `Steamworks.NET.dll` | 3 | 11,568,016 |
| The .NET runtime: 186 DLLs and `createdump.exe` | 187 | 80,374,352 |

All of the game's own code is in that list. The PCK, 202,816 bytes, holds 47 one-byte `.cs` placeholders and 14 other entries: the scene, project settings, two open-licence fonts, the icon and caches. None of it is secret.

## Embedding the .NET files

`dotnet/embed_build_outputs` moves the 204 files into the encrypted pack, which leaves two files to ship. That hides them on disk only until the first launch:

- **Godot unpacks everything in plain form** to `%LOCALAPPDATA%\data_PrecisionArena.Client_windows_x86_64\`, all six game DLLs included.
- **It does not check the unpacked files again.** The script added one byte to the unpacked `PrecisionArena.Simulation.dll`. The next launch ran it (`M2 OK`) and left it in place. Godot compares only the two copies of its publish manifest (`modules/mono/godotsharp_dirs.cpp`).
- It adds a second 93 MB copy per player, outside the folder Steam manages and can repair.

## The key

The key is in the exported `PrecisionArena.exe` as 32 plain bytes, next to the pack it opens. Every player receives it. Finding it without knowing it, and opening the pack with it, were not tried. Godot's format uses the MD5 sum shown above to catch damage and wrong keys. It is not a signature, so someone with the key can make a changed pack that passes.

## Not tested

A visible window, a normal start to the menu, ranked play, frame times and startup cost with these templates; templates that include Direct3D 12, AccessKit or ANGLE; signed executables; CI.

## Reproduce

```powershell
$env:PRECISION_ARENA_GODOT = [Environment]::GetEnvironmentVariable('PRECISION_ARENA_GODOT', 'User')
pwsh research/spikes/check_prereqs.ps1
pwsh research/spikes/custom_templates/build_templates.ps1              # about 30 min the first time, after the download
pwsh research/spikes/custom_templates/build_templates.ps1 -ExportOnly  # about 3 min, saved templates
```

Each run writes `summary.json` and one inventory per export. The two wrong-key cases each show a message box for 20 seconds.

## Decision

**P3 does not need PCK encryption, and should not ship custom templates for it.** It protects packaged resources at rest. This game's resources are not secret, and its code is outside the pack or unpacked in plain form. The cost would be an engine build for every Godot and key change, a different set of rendering options to support, and a build secret to look after.

Look at it again only if the game ships resources worth hiding. Then generate the key per release, keep it in the release machine's secret store, never in Git or in logs, and make the export script launch the result, because the exporter accepts a wrong key silently. Treat the key as public once a build ships.

Custom templates remain possible if P3 later needs a hook that a separate library can't provide. This experiment shows the build is affordable: about 25 minutes from nothing on this PC.
