# Custom .NET templates and PCK encryption: recipe

The steps `build_templates.ps1` runs, in prose. Lab work for R1; nothing here ships.

## Prerequisites

Run `pwsh research/spikes/check_prereqs.ps1`. `custom_templates` must say `can run`: MSVC x64 tools with a Windows SDK, Python and SCons. The check prints the SCons command it found, `scons` or `python -m SCons`, and the script runs that one. `PRECISION_ARENA_GODOT` must point to the pinned 4.7.2 .NET editor.

## Source

```powershell
git clone --depth 1 --branch 4.7.2-stable https://github.com/godotengine/godot.git artifacts/spikes/godot-src
```

The script refuses a checkout at any other tag.

## Key

- Generate 32 random bytes and write them as 64 hex characters to `artifacts/spikes/keys/<runId>-template.key`.
- Generate a second key the same way (`<runId>-wrong.key`) for the wrong-key cases.
- Set the template key as `SCRIPT_AES256_ENCRYPTION_KEY` for the template builds.
- At export time, set the key being tested as `GODOT_SCRIPT_ENCRYPTION_KEY`.
- Reports carry each key's SHA-256 fingerprint (of the hex text), never the key.

## Editor and glue

Run these from `artifacts/spikes/godot-src` inside a `vcvars64.bat` shell. The client renders with OpenGL (`gl_compatibility`), so the build leaves out Direct3D 12 and AccessKit, whose SDKs are separate downloads. A shipped template would need both decided, plus the ANGLE libraries for PCs without OpenGL 3.3.

```text
scons platform=windows module_mono_enabled=yes d3d12=no accesskit=no target=editor
bin\godot.windows.editor.x86_64.mono.console.exe --headless --generate-mono-glue modules/mono/glue
python modules/mono/build_scripts/build_assemblies.py --godot-output-dir=bin --godot-platform=windows
```

## Templates

With `SCRIPT_AES256_ENCRYPTION_KEY` set:

```text
scons platform=windows module_mono_enabled=yes d3d12=no accesskit=no target=template_debug
scons platform=windows module_mono_enabled=yes d3d12=no accesskit=no target=template_release
```

The script copies `bin/godot.windows.template_*.x86_64.mono.exe` to `artifacts/spikes/custom_templates/templates/`, together with the key fingerprint. `-ExportOnly` reuses those templates and finds their key by its fingerprint.

## Export matrix

1. Copy `client/` and `shared/` into the run folder, together with `Directory.Build.props`, `global.json` and `.editorconfig`. The client references `../shared/*`, so it can't build on its own. Delete the copy's `bin/`, `obj/` and `.godot/` folders.
2. Edit the copy's `export_presets.cfg`:
   - `encrypt_pck=true`
   - `encryption_include_filters="*"`
   - `custom_template/debug` and `custom_template/release` set to the built templates
   - `encrypt_directory` set to `false`, then `true`
3. Export each setting twice with the pinned editor: once with the template's key, once with the wrong key.
   A third export with `encrypt_directory=true` and `dotnet/embed_build_outputs=true` puts the .NET files inside the encrypted pack. Godot unpacks them at launch into `%LOCALAPPDATA%`, which the script points inside the run folder.
4. Run each export as `PrecisionArena.exe --headless -- --m0-smoke` and look for `M2 OK`. With a wrong key, Godot opens a message box and waits, so the script closes it after 20 seconds.
   For the embedded export, add one byte to the unpacked `PrecisionArena.Simulation.dll` and run it again.
5. Inventory each export with `DevTools inventory`.

Godot 4.7.2 exits 0 even when the export's `dotnet publish` fails, so the script also counts `ERROR:` lines in each `export.log`.

## Never committed

The key, the engine source and every binary stay under `artifacts/spikes/`, which git ignores.
