# Experiment log

Append-only. One line per run: date, experiment, build ID, commands, result, report.

| Date | Experiment | Build ID | Commands | Result | Report |
|---|---|---|---|---|---|
| 2026-11-22 | R0 export inventory | `20261122T064002Z-50796b8`, `20261122T064035Z-50796b8` | `export_windows.ps1 -Preserve` ×2; `devtools inspect`; two tamper demos | partial — demonstration 1 and visible launches pending (user) | [export_inventory.md](export_inventory.md) |
| 2026-11-28 | R1 NativeAOT | `20261128T012436Z` | `nativeaot/run.ps1` | failed — `Platform linker not found`; the C++ tools were not installed yet | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT | `20261225T195707Z` | `nativeaot/run.ps1` | failed — `vswhere.exe` not on PATH, so the linker path was garbage | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT | `20261225T195803Z` | `nativeaot/run.ps1` | failed — exports, then `native_name == StringName()`; GodotSharp was trimmed | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT, ordinary control | `20261225T195844Z-jit` | `nativeaot/run.ps1 -Jit` | passed | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT | `20261225T195938Z` | `nativeaot/run.ps1` | failed — bindings work; the reflection-based replay reader does not | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT | `20261225T200126Z` | `nativeaot/run.ps1`, then 21 timed launches of each build | passed — with source-generated JSON | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT, reflection JSON on | `20261225T200204Z-reflection-json` | `nativeaot/run.ps1 -ReflectionJson` | passed for source generation; the reflection reader still fails | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT, ordinary control | `20261225T200241Z-jit` | `nativeaot/run.ps1 -Jit` | passed | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT, current game | `20261225T200517Z-client` | `nativeaot/run_client.ps1` | failed — `--m0-smoke` passes; the menu start stops at `HistoryJson` | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT, libraries | `20261225T200402Z`, `20261225T200517Z` | `nativeaot_libs/run.ps1` ×2 | failed — the probe sent a shot outside the arena; the library checks passed | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 NativeAOT, libraries | `20261225T200644Z` | `nativeaot_libs/run.ps1` | passed | [nativeaot_feasibility.md](nativeaot_feasibility.md) |
| 2026-12-25 | R1 native bridge | `native_bridge/{mt,md,v2}` | `native_bridge/build.ps1` ×2; harness on five files; harness with NativeAOT; Godot export and run | passed — first build failed on a quoting bug; `/MD` on a clean PC not tested | [native_bridge.md](native_bridge.md) |
| 2026-12-25 | R1 custom templates and PCK | `20261225T200635Z` | `custom_templates/build_templates.ps1` | failed — the script split `--godot-output-dir` into two arguments; editor and glue built, no templates | [custom_template_pck_coverage.md](custom_template_pck_coverage.md) |
| 2026-12-25 | R1 custom templates and PCK | `20261225T201802Z` | `custom_templates/build_templates.ps1` | passed — templates built, five export cases as expected; file counts included the logs, corrected in the next run | [custom_template_pck_coverage.md](custom_template_pck_coverage.md) |
| 2026-12-25 | R1 custom templates and PCK | `20261225T203704Z` | `custom_templates/build_templates.ps1 -ExportOnly` | passed — same five results; a changed unpacked DLL still runs | [custom_template_pck_coverage.md](custom_template_pck_coverage.md) |
