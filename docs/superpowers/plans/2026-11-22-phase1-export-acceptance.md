# Phase 1 Piece C — Exports, Baseline, Research and Acceptance (M6–M7) Implementation Plan

> **For agentic workers:** execute with superpowers:subagent-driven-development (recommended) or superpowers:executing-plans, task by task, in a worktree. Steps use `- [ ]` checkboxes for tracking.

**Spec:** docs/superpowers/specs/2026-11-19-phase1-export-acceptance-spec.md
**Goal:** Close Phase 1. Deliver checked, reproducible Windows exports with a clean-machine run that closes M0, the P3/P4 seams, opt-in instrumentation and a measured baseline, time-boxed R0/R1 research reports, and the M7 acceptance review and P2/P3 handoff.
**Architecture:** `tools/DevTools` is a new engine-free console app that inventories and checks exports, benchmarks the simulation and aggregates baseline reports. It never ships, and nothing shipped references it. The seams and instrumentation are engine-free code in `shared/ClientCore/Protection` and `shared/ClientCore/Instrumentation`. Thin Godot probes in `client/instrumentation/` are inert unless the game is launched with `-- --diagnostics`. PowerShell drives Godot and the file system. Spikes live under `research/spikes/`, outside both solutions and CI.
**Tech stack:** .NET SDK 10.0.403, C#, Godot 4.7.2 .NET (Compatibility renderer), `System.Reflection.Metadata`, xUnit v2 with coverlet.msbuild, PowerShell 7 (Windows PowerShell 5.1 for the clean-machine script), GitHub Actions `windows-latest`. R1 also needs MSVC, SCons and the Windows SDK.

## Context
- **Merged:** pieces A and B, the Phase 1 manual checklist run and the piece C spec are on `main` at `449a23e`.
- **Delivers:** M6 (Branches C1 and C2), the R0/R1 research (C1 and C3) and M7 (C4), as the spec defines them.
- **Out of scope:** the spec's Non-goals. No Simulation or Protocol behaviour change, no persisted-schema change, no shipped protection, signing or installer.
- **Environment:**
  - Windows 11 Pro x64 dev laptop (the spec's reference machine). .NET SDK 10.0.403 is pinned in `global.json`.
  - `PRECISION_ARENA_GODOT` is set at user level to `Godot_v4.7.2-stable_mono_win64_console.exe`. Agent shells don't inherit it, so load it first with `$env:PRECISION_ARENA_GODOT = [Environment]::GetEnvironmentVariable('PRECISION_ARENA_GODOT','User')`.
  - All commands are PowerShell 7, run from the repository root.
- **Model routing (user):** Opus lead coordinates; Fable for very important decisions; Sonnet subagents implement and review.
- **Commits:**
  - Small, focused, in Conventional Commits form (`type: lowercase imperative summary`). Each task lists its commits.
  - No AI attribution of any kind in commits or PRs, and commit only as the repository's configured git identity.
- **Verified before writing (2026-11-21/22, in a scratch clone of `main` at `449a23e`):** every code block in C1 and C2 below was compiled and run there. Results:
  - **Tests:** `pwsh tools/test.ps1` passes all four gates. Simulation 295 passed (1 skipped), Protocol 69, ClientCore 231 at 97.39% line coverage, DevTools 100 at 96.74%.
  - **Each library commit on its own** (applied in order to a fresh clone; builds with `-warnaserror` and passes the 80% gate):

    | Branch / task (commit) | Suite | Tests | Line coverage |
    |---|---|---|---|
    | C1 / 1 | DevTools | 50 | 90.51% |
    | C1 / 2 | DevTools | 56 | 90.14% |
    | C1 / 3 (first commit) | DevTools | 74 | 92.97% |
    | C1 / 3 (second commit) | DevTools | 89 | 96.46% |
    | C2 / 1 | ClientCore | 176 | 96.45% |
    | C2 / 2 | ClientCore | 211 | 96.83% |
    | C2 / 3 | ClientCore | 231 | 97.39% |
    | C2 / 6 | DevTools | 100 | 96.74% |
  - **Smoke:** `pwsh tools/smoke.ps1` passes S1–S13 headless.
  - **Exports:** both configurations pass `tools/export_windows.ps1`, including `check-export` and the exported `--m0-smoke`. The debug export has 201 files and the release export 196; the release zip is 77.9 MB.
  - **Optimize fix:** without it, the release check reports exactly three `assemblies.unoptimized` violations (ClientCore, Simulation and Protocol). With it, the check passes, and the golden-fixture and adapter suites pass unchanged under `-c ExportRelease`.
  - **Godot install:** `tools/install_godot.ps1` downloaded and SHA-256-verified the editor zip. `-CheckPublisherSums` matched both Windows archives against `SHA512-SUMS.txt`, and the dev machine's editor binaries are byte-identical to the published zip.
  - **Clean-machine checker:** it ran under Windows PowerShell 5.1.26100 from `C:\…\PA Test With Spaces`. E2, E3 and the headless half of E6 passed. E1 failed, as expected on a machine with .NET installed.
  - **Bench:** a `-c Release` run on AC power took 4 s. 120 Hz P99 was 200 ns per tick and the 30-tick pump P99 was 900 ns, both at the 100 ns Stopwatch resolution. A 31-tick gap aborts.
  - **Exported diagnostics:** the release export launched with `-- --diagnostics=samples --bogus` logs the ignored-argument warning and `Protection: unprotected (none)`.
  - **C3 code:**
    - `research/spikes/check_prereqs.ps1` runs. It reports Python only: no MSVC, Windows SDK, SCons, CMake or Windows Sandbox.
    - The NativeAOT spike builds, and on the ordinary JIT runtime it passes every step: exported property, signal, scene reload and replay round trip.
    - The native-bridge harness builds. Given a missing DLL, it reports `Protection: failed (native-bridge): missing`.
    - Every script parses, and the clean-machine checker also parses under PowerShell 5.1.
- **Not verifiable before execution:**
  - the CI `godot` job, which runs on the C1 PR
  - the Windows Sandbox run, since Sandbox is not enabled
  - the manual baseline runs B1–B4
  - the AOT export, the C++ builds and the custom templates, which need MSVC and SCons
  - the M7 documents, which need the measured results

## Refinements to the spec
Found while verifying this plan. Each keeps the spec's intent; where the spec and this list differ, this list wins.
1. **PCK layout pinned.** Godot 4.7.2 writes **format version 4**, which the engine source at `4.7.2-stable` also defines (`PACK_FORMAT_VERSION_V4`).
   - Header: magic, version, engine major/minor/patch, pack flags, file base, directory offset, then zero padding; file data starts 16-byte aligned at byte 112.
   - The directory is at the end. Entry paths are stored **without** `res://`, and the reader adds it back.
   - The reader supports format 4 only, and rejects sparse bundles and encrypted directories by name.
2. **Script placeholders are one byte.** With `dotnet/include_scripts_content=false`, each `.cs` entry is a single `\n`, so the rule is: any `.cs` entry over 1 byte is a violation.
3. **The `res://` case check also reads `[ScriptPath]`.** Once the harness is compiled out, the release `Client.dll` has no `res://` string literals; the only one was in `SmokeTest`. Every Godot script class, though, carries a generated `ScriptPathAttribute("res://…")`, so the case-exact rule checks those arguments too.
4. **Optional `--build-id`.** `inventory` and `check-export` take it, so reports carry the export's ID.
5. **The clean-machine checker is a committed script.** It lives in `tools/clean_machine_check.ps1`, and `clean_machine.ps1` copies it in as `check.ps1`. It gains `-Collect` (copies the game's log, history and settings into the evidence folder) and runs the headless half of E6 itself (smoke from another working directory).
6. **Release exports start from clean library intermediates.** `export_windows.ps1 -Configuration Release` deletes `shared/*/obj/ExportRelease` and `shared/*/bin/ExportRelease` first. While verifying this plan, an incremental build kept unoptimized libraries after the props change (the file's restored timestamp predated the outputs), and the export check caught it.
7. **`install_godot.ps1` gains three parameters.** `-Downloads` and `-TemplatesRoot` make it testable without touching the user's real templates. `-CheckPublisherSums` performs the publisher comparison, so C1 records its output instead of a hand-run command.
8. **`ProtectionGuard` (ClientCore) holds the containment.** It catches, switches to `Failed` and warns, as the spec's AppServices rule describes, and is unit-tested. AppServices only owns it.
9. **`RoundDiagnostics.Build(CompletedRound, DateTimeOffset recordedAt)`.** The record outcome isn't needed for the report.
10. **Shot fields renamed.** The spec's `adapterRejected` is `rejected`, which counts every rejected outcome, for adapter or simulation reasons. A new field, `awaitingPostDraw`, counts decided shots whose render submission came after the report was built; that is the final frame's shots, since reports are built in the deferred end-of-frame call.
11. **Timing-level fields are null.** Below the samples level, `input.tapPresses`, `input.consistent` and the per-kind input sections are `null`.
12. **Allocation-free tap positions.** The tap computes arena-local positions with `GetGlobalTransformWithCanvas().AffineInverse() * position` instead of `MakeInputLocal`. It is the same transform, without allocating an event copy per motion event.
13. **Same shoot predicate in the tap.** The tap counts presses with the router's own shoot test, `IsActionPressed(Shoot, false, true)`, so a modifier-held click can't break the consistency check.
14. **End-of-round memory snapshot.** It is taken in `Build`, in the deferred call, not at the terminal snapshot, which can arrive inside an input callback through `Stop()`.
15. **`baseline-report` groups by subfolder.** Each configuration (`B1` … `B4`) is a folder of its reports with the warm-up round removed. The tool warns when one folder mixes options.
16. **Bench sampling.** Simulation samples time `AdvanceTo(t)` plus any `Submit` at `t` for t = 1 … duration − 1; the stats are exact order statistics. On the dev machine the Stopwatch resolves 100 ns, so per-tick percentiles read 0–300 ns.
17. **DevTools test fixtures.**
    - `tests/DevTools.Fixtures/FakeGodotSharp` is an assembly named `GodotSharp` that defines `Godot.ScriptPathAttribute`.
    - `FakeClient` is an assembly named `PrecisionArena.Client`, built optimized, with a denied type, a script path and a wrong-case literal.
    - Together they let the release rules run without Godot.
18. **`dotnet sln add` brings the fixtures in.** In .NET 10 it also adds referenced projects, so the fixtures appear in `PrecisionArena.sln`.
19. **Small composition-root changes.**
    - `Main` reads `LaunchOptions.M0SmokeArgument` instead of a literal; the value is unchanged.
    - `Main` disposes the protection guard on `NOTIFICATION_PREDELETE`.
    - The smoke harness always passes explicit `LaunchOptions`.
20. **The CI install step writes `GITHUB_ENV`.** It writes the editor path into `$env:GITHUB_ENV`, so later steps see `PRECISION_ARENA_GODOT`. The script itself never edits environment variables.
21. **New `devtools inspect <assembly>`.** R0 needs evidence of what a shipped DLL exposes, and the spec's command list has nothing for it.
22. **Two bridge failure statuses.** The native bridge reports `load failed` for a file that exists but won't load, separately from `missing`, so the `/MD` clean-machine row can be told apart. Its harness exits 3 on a clean failure.
23. **NativeAOT spike details.** It reads its fixture from `-- --fixture=<path>`, and its solution (like the bridge's Godot scene) is committed, because the Godot exporter needs it.

## Execution order
1. **Branches.**
   - C1 `feature/m6-exports` is cut from `main` (at or after `449a23e`).
   - After C1 merges, C2 `feature/m6-baseline` and C3 `feature/r1-spikes` are each cut from `main`. They touch different files and can run in parallel.
   - C4 `feature/m7-acceptance` is cut from `main` after C2 and C3 merge.
2. **Keep `main` green.** Each branch leaves `main` passing:
   - `pwsh tools/test.ps1`
   - `pwsh tools/smoke.ps1`
   - `--m0-smoke` from the editor
   - from C1 on, both `tools/export_windows.ps1` configurations and the CI `godot` job
3. **Task order.** Within a branch, tasks are sequential: one implementer per checkout.
4. **Review and merge.** Review once per branch after its last task, then open the PR; both CI jobs must be green before merge.
5. **Manual steps stay with the user.** Steps marked **(user)** need admin rights, hardware or installs only the user can provide, so the agent prepares everything and hands them over.

## Verification (all of piece C)
- `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → `exit=0`, with line coverage ≥ 80 for Simulation, Protocol, ClientCore and DevTools.
- `dotnet build PrecisionArena.sln -warnaserror` → `0 Warning(s)`, `0 Error(s)`.
- `& $env:PRECISION_ARENA_GODOT --headless --path client -- --m0-smoke; "exit=$LASTEXITCODE"` → `exit=0`.
- `pwsh tools/smoke.ps1; "exit=$LASTEXITCODE"` → `SMOKE PASS` (S1–S13), `exit=0`.
- `pwsh tools/export_windows.ps1 -Configuration Debug` and `-Configuration Release` → `EXPORT PASS`. CI's `test` and `godot` jobs are green.
- `git diff main -- shared/Simulation shared/Protocol tests/fixtures` → empty.
- The manifest records the clean-machine run and closes M0. Every R0/R1 report has a result. `research/performance_baseline.md` names the hardware and records each decision. The M7 documents are complete.

## Branch C1 — feature/m6-exports

**Base:** `main` at or after `449a23e`.
**Delivers:**
- the spec's C1 units: DevTools with its inventory and export checks, the pinned optimization fix, scripted exports, and the CI `godot` job
- the clean-machine kit and run, which closes M0
- the R0 report

**Out of scope:** seams, instrumentation, bench and baseline (C2); R1 spikes (C3).

### File map
| File | Responsibility |
|---|---|
| `tools/DevTools/PrecisionArena.DevTools.csproj`, `Program.cs`, `Cli.cs`, `DevJson.cs` | Dev-only console app: `inventory`, `check-export`, `allowlist-update`, `inspect`; exit codes 0/1/2; one strict JSON style |
| `tools/DevTools/Exports/Glob.cs` | `/`-separated patterns (`*`, `**`, `?`, case-insensitive, non-backtracking) and safe relative paths |
| `tools/DevTools/Exports/PckReader.cs` | Bounded reader for the format-4 PCK header and directory |
| `tools/DevTools/Exports/AssemblyInspector.cs` | `System.Reflection.Metadata` facts: name, references, types, `DebuggableAttribute`, `res://` literals and `[ScriptPath]` |
| `tools/DevTools/Exports/ExportInventory.cs`, `ExportAllowlist.cs`, `ExportChecker.cs` | Inventory, the allowlist model, and the file, assembly and PCK rules |
| `tests/DevTools.Tests/*`, `tests/DevTools.Fixtures/*` | xUnit suite (80% gate) and two fixture assemblies that stand in for Godot's |
| `tools/export_allowlist.json` | Exact per-config file lists, denied patterns, assembly and PCK rules |
| `Directory.Build.props` | `Optimize=true` for `ExportRelease` |
| `tools/export_windows.ps1`, `tools/inventory_export.ps1` | The export pipeline and its checks |
| `tools/godot-pins.json`, `tools/install_godot.ps1`, `.github/workflows/ci.yml` | Pinned, verified Godot install and the `godot` CI job |
| `tools/clean_machine.ps1`, `tools/clean_machine_check.ps1` | Clean-machine kit: zip, hash, PowerShell 5.1 checker, Sandbox config |
| `docs/toolchain-manifest.md`, `docs/phase_1_test_checklist.md` | Windows host, publisher checksums, M0 closure; clean-machine procedure and rows E1–E10 |
| `research/threat_model.md`, `research/export_inventory.md`, `research/experiment_log.md` | R0 |

### Task 1: DevTools library, path rules and PCK reader (TDD)

**Files:** Create `tools/DevTools/PrecisionArena.DevTools.csproj`, `tools/DevTools/Exports/Glob.cs`, `tools/DevTools/Exports/PckReader.cs`, `tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj`, `tests/DevTools.Tests/TestSupport.cs`, `tests/DevTools.Tests/GlobAndPathTests.cs`, `tests/DevTools.Tests/PckReaderTests.cs`, `tests/DevTools.Tests/packages.lock.json` (generated) · Modify `PrecisionArena.sln`, `tools/test.ps1`

The layout `PckReader` pins was read from `core/io/file_access_pack.{h,cpp}` at tag `4.7.2-stable` (format versions 2–4; this engine writes 4) and from a real 4.7.2 export:
- Pack flags: 1 = encrypted directory, 2 = relative file base, 4 = sparse bundle.
- File flags: 1 = encrypted, 2 = removal, 4 = delta.
- The reader accepts format 4 only.
- Task 4 re-checks the reader on this repository's export.

- [ ] **Step 1: Create the library project.** It is a library until Task 3 adds the command line.
`tools/DevTools/PrecisionArena.DevTools.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <RootNamespace>PrecisionArena.DevTools</RootNamespace>
  </PropertyGroup>
  <!-- Development tooling: inventories and checks exports, benchmarks the simulation. It never ships, and no shipped project may reference it. No packages, so nothing to lock. -->
  <ItemGroup>
    <ProjectReference Include="../../shared/ClientCore/PrecisionArena.ClientCore.csproj" />
    <ProjectReference Include="../../shared/Simulation/PrecisionArena.Simulation.csproj" />
  </ItemGroup>
</Project>
```

- [ ] **Step 2: Create the test project.** Task 2 adds the fixture reference and Task 3 the allowlist copy.
`tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <!-- Only the test projects consume packages, so only they lock (see the Simulation.Tests csproj). -->
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
    <RootNamespace>PrecisionArena.DevTools.Tests</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../tools/DevTools/PrecisionArena.DevTools.csproj" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="coverlet.msbuild" Version="[10.1.1]">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="[18.12.0]" />
    <PackageReference Include="xunit" Version="[2.9.3]" />
    <PackageReference Include="xunit.runner.visualstudio" Version="[4.0.1]">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
  </ItemGroup>
</Project>
```

- [ ] **Step 3: Write the tests first.** `PckBuilder` writes the pinned layout, so every reader rule has a synthetic case.
`tests/DevTools.Tests/TestSupport.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PrecisionArena.DevTools.Tests;

/// <summary>A temp folder deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pa-devtools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string relative, string? text = null, byte[]? bytes = null)
    {
        string full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        if (bytes is not null)
        {
            System.IO.File.WriteAllBytes(full, bytes);
        }
        else
        {
            System.IO.File.WriteAllText(full, text ?? string.Empty);
        }

        return full;
    }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

/// <summary>Writes a standalone PCK in the format-4 layout <see cref="PckReader"/> pins: header, 16-byte aligned file data, directory at the end.</summary>
internal sealed class PckBuilder
{
    private readonly List<(string Path, byte[] Data, uint Flags)> _files = new();

    public uint Magic { get; set; } = PckReader.Magic;

    public uint Version { get; set; } = PckReader.SupportedFormatVersion;

    public uint PackFlags { get; set; } = PckReader.RelativeFileBase;

    public int? CountOverride { get; set; }

    public ulong? EntryOffsetOverride { get; set; }

    public PckBuilder Add(string storedPath, string content, uint flags = 0) => Add(storedPath, Encoding.UTF8.GetBytes(content), flags);

    public PckBuilder Add(string storedPath, byte[] data, uint flags = 0)
    {
        _files.Add((storedPath, data, flags));
        return this;
    }

    public byte[] Build()
    {
        const int fileBase = 112;
        var data = new MemoryStream();
        var offsets = new List<long>();
        foreach ((string _, byte[] bytes, uint _) in _files)
        {
            offsets.Add(data.Length);
            data.Write(bytes);
            while (data.Length % 16 != 0)
            {
                data.WriteByte(0);
            }
        }

        var output = new MemoryStream();
        var w = new BinaryWriter(output);
        w.Write(Magic);
        w.Write(Version);
        w.Write(4u);
        w.Write(7u);
        w.Write(2u);
        w.Write(PackFlags);
        w.Write((ulong)fileBase);
        w.Write((ulong)(fileBase + data.Length));
        w.Write(new byte[fileBase - 40]);
        w.Write(data.ToArray());
        w.Write(CountOverride ?? _files.Count);
        for (int i = 0; i < _files.Count; i++)
        {
            byte[] path = Encoding.UTF8.GetBytes(_files[i].Path);
            int padded = (path.Length + 3) / 4 * 4;
            w.Write(padded);
            w.Write(path);
            w.Write(new byte[padded - path.Length]);
            w.Write(EntryOffsetOverride ?? (ulong)offsets[i]);
            w.Write((ulong)_files[i].Data.Length);
            w.Write(new byte[16]);
            w.Write(_files[i].Flags);
        }

        return output.ToArray();
    }
}
```

`tests/DevTools.Tests/GlobAndPathTests.cs`:
```csharp
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class GlobAndPathTests
{
    [Theory]
    [InlineData("*.pdb", "a.pdb", true)]
    [InlineData("*.pdb", "dir/a.pdb", false)]
    [InlineData("**/*.pdb", "a.pdb", true)]
    [InlineData("**/*.pdb", "data_x/sub/a.pdb", true)]
    [InlineData("**/*.PDB", "data_x/A.pdb", true)]
    [InlineData("data_*/PrecisionArena.*.dll", "data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Client.dll", true)]
    [InlineData("data_*/PrecisionArena.*.dll", "data_x/sub/PrecisionArena.Client.dll", false)]
    [InlineData("res://diagnostics/**", "res://diagnostics/smoke_test.tscn", true)]
    [InlineData("res://diagnostics/**", "res://app/diagnostics/x", false)]
    [InlineData("**/export_credentials.cfg", "res://export_credentials.cfg", true)]
    [InlineData("a?c", "abc", true)]
    [InlineData("a?c", "a/c", false)]
    [InlineData("xunit*", "xunit.core", true)]
    [InlineData("*.Tests", "PrecisionArena.Simulation.Tests", true)]
    [InlineData("a+b(c)", "a+b(c)", true)]
    [InlineData("**", "any/depth/at/all", true)]
    public void Glob_operators_and_case(string pattern, string path, bool expected) =>
        Assert.Equal(expected, new Glob(pattern).IsMatch(path));

    [Fact]
    public void Glob_handles_long_hostile_paths_in_linear_time()
    {
        string path = new string('a', 4_096) + "!";
        Assert.False(new Glob("**/*a*a*a*a*.pdb").IsMatch(path));
    }

    [Theory]
    [InlineData("app/Main.cs", true)]
    [InlineData(".godot/uid_cache.bin", true)]
    [InlineData("", false)]
    [InlineData("../escape", false)]
    [InlineData("a/../b", false)]
    [InlineData("./a", false)]
    [InlineData("a//b", false)]
    [InlineData("/rooted", false)]
    [InlineData("C:/drive", false)]
    [InlineData("a\\b", false)]
    [InlineData("nul\0", false)]
    public void Safe_relative_paths(string path, bool expected) =>
        Assert.Equal(expected, ExportPaths.IsSafeRelative(path));

    [Theory]
    [InlineData("app/Main.cs", "res://app/Main.cs")]
    [InlineData("res://app/Main.cs", "res://app/Main.cs")]
    [InlineData("../outside", null)]
    [InlineData("res://../outside", null)]
    public void Pck_paths_become_res_paths_unless_they_escape(string stored, string? expected) =>
        Assert.Equal(expected, ExportPaths.ToResPath(stored));
}
```

`tests/DevTools.Tests/PckReaderTests.cs`:
```csharp
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class PckReaderTests
{
    private static PckDirectory Read(byte[] bytes) => PckReader.Read(new MemoryStream(bytes));

    private static string Fails(byte[] bytes) => Assert.Throws<InvalidDataException>(() => Read(bytes)).Message;

    [Fact]
    public void Reads_header_and_entries()
    {
        byte[] bytes = new PckBuilder()
            .Add("app/Main.cs", "\n")
            .Add("app/main.tscn.remap", "[remap]\npath=\"res://x.scn\"\n")
            .Add("secret.bin", "xxxxxxxx", PckReader.FileEncrypted)
            .Build();

        PckDirectory pck = Read(bytes);

        Assert.Equal(4u, pck.FormatVersion);
        Assert.Equal("4.7.2", pck.EngineVersion);
        Assert.Equal(PckReader.RelativeFileBase, pck.Flags);
        Assert.Equal(112, pck.FileBase);
        Assert.Equal(3, pck.EntryCount);
        Assert.Equal(new[] { "res://app/Main.cs", "res://app/main.tscn.remap", "res://secret.bin" }, pck.Entries.Select(e => e.Path));
        Assert.Equal(new long[] { 1, 27, 8 }, pck.Entries.Select(e => e.Size));
        Assert.Equal(new[] { false, false, true }, pck.Entries.Select(e => e.Encrypted));
        Assert.Equal(new long[] { 0, 16, 48 }, pck.Entries.Select(e => e.Offset));
    }

    [Fact]
    public void Reads_an_empty_pack() => Assert.Empty(Read(new PckBuilder().Build()).Entries);

    [Fact]
    public void Rejects_bad_magic() => Assert.Contains("bad magic 0x", Fails(new PckBuilder { Magic = 0x12345678 }.Add("a", "b").Build()), StringComparison.Ordinal);

    [Theory]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(5u)]
    public void Rejects_unsupported_versions_by_value(uint version) =>
        Assert.Equal($"unsupported format version {version}", Fails(new PckBuilder { Version = version }.Build()));

    [Fact]
    public void Rejects_short_files() => Assert.Contains("shorter than the 40-byte header", Fails(new byte[20]), StringComparison.Ordinal);

    [Fact]
    public void Rejects_a_truncated_directory()
    {
        byte[] bytes = new PckBuilder().Add("app/Main.cs", "\n").Build();
        Assert.Contains("truncated", Fails(bytes[..^10]), StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_directory_offset_past_the_end()
    {
        byte[] bytes = new PckBuilder().Build();
        BitConverter.GetBytes(10_000UL).CopyTo(bytes, 32);
        Assert.Contains("directory offset 10000 is past the end", Fails(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_file_base_past_the_end()
    {
        byte[] bytes = new PckBuilder().Build();
        BitConverter.GetBytes(10_000UL).CopyTo(bytes, 24);
        Assert.Contains("file base 10000 is past the end", Fails(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_entry_data_past_the_end() =>
        Assert.Contains("is past the end", Fails(new PckBuilder { EntryOffsetOverride = ulong.MaxValue - 4 }.Add("a.txt", "x").Build()), StringComparison.Ordinal);

    [Theory]
    [InlineData(-1)]
    [InlineData(100_001)]
    public void Rejects_entry_counts_outside_the_limit(int count) =>
        Assert.Contains($"entry count {count} is outside 0..100000", Fails(new PckBuilder { CountOverride = count }.Build()), StringComparison.Ordinal);

    [Fact]
    public void Rejects_paths_longer_than_the_limit() =>
        Assert.Contains("path length 4100 is outside 1..4096", Fails(new PckBuilder().Add(new string('a', 4_100), "x").Build()), StringComparison.Ordinal);

    [Fact]
    public void Rejects_paths_that_escape_res() =>
        Assert.Contains("escapes res://", Fails(new PckBuilder().Add("../outside.txt", "x").Build()), StringComparison.Ordinal);

    [Fact]
    public void Reports_an_encrypted_directory_instead_of_guessing() =>
        Assert.Contains("the directory is encrypted (pack flags 0x3)", Fails(new PckBuilder { PackFlags = PckReader.RelativeFileBase | PckReader.DirectoryEncrypted }.Add("a", "b").Build()), StringComparison.Ordinal);

    [Fact]
    public void Rejects_sparse_bundles() =>
        Assert.Equal("sparse bundles are not supported", Fails(new PckBuilder { PackFlags = PckReader.SparseBundle }.Build()));

    [Fact]
    public void Reads_from_a_file()
    {
        using var dir = new TempDir();
        string path = dir.File("p.pck", bytes: new PckBuilder().Add("icon.svg", "<svg/>").Build());
        Assert.Equal("res://icon.svg", PckReader.Read(path).Entries.Single().Path);
    }
}
```

- [ ] **Step 4: Add both projects to the root solution and lock the test packages.**
```powershell
dotnet sln PrecisionArena.sln add tools/DevTools/PrecisionArena.DevTools.csproj tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj
dotnet restore tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj
```
Expected: two "added to the solution" lines and a new `tests/DevTools.Tests/packages.lock.json` (commit it). The client solution is not touched. `dotnet test tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj` now fails to compile: `Glob`, `ExportPaths` and `PckReader` don't exist yet.

- [ ] **Step 5: Implement the path rules.**
`tools/DevTools/Exports/Glob.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PrecisionArena.DevTools;

/// <summary>
/// Path patterns with <c>/</c> separators: <c>*</c> matches within one segment, <c>**</c> across segments
/// (<c>**/</c> also matches no segment), <c>?</c> one character. Matching ignores case. Non-backtracking,
/// so hostile paths from a PCK cost linear time.
/// </summary>
public sealed class Glob
{
    private readonly Regex _regex;

    public Glob(string pattern)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        Pattern = pattern;
        _regex = new Regex(ToRegex(pattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    public string Pattern { get; }

    public static bool AnyMatch(IEnumerable<Glob> globs, string path) => globs.Any(g => g.IsMatch(path));

    public static IReadOnlyList<Glob> All(IEnumerable<string> patterns) => patterns.Select(p => new Glob(p)).ToList();

    public bool IsMatch(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _regex.IsMatch(path);
    }

    private static string ToRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                bool slash = i + 2 < pattern.Length && pattern[i + 2] == '/';
                sb.Append(slash ? "(?:.*/)?" : ".*");
                i += slash ? 2 : 1;
            }
            else if (c == '*')
            {
                sb.Append("[^/]*");
            }
            else if (c == '?')
            {
                sb.Append("[^/]");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        return sb.Append('$').ToString();
    }
}

/// <summary>Relative export paths: <c>/</c> separators, no empty, <c>.</c> or <c>..</c> segment, no root, drive or backslash.</summary>
public static class ExportPaths
{
    public const string ResPrefix = "res://";

    public static bool IsSafeRelative(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Contains('\\', StringComparison.Ordinal) || path.Contains(':', StringComparison.Ordinal) || path.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A PCK directory path as <c>res://…</c>; null when it would escape the resource root.</summary>
    public static string? ToResPath(string stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        string relative = stored.StartsWith(ResPrefix, StringComparison.Ordinal) ? stored[ResPrefix.Length..] : stored;
        return IsSafeRelative(relative) ? ResPrefix + relative : null;
    }
}
```

- [ ] **Step 6: Implement the PCK reader.**
`tools/DevTools/Exports/PckReader.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PrecisionArena.DevTools;

public sealed record PckEntry(string Path, long Offset, long Size, uint Flags)
{
    public bool Encrypted => (Flags & PckReader.FileEncrypted) != 0;
}

public sealed record PckDirectory(uint FormatVersion, string EngineVersion, uint Flags, long FileBase, int EntryCount, IReadOnlyList<PckEntry> Entries);

/// <summary>
/// Reads the header and directory of a standalone PCK in the format Godot 4.7.2 writes (format version 4,
/// pinned from core/io/file_access_pack.cpp at tag 4.7.2-stable and checked on a real export). Every read is
/// bounded and offset-checked; anything it cannot read fully throws <see cref="InvalidDataException"/> with the value.
/// </summary>
/// <remarks>
/// Layout, little-endian: magic "GDPC"; u32 format version; u32 major, minor, patch; u32 pack flags; u64 file base;
/// u64 directory offset (both relative to the pack start); then at the directory offset u32 entry count and per entry
/// u32 path length, the path (UTF-8, zero-padded to that length, stored without <c>res://</c>), u64 offset (relative
/// to the file base), u64 size, 16-byte MD5, u32 file flags.
/// </remarks>
public static class PckReader
{
    public const uint Magic = 0x43504447;
    public const uint SupportedFormatVersion = 4;
    public const uint DirectoryEncrypted = 1;
    public const uint RelativeFileBase = 2;
    public const uint SparseBundle = 4;
    public const uint FileEncrypted = 1;
    public const uint FileRemoval = 2;
    public const uint FileDelta = 4;
    public const int MaxEntries = 100_000;
    public const int MaxPathBytes = 4_096;
    public const int HeaderBytes = 40;

    public static PckDirectory Read(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Read(stream);
    }

    public static PckDirectory Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        long length = stream.Length;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        Require(length >= HeaderBytes, $"file is {length} bytes, shorter than the {HeaderBytes}-byte header");
        stream.Position = 0;
        uint magic = reader.ReadUInt32();
        Require(magic == Magic, $"bad magic 0x{magic:x8}");
        uint version = reader.ReadUInt32();
        Require(version == SupportedFormatVersion, $"unsupported format version {version}");
        string engine = $"{reader.ReadUInt32()}.{reader.ReadUInt32()}.{reader.ReadUInt32()}";
        uint flags = reader.ReadUInt32();
        Require((flags & SparseBundle) == 0, "sparse bundles are not supported");
        ulong fileBase = reader.ReadUInt64();
        ulong directory = reader.ReadUInt64();
        Require(fileBase <= (ulong)length, $"file base {fileBase} is past the end ({length})");
        Require(directory <= (ulong)length - 4, $"directory offset {directory} is past the end ({length})");
        stream.Position = (long)directory;
        int count = reader.ReadInt32();
        Require(count is >= 0 and <= MaxEntries, $"entry count {count} is outside 0..{MaxEntries}");
        if ((flags & DirectoryEncrypted) != 0)
        {
            throw new InvalidDataException($"the directory is encrypted (pack flags 0x{flags:x}); entries cannot be listed");
        }

        var entries = new List<PckEntry>(count);
        for (int i = 0; i < count; i++)
        {
            Require(length - stream.Position >= 4, $"entry {i}: truncated");
            int pathBytes = reader.ReadInt32();
            Require(pathBytes is > 0 and <= MaxPathBytes, $"entry {i}: path length {pathBytes} is outside 1..{MaxPathBytes}");
            Require(length - stream.Position >= pathBytes + 36L, $"entry {i}: truncated");
            string stored = Encoding.UTF8.GetString(reader.ReadBytes(pathBytes)).TrimEnd('\0');
            string resPath = ExportPaths.ToResPath(stored) ?? throw new InvalidDataException($"entry {i}: path '{stored}' escapes res://");
            ulong offset = reader.ReadUInt64();
            ulong size = reader.ReadUInt64();
            stream.Position += 16;
            uint fileFlags = reader.ReadUInt32();
            Require(offset <= (ulong)length - fileBase && size <= (ulong)length - fileBase - offset, $"entry {i} ({resPath}): offset {offset} + size {size} is past the end");
            entries.Add(new PckEntry(resPath, (long)offset, (long)size, fileFlags));
        }

        return new PckDirectory(version, engine, flags, (long)fileBase, count, entries);
    }

    /// <summary>The entry's stored bytes (still encrypted if the entry is), at most <paramref name="maxBytes"/>.</summary>
    public static byte[] ReadContent(Stream stream, PckDirectory pck, PckEntry entry, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(pck);
        ArgumentNullException.ThrowIfNull(entry);
        stream.Position = pck.FileBase + entry.Offset;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        return reader.ReadBytes((int)Math.Min(entry.Size, maxBytes));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }
}
```

- [ ] **Step 7: Add DevTools to the coverage gate.**
`tools/test.ps1`:
```powershell
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'artifacts/logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$sln = Join-Path $root 'PrecisionArena.sln'

dotnet restore $sln --locked-mode 2>&1 | Tee-Object -FilePath (Join-Path $logs 'restore.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("restore failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

$targets = @(
    @{ Name = 'Simulation'; Project = 'tests/Simulation.Tests/PrecisionArena.Simulation.Tests.csproj'; Include = '[PrecisionArena.Simulation]*' },
    @{ Name = 'Protocol';   Project = 'tests/Protocol.Tests/PrecisionArena.Protocol.Tests.csproj';     Include = '[PrecisionArena.Protocol]*' },
    @{ Name = 'ClientCore'; Project = 'tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj'; Include = '[PrecisionArena.ClientCore]*' },
    @{ Name = 'DevTools';   Project = 'tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj';     Include = '[PrecisionArena.DevTools]*' }
)

foreach ($t in $targets) {
    $project = Join-Path $root $t.Project
    $coverageDir = Join-Path $logs "coverage-$($t.Name)/"
    dotnet test $project --no-restore --configuration Debug `
        --logger "trx;LogFileName=$($t.Name).trx" --results-directory $logs `
        /p:CollectCoverage=true /p:Threshold=80 /p:ThresholdType=line `
        "/p:Include=$($t.Include)" "/p:CoverletOutput=$coverageDir" /p:CoverletOutputFormat=cobertura `
        2>&1 | Tee-Object -FilePath (Join-Path $logs "test-$($t.Name).log")
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("$($t.Name) tests failed ($LASTEXITCODE)"); exit $LASTEXITCODE }
    $coverage = [xml](Get-Content (Join-Path $coverageDir 'coverage.cobertura.xml'))
    if ([int]$coverage.coverage.'lines-valid' -eq 0) { [Console]::Error.WriteLine("$($t.Name): coverage measured zero lines"); exit 1 }
}
```

- [ ] **Step 8: Run** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"`. Expected:
  - Simulation 295 passed (1 skipped), Protocol 69, ClientCore 168
  - DevTools `Passed: 50` at 90.51% line coverage
  - `exit=0`
- [ ] **Step 9: Commit** — `build: add DevTools project with path rules and PCK reader`

### Task 2: Metadata-only assembly inspector (TDD)

**Files:** Create `tests/DevTools.Fixtures/FakeGodotSharp/FakeGodotSharp.csproj`, `tests/DevTools.Fixtures/FakeGodotSharp/ScriptPathAttribute.cs`, `tests/DevTools.Fixtures/FakeClient/FakeClient.csproj`, `tests/DevTools.Fixtures/FakeClient/FixtureTypes.cs`, `tools/DevTools/Exports/AssemblyInspector.cs`, `tests/DevTools.Tests/AssemblyInspectorTests.cs`, `tests/DevTools.Tests/ArchitectureTests.cs` · Modify `tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj`, `PrecisionArena.sln`

The fixtures stand in for Godot's assemblies, so the release rules can be tested without the engine:
- **`GodotSharp`** defines `Godot.ScriptPathAttribute`, with the same shape as the engine's.
- **`PrecisionArena.Client`** is built optimized and has a script path, a literal the fixture PCK holds, a wrong-case literal, and a denied `SmokeTest` type.

They live outside the test project's folder because its `**/*.cs` glob would compile them.

- [ ] **Step 1: Create the fixtures.**
`tests/DevTools.Fixtures/FakeGodotSharp/FakeGodotSharp.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <!-- Test fixture only: an assembly named like the engine binding, so the export checks can be exercised without Godot. -->
    <AssemblyName>GodotSharp</AssemblyName>
    <RootNamespace>Godot</RootNamespace>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
</Project>
```

`tests/DevTools.Fixtures/FakeGodotSharp/ScriptPathAttribute.cs`:
```csharp
using System;

namespace Godot;

/// <summary>Same shape as GodotSharp's attribute, which Godot's source generators put on every script class.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ScriptPathAttribute(string path) : Attribute
{
    public string Path { get; } = path;
}
```

`tests/DevTools.Fixtures/FakeClient/FakeClient.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <!-- Test fixture only: named like the shipped client so the release-only rules run against it. Built optimized on purpose. -->
    <AssemblyName>PrecisionArena.Client</AssemblyName>
    <RootNamespace>PrecisionArena.Client</RootNamespace>
    <Optimize>true</Optimize>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../FakeGodotSharp/FakeGodotSharp.csproj" />
  </ItemGroup>
</Project>
```

`tests/DevTools.Fixtures/FakeClient/FixtureTypes.cs`:
```csharp
using Godot;

namespace PrecisionArena.Client;

/// <summary>Has a script path that the fixture PCK holds with this exact case.</summary>
[ScriptPath("res://app/Main.cs")]
public sealed class Main
{
    /// <summary>A literal the fixture PCK holds as <c>main.tscn.remap</c>.</summary>
    public static string Scene() => "res://app/main.tscn";

    /// <summary>Wrong case: the fixture PCK holds <c>res://app/main.tscn.remap</c>.</summary>
    public static string WrongCase() => "res://App/main.tscn";
}

/// <summary>A development-harness type name the release rules deny.</summary>
public sealed class SmokeTest
{
}
```

- [ ] **Step 2: Reference the fixture client from the tests and add it to the solution.**
`tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <!-- Only the test projects consume packages, so only they lock (see the Simulation.Tests csproj). -->
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
    <RootNamespace>PrecisionArena.DevTools.Tests</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../tools/DevTools/PrecisionArena.DevTools.csproj" />
    <ProjectReference Include="../DevTools.Fixtures/FakeClient/FakeClient.csproj" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="coverlet.msbuild" Version="[10.1.1]">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="[18.12.0]" />
    <PackageReference Include="xunit" Version="[2.9.3]" />
    <PackageReference Include="xunit.runner.visualstudio" Version="[4.0.1]">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
  </ItemGroup>
</Project>
```

`dotnet sln PrecisionArena.sln add tests/DevTools.Fixtures/FakeClient/FakeClient.csproj` → it adds `FakeClient` and, as a referenced project, `FakeGodotSharp`.

- [ ] **Step 3: Write the tests.** `Garbage_and_native_images…` reads `kernel32.dll`, so this suite is Windows-only, like CI.
`tests/DevTools.Tests/AssemblyInspectorTests.cs`:
```csharp
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class AssemblyInspectorTests
{
    private static string InBin(string file) => Path.Combine(AppContext.BaseDirectory, file);

    [Fact]
    public void Reads_name_references_and_types_of_a_real_engine_free_assembly()
    {
        AssemblyFacts facts = AssemblyInspector.Inspect(InBin("PrecisionArena.ClientCore.dll"));

        Assert.Equal("PrecisionArena.ClientCore", facts.Name);
        Assert.Contains("PrecisionArena.Simulation", facts.References);
        Assert.Contains("PrecisionArena.Protocol", facts.References);
        Assert.DoesNotContain(facts.References, r => r.StartsWith("GodotSharp", StringComparison.Ordinal));
        Assert.Contains("PrecisionArena.ClientCore.LocalPracticeSession", facts.TypeNames);
    }

    [Fact]
    public void Reads_script_paths_and_res_literals_of_the_fixture_client()
    {
        AssemblyFacts facts = AssemblyInspector.Inspect(InBin("PrecisionArena.Client.dll"));

        Assert.Equal("PrecisionArena.Client", facts.Name);
        Assert.Contains("GodotSharp", facts.References);
        Assert.Contains("PrecisionArena.Client.SmokeTest", facts.TypeNames);
        Assert.Equal(new[] { "res://App/main.tscn", "res://app/Main.cs", "res://app/main.tscn" }, facts.ResourcePaths);
        Assert.False(facts.OptimizationsDisabled);
    }

    [Fact]
    public void Optimization_flag_matches_the_runtime_view()
    {
        bool expected = typeof(AssemblyInspectorTests).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled ?? false;
        Assert.Equal(expected, AssemblyInspector.Inspect(typeof(AssemblyInspectorTests).Assembly.Location).OptimizationsDisabled);
        Assert.False(AssemblyInspector.Inspect(typeof(System.Text.Json.JsonSerializer).Assembly.Location).OptimizationsDisabled);
    }

    [Fact]
    public void Garbage_and_native_images_are_rejected_without_loading()
    {
        using var dir = new TempDir();
        Assert.Throws<BadImageFormatException>(() => AssemblyInspector.Inspect(dir.File("garbage.dll", "not a PE file at all")));
        Assert.Throws<InvalidDataException>(() => AssemblyInspector.Inspect(Path.Combine(Environment.SystemDirectory, "kernel32.dll")));
    }
}
```

`tests/DevTools.Tests/ArchitectureTests.cs`:
```csharp
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class ArchitectureTests
{
    [Fact]
    public void DevTools_has_no_engine_reference()
    {
        var referenced = typeof(PckReader).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
        Assert.DoesNotContain(referenced, n => n.StartsWith("GodotSharp", StringComparison.Ordinal));
    }

    [Fact]
    public void No_shipped_assembly_references_DevTools()
    {
        foreach (string name in new[] { "PrecisionArena.ClientCore", "PrecisionArena.Simulation", "PrecisionArena.Protocol" })
        {
            AssemblyFacts facts = AssemblyInspector.Inspect(Path.Combine(AppContext.BaseDirectory, name + ".dll"));
            Assert.DoesNotContain("PrecisionArena.DevTools", facts.References);
        }

        string root = RepoRoot();
        foreach (string project in new[] { "client/PrecisionArena.Client.csproj", "client/PrecisionArena.Client.sln" })
        {
            Assert.DoesNotContain("DevTools", File.ReadAllText(Path.Combine(root, project)), StringComparison.Ordinal);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PrecisionArena.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("PrecisionArena.sln not found above the test output directory");
    }
}
```

- [ ] **Step 4: Implement the inspector.**
  - The two `DebuggableAttribute` constructors have differently sized blobs (8 bytes for `DebuggingModes`, 6 for two booleans), and the inspector tells them apart by length.
  - Type and member names, references and `#US` literals are read straight from metadata, and nothing is loaded.

`tools/DevTools/Exports/AssemblyInspector.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace PrecisionArena.DevTools;

/// <summary>What the export checks need from one assembly, read as metadata. The file is never loaded or run.</summary>
public sealed record AssemblyFacts(
    string Name,
    IReadOnlyList<string> References,
    IReadOnlyList<string> TypeNames,
    bool OptimizationsDisabled,
    IReadOnlyList<string> ResourcePaths);

public static class AssemblyInspector
{
    /// <summary><c>DebuggingModes.DisableOptimizations</c>.</summary>
    private const int DisableOptimizations = 0x100;

    public static AssemblyFacts Inspect(string path)
    {
        using FileStream stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} has no .NET metadata");
        }

        MetadataReader md = pe.GetMetadataReader();
        if (!md.IsAssembly)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is not an assembly");
        }

        string name = md.GetString(md.GetAssemblyDefinition().Name);
        var references = md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var types = new List<string>();
        var resources = new SortedSet<string>(StringComparer.Ordinal);
        foreach (TypeDefinitionHandle handle in md.TypeDefinitions)
        {
            TypeDefinition type = md.GetTypeDefinition(handle);
            string ns = md.GetString(type.Namespace);
            string simple = md.GetString(type.Name);
            types.Add(ns.Length == 0 ? simple : ns + "." + simple);
            foreach (CustomAttributeHandle a in type.GetCustomAttributes())
            {
                if (AttributeTypeName(md, md.GetCustomAttribute(a)) == "Godot.ScriptPathAttribute" && SingleString(md, md.GetCustomAttribute(a)) is { } scriptPath)
                {
                    resources.Add(scriptPath);
                }
            }
        }

        foreach (string literal in UserStrings(md))
        {
            if (literal.StartsWith(ExportPaths.ResPrefix, StringComparison.Ordinal))
            {
                resources.Add(literal);
            }
        }

        return new AssemblyFacts(name, references, types, OptimizationsDisabled(md), resources.ToList());
    }

    private static IEnumerable<string> UserStrings(MetadataReader md)
    {
        int size = md.GetHeapSize(HeapIndex.UserString);
        UserStringHandle handle = MetadataTokens.UserStringHandle(1);
        while (!handle.IsNil && MetadataTokens.GetHeapOffset(handle) < size)
        {
            yield return md.GetUserString(handle);
            handle = md.GetNextHandle(handle);
        }
    }

    private static bool OptimizationsDisabled(MetadataReader md)
    {
        foreach (CustomAttributeHandle handle in md.GetAssemblyDefinition().GetCustomAttributes())
        {
            CustomAttribute attribute = md.GetCustomAttribute(handle);
            if (AttributeTypeName(md, attribute) != "System.Diagnostics.DebuggableAttribute")
            {
                continue;
            }

            // Prolog 0x0001, then either (DebuggingModes modes) — 8 bytes with the named-argument count — or
            // (bool isJITTrackingEnabled, bool isJITOptimizerDisabled) — 6 bytes.
            BlobReader blob = md.GetBlobReader(attribute.Value);
            blob.ReadUInt16();
            if (blob.Length >= 8)
            {
                return (blob.ReadInt32() & DisableOptimizations) != 0;
            }

            blob.ReadBoolean();
            return blob.ReadBoolean();
        }

        return false;
    }

    private static string? AttributeTypeName(MetadataReader md, CustomAttribute attribute)
    {
        EntityHandle parent = attribute.Constructor.Kind switch
        {
            HandleKind.MemberReference => md.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
            HandleKind.MethodDefinition => md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
            _ => default,
        };

        return parent.Kind switch
        {
            HandleKind.TypeReference => Full(md, md.GetTypeReference((TypeReferenceHandle)parent).Namespace, md.GetTypeReference((TypeReferenceHandle)parent).Name),
            HandleKind.TypeDefinition => Full(md, md.GetTypeDefinition((TypeDefinitionHandle)parent).Namespace, md.GetTypeDefinition((TypeDefinitionHandle)parent).Name),
            _ => null,
        };
    }

    private static string Full(MetadataReader md, StringHandle ns, StringHandle name) =>
        md.GetString(ns) is { Length: > 0 } n ? n + "." + md.GetString(name) : md.GetString(name);

    /// <summary>The first fixed argument when it is a string, as in <c>[ScriptPath("res://…")]</c>.</summary>
    private static string? SingleString(MetadataReader md, CustomAttribute attribute)
    {
        BlobReader blob = md.GetBlobReader(attribute.Value);
        return blob.Length > 2 && blob.ReadUInt16() == 1 ? blob.ReadSerializedString() : null;
    }
}
```

- [ ] **Step 5: Run** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → DevTools `Passed: 56` at 90.14%, `exit=0`.
- [ ] **Step 6: Commit** — `feat: add metadata-only assembly inspector`

### Task 3: Inventory, export checks, allowlist and the command line (TDD)

**Files:** Create `tools/DevTools/DevJson.cs`, `tools/DevTools/Exports/ExportInventory.cs`, `tools/DevTools/Exports/ExportAllowlist.cs`, `tools/DevTools/Exports/ExportChecker.cs`, `tools/export_allowlist.json`, `tests/DevTools.Tests/FakeExport.cs`, `tests/DevTools.Tests/InventoryTests.cs`, `tests/DevTools.Tests/ExportCheckerTests.cs`, `tests/DevTools.Tests/AllowlistTests.cs`, then `tools/DevTools/Program.cs`, `tools/DevTools/Cli.cs`, `tests/DevTools.Tests/CliTests.cs` · Modify `tools/DevTools/PrecisionArena.DevTools.csproj`, `tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj`

- [ ] **Step 1: Add the allowlist with empty file lists.** Task 4 fills `debug` and Task 5 fills `release`, from real exports.
`tools/export_allowlist.json`:
```json
{
  "schemaVersion": 1,
  "files": {
    "debug": [],
    "release": []
  },
  "deniedFiles": {
    "all": [
      "**/*.cs",
      "**/*.csproj",
      "**/*.sln",
      "**/export_credentials.cfg",
      "**/*.key",
      "**/*Tests*.dll",
      "**/xunit*",
      "**/coverlet*",
      "**/Microsoft.TestPlatform*"
    ],
    "release": [
      "**/*.pdb",
      "PrecisionArena.console.exe"
    ]
  },
  "assemblies": {
    "expected": [
      "PrecisionArena.Client",
      "PrecisionArena.ClientCore",
      "PrecisionArena.Simulation",
      "PrecisionArena.Protocol"
    ],
    "engineFree": [
      "PrecisionArena.ClientCore",
      "PrecisionArena.Simulation",
      "PrecisionArena.Protocol"
    ],
    "deniedReferences": [
      "GodotSharpEditor",
      "PrecisionArena.DevTools",
      "xunit*",
      "coverlet*",
      "Microsoft.TestPlatform*",
      "*.Tests"
    ],
    "releaseDeniedTypes": [
      "SmokeTest",
      "ManualSessionClock",
      "FixedSessionEntropy"
    ]
  },
  "pck": {
    "denied": [
      "res://diagnostics/**",
      "**/*.csproj",
      "**/*.sln",
      "res://export_presets.cfg",
      "**/export_credentials.cfg"
    ]
  }
}
```

- [ ] **Step 2: Copy the allowlist next to the tests.**
`tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
    <!-- Only the test projects consume packages, so only they lock (see the Simulation.Tests csproj). -->
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
    <RootNamespace>PrecisionArena.DevTools.Tests</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../tools/DevTools/PrecisionArena.DevTools.csproj" />
    <ProjectReference Include="../DevTools.Fixtures/FakeClient/FakeClient.csproj" />
  </ItemGroup>
  <ItemGroup>
    <None Include="../../tools/export_allowlist.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="coverlet.msbuild" Version="[10.1.1]">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="[18.12.0]" />
    <PackageReference Include="xunit" Version="[2.9.3]" />
    <PackageReference Include="xunit.runner.visualstudio" Version="[4.0.1]">
      <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
      <PrivateAssets>all</PrivateAssets>
    </PackageReference>
  </ItemGroup>
</Project>
```

- [ ] **Step 3: Write the tests.** `FakeExport` copies the real ClientCore, Simulation and Protocol from the test output. Those are Debug builds, so the release tests expect exactly three `assemblies.unoptimized` violations, while the fixture client is optimized.
`tests/DevTools.Tests/FakeExport.cs`:
```csharp
using System;
using System.IO;
using System.Linq;

namespace PrecisionArena.DevTools.Tests;

/// <summary>A minimal export folder: executable, PCK, and the real ClientCore/Simulation/Protocol assemblies plus the fixture client.</summary>
internal static class FakeExport
{
    public const string Data = "data_PrecisionArena.Client_windows_x86_64";

    public static PckBuilder DefaultPck() => new PckBuilder()
        .Add("app/Main.cs", "\n")
        .Add("app/main.tscn.remap", "[remap]\n")
        .Add("project.binary", "binary");

    public static void Create(TempDir dir, PckBuilder? pck = null, bool withPdb = false)
    {
        dir.File("PrecisionArena.exe", "exe");
        dir.File("PrecisionArena.pck", bytes: (pck ?? DefaultPck()).Build());
        foreach (string name in new[] { "PrecisionArena.Client", "PrecisionArena.ClientCore", "PrecisionArena.Simulation", "PrecisionArena.Protocol" })
        {
            string target = System.IO.Path.Combine(dir.Path, Data, name + ".dll");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(System.IO.Path.Combine(AppContext.BaseDirectory, name + ".dll"), target, overwrite: true);
            if (withPdb)
            {
                dir.File($"{Data}/{name}.pdb", "pdb");
            }
        }
    }

    public static ExportAllowlist Allowlist(TempDir dir, string config) =>
        DefaultAllowlist().WithFiles(config, ExportInventory.Build(dir.Path, config, "test").Files.Select(f => f.Path));

    public static ExportAllowlist DefaultAllowlist() => ExportAllowlist.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "export_allowlist.json"));
}
```

`tests/DevTools.Tests/InventoryTests.cs`:
```csharp
using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class InventoryTests
{
    [Fact]
    public void Lists_every_file_sorted_with_slash_paths_hashes_and_totals()
    {
        using var dir = new TempDir();
        dir.File("b.txt", "abc");
        dir.File("A.txt", string.Empty);
        dir.File("data_x/z.dll", "12345");
        dir.File("PrecisionArena.pck", bytes: new PckBuilder().Add("app/Main.cs", "\n").Build());

        ExportInventory inventory = ExportInventory.Build(dir.Path, "debug", "20261121T000000Z-abc1234");

        Assert.Equal(new[] { "A.txt", "PrecisionArena.pck", "b.txt", "data_x/z.dll" }, inventory.Files.Select(f => f.Path));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", inventory.Files.Single(f => f.Path == "b.txt").Sha256);
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", inventory.Files.Single(f => f.Path == "A.txt").Sha256);
        Assert.Equal(4, inventory.FileCount);
        Assert.Equal(inventory.Files.Sum(f => f.Bytes), inventory.TotalBytes);
        Assert.Equal("20261121T000000Z-abc1234", inventory.BuildId);
        Assert.Equal("res://app/Main.cs", inventory.Pck!.Entries.Single().Path);
        Assert.Null(inventory.PckError);
    }

    [Fact]
    public void A_missing_or_unreadable_pck_is_recorded_not_thrown()
    {
        using var dir = new TempDir();
        dir.File("x.txt", "x");
        ExportInventory missing = ExportInventory.Build(dir.Path, "release", "b");
        Assert.Null(missing.Pck);
        Assert.Equal("PrecisionArena.pck is missing", missing.PckError);

        dir.File("PrecisionArena.pck", bytes: new byte[64]);
        ExportInventory unreadable = ExportInventory.Build(dir.Path, "release", "b");
        Assert.Null(unreadable.Pck);
        Assert.Equal("bad magic 0x00000000", unreadable.PckError);
    }

    [Fact]
    public void A_missing_folder_throws() =>
        Assert.Throws<DirectoryNotFoundException>(() => ExportInventory.Build(Path.Combine(Path.GetTempPath(), "pa-missing-" + System.Guid.NewGuid()), "debug", "b"));
}
```

`tests/DevTools.Tests/ExportCheckerTests.cs`:
```csharp
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class ExportCheckerTests
{
    private static ExportCheckReport Check(TempDir dir, string config, ExportAllowlist allowlist) =>
        ExportChecker.Check(dir.Path, ExportInventory.Build(dir.Path, config, "test"), allowlist);

    private static List<string> Rules(ExportCheckReport report) => report.Violations.Select(v => $"{v.Rule} {v.Path}").ToList();

    [Fact]
    public void A_debug_export_matching_its_allowlist_passes()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir, withPdb: true);

        ExportCheckReport report = Check(dir, "debug", FakeExport.Allowlist(dir, "debug"));

        Assert.True(report.Passed, string.Join("; ", Rules(report)));
        Assert.Equal("debug", report.Config);
        Assert.Equal("test", report.BuildId);
    }

    [Fact]
    public void Missing_unexpected_and_denied_files_are_each_reported()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir);
        ExportAllowlist allowlist = FakeExport.Allowlist(dir, "debug");
        allowlist = allowlist.WithFiles("debug", allowlist.Files.Debug.Append("gone.txt"));
        dir.File("extra.txt", "x");
        dir.File("src/Main.cs", "class Main {}");

        List<string> rules = Rules(Check(dir, "debug", allowlist));

        Assert.Contains("files.missing gone.txt", rules);
        Assert.Contains("files.unexpected extra.txt", rules);
        Assert.Contains("files.unexpected src/Main.cs", rules);
        Assert.Contains("files.denied src/Main.cs", rules);
    }

    [Fact]
    public void Denied_patterns_win_over_the_exact_list()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir, withPdb: true);
        dir.File("PrecisionArena.console.exe", "wrapper");

        ExportCheckReport report = Check(dir, "release", FakeExport.Allowlist(dir, "release"));

        List<string> rules = Rules(report);
        Assert.Contains("files.denied PrecisionArena.console.exe", rules);
        Assert.Contains($"files.denied {FakeExport.Data}/PrecisionArena.ClientCore.pdb", rules);
        Assert.DoesNotContain(rules, r => r.StartsWith("files.missing", System.StringComparison.Ordinal) || r.StartsWith("files.unexpected", System.StringComparison.Ordinal));
    }

    [Fact]
    public void Release_rules_find_harness_types_wrong_case_paths_and_unoptimized_libraries()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir);

        ExportCheckReport report = Check(dir, "release", FakeExport.Allowlist(dir, "release"));

        Assert.False(report.Passed);
        Assert.Contains(report.Violations, v => v.Rule == "assemblies.deniedType" && v.Detail == "defines PrecisionArena.Client.SmokeTest");
        Violation wrongCase = Assert.Single(report.Violations, v => v.Rule == "assemblies.resourcePath");
        Assert.Equal("res://App/main.tscn is not in the PCK with that exact case", wrongCase.Detail);

        // The real libraries in the test output are Debug builds; the fixture client is built optimized.
        bool debugLibraries = AssemblyInspector.Inspect(Path.Combine(System.AppContext.BaseDirectory, "PrecisionArena.Simulation.dll")).OptimizationsDisabled;
        Assert.Equal(debugLibraries ? 3 : 0, report.Violations.Count(v => v.Rule == "assemblies.unoptimized"));
        Assert.DoesNotContain(report.Violations, v => v.Rule == "assemblies.unoptimized" && v.Path.EndsWith("PrecisionArena.Client.dll", System.StringComparison.Ordinal));
    }

    [Fact]
    public void Debug_exports_skip_the_release_only_rules()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir);
        Assert.True(Check(dir, "debug", FakeExport.Allowlist(dir, "debug")).Passed);
    }

    [Fact]
    public void Assembly_set_engine_boundary_and_denied_references_are_checked()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir);
        File.Delete(Path.Combine(dir.Path, FakeExport.Data, "PrecisionArena.Protocol.dll"));
        File.Copy(typeof(ExportCheckerTests).Assembly.Location, Path.Combine(dir.Path, FakeExport.Data, "PrecisionArena.DevTools.Tests.dll"));
        dir.File($"{FakeExport.Data}/PrecisionArena.Broken.dll", "not an assembly");
        ExportAllowlist allowlist = FakeExport.Allowlist(dir, "debug");
        allowlist = allowlist with { Assemblies = allowlist.Assemblies with { EngineFree = allowlist.Assemblies.EngineFree.Append("PrecisionArena.Client").ToList() } };

        ExportCheckReport report = Check(dir, "debug", allowlist);

        Assert.Contains(report.Violations, v => v.Rule == "assemblies.set" && v.Path == "PrecisionArena.Protocol" && v.Detail == "expected assembly is missing");
        Assert.Contains(report.Violations, v => v.Rule == "assemblies.set" && v.Path == "PrecisionArena.DevTools.Tests" && v.Detail == "unexpected PrecisionArena assembly");
        Assert.Contains(report.Violations, v => v.Rule == "assemblies.engineFree" && v.Detail == "PrecisionArena.Client references GodotSharp");
        Assert.Contains(report.Violations, v => v.Rule == "assemblies.deniedReference" && v.Detail.StartsWith("PrecisionArena.DevTools.Tests references xunit", System.StringComparison.Ordinal));
        Assert.Contains(report.Violations, v => v.Rule == "assemblies.deniedReference" && v.Detail.StartsWith("PrecisionArena.DevTools.Tests references PrecisionArena.DevTools (", System.StringComparison.Ordinal));
        Assert.Contains(report.Violations, v => v.Rule == "files.denied" && v.Path.EndsWith("PrecisionArena.DevTools.Tests.dll", System.StringComparison.Ordinal));
        Assert.Contains(report.Violations, v => v.Rule == "assemblies.unreadable" && v.Path.EndsWith("PrecisionArena.Broken.dll", System.StringComparison.Ordinal));
    }

    [Fact]
    public void Pck_denied_entries_and_script_source_are_reported()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir, FakeExport.DefaultPck()
            .Add("diagnostics/smoke_test.tscn", "scene")
            .Add("export_presets.cfg", "[preset.0]")
            .Add("features/Leak.cs", "public class Leak {}"));

        List<string> rules = Rules(Check(dir, "debug", FakeExport.Allowlist(dir, "debug")));

        Assert.Contains("pck.denied res://diagnostics/smoke_test.tscn", rules);
        Assert.Contains("pck.denied res://export_presets.cfg", rules);
        Assert.Contains("pck.scriptContent res://features/Leak.cs", rules);
        Assert.DoesNotContain("pck.scriptContent res://app/Main.cs", rules);
    }

    [Fact]
    public void An_unreadable_pck_is_a_violation_and_skips_the_resource_path_rule()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir, new PckBuilder { Version = 3 });

        ExportCheckReport report = Check(dir, "release", FakeExport.Allowlist(dir, "release"));

        Violation pck = Assert.Single(report.Violations, v => v.Rule == "pck.unreadable");
        Assert.Equal("unsupported format version 3", pck.Detail);
        Assert.DoesNotContain(report.Violations, v => v.Rule == "assemblies.resourcePath");
    }
}
```

`tests/DevTools.Tests/AllowlistTests.cs`:
```csharp
using System;
using System.IO;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class AllowlistTests
{
    [Fact]
    public void The_repository_allowlist_loads_and_denies_what_the_spec_lists()
    {
        ExportAllowlist allowlist = FakeExport.DefaultAllowlist();

        Assert.Equal(1, allowlist.SchemaVersion);
        Assert.Contains("**/*.pdb", allowlist.DeniedFor("release"));
        Assert.DoesNotContain("**/*.pdb", allowlist.DeniedFor("debug"));
        Assert.Contains("**/*.cs", allowlist.DeniedFor("debug"));
        Assert.Equal(new[] { "SmokeTest", "ManualSessionClock", "FixedSessionEntropy" }, allowlist.Assemblies.ReleaseDeniedTypes);
        Assert.Contains("res://diagnostics/**", allowlist.Pck.Denied);
    }

    [Fact]
    public void With_files_sorts_ordinally_and_touches_one_config()
    {
        ExportAllowlist allowlist = FakeExport.DefaultAllowlist().WithFiles("release", new[] { "b", "B", "a" });
        Assert.Equal(new[] { "B", "a", "b" }, allowlist.Files.Release);
        Assert.Equal(FakeExport.DefaultAllowlist().Files.Debug, allowlist.Files.Debug);
    }

    [Theory]
    [InlineData("{ \"schemaVersion\": 2, \"files\": { \"debug\": [], \"release\": [] }, \"deniedFiles\": { \"all\": [], \"release\": [] }, \"assemblies\": { \"expected\": [], \"engineFree\": [], \"deniedReferences\": [], \"releaseDeniedTypes\": [] }, \"pck\": { \"denied\": [] } }", "schemaVersion 2 is not supported")]
    [InlineData("{ \"schemaVersion\": 1 }", "")]
    [InlineData("[]", "")]
    [InlineData("null", "holds null")]
    public void Invalid_allowlists_are_rejected(string json, string message)
    {
        using var dir = new TempDir();
        string path = dir.File("a.json", json);
        Assert.Contains(message, Assert.Throws<InvalidDataException>(() => ExportAllowlist.Load(path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Oversized_allowlists_are_rejected_before_parsing()
    {
        using var dir = new TempDir();
        string path = dir.File("a.json", new string(' ', (int)ExportAllowlist.MaxBytes + 1));
        Assert.Contains("is larger than", Assert.Throws<InvalidDataException>(() => ExportAllowlist.Load(path)).Message, StringComparison.Ordinal);
    }
}
```

- [ ] **Step 4: Implement JSON, inventory, allowlist and checks.**
`tools/DevTools/DevJson.cs`:
```csharp
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrecisionArena.DevTools;

/// <summary>One JSON style for every DevTools file: camelCase, indented, LF, strict on read.</summary>
public static class DevJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        MaxDepth = 16,
    };

    public static void Write<T>(string path, T value)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(value, Options) + "\n");
    }

    /// <summary>Reads a size-limited, strictly parsed document; throws <see cref="InvalidDataException"/> on any problem.</summary>
    public static T Read<T>(string path, long maxBytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var info = new FileInfo(path);
        if (info.Length > maxBytes)
        {
            throw new InvalidDataException($"{path} is larger than {maxBytes} bytes");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options) ?? throw new InvalidDataException($"{path} holds null");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }
    }
}
```

`tools/DevTools/Exports/ExportInventory.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace PrecisionArena.DevTools;

public sealed record InventoryFile(string Path, long Bytes, string Sha256);

public sealed record InventoryPckEntry(string Path, long Bytes, bool Encrypted);

public sealed record InventoryPck(uint FormatVersion, string EngineVersion, uint Flags, int EntryCount, IReadOnlyList<InventoryPckEntry> Entries);

/// <summary>Every file of an export folder, plus its PCK directory. <see cref="PckError"/> says why <see cref="Pck"/> is null.</summary>
public sealed record ExportInventory(
    int SchemaVersion,
    string BuildId,
    string Config,
    int FileCount,
    long TotalBytes,
    IReadOnlyList<InventoryFile> Files,
    InventoryPck? Pck,
    string? PckError)
{
    public const int CurrentSchema = 1;
    public const string PckFileName = "PrecisionArena.pck";

    public static ExportInventory Build(string directory, string config, string buildId)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        string root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"export folder not found: {directory}");
        }

        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => new InventoryFile(Path.GetRelativePath(root, f).Replace('\\', '/'), new FileInfo(f).Length, Sha256Of(f)))
            .OrderBy(f => f.Path, StringComparer.Ordinal)
            .ToList();

        InventoryPck? pck = null;
        string? pckError = null;
        string pckPath = Path.Combine(root, PckFileName);
        if (!File.Exists(pckPath))
        {
            pckError = $"{PckFileName} is missing";
        }
        else
        {
            try
            {
                PckDirectory read = PckReader.Read(pckPath);
                pck = new InventoryPck(read.FormatVersion, read.EngineVersion, read.Flags, read.EntryCount, read.Entries.Select(e => new InventoryPckEntry(e.Path, e.Size, e.Encrypted)).ToList());
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                pckError = ex.Message;
            }
        }

        return new ExportInventory(CurrentSchema, buildId, config, files.Count, files.Sum(f => f.Bytes), files, pck, pckError);
    }

    public static string Sha256Of(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
```

`tools/DevTools/Exports/ExportAllowlist.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PrecisionArena.DevTools;

public sealed record AllowlistFiles(IReadOnlyList<string> Debug, IReadOnlyList<string> Release);

public sealed record AllowlistDenied(IReadOnlyList<string> All, IReadOnlyList<string> Release);

public sealed record AllowlistAssemblies(
    IReadOnlyList<string> Expected,
    IReadOnlyList<string> EngineFree,
    IReadOnlyList<string> DeniedReferences,
    IReadOnlyList<string> ReleaseDeniedTypes);

public sealed record AllowlistPck(IReadOnlyList<string> Denied);

/// <summary><c>tools/export_allowlist.json</c>: the exact reviewed file list per configuration, plus denied patterns and assembly rules.</summary>
public sealed record ExportAllowlist(int SchemaVersion, AllowlistFiles Files, AllowlistDenied DeniedFiles, AllowlistAssemblies Assemblies, AllowlistPck Pck)
{
    public const int CurrentSchema = 1;
    public const long MaxBytes = 1024 * 1024;

    public static ExportAllowlist Load(string path)
    {
        ExportAllowlist allowlist = DevJson.Read<ExportAllowlist>(path, MaxBytes);
        return allowlist.SchemaVersion == CurrentSchema ? allowlist : throw new InvalidDataException($"{path}: schemaVersion {allowlist.SchemaVersion} is not supported");
    }

    public IReadOnlyList<string> FilesFor(string config) => config == ExportConfigs.Release ? Files.Release : Files.Debug;

    public IReadOnlyList<string> DeniedFor(string config) => config == ExportConfigs.Release ? DeniedFiles.All.Concat(DeniedFiles.Release).ToList() : DeniedFiles.All;

    /// <summary>A copy whose exact list for <paramref name="config"/> is <paramref name="paths"/>, sorted ordinally.</summary>
    public ExportAllowlist WithFiles(string config, IEnumerable<string> paths)
    {
        List<string> sorted = paths.OrderBy(p => p, StringComparer.Ordinal).ToList();
        return this with { Files = config == ExportConfigs.Release ? Files with { Release = sorted } : Files with { Debug = sorted } };
    }
}

public static class ExportConfigs
{
    public const string Debug = "debug";
    public const string Release = "release";

    public static bool IsValid(string? config) => config is Debug or Release;
}
```

`tools/DevTools/Exports/ExportChecker.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PrecisionArena.DevTools;

public sealed record Violation(string Rule, string Path, string Detail);

public sealed record ExportCheckReport(int SchemaVersion, string BuildId, string Config, bool Passed, IReadOnlyList<Violation> Violations)
{
    public const int CurrentSchema = 1;
}

/// <summary>Applies the file, assembly and PCK rules to one export. Collects every violation instead of stopping at the first.</summary>
public static class ExportChecker
{
    /// <summary><c>dotnet/include_scripts_content=false</c> exports each script as a single newline (observed on 4.7.2).</summary>
    public const long MaxScriptPlaceholderBytes = 1;

    private static readonly Glob ProjectAssembly = new("data_*/PrecisionArena.*.dll");

    public static ExportCheckReport Check(string directory, ExportInventory inventory, ExportAllowlist allowlist)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(allowlist);
        string root = Path.GetFullPath(directory);
        string config = inventory.Config;
        bool release = config == ExportConfigs.Release;
        var violations = new List<Violation>();
        CheckFiles(inventory, allowlist, config, violations);
        HashSet<string>? pckPaths = CheckPck(inventory, allowlist, violations);
        CheckAssemblies(root, inventory, allowlist, release, pckPaths, violations);
        return new ExportCheckReport(ExportCheckReport.CurrentSchema, inventory.BuildId, config, violations.Count == 0, violations);
    }

    private static void CheckFiles(ExportInventory inventory, ExportAllowlist allowlist, string config, List<Violation> violations)
    {
        var actual = new HashSet<string>(inventory.Files.Select(f => f.Path), StringComparer.Ordinal);
        var expected = new HashSet<string>(allowlist.FilesFor(config), StringComparer.Ordinal);
        foreach (string path in expected.Where(p => !actual.Contains(p)).OrderBy(p => p, StringComparer.Ordinal))
        {
            violations.Add(new Violation("files.missing", path, "listed in the allowlist but not in the export"));
        }

        foreach (string path in actual.Where(p => !expected.Contains(p)).OrderBy(p => p, StringComparer.Ordinal))
        {
            violations.Add(new Violation("files.unexpected", path, "in the export but not in the allowlist"));
        }

        IReadOnlyList<Glob> denied = Glob.All(allowlist.DeniedFor(config));
        foreach (InventoryFile file in inventory.Files)
        {
            if (denied.FirstOrDefault(g => g.IsMatch(file.Path)) is { } glob)
            {
                violations.Add(new Violation("files.denied", file.Path, $"matches denied pattern {glob.Pattern}"));
            }
        }
    }

    private static HashSet<string>? CheckPck(ExportInventory inventory, ExportAllowlist allowlist, List<Violation> violations)
    {
        if (inventory.Pck is not { } pck)
        {
            violations.Add(new Violation("pck.unreadable", ExportInventory.PckFileName, inventory.PckError ?? "not read"));
            return null;
        }

        IReadOnlyList<Glob> denied = Glob.All(allowlist.Pck.Denied);
        foreach (InventoryPckEntry entry in pck.Entries)
        {
            if (denied.FirstOrDefault(g => g.IsMatch(entry.Path)) is { } glob)
            {
                violations.Add(new Violation("pck.denied", entry.Path, $"matches denied pattern {glob.Pattern}"));
            }

            if (entry.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && entry.Bytes > MaxScriptPlaceholderBytes)
            {
                violations.Add(new Violation("pck.scriptContent", entry.Path, $"{entry.Bytes} bytes; script placeholders are {MaxScriptPlaceholderBytes} byte"));
            }
        }

        return new HashSet<string>(pck.Entries.Select(e => e.Path), StringComparer.Ordinal);
    }

    private static void CheckAssemblies(string root, ExportInventory inventory, ExportAllowlist allowlist, bool release, HashSet<string>? pckPaths, List<Violation> violations)
    {
        AllowlistAssemblies rules = allowlist.Assemblies;
        IReadOnlyList<Glob> deniedReferences = Glob.All(rules.DeniedReferences);
        var deniedTypes = new HashSet<string>(rules.ReleaseDeniedTypes, StringComparer.Ordinal);
        var engineFree = new HashSet<string>(rules.EngineFree, StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (InventoryFile file in inventory.Files.Where(f => ProjectAssembly.IsMatch(f.Path)))
        {
            AssemblyFacts facts;
            try
            {
                facts = AssemblyInspector.Inspect(Path.Combine(root, file.Path));
            }
            catch (Exception ex) when (ex is InvalidDataException or BadImageFormatException)
            {
                violations.Add(new Violation("assemblies.unreadable", file.Path, ex.Message));
                continue;
            }

            found.Add(facts.Name);
            foreach (string reference in facts.References)
            {
                if (engineFree.Contains(facts.Name) && reference.StartsWith("GodotSharp", StringComparison.Ordinal))
                {
                    violations.Add(new Violation("assemblies.engineFree", file.Path, $"{facts.Name} references {reference}"));
                }

                if (deniedReferences.FirstOrDefault(g => g.IsMatch(reference)) is { } glob)
                {
                    violations.Add(new Violation("assemblies.deniedReference", file.Path, $"{facts.Name} references {reference} ({glob.Pattern})"));
                }
            }

            if (!release)
            {
                continue;
            }

            if (facts.OptimizationsDisabled)
            {
                violations.Add(new Violation("assemblies.unoptimized", file.Path, $"{facts.Name} was built with optimizations disabled"));
            }

            if (facts.Name != "PrecisionArena.Client")
            {
                continue;
            }

            foreach (string type in facts.TypeNames.Where(t => deniedTypes.Contains(t[(t.LastIndexOf('.') + 1)..])))
            {
                violations.Add(new Violation("assemblies.deniedType", file.Path, $"defines {type}"));
            }

            foreach (string resource in facts.ResourcePaths)
            {
                if (pckPaths is not null && !pckPaths.Contains(resource) && !pckPaths.Contains(resource + ".remap") && !pckPaths.Contains(resource + ".import"))
                {
                    violations.Add(new Violation("assemblies.resourcePath", file.Path, $"{resource} is not in the PCK with that exact case"));
                }
            }
        }

        foreach (string name in rules.Expected.Where(n => !found.Contains(n)))
        {
            violations.Add(new Violation("assemblies.set", name, "expected assembly is missing"));
        }

        foreach (string name in found.Where(n => !rules.Expected.Contains(n, StringComparer.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
        {
            violations.Add(new Violation("assemblies.set", name, "unexpected PrecisionArena assembly"));
        }
    }
}
```

- [ ] **Step 5: Run** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → DevTools `Passed: 74` at 92.97%, `exit=0`.
- [ ] **Step 6: Commit** — `feat: add export inventory, allowlist and checks to DevTools`
- [ ] **Step 7: Make DevTools a console app.**
`tools/DevTools/PrecisionArena.DevTools.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <RootNamespace>PrecisionArena.DevTools</RootNamespace>
  </PropertyGroup>
  <!-- Development tooling: inventories and checks exports, benchmarks the simulation. It never ships, and no shipped project may reference it. No packages, so nothing to lock. -->
  <ItemGroup>
    <ProjectReference Include="../../shared/ClientCore/PrecisionArena.ClientCore.csproj" />
    <ProjectReference Include="../../shared/Simulation/PrecisionArena.Simulation.csproj" />
  </ItemGroup>
</Project>
```

`tools/DevTools/Program.cs`:
```csharp
using System;
using PrecisionArena.DevTools;

return Cli.Run(args, Console.Out, Console.Error);
```

- [ ] **Step 8: Write the command-line tests, then the command line.**
  - `inspect` is R0's evidence of what a shipped assembly exposes; the spec's command list has no command for this.
  - Options are read before any I/O, so a missing `--out` is a usage error and not a "folder not found".

`tests/DevTools.Tests/CliTests.cs`:
```csharp
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class CliTests
{
    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int code = Cli.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Theory]
    [InlineData(new string[0], "no command")]
    [InlineData(new[] { "frobnicate" }, "unknown command 'frobnicate'")]
    [InlineData(new[] { "inventory", "dir", "--config" }, "option '--config' needs a value")]
    [InlineData(new[] { "inventory", "dir", "--", "x" }, "option '--' needs a value")]
    [InlineData(new[] { "inventory", "dir", "--config", "debug", "--config", "release" }, "option '--config' is given twice")]
    [InlineData(new[] { "inventory", "dir", "--config", "debug", "--color", "x" }, "unknown option '--color'")]
    [InlineData(new[] { "inventory", "--config", "debug", "--out", "x" }, "expected exactly one <dir>, got 0")]
    [InlineData(new[] { "inventory", "a", "b", "--config", "debug", "--out", "x" }, "expected exactly one <dir>, got 2")]
    [InlineData(new[] { "inventory", "dir", "--config", "Debug", "--out", "x" }, "--config must be debug or release, got 'Debug'")]
    [InlineData(new[] { "inventory", "dir", "--config", "debug" }, "missing --out")]
    public void Usage_errors_exit_2_with_the_reason(string[] args, string reason)
    {
        (int code, _, string err) = Run(args);
        Assert.Equal(Cli.UsageOrIo, code);
        Assert.Contains("error: " + reason, err, System.StringComparison.Ordinal);
        Assert.Contains("usage:", err, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Io_errors_exit_2_without_usage()
    {
        (int code, _, string err) = Run("inventory", Path.Combine(Path.GetTempPath(), "pa-missing-" + System.Guid.NewGuid()), "--config", "debug", "--out", "x.json");
        Assert.Equal(Cli.UsageOrIo, code);
        Assert.StartsWith("error: export folder not found", err, System.StringComparison.Ordinal);
        Assert.DoesNotContain("usage:", err, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Inventory_writes_the_document_and_a_summary()
    {
        using var dir = new TempDir();
        using var outDir = new TempDir();
        FakeExport.Create(dir);
        string outFile = Path.Combine(outDir.Path, "nested", "inventory.json");

        (int code, string output, _) = Run("inventory", dir.Path, "--config", "release", "--out", outFile, "--build-id", "20261121T000000Z-abc1234");

        Assert.Equal(Cli.Pass, code);
        Assert.Equal("6 files", output.Split(',')[0]);
        Assert.EndsWith("PCK 3 entries\n", output.Replace("\r\n", "\n", System.StringComparison.Ordinal), System.StringComparison.Ordinal);
        string json = File.ReadAllText(outFile);
        Assert.DoesNotContain("\r", json, System.StringComparison.Ordinal);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.Equal("20261121T000000Z-abc1234", doc.RootElement.GetProperty("buildId").GetString());
        Assert.Equal(6, doc.RootElement.GetProperty("fileCount").GetInt32());
    }

    [Fact]
    public void Allowlist_update_then_check_export_round_trips()
    {
        using var dir = new TempDir();
        using var work = new TempDir();
        FakeExport.Create(dir);
        string allowlist = Path.Combine(work.Path, "allowlist.json");
        DevJson.Write(allowlist, FakeExport.DefaultAllowlist().WithFiles("debug", []).WithFiles("release", []));
        string report = Path.Combine(work.Path, "report.json");

        (int failCode, string failOut, _) = Run("check-export", dir.Path, "--config", "debug", "--allowlist", allowlist, "--out", report);
        Assert.Equal(Cli.CheckFailed, failCode);
        Assert.Contains("VIOLATION files.unexpected PrecisionArena.exe: in the export but not in the allowlist", failOut, System.StringComparison.Ordinal);
        Assert.Contains("CHECK FAIL debug: 6 violation(s)", failOut, System.StringComparison.Ordinal);

        (int updateCode, string updateOut, _) = Run("allowlist-update", dir.Path, "--config", "debug", "--allowlist", allowlist);
        Assert.Equal(Cli.Pass, updateCode);
        Assert.StartsWith("debug: 6 files (6 added, 0 removed)", updateOut, System.StringComparison.Ordinal);
        ExportAllowlist updated = ExportAllowlist.Load(allowlist);
        Assert.Equal(updated.Files.Debug.OrderBy(p => p, System.StringComparer.Ordinal), updated.Files.Debug);
        Assert.Empty(updated.Files.Release);
        Assert.Equal(FakeExport.DefaultAllowlist().DeniedFiles, updated.DeniedFiles, new DeniedComparer());

        (int passCode, string passOut, _) = Run("check-export", dir.Path, "--config", "debug", "--allowlist", allowlist, "--out", report, "--build-id", "b1");
        Assert.Equal(Cli.Pass, passCode);
        Assert.Contains("CHECK PASS debug", passOut, System.StringComparison.Ordinal);
        Assert.Contains("\"passed\": true", File.ReadAllText(report), System.StringComparison.Ordinal);
    }

    [Fact]
    public void Inspect_lists_what_an_assembly_exposes()
    {
        var output = new StringWriter();
        Assert.Equal(Cli.Pass, Cli.Run(new[] { "inspect", Path.Combine(System.AppContext.BaseDirectory, "PrecisionArena.Client.dll") }, output, new StringWriter()));
        string text = output.ToString().Replace("\r\n", "\n", System.StringComparison.Ordinal);
        Assert.Contains("assembly PrecisionArena.Client, optimizations enabled\n", text, System.StringComparison.Ordinal);
        Assert.Contains("references (2): GodotSharp, System.Runtime\n", text, System.StringComparison.Ordinal);
        Assert.Contains("\n  PrecisionArena.Client.SmokeTest\n", text, System.StringComparison.Ordinal);
        Assert.Contains("resource paths (3):\n  res://App/main.tscn\n  res://app/Main.cs\n", text, System.StringComparison.Ordinal);

        using var dir = new TempDir();
        var error = new StringWriter();
        Assert.Equal(Cli.UsageOrIo, Cli.Run(new[] { "inspect", dir.File("x.dll", "not a PE file") }, new StringWriter(), error));
        Assert.StartsWith("error: ", error.ToString(), System.StringComparison.Ordinal);
        Assert.Equal(Cli.UsageOrIo, Cli.Run(new[] { "inspect", "a.dll", "--config", "debug" }, new StringWriter(), new StringWriter()));
    }

    [Fact]
    public void A_bad_allowlist_is_an_io_error()
    {
        using var dir = new TempDir();
        using var work = new TempDir();
        FakeExport.Create(dir);
        string allowlist = work.File("allowlist.json", "{ \"schemaVersion\": 1, \"surprise\": true }");

        (int code, _, string err) = Run("check-export", dir.Path, "--config", "debug", "--allowlist", allowlist, "--out", Path.Combine(work.Path, "r.json"));

        Assert.Equal(Cli.UsageOrIo, code);
        Assert.StartsWith("error: ", err, System.StringComparison.Ordinal);
    }

    private sealed class DeniedComparer : System.Collections.Generic.IEqualityComparer<AllowlistDenied>
    {
        public bool Equals(AllowlistDenied? x, AllowlistDenied? y) => x!.All.SequenceEqual(y!.All) && x.Release.SequenceEqual(y.Release);

        public int GetHashCode(AllowlistDenied obj) => obj.All.Count;
    }
}
```

`tools/DevTools/Cli.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PrecisionArena.DevTools;

/// <summary>Command-line entry. Exit codes: 0 = pass, 1 = a check failed, 2 = usage or I/O error.</summary>
public static class Cli
{
    public const int Pass = 0;
    public const int CheckFailed = 1;
    public const int UsageOrIo = 2;

    public const string Usage = """
        usage:
          devtools inventory <dir> --config debug|release --out <file> [--build-id <id>]
          devtools check-export <dir> --config debug|release --allowlist <file> --out <file> [--build-id <id>]
          devtools allowlist-update <dir> --config debug|release --allowlist <file>
          devtools inspect <assembly.dll>
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            if (args.Length == 0)
            {
                throw new UsageException("no command");
            }

            var parsed = CliArgs.Parse(args.Skip(1));
            return args[0] switch
            {
                "inventory" => Inventory(parsed, output),
                "check-export" => CheckExport(parsed, output),
                "allowlist-update" => AllowlistUpdate(parsed, output),
                "inspect" => Inspect(parsed, output),
                _ => throw new UsageException($"unknown command '{args[0]}'"),
            };
        }
        catch (UsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            error.WriteLine(Usage);
            return UsageOrIo;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error.WriteLine($"error: {ex.Message}");
            return UsageOrIo;
        }
    }

    private static int Inventory(CliArgs args, TextWriter output)
    {
        args.Allow("config", "out", "build-id");
        string dir = args.Single("<dir>");
        string config = args.Config();
        string outPath = args.Required("out");
        ExportInventory inventory = ExportInventory.Build(dir, config, args.Optional("build-id") ?? "unknown");
        DevJson.Write(outPath, inventory);
        output.WriteLine($"{inventory.FileCount} files, {inventory.TotalBytes} bytes, PCK {(inventory.Pck is { } p ? $"{p.EntryCount} entries" : inventory.PckError)}");
        return Pass;
    }

    private static int CheckExport(CliArgs args, TextWriter output)
    {
        args.Allow("config", "allowlist", "out", "build-id");
        string dir = args.Single("<dir>");
        string config = args.Config();
        string outPath = args.Required("out");
        ExportAllowlist allowlist = ExportAllowlist.Load(args.Required("allowlist"));
        ExportInventory inventory = ExportInventory.Build(dir, config, args.Optional("build-id") ?? "unknown");
        ExportCheckReport report = ExportChecker.Check(dir, inventory, allowlist);
        DevJson.Write(outPath, report);
        foreach (Violation v in report.Violations)
        {
            output.WriteLine($"VIOLATION {v.Rule} {v.Path}: {v.Detail}");
        }

        output.WriteLine(report.Passed ? $"CHECK PASS {report.Config}" : $"CHECK FAIL {report.Config}: {report.Violations.Count} violation(s)");
        return report.Passed ? Pass : CheckFailed;
    }

    private static int AllowlistUpdate(CliArgs args, TextWriter output)
    {
        args.Allow("config", "allowlist");
        string dir = args.Single("<dir>");
        string config = args.Config();
        string path = args.Required("allowlist");
        ExportAllowlist allowlist = ExportAllowlist.Load(path);
        ExportInventory inventory = ExportInventory.Build(dir, config, "unknown");
        var before = new HashSet<string>(allowlist.FilesFor(config), StringComparer.Ordinal);
        var after = inventory.Files.Select(f => f.Path).ToList();
        DevJson.Write(path, allowlist.WithFiles(config, after));
        output.WriteLine($"{config}: {after.Count} files ({after.Count(p => !before.Contains(p))} added, {before.Count(p => !after.Contains(p, StringComparer.Ordinal))} removed)");
        return Pass;
    }

    /// <summary>R0 evidence: what one shipped assembly exposes, read as metadata without loading it.</summary>
    private static int Inspect(CliArgs args, TextWriter output)
    {
        args.Allow();
        string path = args.Single("<assembly.dll>");
        AssemblyFacts facts;
        try
        {
            facts = AssemblyInspector.Inspect(path);
        }
        catch (BadImageFormatException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }

        output.WriteLine($"assembly {facts.Name}, optimizations {(facts.OptimizationsDisabled ? "disabled" : "enabled")}");
        output.WriteLine($"references ({facts.References.Count}): {string.Join(", ", facts.References)}");
        output.WriteLine($"types ({facts.TypeNames.Count}):");
        foreach (string type in facts.TypeNames)
        {
            output.WriteLine($"  {type}");
        }

        output.WriteLine($"resource paths ({facts.ResourcePaths.Count}):");
        foreach (string resource in facts.ResourcePaths)
        {
            output.WriteLine($"  {resource}");
        }

        return Pass;
    }
}

public sealed class UsageException(string message) : Exception(message);

/// <summary>Positional arguments plus <c>--name value</c> options. Each option may appear once.</summary>
public sealed class CliArgs
{
    private readonly Dictionary<string, string> _options = new(StringComparer.Ordinal);
    private readonly List<string> _positional = new();

    public static CliArgs Parse(IEnumerable<string> args)
    {
        var parsed = new CliArgs();
        using IEnumerator<string> e = args.GetEnumerator();
        while (e.MoveNext())
        {
            string arg = e.Current;
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                parsed._positional.Add(arg);
                continue;
            }

            string name = arg[2..];
            if (name.Length == 0 || !e.MoveNext())
            {
                throw new UsageException($"option '{arg}' needs a value");
            }

            if (!parsed._options.TryAdd(name, e.Current))
            {
                throw new UsageException($"option '--{name}' is given twice");
            }
        }

        return parsed;
    }

    public void Allow(params string[] names)
    {
        if (_options.Keys.FirstOrDefault(k => !names.Contains(k, StringComparer.Ordinal)) is { } unknown)
        {
            throw new UsageException($"unknown option '--{unknown}'");
        }
    }

    public string Single(string what) =>
        _positional.Count == 1 ? _positional[0] : throw new UsageException($"expected exactly one {what}, got {_positional.Count}");

    public string Required(string name) =>
        _options.TryGetValue(name, out string? value) ? value : throw new UsageException($"missing --{name}");

    public string? Optional(string name) => _options.GetValueOrDefault(name);

    public string Config()
    {
        string config = Required("config");
        return ExportConfigs.IsValid(config) ? config : throw new UsageException($"--config must be debug or release, got '{config}'");
    }
}
```

- [ ] **Step 9: Run** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → DevTools `Passed: 89` at 96.46%, `exit=0`. Then `dotnet build PrecisionArena.sln -warnaserror` → `0 Warning(s)`.
- [ ] **Step 10: Commit** — `feat: add the DevTools command line`

### Task 4: Scripted exports with inventory, checks and exported smoke

**Files:** Create `tools/inventory_export.ps1`, `tools/export_windows.ps1` · Modify `tools/export_allowlist.json` (debug list)

`export_windows.ps1` implements the spec's eight pipeline rules, plus refinement 6 (clean library intermediates for release). Export folders, logs, symbols, zips and baselines all stay under the git-ignored `artifacts/`.

- [ ] **Step 1: Write the inventory and check runner.** Any export folder works with it, including an unzipped clean-machine copy.
`tools/inventory_export.ps1`:
```powershell
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidateSet('Debug', 'Release')][string]$Configuration,
    [string]$BuildId = 'unknown'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cfg = $Configuration.ToLowerInvariant()
$folder = (Resolve-Path -LiteralPath $Path).Path.TrimEnd('\', '/')

dotnet build (Join-Path $root 'tools/DevTools/PrecisionArena.DevTools.csproj') --configuration Release --nologo -v q
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("DevTools build failed ($LASTEXITCODE)"); exit 2 }
$devtools = Join-Path $root 'tools/DevTools/bin/Release/net10.0/PrecisionArena.DevTools.dll'

dotnet $devtools inventory $folder --config $cfg --build-id $BuildId --out "$folder.inventory.json"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet $devtools check-export $folder --config $cfg --build-id $BuildId --allowlist (Join-Path $root 'tools/export_allowlist.json') --out "$folder.check.json"
exit $LASTEXITCODE
```

- [ ] **Step 2: Write the export pipeline.**
`tools/export_windows.ps1`:
```powershell
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Debug', 'Release')][string]$Configuration,
    [switch]$Zip,
    # Keeps the zip, inventory, check report, build info and symbols under artifacts/baselines/<buildId>/ (implies -Zip).
    [switch]$Preserve
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$logs = Join-Path $artifacts 'logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$client = Join-Path $root 'client'
$cfg = $Configuration.ToLowerInvariant()

function Fail([string]$message, [int]$code = 1) {
    [Console]::Error.WriteLine("EXPORT FAIL ${cfg}: $message")
    exit $code
}

$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot -or -not (Test-Path -LiteralPath $godot -PathType Leaf)) {
    [Console]::Error.WriteLine('Set PRECISION_ARENA_GODOT to the Godot 4.7.2 .NET console executable.')
    exit 2
}

# 1. Build ID: UTC time, short commit, and -dirty when the working tree has changes.
$commit = (git -C $root rev-parse HEAD).Trim()
$dirty = [bool](git -C $root status --porcelain)
$buildId = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", [Globalization.CultureInfo]::InvariantCulture) + '-' + $commit.Substring(0, 7) + ($dirty ? '-dirty' : '')

# 2. A fresh output folder, deleted only after checking it is inside artifacts/.
$out = [IO.Path]::GetFullPath((Join-Path $artifacts "windows-x64-$cfg"))
if (-not $out.StartsWith([IO.Path]::GetFullPath($artifacts) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    Fail "output folder $out is outside artifacts/" 2
}
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null

# Release builds the plain libraries from clean intermediates, so a stale (for example unoptimized) build cannot ship.
if ($cfg -eq 'release') {
    foreach ($stale in Get-ChildItem -Path (Join-Path $root 'shared/*/obj/ExportRelease'), (Join-Path $root 'shared/*/bin/ExportRelease') -Directory -ErrorAction SilentlyContinue) {
        Remove-Item -LiteralPath $stale.FullName -Recurse -Force
    }
}

# 3. Import, then export with the pinned preset.
& $godot --headless --path $client --import 2>&1 | Tee-Object -FilePath (Join-Path $logs "export-import-$cfg.log")
if ($LASTEXITCODE -ne 0) { Fail "import exited $LASTEXITCODE" }
$exportLog = Join-Path $logs "export-$cfg.log"
& $godot --headless --path $client "--export-$cfg" 'Windows Desktop' (Join-Path $out 'PrecisionArena.exe') --log-file $exportLog 2>&1 | Out-Host
$exportCode = $LASTEXITCODE

# 4. The exporter can exit 0 without building (M0 saw it with no solution file), so check the log and the outputs too.
if ($exportCode -ne 0) { Fail "export exited $exportCode" }
$bad = Select-String -LiteralPath $exportLog -Pattern 'ERROR:', 'Build failed' -SimpleMatch | Select-Object -First 1
if ($bad) { Fail "export log line $($bad.LineNumber): $($bad.Line)" }
foreach ($required in 'PrecisionArena.exe', 'PrecisionArena.pck', 'data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Client.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $out $required) -PathType Leaf)) { Fail "missing $required" }
}

# 5. Release symbols leave the shipped folder for the private archive, keeping relative paths.
$symbols = $null
if ($cfg -eq 'release') {
    $symbols = Join-Path $artifacts "symbols/$buildId"
    foreach ($pdb in Get-ChildItem -LiteralPath $out -Recurse -File -Filter '*.pdb') {
        $target = Join-Path $symbols ([IO.Path]::GetRelativePath($out, $pdb.FullName))
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Move-Item -LiteralPath $pdb.FullName -Destination $target
    }
}

# 6. Build record, then inventory and checks; a violation fails the export.
$info = [ordered]@{
    buildId      = $buildId
    commit       = $commit
    dirty        = $dirty
    config       = $cfg
    godotVersion = (& $godot --version | Select-Object -Last 1).Trim()
    dotnetSdk    = (dotnet --version).Trim()
    createdUtc   = [DateTime]::UtcNow.ToString('o', [Globalization.CultureInfo]::InvariantCulture)
    exportLog    = [IO.Path]::GetRelativePath($root, $exportLog).Replace('\', '/')
    zip          = $null
}
$infoPath = "$out.build-info.json"
$info | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $infoPath -Encoding utf8NoBOM
& (Join-Path $PSScriptRoot 'inventory_export.ps1') -Path $out -Configuration $Configuration -BuildId $buildId
if ($LASTEXITCODE -ne 0) { Fail "export checks failed (see $out.check.json)" }

# 7. Exported smoke: the shipped executable, headless, honours the user arguments after --.
$exe = Join-Path $out ($cfg -eq 'debug' ? 'PrecisionArena.console.exe' : 'PrecisionArena.exe')
$smokeLog = Join-Path $logs "export-smoke-$cfg.log"
if (Test-Path -LiteralPath $smokeLog) { Remove-Item -LiteralPath $smokeLog }
$psi = [Diagnostics.ProcessStartInfo]::new($exe)
foreach ($a in '--headless', '--log-file', $smokeLog, '--', '--m0-smoke') { $psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false
$psi.WorkingDirectory = $out
$process = [Diagnostics.Process]::Start($psi)
if (-not $process.WaitForExit(60000)) {
    $process.Kill($true)
    Fail 'exported smoke did not exit within 60 s'
}
$smoke = Get-Content -LiteralPath $smokeLog -Raw
if ($process.ExitCode -ne 0) { Fail "exported smoke exited $($process.ExitCode)" }
if ($smoke -notmatch 'M2 OK') { Fail 'exported smoke did not print M2 OK' }
if ($smoke -match 'SCRIPT ERROR|ERROR:') { Fail 'exported smoke logged an error' }

# 8. Optional zip and preserved baseline.
if ($Zip -or $Preserve) {
    $zipPath = Join-Path $artifacts "PrecisionArena-$buildId-win-x64-$cfg.zip"
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath }
    [IO.Compression.ZipFile]::CreateFromDirectory($out, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)
    $info.zip = [ordered]@{ file = (Split-Path -Leaf $zipPath); bytes = (Get-Item -LiteralPath $zipPath).Length; sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant() }
    $info | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $infoPath -Encoding utf8NoBOM
    if ($Preserve) {
        $keep = Join-Path $artifacts "baselines/$buildId"
        New-Item -ItemType Directory -Force -Path $keep | Out-Null
        Copy-Item -LiteralPath $zipPath, $infoPath, "$out.inventory.json", "$out.check.json" -Destination $keep
        if ($symbols -and (Test-Path -LiteralPath $symbols)) { Copy-Item -LiteralPath $symbols -Destination (Join-Path $keep 'symbols') -Recurse }
    }
}

Write-Output "EXPORT PASS $cfg $buildId"
```

- [ ] **Step 3: First debug export.** Run `pwsh tools/export_windows.ps1 -Configuration Debug`. Expected:
  - `CHECK FAIL debug: 201 violation(s)` and `EXPORT FAIL debug: export checks failed`
  - every violation is `files.unexpected`, because the list is still empty
  - `artifacts/windows-x64-debug.inventory.json` shows `"formatVersion": 4`, `"engineVersion": "4.7.2"`, `"entryCount": 29`, and every `.cs` entry at `"bytes": 1`

  This is the reader's check against a real export.
- [ ] **Step 4: Record the debug file list.**
```powershell
dotnet tools/DevTools/bin/Release/net10.0/PrecisionArena.DevTools.dll allowlist-update artifacts/windows-x64-debug --config debug --allowlist tools/export_allowlist.json
```
→ `debug: 201 files (201 added, 0 removed)`. Review the diff in `tools/export_allowlist.json` (`git diff tools/export_allowlist.json`). It should contain only:
  - `PrecisionArena.console.exe`, `PrecisionArena.exe` and `PrecisionArena.pck`
  - under `data_PrecisionArena.Client_windows_x86_64/`: the four `PrecisionArena.*.dll` and their `.pdb`s, `PrecisionArena.Client.deps.json` and `.runtimeconfig.json`, `GodotSharp.dll`, and the bundled .NET 10 runtime (`coreclr.dll`, `hostfxr.dll`, `mscordaccore_amd64_amd64_10.0.1426.52326.dll`, `System.*.dll` and so on)

  Anything else is a finding to investigate, not something to allow.
- [ ] **Step 5: Debug export again** → `CHECK PASS debug`, the exported `PrecisionArena.console.exe` prints `M2 OK: ruleset hash=ec6769ea…`, and the script ends with `EXPORT PASS debug <buildId>`.
- [ ] **Step 6: Release export, before the fix.** Run `pwsh tools/export_windows.ps1 -Configuration Release` → `CHECK FAIL release: 199 violation(s)`. That is 196 `files.unexpected` plus exactly three `assemblies.unoptimized` (ClientCore, Simulation, Protocol): the spec's M0 finding, reproduced on the current code. Leave the release list empty.
- [ ] **Step 7: Commit** — `feat: add scripted Windows exports with inventory and checks` (both scripts and the debug list)

### Task 5: Optimize the plain libraries in ExportRelease

**Files:** Modify `Directory.Build.props`, `tools/export_allowlist.json` (release list)

- [ ] **Step 1: Set `Optimize` for Godot's release configuration.**
`Directory.Build.props`:
```xml
<Project>
  <PropertyGroup>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <EnableNETAnalyzers>true</EnableNETAnalyzers>
    <Deterministic>true</Deterministic>
  </PropertyGroup>
  <!-- Godot builds the plain libraries with its ExportRelease configuration, and Microsoft.NET.Sdk optimizes only Release by default. -->
  <PropertyGroup Condition="'$(Configuration)' == 'ExportRelease'">
    <Optimize>true</Optimize>
  </PropertyGroup>
</Project>
```

- [ ] **Step 2: Release export** → only the 196 `files.unexpected` remain.
- [ ] **Step 3: Record the release file list.**
```powershell
dotnet tools/DevTools/bin/Release/net10.0/PrecisionArena.DevTools.dll allowlist-update artifacts/windows-x64-release --config release --allowlist tools/export_allowlist.json
```
→ `release: 196 files (196 added, 0 removed)`. The diff must equal the debug list minus `PrecisionArena.console.exe` and the four PDBs.
- [ ] **Step 4: Release export again** → `CHECK PASS release`, `M2 OK` from `PrecisionArena.exe`, and `EXPORT PASS release <buildId>`. The PDBs are under `artifacts/symbols/<buildId>/data_PrecisionArena.Client_windows_x86_64/`.
- [ ] **Step 5: Integer rules are unchanged by optimization.**
  - `dotnet test tests/Simulation.Tests/PrecisionArena.Simulation.Tests.csproj -c ExportRelease` → `Passed: 295, Skipped: 1` (the golden fixtures)
  - `dotnet test tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj -c ExportRelease` → `Passed: 168` (adapter scheduling)
  - `pwsh tools/test.ps1` → `exit=0`
- [ ] **Step 6: Commits**
  - `fix: optimize plain libraries in ExportRelease builds` (`Directory.Build.props`)
  - `build: pin the release export file list` (the allowlist)

### Task 6: Pinned Godot install and the CI godot job

**Files:** Create `tools/godot-pins.json`, `tools/install_godot.ps1` · Modify `.github/workflows/ci.yml`, `docs/toolchain-manifest.md`

The pins come from the `4.7.2-stable` GitHub release's asset digests:
- the template archive matches the M0 manifest's SHA-256
- both Windows archives also match the release's `SHA512-SUMS.txt`

- [ ] **Step 1: Pin the editor and templates.**
`tools/godot-pins.json`:
```json
{
  "godotVersion": "4.7.2-stable",
  "templatesFolder": "4.7.2.stable.mono",
  "publisherSums": "https://github.com/godotengine/godot/releases/download/4.7.2-stable/SHA512-SUMS.txt",
  "editor": {
    "url": "https://github.com/godotengine/godot/releases/download/4.7.2-stable/Godot_v4.7.2-stable_mono_win64.zip",
    "file": "Godot_v4.7.2-stable_mono_win64.zip",
    "sha256": "a2a48473a7414c5f19fab690518caebb738c09ef9601f6bd2388676a7f53b3c0",
    "executable": "Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe"
  },
  "templates": {
    "url": "https://github.com/godotengine/godot/releases/download/4.7.2-stable/Godot_v4.7.2-stable_mono_export_templates.tpz",
    "file": "Godot_v4.7.2-stable_mono_export_templates.tpz",
    "sha256": "92f8681e349ef1f90891b792da95e3b2b0bd1ed610b78018c58feb2d87e15a9d",
    "include": [
      "templates/version.txt",
      "templates/windows_debug_x86_64.exe",
      "templates/windows_debug_x86_64_console.exe",
      "templates/windows_release_x86_64.exe",
      "templates/windows_release_x86_64_console.exe"
    ]
  }
}
```

- [ ] **Step 2: Write the installer.** It installs only the five Windows x64 template files, about 213 MB, not the 1.2 GB archive.
`tools/install_godot.ps1`:
```powershell
[CmdletBinding()]
param(
    # Folder the editor archive is extracted into.
    [Parameter(Mandatory)][string]$Destination,
    # Where downloaded archives are kept (git-ignored).
    [string]$Downloads = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/downloads'),
    # Godot's per-user template root; the Windows template files go into <root>/<templatesFolder>/.
    [string]$TemplatesRoot = (Join-Path $env:APPDATA 'Godot/export_templates'),
    # Also compare each archive's SHA-512 with the publisher's checksum file.
    [switch]$CheckPublisherSums
)
# Installs the pinned Godot .NET editor and only the Windows x64 export templates. Writes the console
# executable's path as its only output. Never edits user environment variables.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$pins = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'godot-pins.json') -Raw | ConvertFrom-Json
$exe = Join-Path $Destination $pins.editor.executable
$templates = Join-Path $TemplatesRoot $pins.templatesFolder
$templateFiles = $pins.templates.include | ForEach-Object { Join-Path $templates ($_ -replace '^templates/', '') }

function Get-PinnedArchive($pin) {
    if ($pin.sha256 -notmatch '^[0-9a-f]{64}$') { throw "godot-pins.json has no SHA-256 for $($pin.file)" }
    New-Item -ItemType Directory -Force -Path $Downloads | Out-Null
    $path = Join-Path $Downloads $pin.file
    if (-not (Test-Path -LiteralPath $path)) {
        Write-Host "Downloading $($pin.url)"
        Invoke-WebRequest -Uri $pin.url -OutFile "$path.part"
        Move-Item -LiteralPath "$path.part" -Destination $path -Force
    }
    $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $pin.sha256) {
        Remove-Item -LiteralPath $path
        throw "SHA-256 mismatch for $($pin.file): expected $($pin.sha256), got $actual"
    }
    Write-Host "Verified $($pin.file) $actual"
    return $path
}

$cached = (Test-Path -LiteralPath $exe) -and -not ($templateFiles | Where-Object { -not (Test-Path -LiteralPath $_) })
if ($cached -and -not $CheckPublisherSums) {
    Write-Host "Using the installed editor and templates (cache keyed on godot-pins.json)"
}
else {
    $editorZip = Get-PinnedArchive $pins.editor
    $templateZip = Get-PinnedArchive $pins.templates
    if ($CheckPublisherSums) {
        $sumsPath = Join-Path $Downloads 'SHA512-SUMS.txt'
        Invoke-WebRequest -Uri $pins.publisherSums -OutFile $sumsPath
        $sums = Get-Content -LiteralPath $sumsPath
        foreach ($archive in $editorZip, $templateZip) {
            $name = Split-Path -Leaf $archive
            $sha512 = (Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash.ToLowerInvariant()
            $listed = foreach ($line in $sums) { if ($line -match "^([0-9a-f]{128})\s+$([regex]::Escape($name))\s*$") { $Matches[1] } }
            if ($listed -ne $sha512) { throw "publisher SHA-512 mismatch for ${name}: listed '$listed', got $sha512" }
            Write-Host "Publisher SHA-512 matches for $name"
        }
    }

    [IO.Compression.ZipFile]::ExtractToDirectory($editorZip, $Destination, $true)
    New-Item -ItemType Directory -Force -Path $templates | Out-Null
    $zip = [IO.Compression.ZipFile]::OpenRead($templateZip)
    try {
        foreach ($name in $pins.templates.include) {
            $entry = $zip.GetEntry($name)
            if (-not $entry) { throw "$name is not in $($pins.templates.file)" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $templates ($name -replace '^templates/', '')), $true)
        }
    }
    finally {
        $zip.Dispose()
    }
}

if (-not (Test-Path -LiteralPath $exe)) { throw "the editor archive did not contain $($pins.editor.executable)" }
Write-Output $exe
```

- [ ] **Step 3: Check it locally without touching your real install.** It downloads the 116 MB editor zip; copy the template archive into `artifacts/downloads/` first if you have it.
```powershell
pwsh tools/install_godot.ps1 -Destination "$env:TEMP\pa-godot" -TemplatesRoot "$env:TEMP\pa-templates" -CheckPublisherSums
```
Expected:
  - `Verified Godot_v4.7.2-stable_mono_win64.zip a2a48473…` and `Verified …export_templates.tpz 92f8681e…`
  - `Publisher SHA-512 matches for` both archives
  - the console executable's path, as the last line
  - a second run prints `Using the installed editor and templates`
  - `(Get-FileHash "$env:TEMP\pa-godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe").Hash` equals the hash of `$env:PRECISION_ARENA_GODOT` (`2445D009…`)

  Then delete both temp folders.
- [ ] **Step 4: Add the job.**
`.github/workflows/ci.yml`:
```yaml
name: ci

on:
  pull_request:
  push:
    branches: [main]

jobs:
  test:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json
      - name: Build and test
        shell: pwsh
        run: pwsh tools/test.ps1
      - name: Upload logs
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: logs
          path: artifacts/logs

  godot:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          global-json-file: global.json
      # Only the extracted editor and the Windows template files are cached; a miss downloads and verifies the pinned archives.
      - name: Cache Godot editor and Windows templates
        uses: actions/cache@v4
        with:
          path: |
            ${{ runner.temp }}/godot
            ~/AppData/Roaming/Godot/export_templates/4.7.2.stable.mono
          key: godot-${{ hashFiles('tools/godot-pins.json') }}
      - name: Install Godot
        shell: pwsh
        run: |
          $exe = pwsh tools/install_godot.ps1 -Destination "$env:RUNNER_TEMP/godot" | Select-Object -Last 1
          if ($LASTEXITCODE -ne 0 -or -not $exe) { exit 1 }
          "PRECISION_ARENA_GODOT=$exe" | Out-File -FilePath $env:GITHUB_ENV -Append -Encoding utf8
      - name: Smoke
        shell: pwsh
        run: pwsh tools/smoke.ps1
      - name: Export debug
        shell: pwsh
        run: pwsh tools/export_windows.ps1 -Configuration Debug
      - name: Export release
        shell: pwsh
        run: pwsh tools/export_windows.ps1 -Configuration Release
      # Reports only, never binaries.
      - name: Upload logs and export reports
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: godot-logs
          path: |
            artifacts/logs
            artifacts/*.inventory.json
            artifacts/*.check.json
            artifacts/*.build-info.json
```

- [ ] **Step 5: Record the Windows host and the checksum comparison.** In `docs/toolchain-manifest.md`:
  - Change the first line to: `Recorded 2026-11-08 on the macOS dev machine; Windows host and publisher checksums added in piece C. **M0 is not complete** until the clean-machine run (C1 Task 7).`
  - Insert after the macOS `## Host` table:
````markdown
## Host (Windows, since 2026-11-17)

| Item | Value |
|---|---|
| OS / arch | Windows 11 Pro build 26200, x64 (ASUS ROG Strix SCAR 16, Intel Core Ultra 9 275HX) |
| .NET SDK / runtime | 10.0.403 / Microsoft.NETCore.App 10.0.14 |
| Godot editor | 4.7.2.stable.mono.official.ed1daf0bf, `E:\DevTools\GODOT\4.7.2-dotnet\` (byte-identical to the published zip: console exe `2445d009…`, editor exe `45336315…`) |
| PowerShell | 7.7.0 for `tools/*.ps1`; Windows PowerShell 5.1.26100 for the clean-machine checker |
| Env | `PRECISION_ARENA_GODOT` (user level) → the console editor; CI sets it from `tools/install_godot.ps1` |

## Publisher checksums (Windows archives)

`pwsh tools/install_godot.ps1 … -CheckPublisherSums` on <date>: both archives match `SHA512-SUMS.txt` from the `4.7.2-stable` release.

| Archive | SHA-256 (pinned in `tools/godot-pins.json`) | SHA-512 (publisher) |
|---|---|---|
| `Godot_v4.7.2-stable_mono_win64.zip` | `a2a48473a7414c5f19fab690518caebb738c09ef9601f6bd2388676a7f53b3c0` | `79229fd1…3d0367757` (match) |
| `Godot_v4.7.2-stable_mono_export_templates.tpz` | `92f8681e349ef1f90891b792da95e3b2b0bd1ed610b78018c58feb2d87e15a9d` | `bb5c41d7…e2ff6bd5a` (match) |
````
  - Under "Remaining for M0 acceptance", tick `Compare download hashes to the publisher's checksums.` and add ` — matched; see "Publisher checksums".`
- [ ] **Step 6: Commits**
  - `ci: add Godot job with pinned and verified editor and templates` (pins, installer, workflow)
  - `docs: record the Windows host and publisher checksum match`
- [ ] **Step 7: Push and confirm CI.** Both `test` and `godot` must be green. The first `godot` run downloads about 1.3 GB on a cache miss; later runs restore the cache. The `godot-logs` artifact holds logs, inventories and check reports, and no binaries.
  - If CI minutes matter (spec Open Question 3), add `if: github.event_name == 'push' || github.event_name == 'workflow_dispatch'` to the job and `workflow_dispatch:` to `on:`. Record that choice in the PR.

### Task 7: Clean-machine kit and run (closes M0)

**Files:** Create `tools/clean_machine_check.ps1`, `tools/clean_machine.ps1` · Modify `docs/phase_1_test_checklist.md`, `docs/toolchain-manifest.md`

- [ ] **Step 1: Write the checker.** It must stay Windows PowerShell 5.1-compatible: no ternary, no `??`, no pwsh-only parameters.
`tools/clean_machine_check.ps1`:
```powershell
# Clean-machine check for one release zip. Runs on Windows PowerShell 5.1, the only shell a clean Windows has:
# no ternary, no null-coalescing, no pwsh-only parameters. clean_machine.ps1 copies it beside the zip as check.ps1.
param(
    [string]$InputDir = 'C:\PA-Input',
    [string]$EvidenceDir = 'C:\PA-Evidence',
    [string]$Target = 'C:\PA Test With Spaces',
    # After manual play: copy the game's log, history and settings into the evidence folder, then stop.
    [switch]$Collect
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $EvidenceDir | Out-Null
$userData = Join-Path $env:APPDATA 'Godot\app_userdata\Precision Arena'

if ($Collect) {
    $copy = Join-Path $EvidenceDir 'user-data'
    New-Item -ItemType Directory -Force -Path $copy | Out-Null
    foreach ($item in 'logs', 'practice_history_v1.json', 'practice_history_v1.json.bak', 'settings.cfg') {
        $source = Join-Path $userData $item
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $copy -Recurse -Force }
    }
    Write-Output "Collected user data into $copy"
    return
}

Start-Transcript -LiteralPath (Join-Path $EvidenceDir 'check-transcript.txt') -Force | Out-Null
$results = New-Object System.Collections.Generic.List[string]
function Add-Result([string]$row, [bool]$passed, [string]$detail) {
    $state = 'FAIL'
    if ($passed) { $state = 'PASS' }
    $line = "$row $state $detail"
    $results.Add($line)
    Write-Output $line
}

function Invoke-Smoke([string]$exe, [string]$workingDirectory, [string]$log) {
    if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log }
    $p = Start-Process -FilePath $exe -ArgumentList @('--headless', '--log-file', "`"$log`"", '--', '--m0-smoke') -WorkingDirectory $workingDirectory -PassThru
    $null = $p.Handle
    if (-not $p.WaitForExit(60000)) {
        $p.Kill()
        return 'did not exit within 60 s'
    }
    $text = ''
    if (Test-Path -LiteralPath $log) { $text = Get-Content -LiteralPath $log -Raw }
    if ($p.ExitCode -ne 0) { return "exit code $($p.ExitCode)" }
    if ($text -notmatch 'M2 OK') { return 'no M2 OK line' }
    if ($text -match 'SCRIPT ERROR|ERROR:') { return 'an error line was logged' }
    return $null
}

# Environment record (E8 also needs the renderer line from the game's own log after visible play).
$os = Get-CimInstance Win32_OperatingSystem
Write-Output "OS: $($os.Caption) $($os.Version) build $($os.BuildNumber)"
foreach ($gpu in Get-CimInstance Win32_VideoController) { Write-Output "GPU: $($gpu.Name) driver $($gpu.DriverVersion)" }
Write-Output "PowerShell: $($PSVersionTable.PSVersion)"

# E1: no editor, SDK or separately installed .NET.
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
$programDotnet = Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'dotnet')
$godot = Get-Command 'godot*' -ErrorAction SilentlyContinue
Add-Result 'E1' ((-not $dotnet) -and (-not $programDotnet) -and (-not $godot)) "dotnet on PATH: $([bool]$dotnet); Program Files\dotnet: $programDotnet; godot on PATH: $([bool]$godot)"

# E2: the zip matches its recorded hash and extracts to a path with spaces.
$zip = Get-ChildItem -LiteralPath $InputDir -Filter 'PrecisionArena-*-win-x64-release.zip' | Select-Object -First 1
if (-not $zip) { throw "no release zip in $InputDir" }
$expected = ((Get-Content -LiteralPath "$($zip.FullName).sha256" -Raw).Trim() -split '\s+')[0].ToLowerInvariant()
$actual = (Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
if (Test-Path -LiteralPath $Target) { Remove-Item -LiteralPath $Target -Recurse -Force }
Expand-Archive -LiteralPath $zip.FullName -DestinationPath $Target
$exe = Join-Path $Target 'PrecisionArena.exe'
Add-Result 'E2' (($expected -eq $actual) -and (Test-Path -LiteralPath $exe)) "$($zip.Name) sha256 $actual (expected $expected), extracted to '$Target'"

# E3: headless smoke from the install folder; E6 (headless part): the same from another working directory.
$e3 = Invoke-Smoke $exe $Target (Join-Path $EvidenceDir 'smoke.log')
Add-Result 'E3' ($null -eq $e3) "$e3"
$e6 = Invoke-Smoke $exe $env:TEMP (Join-Path $EvidenceDir 'smoke-other-cwd.log')
Add-Result 'E6-headless' ($null -eq $e6) "$e6"

$results | Set-Content -LiteralPath (Join-Path $EvidenceDir 'check-results.txt') -Encoding UTF8
Write-Output ''
Write-Output "Now play visibly: & '$exe'"
Write-Output 'E4 both modes menu to results; E5 restart, Escape, a settings change, quit, relaunch: history and settings persist;'
Write-Output 'E6 launch from another folder; E7 offline throughout; E8 note the renderer line from the log.'
Write-Output "Then run: powershell -ExecutionPolicy Bypass -File '$PSCommandPath' -Collect -EvidenceDir '$EvidenceDir', and save a screenshot there."
Stop-Transcript | Out-Null
```

- [ ] **Step 2: Write the kit builder.**
`tools/clean_machine.ps1`:
```powershell
[CmdletBinding()]
param(
    # The build ID of a release export made with -Zip or -Preserve.
    [Parameter(Mandatory)][string]$BuildId
)
# Prepares artifacts/clean-machine/<buildId>/: input/ (the zip, its .sha256 and check.ps1), evidence/, and sandbox.wsb,
# which maps input read-only at C:\PA-Input and evidence writable at C:\PA-Evidence with networking off.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
if ($BuildId -notmatch '^\d{8}T\d{6}Z-[0-9a-f]{7}(-dirty)?$') { [Console]::Error.WriteLine("not a build ID: $BuildId"); exit 2 }
$name = "PrecisionArena-$BuildId-win-x64-release.zip"
$zip = @((Join-Path $artifacts $name), (Join-Path $artifacts "baselines/$BuildId/$name")) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $zip) { [Console]::Error.WriteLine("no $name under artifacts/ or artifacts/baselines/$BuildId/; export with -Zip first"); exit 2 }

$folder = Join-Path $artifacts "clean-machine/$BuildId"
$inputDir = Join-Path $folder 'input'
$evidence = Join-Path $folder 'evidence'
New-Item -ItemType Directory -Force -Path $inputDir, $evidence | Out-Null
Copy-Item -LiteralPath $zip -Destination $inputDir -Force
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath (Join-Path $inputDir "$name.sha256") -Value "$hash  $name" -Encoding ascii
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'clean_machine_check.ps1') -Destination (Join-Path $inputDir 'check.ps1') -Force

$escape = [Security.SecurityElement]
$wsb = @"
<Configuration>
  <Networking>Disable</Networking>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$($escape::Escape([IO.Path]::GetFullPath($inputDir)))</HostFolder>
      <SandboxFolder>C:\PA-Input</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$($escape::Escape([IO.Path]::GetFullPath($evidence)))</HostFolder>
      <SandboxFolder>C:\PA-Evidence</SandboxFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell.exe -ArgumentList '-NoExit','-NoProfile','-ExecutionPolicy','Bypass','-File','C:\PA-Input\check.ps1'"</Command>
  </LogonCommand>
</Configuration>
"@
$wsbPath = Join-Path $folder 'sandbox.wsb'
Set-Content -LiteralPath $wsbPath -Value $wsb -Encoding utf8NoBOM
Write-Output "Prepared $folder"
Write-Output "Open $wsbPath (Windows Sandbox). For a VM or another PC, copy input\ there and run check.ps1 with -InputDir and -EvidenceDir."
```

- [ ] **Step 3: Dry-run on the dev machine.**
  - Run `pwsh tools/export_windows.ps1 -Configuration Release -Preserve` and note the build ID, then `pwsh tools/clean_machine.ps1 -BuildId <id>`.
  - Then run: `powershell.exe -NoProfile -ExecutionPolicy Bypass -File artifacts/clean-machine/<id>/input/check.ps1 -InputDir artifacts/clean-machine/<id>/input -EvidenceDir "$env:TEMP\pa-evidence" -Target "$env:TEMP\PA Test With Spaces"`.
  - Expected: `E1 FAIL` (this machine has .NET), then `E2 PASS`, `E3 PASS` and `E6-headless PASS`.
  - `[xml](Get-Content artifacts/clean-machine/<id>/sandbox.wsb -Raw)` parses.
- [ ] **Step 4: Add the procedure and rows to the checklist.** Append to `docs/phase_1_test_checklist.md`:
````markdown
## Clean-machine procedure

Closes M0. The exported release build must run where no editor, SDK or separately installed .NET exists.

1. On the dev machine: `pwsh tools/export_windows.ps1 -Configuration Release -Preserve`, note the build ID, then `pwsh tools/clean_machine.ps1 -BuildId <id>`.
2. **Windows Sandbox (preferred):** open `artifacts\clean-machine\<id>\sandbox.wsb`. The build folder is mapped read-only at `C:\PA-Input`, the evidence folder writable at `C:\PA-Evidence`, and networking is off. `check.ps1` starts in a PowerShell window by itself.
   **Hyper-V VM or another PC:** copy `input\` there and run `powershell -ExecutionPolicy Bypass -File check.ps1 -InputDir <copy> -EvidenceDir <folder>`. Disconnect the network first.
3. `check.ps1` (Windows PowerShell 5.1):
   - verifies the zip hash
   - extracts it to `C:\PA Test With Spaces\`
   - records that `dotnet` is absent
   - runs the headless `--m0-smoke`, from the install folder and from another working directory
   - writes `check-results.txt`
4. Play the rows below. Then run `check.ps1 -Collect` to copy the game's log, history and settings into the evidence folder, and save a screenshot there.
5. If the Sandbox can't render at all, the headless rows still count for E1–E3; play E4–E8 in a VM or on another PC and say so here. A missing runtime fails packaging: never fix it by installing .NET. Don't diagnose a missing GL driver as a missing runtime.

## Exported build

### Run record

| Field | Value |
|---|---|
| Date | |
| Build ID / zip SHA-256 | |
| Environment | Windows Sandbox / Hyper-V VM / other PC; OS build |
| GPU seen / rendering driver | from `check.ps1` and the game log (`opengl3` or ANGLE) |

| ID | Check | Expected | Result |
|---|---|---|---|
| E1 | Clean environment | No editor, SDK or modern .NET (`check.ps1` E1) | |
| E2 | Hash and path | Zip hash matches; extracted to a path with spaces (`check.ps1` E2) | |
| E3 | Headless smoke | Exit 0 and `M2 OK` (`check.ps1` E3) | |
| E4 | Both modes, visibly | Static and Moving play from menu to results | |
| E5 | Persistence | Restart, Escape and a settings change, then quit and relaunch: history and settings persist | |
| E6 | Working directory | Launch from another folder (`cd C:\; & 'C:\PA Test With Spaces\PrecisionArena.exe'`); `check.ps1` E6-headless also passes | |
| E7 | Offline | Runs with networking off throughout | |
| E8 | Renderer | Adapter and rendering driver recorded from the log | |
| E9 | Debug export (dev machine) | `PrecisionArena.console.exe` shows console output; E3 and E4 pass | |
| E10 | Release export (dev machine) | P1, P2, P5, P6, D1 and D4 re-run on `artifacts\windows-x64-release\PrecisionArena.exe` | |
````
- [ ] **Step 5: Commits**
  - `feat: add the clean-machine check kit` (both scripts)
  - `docs: add the clean-machine procedure and exported-build rows`
- [ ] **Step 6 (user): Enable Windows Sandbox** (spec Open Question 1). In an elevated PowerShell run `Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All`, then reboot. The fallback is a Hyper-V VM (Hyper-V is already running) or another PC.
- [ ] **Step 7 (user): Run the procedure.**
  - Fill the run record and rows E1–E10; a row that can't be done is **not tested**, with the reason.
  - Keep the evidence folder under `artifacts/clean-machine/<id>/evidence/`; it is git-ignored, so reference it from the record.
- [ ] **Step 8: Close M0 in the manifest.** In `docs/toolchain-manifest.md`:
  - Tick the clean-machine item with: environment, OS build, build ID, zip SHA-256, E1–E8 results, and the renderer line.
  - Change the first line to `**M0 is complete** (clean-machine run <date>, build <id>).`
- [ ] **Step 9: Commit** — `docs: record the clean-machine run and close M0`

### Task 8: R0 — threat model, export inventory and tamper demonstrations (0.5-day box)

**Files:** Create `research/threat_model.md`, `research/export_inventory.md`, `research/experiment_log.md`

- [ ] **Step 1: Preserve both baselines.**
  - Run `pwsh tools/export_windows.ps1 -Configuration Debug -Preserve` and `-Configuration Release -Preserve`, and note both build IDs.
  - `artifacts/baselines/<id>/` now holds each zip, inventory, check report, build info and (release) symbols. P3 compares against these.
- [ ] **Step 2: Gather the exposure evidence.**
  - `dotnet tools/DevTools/bin/Release/net10.0/PrecisionArena.DevTools.dll inspect artifacts/windows-x64-release/data_PrecisionArena.Client_windows_x86_64/<name>.dll` for each of the four `PrecisionArena.*.dll`. It lists every type name and every `res://` path, read without loading the code.
  - From the inventories: the file count and bytes per config, and the PCK entry count, flags (`2` = relative file base, so no encryption) and `.cs` placeholders at 1 byte.
  - Release ships no PDB. Debug ships four.
- [ ] **Step 3: Tamper demonstration 1 (trust model).**
  - Copy `%APPDATA%\Godot\app_userdata\Precision Arena\` aside.
  - In `practice_history_v1.json`, pick a completed `static_click_v1` summary with `hits` ≥ 1, so its acquisition fields are already set. Edit it so it stays valid: `"hits": 9999`, `"misses": 0`, `"score": 999900`, `"accuracyBasisPoints": 10000`. Any invalid value makes the loader reject the whole file and restore `.bak`, which demonstrates nothing.
  - Launch the release export and open History. Expected: shown as the personal best, because practice data is editable by design and labelled "Local Practice — unverified".
  - Restore the copy.
- [ ] **Step 4: Tamper demonstration 2 (no integrity check).** Work on a copy, never on `artifacts/windows-x64-release`.
  - Copy the release folder to `$env:TEMP\pa-tamper` and flip one byte at the middle offset of its `PrecisionArena.ClientCore.dll`:
```powershell
$f = "$env:TEMP\pa-tamper\data_PrecisionArena.Client_windows_x86_64\PrecisionArena.ClientCore.dll"
$b = [IO.File]::ReadAllBytes($f); $i = [int]($b.Length / 2); $b[$i] = $b[$i] -bxor 0xFF; [IO.File]::WriteAllBytes($f, $b)
```
  - Run `--headless --log-file … -- --m0-smoke`, then a visible launch. Record what happens: crash, load error, or silent acceptance.
  - Repeat on a fresh copy, flipping a byte inside the PCK's `project.binary` data. Its offset is from the inventory: file base 112 + entry offset.
  - Delete the copies.
- [ ] **Step 5: Write the R0 report.**
`research/export_inventory.md`:
````markdown
# R0 — Export inventory and exposure

| Field | Value |
|---|---|
| Date / time box / time spent | <date> / 0.5 day / <h> |
| Toolchain | Godot 4.7.2 .NET (ed1daf0bf), .NET SDK 10.0.403, runtime 10.0.14 |
| Build IDs | debug `<id>`, release `<id>` (`artifacts/baselines/`) |
| Question | What does an ordinary export ship and expose, and which routines need protection? |
| Result | passed / failed / time-box exhausted |

## Inventory
| Config | Files | Bytes | Zip SHA-256 | PCK entries | PCK flags |
|---|---|---|---|---|---|
| debug | 201 | | | | |
| release | 196 | | | | |

Origins: `PrecisionArena.exe` (+ debug's console wrapper) is the Godot template; `PrecisionArena.pck` holds the scene, project settings, icon, caches and 1-byte script placeholders; `data_…/` holds our four assemblies, `GodotSharp.dll`, deps/runtimeconfig and the bundled .NET 10 runtime.

## What is exposed
- Managed IL with full type, member and string metadata in all four `PrecisionArena.*.dll` (`devtools inspect` output: <type counts>, <res:// paths>). Release assemblies are optimized but not obfuscated.
- The PCK is unencrypted (flags `0x2`); every entry is listed by path. Scripts are placeholders, but the scene and `project.binary` are readable.
- PDBs: debug ships four; release ships none (kept in `artifacts/symbols/<id>/`).

## Tamper demonstrations
| Demonstration | Expected | Observed |
|---|---|---|
| Fake personal best in `practice_history_v1.json` | Accepted (editable practice data) | |
| One byte flipped in `PrecisionArena.ClientCore.dll` (copy) | Crash, load failure or silent acceptance | |
| One byte flipped in the PCK's `project.binary` (copy) | Crash, load failure or silent acceptance | |

## Decision
Phase 1 protects no routine: everything client-side is untrusted, and practice is labelled unverified. Candidates carried to R1 and the P3 handoff: <e.g. session-gated evidence, integrity of shipped assemblies>. AOT viability: see `nativeaot_feasibility.md`.
````
`research/threat_model.md`:
````markdown
# Phase 1 threat model

Scoped from `Precision_Arena_Development_Plan_v0.1.md` §3 to what Phase 1 ships: an offline, local practice client.

## Assets
| Asset | Phase 1 control | Remaining limitation |
|---|---|---|
| Practice scores, history and bests | Strict, size-limited parsing; labelled "Local Practice — unverified" | Editable by the player by design (R0 demonstration 1) |
| Replays and diagnostics files | Strict parsing; opt-in; local only | Editable; never trusted as evidence |
| Shipped binaries (exe, PCK, assemblies) | Checked at build time (`check-export`) | No runtime integrity check (R0 demonstration 2) |
| Rules and scoring code | Engine-free, deterministic, golden fixtures | Readable IL; a patched client can score anything locally |
| Release hygiene (no harness, tests, sources, credentials, PDBs) | `check-export` in CI | Covers our outputs only |

## The practice attacker
Has the shipped files and full control of the machine: can read and patch files, assemblies and memory, attach debuggers, change the clock and automate input. Phase 1 does not try to stop this; it keeps the boundaries that later work needs.

## Trust rules
- Everything client-side is untrusted: scores, replays, diagnostics, protection status.
- No client value becomes an official result; ranked play starts on a server (P2).
- `IProtectionSession` status is not proof; `Unprotected` is the truthful Phase 1 state.
- Mouse samples are personal data: opt-in, local, never uploaded.

## R0 observations
<link and summary from `export_inventory.md`>
````
`research/experiment_log.md`:
````markdown
# Experiment log

Append-only. One line per run: date, experiment, build ID, commands, result, report.

| Date | Experiment | Build ID | Commands | Result | Report |
|---|---|---|---|---|---|
| <date> | R0 export inventory | `<debug id>`, `<release id>` | `export_windows.ps1 -Preserve` ×2; `devtools inspect`; two tamper demos | | [export_inventory.md](export_inventory.md) |
````
- [ ] **Step 6: Commit** — `docs: add the Phase 1 threat model and R0 export inventory`

### Task 9: Final verification (Branch C1)

**Files:** none (fix any failure in the task that owns the file)

- [ ] **Step 1:** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` →
  - Simulation `Passed: 295, Skipped: 1`, Protocol `Passed: 69`, ClientCore `Passed: 168`
  - DevTools `Passed: 89` (≥ 80%)
  - `exit=0`
- [ ] **Step 2:** `dotnet build PrecisionArena.sln -warnaserror` and `dotnet build client/PrecisionArena.Client.sln -c Release` → both `0 Warning(s)`, `0 Error(s)`.
- [ ] **Step 3:** `& $env:PRECISION_ARENA_GODOT --headless --path client -- --m0-smoke; "exit=$LASTEXITCODE"` → `exit=0`. `pwsh tools/smoke.ps1` → `SMOKE PASS`.
- [ ] **Step 4:** both `tools/export_windows.ps1` configurations → `EXPORT PASS`.
- [ ] **Step 5:** `git diff main -- shared/Simulation shared/Protocol tests/fixtures` → empty. `git status --short` → clean.
- [ ] **Step 6:** The manifest closes M0, rows E1–E10 have results or **not tested**, and the R0 report has a result.

### Branch C1 done when
- [ ] Tasks 1–9 are checked, each commit listed above is on `feature/m6-exports`
- [ ] The PR states the local smoke and export results, the clean-machine evidence and the CI-cost choice, and both CI jobs are green

## Branch C2 — feature/m6-baseline

**Base:** `main` after C1 merges.
**Delivers:**
- the spec's C2 units: the `IProtectionSession` and `IInputEvidenceSink` seams, opt-in instrumentation and its reports, smoke S11–S13, `devtools bench` and `baseline-report`
- the performance and input baseline on the reference laptop, with a decision for each limit

**Out of scope:** any change to Simulation, Protocol, persisted schemas or gameplay; a settings checkbox for diagnostics.

### File map
| File | Responsibility |
|---|---|
| `shared/ClientCore/Protection/ProtectionSession.cs` | `IProtectionSession`, `ProtectionStatus`/`ProtectionState`, `UnprotectedSession`, `ProtectionGuard` |
| `shared/ClientCore/Instrumentation/LaunchOptions.cs` | `--diagnostics[=timing\|samples]`, `--input-accumulation=…`, `--m0-smoke`, warnings |
| `shared/ClientCore/Instrumentation/LatencyHistogram.cs` | Fixed buckets, exact count/sum/min/max, the ceil-rank percentile, sparse summary |
| `shared/ClientCore/Instrumentation/InputEvidence.cs` | `InputSample`, `IInputEvidenceSink`, `NullInputEvidenceSink`, `BoundedInputRecorder` |
| `shared/ClientCore/Instrumentation/ShotTimingTracker.cs` | Callback → decision → render submission, presented lag, 256 pending |
| `shared/ClientCore/Instrumentation/RoundDiagnostics.cs` | `FrameStats`, `PumpStats`, the capture window, consistency, `Build` |
| `shared/ClientCore/Instrumentation/DiagnosticsReport.cs` | Report records, strict serializer, archive (newest 20, ≤ 8 MiB) |
| `client/instrumentation/*` | `InputEvidenceTap`, `FrameProbe`, `DiagnosticsProbe` (engine facts) |
| `client/app/*`, `client/session/SessionController.cs`, `client/input/InputRouter.cs`, `client/features/practice/PracticeScreen.cs` | Wiring: guard, diagnostics, pump timing, router reports, accumulation |
| `client/diagnostics/SmokeTest.cs` | S11–S13 |
| `tools/DevTools/Bench/*`, `tools/DevTools/Cli.cs` | `bench`, `baseline-report` |
| `research/performance_baseline.md`, `docs/phase_1_test_checklist.md` | Baseline and D11 |

### Task 1: Protection seam (TDD)

**Files:** Create `shared/ClientCore/Protection/ProtectionSession.cs`, `tests/ClientCore.Tests/ProtectionTests.cs`

- [ ] **Step 1: Write the tests.**
`tests/ClientCore.Tests/ProtectionTests.cs`:
```csharp
using System;
using System.Collections.Generic;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class ProtectionTests
{
    [Fact]
    public void Unprotected_session_is_the_truthful_no_op()
    {
        using var session = new UnprotectedSession();
        session.Initialize();
        session.BeginRound(1);
        session.EndRound(1);

        Assert.Equal(new ProtectionStatus(ProtectionState.Unprotected, "none", null), session.Status);
        Assert.Equal("Protection: unprotected (none)", session.Status.ToLogLine());
    }

    [Fact]
    public void Guard_passes_calls_through_while_the_session_works()
    {
        var spy = new SpySession();
        var warnings = new List<string>();
        using (var guard = new ProtectionGuard(spy, warnings.Add))
        {
            guard.Initialize();
            guard.BeginRound(7);
            guard.EndRound(7);
            Assert.Equal(new ProtectionStatus(ProtectionState.Active, "spy", "ok"), guard.Status);
        }

        Assert.Equal(new[] { "init", "begin 7", "end 7", "dispose" }, spy.Calls);
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("init")]
    [InlineData("begin")]
    [InlineData("end")]
    [InlineData("status")]
    public void A_throwing_session_fails_once_and_later_calls_are_skipped(string throwOn)
    {
        var spy = new SpySession { ThrowOn = throwOn };
        var warnings = new List<string>();
        var guard = new ProtectionGuard(spy, warnings.Add);

        guard.Initialize();
        guard.BeginRound(1);
        guard.EndRound(1);
        ProtectionStatus status = guard.Status;
        guard.BeginRound(2);
        guard.Dispose();

        Assert.Equal(new ProtectionStatus(ProtectionState.Failed, "spy", nameof(InvalidOperationException)), status);
        Assert.Equal("Protection: failed (spy): InvalidOperationException", status.ToLogLine());
        Assert.Single(warnings);
        Assert.DoesNotContain("begin 2", spy.Calls);
        Assert.Contains("dispose", spy.Calls);
    }

    [Fact]
    public void A_session_whose_status_throws_at_construction_is_failed_with_an_unknown_provider()
    {
        var warnings = new List<string>();
        var guard = new ProtectionGuard(new SpySession { ThrowOn = "status-always" }, warnings.Add);

        Assert.Equal(new ProtectionStatus(ProtectionState.Failed, "unknown", nameof(InvalidOperationException)), guard.Status);
        Assert.Single(warnings);
    }

    [Fact]
    public void Dispose_exceptions_are_swallowed()
    {
        var guard = new ProtectionGuard(new SpySession { ThrowOn = "dispose" }, _ => { });
        guard.Dispose();
    }

    private sealed class SpySession : IProtectionSession
    {
        private int _statusReads;

        public string? ThrowOn { get; init; }

        public List<string> Calls { get; } = new();

        public ProtectionStatus Status
        {
            get
            {
                // The guard reads the provider once at construction; "status" throws on the next read.
                if (ThrowOn == "status-always" || (ThrowOn == "status" && _statusReads++ > 0))
                {
                    throw new InvalidOperationException("status");
                }

                return new ProtectionStatus(ProtectionState.Active, "spy", "ok");
            }
        }

        public void Initialize() => Hit("init", "init");

        public void BeginRound(long roundId) => Hit("begin", $"begin {roundId}");

        public void EndRound(long roundId) => Hit("end", $"end {roundId}");

        public void Dispose() => Hit("dispose", "dispose");

        private void Hit(string key, string call)
        {
            Calls.Add(call);
            if (ThrowOn == key)
            {
                throw new InvalidOperationException(key);
            }
        }
    }
}
```

- [ ] **Step 2: Implement the seam.** `ProtectionGuard` is the containment the spec puts in AppServices (refinement 8).
`shared/ClientCore/Protection/ProtectionSession.cs`:
```csharp
using System;

namespace PrecisionArena.ClientCore;

public enum ProtectionState { Unprotected, Initializing, Active, Degraded, Failed }

/// <summary>What the protection component says about itself. It proves nothing and is never shown as a trust claim.</summary>
public sealed record ProtectionStatus(ProtectionState State, string Provider, string? Detail)
{
    /// <summary>The one startup log line, e.g. <c>Protection: unprotected (none)</c>.</summary>
    public string ToLogLine() =>
        $"Protection: {State.ToString().ToLowerInvariant()} ({Provider}){(Detail is null ? string.Empty : ": " + Detail)}";
}

/// <summary>
/// P3/P4 seam. Called once at startup, when a round first runs, and in the deferred end-of-round call;
/// never per frame or from an input callback. Practice never depends on it.
/// </summary>
public interface IProtectionSession : IDisposable
{
    ProtectionStatus Status { get; }

    void Initialize();

    void BeginRound(long roundId);

    void EndRound(long roundId);
}

/// <summary>The only implementation that ships in Phase 1: the truthful "nothing protects this build".</summary>
public sealed class UnprotectedSession : IProtectionSession
{
    public static ProtectionStatus UnprotectedStatus { get; } = new(ProtectionState.Unprotected, "none", null);

    public ProtectionStatus Status => UnprotectedStatus;

    public void Initialize()
    {
    }

    public void BeginRound(long roundId)
    {
    }

    public void EndRound(long roundId)
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// Contains the seam: an exception from any call switches the status to <see cref="ProtectionState.Failed"/>
/// with the exception type, reports one warning, and skips every later call. A missing component is normal in Phase 1.
/// </summary>
public sealed class ProtectionGuard : IDisposable
{
    private readonly IProtectionSession _session;
    private readonly Action<string> _warn;
    private readonly string _provider = "unknown";
    private ProtectionStatus? _failed;

    public ProtectionGuard(IProtectionSession session, Action<string> warn)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(warn);
        _session = session;
        _warn = warn;
        try
        {
            _provider = session.Status.Provider;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail(ex);
        }
    }

    public ProtectionStatus Status
    {
        get
        {
            if (_failed is not null)
            {
                return _failed;
            }

            try
            {
                return _session.Status;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return Fail(ex);
            }
        }
    }

    public void Initialize() => Call(_session.Initialize);

    public void BeginRound(long roundId) => Call(() => _session.BeginRound(roundId));

    public void EndRound(long roundId) => Call(() => _session.EndRound(roundId));

    /// <summary>Always attempted, even after a failure; an exception here is only swallowed.</summary>
    public void Dispose()
    {
        try
        {
            _session.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Shutting down: nothing is left to report to.
        }
    }

    private void Call(Action action)
    {
        if (_failed is not null)
        {
            return;
        }

        try
        {
            action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fail(ex);
        }
    }

    private ProtectionStatus Fail(Exception ex)
    {
        _failed = new ProtectionStatus(ProtectionState.Failed, _provider, ex.GetType().Name);
        _warn($"Protection failed ({ex.GetType().Name}); practice continues unprotected.");
        return _failed;
    }
}
```

- [ ] **Step 3: Run** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → ClientCore `Passed: 176` at 96.45%, `exit=0`.
- [ ] **Step 4: Commit** — `feat: add the protection session seam`

### Task 2: Launch options, latency histogram and bounded input recorder (TDD)

**Files:** Create `shared/ClientCore/Instrumentation/LaunchOptions.cs`, `shared/ClientCore/Instrumentation/LatencyHistogram.cs`, `shared/ClientCore/Instrumentation/InputEvidence.cs`, `tests/ClientCore.Tests/LaunchOptionsTests.cs`, `tests/ClientCore.Tests/HistogramAndRecorderTests.cs`

- [ ] **Step 1: Write the tests.** `Record_allocates_nothing_even_when_full` measures `GC.GetAllocatedBytesForCurrentThread()` across 10,000 calls on a full recorder; it also passes under coverlet's instrumentation.
`tests/ClientCore.Tests/LaunchOptionsTests.cs`:
```csharp
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class LaunchOptionsTests
{
    private static LaunchOptions Parse(params string[] args) => LaunchOptions.Parse(args);

    [Fact]
    public void Defaults_are_off_and_default_accumulation()
    {
        LaunchOptions options = Parse();
        Assert.Equal(DiagnosticsLevel.Off, options.Diagnostics);
        Assert.Equal(InputAccumulation.Default, options.Accumulation);
        Assert.False(options.M0Smoke);
        Assert.Empty(options.Warnings);
        Assert.Equal(options.Diagnostics, LaunchOptions.Default.Diagnostics);
    }

    [Theory]
    [InlineData("--diagnostics", DiagnosticsLevel.Timing)]
    [InlineData("--diagnostics=timing", DiagnosticsLevel.Timing)]
    [InlineData("--diagnostics=samples", DiagnosticsLevel.Samples)]
    public void Diagnostics_levels(string arg, DiagnosticsLevel expected)
    {
        LaunchOptions options = Parse(arg);
        Assert.Equal(expected, options.Diagnostics);
        Assert.Empty(options.Warnings);
    }

    [Theory]
    [InlineData("--input-accumulation=default", InputAccumulation.Default)]
    [InlineData("--input-accumulation=off-during-rounds", InputAccumulation.OffDuringRounds)]
    public void Accumulation_modes(string arg, InputAccumulation expected) => Assert.Equal(expected, Parse(arg).Accumulation);

    [Fact]
    public void M0_smoke_is_known()
    {
        LaunchOptions options = Parse("--m0-smoke");
        Assert.True(options.M0Smoke);
        Assert.Empty(options.Warnings);
    }

    [Theory]
    [InlineData("--verbose", "unknown argument '--verbose'")]
    [InlineData("--m0-smoke=1", "unknown argument '--m0-smoke=1'")]
    [InlineData("--diagnostics=verbose", "malformed argument '--diagnostics=verbose'")]
    [InlineData("--diagnostics=", "malformed argument '--diagnostics='")]
    [InlineData("--input-accumulation", "malformed argument '--input-accumulation'")]
    [InlineData("--input-accumulation=off", "malformed argument '--input-accumulation=off'")]
    public void Bad_arguments_warn_and_are_ignored(string arg, string warning)
    {
        LaunchOptions options = Parse(arg);
        Assert.Equal(new[] { warning }, options.Warnings);
        Assert.Equal(DiagnosticsLevel.Off, options.Diagnostics);
        Assert.Equal(InputAccumulation.Default, options.Accumulation);
    }

    [Fact]
    public void Duplicates_warn_and_the_first_wins()
    {
        LaunchOptions options = Parse("--diagnostics=samples", "--diagnostics", "--input-accumulation=off-during-rounds", "--input-accumulation=default", "--m0-smoke", "--m0-smoke");

        Assert.Equal(DiagnosticsLevel.Samples, options.Diagnostics);
        Assert.Equal(InputAccumulation.OffDuringRounds, options.Accumulation);
        Assert.True(options.M0Smoke);
        Assert.Equal(
            new[]
            {
                "duplicate argument '--diagnostics' (the first one is used)",
                "duplicate argument '--input-accumulation=default' (the first one is used)",
                "duplicate argument '--m0-smoke' (the first one is used)",
            },
            options.Warnings);
    }
}
```

`tests/ClientCore.Tests/HistogramAndRecorderTests.cs`:
```csharp
using System;
using System.Linq;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class LatencyHistogramTests
{
    [Theory]
    [InlineData(0, 0, 10)]
    [InlineData(9, 0, 10)]
    [InlineData(999, 99, 1_000)]
    [InlineData(1_000, 100, 1_100)]
    [InlineData(99_999, 1_089, 100_000)]
    [InlineData(100_000, 1_090, 110_000)]
    [InlineData(9_999_999, 2_079, 10_000_000)]
    [InlineData(10_000_000, 2_080, long.MaxValue)]
    public void Bucket_edges(long value, int index, long upper)
    {
        Assert.Equal(index, LatencyHistogram.IndexOf(value));
        Assert.Equal(upper, LatencyHistogram.UpperBound(index));
    }

    [Fact]
    public void Percentile_uses_the_ceil_rank_and_the_bucket_upper_bound_capped_at_max()
    {
        var h = new LatencyHistogram();
        foreach (long v in new long[] { 5, 15, 25, 35, 1_234 })
        {
            h.Add(v);
        }

        Assert.Equal(10, h.Percentile(0.2));    // rank 1 → bucket [0,10)
        Assert.Equal(20, h.Percentile(0.21));   // rank ceil(1.05) = 2 → [10,20)
        Assert.Equal(40, h.Percentile(0.8));    // rank 4 → [30,40)
        Assert.Equal(1_234, h.Percentile(1.0)); // [1200,1300) capped at the exact max
        Assert.Equal((5, 1_234, 5, 1_314L), (h.Min, h.Max, h.Count, h.Sum));
    }

    [Fact]
    public void Overflow_and_negative_samples()
    {
        var h = new LatencyHistogram();
        h.Add(-5);
        h.Add(20_000_000);

        Assert.Equal(1, h.NegativeSamples);
        Assert.Equal(0, h.Min);
        Assert.Equal(20_000_000, h.Max);
        Assert.Equal(20_000_000, h.Percentile(0.99));
        HistogramSummary s = h.Summarize();
        Assert.Equal(new[] { new long[] { 10, 1 }, new long[] { long.MaxValue, 1 } }, s.Buckets);
    }

    [Fact]
    public void Empty_histograms_summarize_to_nulls()
    {
        HistogramSummary s = new LatencyHistogram().Summarize();
        Assert.Equal(new HistogramSummary(0, 0, null, null, 0, null, null, null, s.Buckets), s);
        Assert.Empty(s.Buckets);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.1)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void Percentile_rejects_p_outside_0_to_1(double p) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new LatencyHistogram().Percentile(p));

    [Fact]
    public void Clear_resets_everything()
    {
        var h = new LatencyHistogram();
        h.Add(-1);
        h.Add(500);
        h.Clear();
        Assert.Equal((0L, 0L, 0L, 0L, 0L), (h.Count, h.Sum, h.Min, h.Max, h.NegativeSamples));
        Assert.Null(h.Percentile(0.5));
    }
}

public class BoundedInputRecorderTests
{
    [Fact]
    public void Keeps_the_first_samples_and_counts_the_rest_as_dropped_per_kind()
    {
        var r = new BoundedInputRecorder(capacity: 3);
        r.Reset(42);
        r.Record(new InputSample(InputSampleKind.Motion, 1_000, 1, 2));
        r.Record(new InputSample(InputSampleKind.Press, 1_500, 3, 4));
        r.Record(new InputSample(InputSampleKind.Motion, 2_000, 5, 6));
        r.Record(new InputSample(InputSampleKind.Motion, 3_000, 7, 8));
        r.Record(new InputSample(InputSampleKind.Release, 3_100, 9, 10));

        Assert.Equal(42, r.RoundId);
        Assert.Equal(3, r.Stored);
        Assert.Equal(new[] { 1_000L, 1_500, 2_000 }, r.Samples.ToArray().Select(s => s.TimestampUs));
        Assert.Equal((3L, 1L, 1L), (r.Total(InputSampleKind.Motion), r.Total(InputSampleKind.Press), r.Total(InputSampleKind.Release)));
        Assert.Equal((1L, 0L, 1L), (r.Dropped(InputSampleKind.Motion), r.Dropped(InputSampleKind.Press), r.Dropped(InputSampleKind.Release)));
        // Intervals cover dropped events too: motion 1000 → 2000 → 3000.
        Assert.Equal(2, r.Interval(InputSampleKind.Motion).Count);
        Assert.Equal(2_000, r.Interval(InputSampleKind.Motion).Sum);
        Assert.Equal(0, r.Interval(InputSampleKind.Press).Count);
    }

    [Fact]
    public void Reset_clears_samples_totals_and_intervals()
    {
        var r = new BoundedInputRecorder(capacity: 2);
        r.Record(new InputSample(InputSampleKind.Motion, 1, 0, 0));
        r.Record(new InputSample(InputSampleKind.Motion, 2, 0, 0));
        r.Reset(7);
        r.Record(new InputSample(InputSampleKind.Motion, 100, 0, 0));

        Assert.Equal(1, r.Stored);
        Assert.Equal(1, r.Total(InputSampleKind.Motion));
        Assert.Equal(0, r.Interval(InputSampleKind.Motion).Count);
        Assert.Equal(BoundedInputRecorder.DefaultCapacity, new BoundedInputRecorder().Capacity);
    }

    [Fact]
    public void Unknown_kinds_are_ignored()
    {
        var r = new BoundedInputRecorder(capacity: 2);
        r.Record(new InputSample((InputSampleKind)9, 1, 0, 0));
        Assert.Equal(0, r.Stored);
    }

    [Fact]
    public void Record_allocates_nothing_even_when_full()
    {
        var r = new BoundedInputRecorder(capacity: 64);
        var sample = new InputSample(InputSampleKind.Motion, 0, 1, 1);
        for (int i = 0; i < 128; i++)
        {
            r.Record(sample with { TimestampUs = i });
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++)
        {
            r.Record(new InputSample(InputSampleKind.Press, i, i, i));
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        NullInputEvidenceSink.Instance.Record(sample);
    }

    [Fact]
    public void Capacity_must_be_positive() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedInputRecorder(0));
}
```

- [ ] **Step 2: Implement.**
`shared/ClientCore/Instrumentation/LaunchOptions.cs`:
```csharp
using System;
using System.Collections.Generic;

namespace PrecisionArena.ClientCore;

public enum DiagnosticsLevel { Off, Timing, Samples }

public enum InputAccumulation { Default, OffDuringRounds }

/// <summary>
/// User arguments after <c>--</c>. Diagnostics are off unless asked for. Unknown, duplicate or malformed arguments each add
/// a warning and are otherwise ignored (the first occurrence wins), so a typo never stops the game.
/// </summary>
public sealed record LaunchOptions(DiagnosticsLevel Diagnostics, InputAccumulation Accumulation, bool M0Smoke, IReadOnlyList<string> Warnings)
{
    public const string M0SmokeArgument = "--m0-smoke";
    public const string DiagnosticsArgument = "--diagnostics";
    public const string AccumulationArgument = "--input-accumulation";

    public static LaunchOptions Default { get; } = new(DiagnosticsLevel.Off, InputAccumulation.Default, false, Array.Empty<string>());

    public static LaunchOptions Parse(IReadOnlyList<string> userArgs)
    {
        ArgumentNullException.ThrowIfNull(userArgs);
        DiagnosticsLevel? diagnostics = null;
        InputAccumulation? accumulation = null;
        bool smoke = false;
        var warnings = new List<string>();
        foreach (string arg in userArgs)
        {
            int equals = arg.IndexOf('=', StringComparison.Ordinal);
            string name = equals < 0 ? arg : arg[..equals];
            string? value = equals < 0 ? null : arg[(equals + 1)..];
            switch (name)
            {
                case M0SmokeArgument when value is null:
                    if (smoke)
                    {
                        warnings.Add(Duplicate(arg));
                    }

                    smoke = true;
                    break;
                case DiagnosticsArgument:
                    DiagnosticsLevel? level = value switch
                    {
                        null or "timing" => DiagnosticsLevel.Timing,
                        "samples" => DiagnosticsLevel.Samples,
                        _ => null,
                    };
                    Set(ref diagnostics, level, arg, warnings);
                    break;
                case AccumulationArgument:
                    InputAccumulation? mode = value switch
                    {
                        "default" => InputAccumulation.Default,
                        "off-during-rounds" => InputAccumulation.OffDuringRounds,
                        _ => null,
                    };
                    Set(ref accumulation, mode, arg, warnings);
                    break;
                default:
                    warnings.Add($"unknown argument '{arg}'");
                    break;
            }
        }

        return new LaunchOptions(diagnostics ?? DiagnosticsLevel.Off, accumulation ?? InputAccumulation.Default, smoke, warnings);
    }

    private static void Set<T>(ref T? slot, T? parsed, string arg, List<string> warnings)
        where T : struct
    {
        if (parsed is null)
        {
            warnings.Add($"malformed argument '{arg}'");
        }
        else if (slot is not null)
        {
            warnings.Add(Duplicate(arg));
        }
        else
        {
            slot = parsed;
        }
    }

    private static string Duplicate(string arg) => $"duplicate argument '{arg}' (the first one is used)";
}
```

`shared/ClientCore/Instrumentation/LatencyHistogram.cs`:
```csharp
using System;
using System.Collections.Generic;

namespace PrecisionArena.ClientCore;

/// <summary>
/// Fixed-bucket histogram of non-negative integers (microseconds, or ticks for presented lag). Buckets are 10 wide below
/// 1,000, 100 wide to 100,000, 10,000 wide to 10,000,000, then one overflow bucket. Count, sum, min and max are exact;
/// <see cref="Add"/> never allocates.
/// </summary>
public sealed class LatencyHistogram
{
    public const int BucketCount = 2_081;
    private const int OverflowBucket = BucketCount - 1;
    private readonly long[] _counts = new long[BucketCount];

    public long Count { get; private set; }

    public long Sum { get; private set; }

    public long Min { get; private set; }

    public long Max { get; private set; }

    /// <summary>Inputs below zero, each counted as 0.</summary>
    public long NegativeSamples { get; private set; }

    /// <summary>Bucket holding <paramref name="value"/>; each bucket covers [previous upper bound, its upper bound).</summary>
    public static int IndexOf(long value) =>
        value < 1_000 ? (int)(Math.Max(value, 0) / 10)
        : value < 100_000 ? 100 + (int)((value - 1_000) / 100)
        : value < 10_000_000 ? 1_090 + (int)((value - 100_000) / 10_000)
        : OverflowBucket;

    /// <summary>Exclusive upper bound of bucket <paramref name="index"/>; <see cref="long.MaxValue"/> for overflow.</summary>
    public static long UpperBound(int index) =>
        index < 100 ? (index + 1) * 10L
        : index < 1_090 ? 1_000 + ((index - 99) * 100L)
        : index < OverflowBucket ? 100_000 + ((index - 1_089) * 10_000L)
        : long.MaxValue;

    public void Add(long value)
    {
        if (value < 0)
        {
            NegativeSamples++;
            value = 0;
        }

        _counts[IndexOf(value)]++;
        Min = Count == 0 ? value : Math.Min(Min, value);
        Max = Count == 0 ? value : Math.Max(Max, value);
        Count++;
        Sum += value;
    }

    /// <summary>Rank ceil(p × n), 1-based; the upper bound of the bucket holding it, capped at the exact max. Null when empty.</summary>
    public long? Percentile(double p)
    {
        if (p is <= 0 or > 1 || double.IsNaN(p))
        {
            throw new ArgumentOutOfRangeException(nameof(p), p, "p must be in (0, 1]");
        }

        if (Count == 0)
        {
            return null;
        }

        long rank = Math.Max(1, (long)Math.Ceiling(p * Count));
        long seen = 0;
        for (int i = 0; i < BucketCount; i++)
        {
            seen += _counts[i];
            if (seen >= rank)
            {
                return Math.Min(UpperBound(i), Max);
            }
        }

        return Max;
    }

    public void Clear()
    {
        Array.Clear(_counts);
        Count = 0;
        Sum = 0;
        Min = 0;
        Max = 0;
        NegativeSamples = 0;
    }

    public HistogramSummary Summarize()
    {
        var buckets = new List<long[]>();
        for (int i = 0; i < BucketCount; i++)
        {
            if (_counts[i] > 0)
            {
                buckets.Add(new[] { UpperBound(i), _counts[i] });
            }
        }

        bool any = Count > 0;
        return new HistogramSummary(Count, Sum, any ? Min : null, any ? Max : null, NegativeSamples, Percentile(0.50), Percentile(0.95), Percentile(0.99), buckets);
    }
}

/// <summary>Serialized form: exact count, sum, min, max; P50/P95/P99 by the bucket rule; sparse <c>[upperBound, count]</c> pairs.</summary>
public sealed record HistogramSummary(long Count, long Sum, long? Min, long? Max, long NegativeSamples, long? P50, long? P95, long? P99, IReadOnlyList<long[]> Buckets);
```

`shared/ClientCore/Instrumentation/InputEvidence.cs`:
```csharp
using System;

namespace PrecisionArena.ClientCore;

public enum InputSampleKind { Motion, Press, Release }

/// <summary>One mouse event: session-clock microseconds and arena-local logical units, unclamped. Diagnostics only; never scoring.</summary>
public readonly record struct InputSample(InputSampleKind Kind, long TimestampUs, float X, float Y);

/// <summary>P4 seam: a bounded, incremental evidence sink. Called from input callbacks, so it must be O(1) and allocation-free.</summary>
public interface IInputEvidenceSink
{
    void Record(in InputSample sample);
}

public sealed class NullInputEvidenceSink : IInputEvidenceSink
{
    public static NullInputEvidenceSink Instance { get; } = new();

    public void Record(in InputSample sample)
    {
    }
}

/// <summary>
/// Keeps the first <see cref="Capacity"/> samples of a round and counts later ones as dropped, per kind. Totals and
/// per-kind interval histograms cover every event, so delivery rates never depend on capacity. Preallocated; never allocates per call.
/// </summary>
public sealed class BoundedInputRecorder : IInputEvidenceSink
{
    public const int DefaultCapacity = 16_384;
    private const int Kinds = 3;
    private readonly InputSample[] _samples;
    private readonly long[] _totals = new long[Kinds];
    private readonly long[] _dropped = new long[Kinds];
    private readonly long[] _last = new long[Kinds];
    private readonly LatencyHistogram[] _intervals = { new(), new(), new() };

    public BoundedInputRecorder(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _samples = new InputSample[capacity];
        Reset(LocalPracticeSession.NoRound);
    }

    public int Capacity => _samples.Length;

    public long RoundId { get; private set; }

    public int Stored { get; private set; }

    public ReadOnlySpan<InputSample> Samples => _samples.AsSpan(0, Stored);

    public long Total(InputSampleKind kind) => _totals[(int)kind];

    public long Dropped(InputSampleKind kind) => _dropped[(int)kind];

    /// <summary>Microseconds between consecutive events of <paramref name="kind"/>.</summary>
    public LatencyHistogram Interval(InputSampleKind kind) => _intervals[(int)kind];

    public void Reset(long roundId)
    {
        RoundId = roundId;
        Stored = 0;
        Array.Clear(_totals);
        Array.Clear(_dropped);
        Array.Fill(_last, long.MinValue);
        foreach (LatencyHistogram h in _intervals)
        {
            h.Clear();
        }
    }

    public void Record(in InputSample sample)
    {
        int k = (int)sample.Kind;
        if ((uint)k >= Kinds)
        {
            return;
        }

        _totals[k]++;
        if (_last[k] != long.MinValue)
        {
            _intervals[k].Add(sample.TimestampUs - _last[k]);
        }

        _last[k] = sample.TimestampUs;
        if (Stored < _samples.Length)
        {
            _samples[Stored++] = sample;
        }
        else
        {
            _dropped[k]++;
        }
    }
}
```

- [ ] **Step 3: Run** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → ClientCore `Passed: 211` at 96.83%, `exit=0`.
- [ ] **Step 4: Commit** — `feat: add launch options, latency histogram and bounded input recorder`

### Task 3: Shot timing, round diagnostics and the report archive (TDD)

**Files:** Create `shared/ClientCore/Instrumentation/ShotTimingTracker.cs`, `shared/ClientCore/Instrumentation/RoundDiagnostics.cs`, `shared/ClientCore/Instrumentation/DiagnosticsReport.cs`, `tests/ClientCore.Tests/DiagnosticsTests.cs` · Modify `tests/ClientCore.Tests/ArchitectureTests.cs`

- [ ] **Step 1: Extend the source scan.** In `tests/ClientCore.Tests/ArchitectureTests.cs`, add `[InlineData("client/instrumentation")]` after `[InlineData("client/input")]` on `Views_do_not_use_Simulation_types`. The new folder is vacuous until Task 4.
- [ ] **Step 2: Write the tests.** `Build_reports_a_real_round_from_the_adapter` plays a real round through `Driver.Play`. `A_full_sample_buffer_stays_under_the_size_limit` serializes 16,384 samples and asserts at most 4 MiB, half the limit.
`tests/ClientCore.Tests/DiagnosticsTests.cs`:
```csharp
using System;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class ShotTimingTrackerTests
{
    private static ShotOutcomeDto Outcome(int sequence, string status, int acceptedTick) => new()
    {
        RoundId = 1,
        Sequence = sequence,
        AcceptedTick = acceptedTick,
        Status = status,
        Reason = status == ShotStatuses.Rejected ? ShotReasons.BeforeStart : null,
        TargetId = null,
        Hits = 0,
        Misses = 0,
    };

    [Fact]
    public void Pairs_submit_decision_and_post_draw()
    {
        var t = new ShotTimingTracker();
        t.OnSubmitted(0, callbackUs: 1_000, presentedTick: 10);
        t.OnSubmitted(1, callbackUs: 1_200, presentedTick: 10);
        t.OnResolved(Outcome(0, ShotStatuses.Hit, 12), nowUs: 9_000);
        t.OnResolved(Outcome(1, ShotStatuses.Rejected, 0), nowUs: 9_000);
        Assert.Equal((0, 2), (t.Unresolved, t.AwaitingPostDraw));
        t.OnPostDraw(15_000);

        Assert.Equal((2, 2, 1, 0, 0), (t.Submitted, t.Resolved, t.Rejected, t.Unresolved, t.AwaitingPostDraw));
        Assert.Equal(8_000 + 7_800, t.CallbackToDecision.Sum);
        Assert.Equal(2, t.DecisionToPostDraw.Count);
        Assert.Equal(14_000 + 13_800, t.CallbackToPostDraw.Sum);
        Assert.Equal(1, t.PresentedLag.Count);
        Assert.Equal(2, t.PresentedLag.Max);
    }

    [Fact]
    public void One_post_draw_closes_several_resolutions_and_leaves_unresolved_shots_pending()
    {
        var t = new ShotTimingTracker();
        t.OnSubmitted(0, 0, 0);
        t.OnSubmitted(1, 0, 0);
        t.OnSubmitted(2, 0, 0);
        t.OnResolved(Outcome(0, ShotStatuses.Miss, 1), 100);
        t.OnResolved(Outcome(1, ShotStatuses.Hit, 1), 100);
        t.OnResolved(Outcome(9, ShotStatuses.Hit, 1), 100);
        t.OnResolved(Outcome(0, ShotStatuses.Hit, 1), 100);
        t.OnPostDraw(300);

        Assert.Equal(2, t.Resolved);
        Assert.Equal(1, t.Unresolved);
        Assert.Equal(2, t.DecisionToPostDraw.Count);
        t.OnResolved(Outcome(2, ShotStatuses.Hit, 3), 400);
        Assert.Equal(0, t.Unresolved);
        Assert.Equal(1, t.AwaitingPostDraw);
    }

    [Fact]
    public void Pending_overflow_is_counted_and_reset_clears_it()
    {
        var t = new ShotTimingTracker();
        for (int i = 0; i < ShotTimingTracker.Capacity + 5; i++)
        {
            t.OnSubmitted(i, i, 0);
        }

        Assert.Equal(5, t.PendingOverflow);
        Assert.Equal(ShotTimingTracker.Capacity + 5, t.Submitted);
        t.Reset();
        Assert.Equal((0, 0, 0, 0), (t.Submitted, t.PendingOverflow, t.Unresolved, t.AwaitingPostDraw));
    }
}

public class RoundDiagnosticsTests
{
    private static readonly DiagnosticsEnvironment Env = new("debug", "4.7.2.stable.mono", "10.0.14", "Windows 10.0.26200", "cpu", "adapter", "vendor", "opengl3", "Enabled", 0, 240, "Windowed", "1280x720", 1, "samples", "default", 1_234);

    private static SessionSnapshot Snap(long round, string state, int tick) => new()
    {
        RoundId = round,
        State = state,
        Tick = tick,
        SnapshotId = tick + 1,
        RulesHash = new string('a', 64),
        Targets = Array.Empty<VisibleTargetDto>(),
        Hits = 0,
        Misses = 0,
        Expired = 0,
    };

    private static RoundDiagnostics Make(DiagnosticsLevel level = DiagnosticsLevel.Samples) =>
        new(level, () => Env, () => MemorySnapshot.Capture(4_096));

    [Fact]
    public void Off_has_no_diagnostics_object() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(DiagnosticsLevel.Off));

    [Fact]
    public void Captures_only_while_the_round_runs()
    {
        RoundDiagnostics d = Make();
        d.OnFrame(0, 100);
        d.OnTapPress();
        d.OnRouted(true);
        Assert.False(d.Capturing);

        d.OnSnapshot(Snap(5, SessionStates.Running, 0));
        d.OnFrame(1_000, 100);
        d.OnFrame(9_000, 200);
        d.OnFrame(70_000, 300);
        d.OnFrame(400_000, 300);
        d.OnSnapshot(Snap(5, SessionStates.Running, 3));
        d.OnPumped(250);
        d.OnSnapshot(Snap(5, SessionStates.Running, 40));
        d.OnPumped(900);
        d.OnTapPress();
        d.OnTapPress();
        d.OnRouted(true);
        d.OnRouted(false);
        d.OnRenderTimes(1_500, 0);
        d.OnSnapshot(Snap(5, SessionStates.Aborted, 40));
        d.OnFrame(500_000, 1);
        d.OnPumped(1);
        d.OnRenderTimes(1, 1);

        Assert.False(d.Capturing);
        Assert.Equal(3, d.Frames.IntervalUs.Count);
        Assert.Equal((2L, 1L), (d.Frames.Stalls, d.Frames.LongStalls));
        Assert.Equal(new long[] { 0, 0, 0, 1 }, d.Pumps.TicksPerPump.Take(4));
        Assert.Equal(1, d.Pumps.TicksPerPump[PumpStats.MaxTrackedTicks + 1]);
        Assert.Equal(37, d.Pumps.MaxTicks);
        Assert.Equal((2L, 1L, 1L, true), (d.TapPresses, d.RouterSubmitted, d.RouterIgnoredOutsideArena, d.InputConsistent));
        Assert.Equal(1, d.RenderCpuUs.Count);
        Assert.Equal(0, d.RenderGpuUs.Count);
    }

    [Fact]
    public void A_new_round_resets_and_a_stale_terminal_snapshot_is_ignored()
    {
        RoundDiagnostics d = Make();
        d.OnSnapshot(Snap(1, SessionStates.Running, 0));
        d.OnRouted(true);
        d.OnSnapshot(Snap(2, SessionStates.Running, 0));
        d.OnSnapshot(Snap(1, SessionStates.Aborted, 10));

        Assert.True(d.Capturing);
        Assert.Equal(2, d.RoundId);
        Assert.Equal(0, d.RouterSubmitted);
        Assert.False(d.InputConsistent is false);
    }

    [Fact]
    public void Timing_level_has_no_recorder_or_consistency_check()
    {
        RoundDiagnostics d = Make(DiagnosticsLevel.Timing);
        Assert.Null(d.Recorder);
        Assert.Same(NullInputEvidenceSink.Instance, d.Sink);
        Assert.Null(d.InputConsistent);
    }

    [Fact]
    public void Build_reports_a_real_round_from_the_adapter()
    {
        CompletedRound round = Driver.Play(roundId: 77, hits: 2, misses: 1);
        RoundDiagnostics d = Make();
        d.OnSnapshot(Snap(77, SessionStates.Running, 0));
        d.Recorder!.Record(new InputSample(InputSampleKind.Press, 123_456_789, 960.5f, 540.25f));
        d.Shots.OnSubmitted(0, 1_000, 10);
        d.Shots.OnResolved(new ShotOutcomeDto { RoundId = 77, Sequence = 0, AcceptedTick = 11, Status = ShotStatuses.Hit, Reason = null, TargetId = 0, Hits = 1, Misses = 0 }, 2_000);

        DiagnosticsReport report = d.Build(round, new DateTimeOffset(2026, 11, 22, 1, 2, 3, TimeSpan.Zero));

        Assert.Equal((77L, "static_click_v1", "completed", (string?)null), (report.RoundId, report.RulesetId, report.Terminal, report.AbortReason));
        Assert.Equal(round.Result.RulesHash, report.RulesHash);
        Assert.Equal("2026-11-22T01:02:03.0000000Z", report.RecordedAtUtc);
        Assert.Equal(Env, report.Environment);
        Assert.Equal((1, 1, 0, 1), (report.Shots.Submitted, report.Shots.Resolved, report.Shots.Unresolved, report.Shots.AwaitingPostDraw));
        Assert.Equal(1, report.Shots.PresentedLagTicks.Max);
        Assert.Equal(1, report.Input.Stored);
        Assert.Equal(1, report.Input.Press!.Total);
        Assert.Equal(new[] { 1.0, 123_456_789, 960.5, 540.25 }, report.Samples!.Single());
        Assert.Equal(4_096, report.Memory.Start.EngineStaticBytes);
        Assert.Null(report.Render);
    }

    [Fact]
    public void Build_without_a_captured_round_still_reports()
    {
        DiagnosticsReport report = Make(DiagnosticsLevel.Timing).Build(Driver.Play(roundId: 3, stop: StopReason.Menu), DateTimeOffset.UnixEpoch);
        Assert.Equal(("aborted", "menu"), (report.Terminal, report.AbortReason));
        Assert.Null(report.Samples);
        Assert.Null(report.Input.Motion);
        Assert.Null(report.Input.TapPresses);
    }
}

public class DiagnosticsSerializationTests
{
    private static DiagnosticsReport Report(int samples)
    {
        var d = new RoundDiagnostics(DiagnosticsLevel.Samples, () => new DiagnosticsEnvironment("release", "4.7.2", "10.0.14", "Windows", "cpu", "gpu", "vendor", "opengl3", "Enabled", 0, 240, "Fullscreen", "2560x1600", 1.5, "samples", "default", null), () => MemorySnapshot.Capture(1));
        d.OnSnapshot(new SessionSnapshot { RoundId = 9, State = SessionStates.Running, Tick = 0, SnapshotId = 1, RulesHash = new string('b', 64), Targets = Array.Empty<VisibleTargetDto>(), Hits = 0, Misses = 0, Expired = 0 });
        for (int i = 0; i < samples; i++)
        {
            d.Recorder!.Record(new InputSample((InputSampleKind)(i % 3), 1_000_000_000_000L + (i * 977L), 1919.996f - (i % 1920), -12.5f + (i % 1080)));
        }

        for (int i = 0; i < 2_000; i++)
        {
            d.OnFrame(i * 4_167L + (i % 7 * 131), 900 + (i % 400));
        }

        d.OnRenderTimes(1_200, 800);
        return d.Build(Driver.Play(roundId: 9), DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public void Round_trips_and_writes_lf_only()
    {
        DiagnosticsReport report = Report(100);
        byte[] bytes = DiagnosticsSerializer.Serialize(report);
        DiagnosticsReport back = DiagnosticsSerializer.Parse(bytes);

        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.Equal(report.Environment, back.Environment);
        Assert.Equal(report.Frames.IntervalUs.P99, back.Frames.IntervalUs.P99);
        Assert.Equal(report.Samples!.Count, back.Samples!.Count);
        Assert.Equal(report.Samples[42], back.Samples[42]);
        Assert.NotNull(back.Render);
        Assert.Equal(DiagnosticsSerializer.Serialize(back), bytes);
    }

    [Fact]
    public void A_full_sample_buffer_stays_under_the_size_limit()
    {
        byte[] bytes = DiagnosticsSerializer.Serialize(Report(BoundedInputRecorder.DefaultCapacity));
        Assert.InRange(bytes.Length, 1, DiagnosticsSerializer.MaxBytes / 2);
    }

    [Theory]
    [InlineData("{\"schemaVersion\": 1, \"surprise\": 1}")]
    [InlineData("[1,2]")]
    [InlineData("null")]
    [InlineData("{")]
    public void Rejects_anything_but_a_strict_v1_report(string json) =>
        Assert.Throws<InvalidDataException>(() => DiagnosticsSerializer.Parse(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Rejects_other_schema_versions_and_oversized_input()
    {
        string v2 = Encoding.UTF8.GetString(DiagnosticsSerializer.Serialize(Report(1))).Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2", StringComparison.Ordinal);
        Assert.Contains("schemaVersion 2", Assert.Throws<InvalidDataException>(() => DiagnosticsSerializer.Parse(Encoding.UTF8.GetBytes(v2))).Message, StringComparison.Ordinal);
        Assert.Contains("8 MiB", Assert.Throws<InvalidDataException>(() => DiagnosticsSerializer.Parse(new byte[DiagnosticsSerializer.MaxBytes + 1])).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Archive_names_files_by_time_and_round_and_keeps_the_newest_20()
    {
        var files = new MemoryFileStore();
        var archive = new DiagnosticsArchive(files, "data");
        DiagnosticsReport report = Report(1);
        var at = new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 22; i++)
        {
            Assert.True(archive.Save(report with { RoundId = i }, at.AddSeconds(i)).Saved);
        }

        var kept = files.Files.Keys.Where(k => k.StartsWith(Path.Combine("data", "diagnostics"), StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        Assert.Equal(DiagnosticsArchive.MaxFiles, kept.Count);
        Assert.Equal(Path.Combine("data", "diagnostics", "20261122T100002000Z-2.json"), kept[0]);
        Assert.DoesNotContain(kept, k => k.EndsWith(".tmp", StringComparison.Ordinal));
        Assert.Equal(Path.Combine("data", "diagnostics"), archive.Directory);
    }

    [Fact]
    public void Archive_failures_are_reported_and_the_temp_file_is_removed()
    {
        var files = new MemoryFileStore { Fault = (op, _) => op == "move" ? new IOException("disk full") : null };
        SaveResult result = new DiagnosticsArchive(files, "data").Save(Report(1), DateTimeOffset.UnixEpoch);

        Assert.False(result.Saved);
        Assert.Equal("disk full", result.Error);
        Assert.Empty(files.Files);
    }

    [Fact]
    public void Archive_survives_a_failing_cleanup()
    {
        var files = new MemoryFileStore { Fault = (op, _) => op is "move" or "delete" ? new UnauthorizedAccessException("denied") : null };
        SaveResult result = new DiagnosticsArchive(files, "data").Save(Report(1), DateTimeOffset.UnixEpoch);
        Assert.Equal("denied", result.Error);
    }
}
```

- [ ] **Step 3: Implement.**
`shared/ClientCore/Instrumentation/ShotTimingTracker.cs`:
```csharp
using System;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>
/// One round's shot timing: callback → decision (outcome handled in the pump), decision → the next render submission
/// (<c>FramePostDraw</c>, not photons), callback → render submission, and presented lag (accepted tick − presented tick,
/// hit and miss only). Holds at most <see cref="Capacity"/> pending shots, like the shot queue; overflow is counted.
/// </summary>
public sealed class ShotTimingTracker
{
    public const int Capacity = 256;
    private readonly Pending[] _pending = new Pending[Capacity];
    private int _count;

    public int Submitted { get; private set; }

    public int Resolved { get; private set; }

    /// <summary>Outcomes with status <c>rejected</c>, for any adapter or simulation reason; excluded from presented lag.</summary>
    public int Rejected { get; private set; }

    public int PendingOverflow { get; private set; }

    /// <summary>Submitted shots with no outcome yet. Must be 0 when a round ends.</summary>
    public int Unresolved
    {
        get
        {
            int n = 0;
            for (int i = 0; i < _count; i++)
            {
                n += _pending[i].DecisionUs is null ? 1 : 0;
            }

            return n;
        }
    }

    /// <summary>Decided shots still waiting for a render submission.</summary>
    public int AwaitingPostDraw => _count - Unresolved;

    public LatencyHistogram CallbackToDecision { get; } = new();

    public LatencyHistogram DecisionToPostDraw { get; } = new();

    public LatencyHistogram CallbackToPostDraw { get; } = new();

    /// <summary>In ticks, not microseconds.</summary>
    public LatencyHistogram PresentedLag { get; } = new();

    public void Reset()
    {
        _count = 0;
        Submitted = 0;
        Resolved = 0;
        Rejected = 0;
        PendingOverflow = 0;
        CallbackToDecision.Clear();
        DecisionToPostDraw.Clear();
        CallbackToPostDraw.Clear();
        PresentedLag.Clear();
    }

    /// <summary>From the input router, right after <c>SubmitShot</c>.</summary>
    public void OnSubmitted(int sequence, long callbackUs, int presentedTick)
    {
        Submitted++;
        if (_count == Capacity)
        {
            PendingOverflow++;
            return;
        }

        _pending[_count++] = new Pending(sequence, callbackUs, presentedTick, null);
    }

    /// <summary>From the screen's <c>ShotResolved</c> handler, inside the pump.</summary>
    public void OnResolved(ShotOutcomeDto outcome, long nowUs)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        for (int i = 0; i < _count; i++)
        {
            ref Pending p = ref _pending[i];
            if (p.Sequence != outcome.Sequence || p.DecisionUs is not null)
            {
                continue;
            }

            Resolved++;
            p.DecisionUs = nowUs;
            CallbackToDecision.Add(nowUs - p.CallbackUs);
            if (outcome.Status == ShotStatuses.Rejected)
            {
                Rejected++;
            }
            else
            {
                PresentedLag.Add(outcome.AcceptedTick - p.PresentedTick);
            }

            return;
        }
    }

    /// <summary>From <c>RenderingServer.FramePostDraw</c>: closes every decided shot.</summary>
    public void OnPostDraw(long nowUs)
    {
        int kept = 0;
        for (int i = 0; i < _count; i++)
        {
            Pending p = _pending[i];
            if (p.DecisionUs is { } decided)
            {
                DecisionToPostDraw.Add(nowUs - decided);
                CallbackToPostDraw.Add(nowUs - p.CallbackUs);
            }
            else
            {
                _pending[kept++] = p;
            }
        }

        _count = kept;
    }

    private struct Pending(int sequence, long callbackUs, int presentedTick, long? decisionUs)
    {
        public int Sequence = sequence;
        public long CallbackUs = callbackUs;
        public int PresentedTick = presentedTick;
        public long? DecisionUs = decisionUs;
    }
}
```

`shared/ClientCore/Instrumentation/RoundDiagnostics.cs`:
```csharp
using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>Frame interval and process time while a round runs, plus stalls over 50 ms and 250 ms.</summary>
public sealed class FrameStats
{
    public const long StallUs = 50_000;
    public const long LongStallUs = 250_000;
    private long _lastFrameUs = long.MinValue;

    public LatencyHistogram IntervalUs { get; } = new();

    public LatencyHistogram ProcessUs { get; } = new();

    public long Stalls { get; private set; }

    public long LongStalls { get; private set; }

    public void Reset()
    {
        _lastFrameUs = long.MinValue;
        IntervalUs.Clear();
        ProcessUs.Clear();
        Stalls = 0;
        LongStalls = 0;
    }

    public void OnFrame(long nowUs, long processUs)
    {
        if (_lastFrameUs != long.MinValue)
        {
            long interval = nowUs - _lastFrameUs;
            IntervalUs.Add(interval);
            Stalls += interval > StallUs ? 1 : 0;
            LongStalls += interval > LongStallUs ? 1 : 0;
        }

        _lastFrameUs = nowUs;
        ProcessUs.Add(processUs);
    }
}

/// <summary>Pump duration and the ticks each pump advanced (0..32, then overflow).</summary>
public sealed class PumpStats
{
    public const int MaxTrackedTicks = 32;
    private readonly long[] _ticks = new long[MaxTrackedTicks + 2];

    public LatencyHistogram DurationUs { get; } = new();

    public int MaxTicks { get; private set; }

    public IReadOnlyList<long> TicksPerPump => _ticks;

    public void Reset()
    {
        Array.Clear(_ticks);
        DurationUs.Clear();
        MaxTicks = 0;
    }

    public void OnPump(long durationUs, int ticksAdvanced)
    {
        DurationUs.Add(durationUs);
        int ticks = Math.Max(ticksAdvanced, 0);
        _ticks[Math.Min(ticks, MaxTrackedTicks + 1)]++;
        MaxTicks = Math.Max(MaxTicks, ticks);
    }
}

/// <summary>
/// One round's diagnostics, opt-in by launch argument. Capture runs from the round's first <c>running</c> snapshot to its
/// terminal snapshot; countdown, menus and results are excluded. Input-path calls are O(1) and allocation-free; the report is
/// built in the deferred end-of-round call.
/// </summary>
public sealed class RoundDiagnostics
{
    private readonly Func<DiagnosticsEnvironment> _environment;
    private readonly Func<MemorySnapshot> _memory;
    private DiagnosticsEnvironment? _roundEnvironment;
    private MemorySnapshot? _startMemory;
    private int _tickAtLastPump;
    private int _currentTick;

    public RoundDiagnostics(DiagnosticsLevel level, Func<DiagnosticsEnvironment> environment, Func<MemorySnapshot> memory)
    {
        if (level == DiagnosticsLevel.Off)
        {
            throw new ArgumentOutOfRangeException(nameof(level), "diagnostics that are off have no RoundDiagnostics");
        }

        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(memory);
        Level = level;
        _environment = environment;
        _memory = memory;
        Recorder = level == DiagnosticsLevel.Samples ? new BoundedInputRecorder() : null;
    }

    public DiagnosticsLevel Level { get; }

    public long RoundId { get; private set; } = LocalPracticeSession.NoRound;

    public bool Capturing { get; private set; }

    /// <summary>Null below <see cref="DiagnosticsLevel.Samples"/>.</summary>
    public BoundedInputRecorder? Recorder { get; }

    public IInputEvidenceSink Sink => Recorder is null ? NullInputEvidenceSink.Instance : Recorder;

    public ShotTimingTracker Shots { get; } = new();

    public FrameStats Frames { get; } = new();

    public PumpStats Pumps { get; } = new();

    public LatencyHistogram RenderCpuUs { get; } = new();

    public LatencyHistogram RenderGpuUs { get; } = new();

    /// <summary>Left-button shoot presses the input tap saw while the presented snapshot was running.</summary>
    public long TapPresses { get; private set; }

    public long RouterSubmitted { get; private set; }

    public long RouterIgnoredOutsideArena { get; private set; }

    /// <summary>Null below <see cref="DiagnosticsLevel.Samples"/>, where no tap counts presses.</summary>
    public bool? InputConsistent => Recorder is null ? null : TapPresses == RouterSubmitted + RouterIgnoredOutsideArena;

    /// <summary>Starts capture on a round's first running snapshot and stops it on that round's terminal snapshot.</summary>
    public void OnSnapshot(SessionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.State == SessionStates.Running)
        {
            if (snapshot.RoundId != RoundId)
            {
                Begin(snapshot.RoundId);
            }

            _currentTick = snapshot.Tick;
        }
        else if (snapshot.RoundId == RoundId && snapshot.State is SessionStates.Completed or SessionStates.Aborted)
        {
            Capturing = false;
        }
    }

    public void OnPumped(long durationUs)
    {
        if (!Capturing)
        {
            return;
        }

        Pumps.OnPump(durationUs, _currentTick - _tickAtLastPump);
        _tickAtLastPump = _currentTick;
    }

    public void OnFrame(long nowUs, long processUs)
    {
        if (Capturing)
        {
            Frames.OnFrame(nowUs, processUs);
        }
    }

    /// <summary>Renderer-reported times; zero means the renderer does not report them.</summary>
    public void OnRenderTimes(long cpuUs, long gpuUs)
    {
        if (!Capturing)
        {
            return;
        }

        if (cpuUs > 0)
        {
            RenderCpuUs.Add(cpuUs);
        }

        if (gpuUs > 0)
        {
            RenderGpuUs.Add(gpuUs);
        }
    }

    public void OnTapPress() => TapPresses += Capturing ? 1 : 0;

    public void OnRouted(bool insideArena)
    {
        if (!Capturing)
        {
            return;
        }

        if (insideArena)
        {
            RouterSubmitted++;
        }
        else
        {
            RouterIgnoredOutsideArena++;
        }
    }

    public DiagnosticsReport Build(CompletedRound round, DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(round);
        SessionResultDto r = round.Result;
        DiagnosticsEnvironment environment = _roundEnvironment ?? _environment();
        MemorySnapshot start = _startMemory ?? _memory();
        List<double[]>? samples = null;
        if (Recorder is { } recorder)
        {
            samples = new List<double[]>(recorder.Stored);
            foreach (InputSample s in recorder.Samples)
            {
                samples.Add(new double[] { (int)s.Kind, s.TimestampUs, s.X, s.Y });
            }
        }

        return new DiagnosticsReport(
            DiagnosticsSerializer.SchemaVersion,
            r.RoundId,
            round.RulesetId,
            r.RulesHash,
            r.Terminal,
            r.AbortReason,
            recordedAt.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            environment,
            new FrameSection(Frames.IntervalUs.Summarize(), Frames.ProcessUs.Summarize(), Frames.Stalls, Frames.LongStalls),
            new PumpSection(Pumps.DurationUs.Summarize(), new List<long>(Pumps.TicksPerPump), Pumps.MaxTicks),
            new ShotSection(
                Shots.Submitted,
                Shots.Resolved,
                Shots.Unresolved,
                Shots.AwaitingPostDraw,
                Shots.PendingOverflow,
                Shots.Rejected,
                Shots.CallbackToDecision.Summarize(),
                Shots.DecisionToPostDraw.Summarize(),
                Shots.CallbackToPostDraw.Summarize(),
                Shots.PresentedLag.Summarize()),
            new InputSection(
                Recorder is null ? null : TapPresses,
                RouterSubmitted,
                RouterIgnoredOutsideArena,
                InputConsistent,
                Recorder?.Stored ?? 0,
                Kind(InputSampleKind.Motion),
                Kind(InputSampleKind.Press),
                Kind(InputSampleKind.Release)),
            new MemorySection(start, _memory()),
            RenderCpuUs.Count + RenderGpuUs.Count == 0 ? null : new RenderSection(RenderCpuUs.Summarize(), RenderGpuUs.Summarize()),
            samples);
    }

    private InputKindSection? Kind(InputSampleKind kind) =>
        Recorder is { } r ? new InputKindSection(r.Total(kind), r.Dropped(kind), r.Interval(kind).Summarize()) : null;

    private void Begin(long roundId)
    {
        RoundId = roundId;
        Capturing = true;
        _tickAtLastPump = 0;
        _currentTick = 0;
        TapPresses = 0;
        RouterSubmitted = 0;
        RouterIgnoredOutsideArena = 0;
        Recorder?.Reset(roundId);
        Shots.Reset();
        Frames.Reset();
        Pumps.Reset();
        RenderCpuUs.Clear();
        RenderGpuUs.Clear();
        _roundEnvironment = _environment();
        _startMemory = _memory();
    }
}
```

`shared/ClientCore/Instrumentation/DiagnosticsReport.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrecisionArena.ClientCore;

/// <summary>Where and how the round ran. Gathered by the Godot side at round start; <c>StartupMs</c> is per launch.</summary>
public sealed record DiagnosticsEnvironment(
    string BuildKind,
    string GodotVersion,
    string Runtime,
    string Os,
    string Cpu,
    string Adapter,
    string AdapterVendor,
    string RenderingDriver,
    string Vsync,
    int MaxFps,
    double RefreshHz,
    string WindowMode,
    string WindowSize,
    double ScreenScale,
    string Diagnostics,
    string InputAccumulation,
    long? StartupMs);

public sealed record MemorySnapshot(int Gen0Collections, int Gen1Collections, int Gen2Collections, long AllocatedBytesThisThread, long ManagedHeapBytes, long WorkingSetBytes, long EngineStaticBytes)
{
    /// <summary>The managed values; the engine value comes from the caller (Godot's <c>OS.GetStaticMemoryUsage()</c>).</summary>
    public static MemorySnapshot Capture(long engineStaticBytes) => new(
        GC.CollectionCount(0),
        GC.CollectionCount(1),
        GC.CollectionCount(2),
        GC.GetAllocatedBytesForCurrentThread(),
        GC.GetTotalMemory(false),
        Environment.WorkingSet,
        engineStaticBytes);
}

public sealed record FrameSection(HistogramSummary IntervalUs, HistogramSummary ProcessUs, long StallsOver50Ms, long StallsOver250Ms);

public sealed record PumpSection(HistogramSummary DurationUs, IReadOnlyList<long> TicksPerPump, int MaxTicks);

public sealed record ShotSection(
    int Submitted,
    int Resolved,
    int Unresolved,
    int AwaitingPostDraw,
    int PendingOverflow,
    int Rejected,
    HistogramSummary CallbackToDecisionUs,
    HistogramSummary DecisionToPostDrawUs,
    HistogramSummary CallbackToPostDrawUs,
    HistogramSummary PresentedLagTicks);

public sealed record InputKindSection(long Total, long Dropped, HistogramSummary IntervalUs);

/// <summary>Tap counts and per-kind sections are null below the samples level.</summary>
public sealed record InputSection(
    long? TapPresses,
    long RouterSubmitted,
    long RouterIgnoredOutsideArena,
    bool? Consistent,
    int Stored,
    InputKindSection? Motion,
    InputKindSection? Press,
    InputKindSection? Release);

public sealed record MemorySection(MemorySnapshot Start, MemorySnapshot End);

public sealed record RenderSection(HistogramSummary CpuUs, HistogramSummary GpuUs);

/// <summary>Schema v1. Holds nothing that is not already in history or the replay, apart from the input samples.</summary>
public sealed record DiagnosticsReport(
    int SchemaVersion,
    long RoundId,
    string RulesetId,
    string RulesHash,
    string Terminal,
    string? AbortReason,
    string RecordedAtUtc,
    DiagnosticsEnvironment Environment,
    FrameSection Frames,
    PumpSection Pumps,
    ShotSection Shots,
    InputSection Input,
    MemorySection Memory,
    RenderSection? Render,
    IReadOnlyList<double[]>? Samples);

/// <summary>Strict JSON for diagnostics reports, read back as untrusted input (size limit first).</summary>
public static class DiagnosticsSerializer
{
    public const int SchemaVersion = 1;
    public const int MaxBytes = 8 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8,
        AllowDuplicateProperties = false,
    };

    public static byte[] Serialize(DiagnosticsReport report) => JsonSerializer.SerializeToUtf8Bytes(report, Options);

    /// <summary>Throws <see cref="InvalidDataException"/> for anything that is not a v1 report within the size limit.</summary>
    public static DiagnosticsReport Parse(byte[] utf8)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        if (utf8.Length > MaxBytes)
        {
            throw new InvalidDataException("the report is larger than 8 MiB");
        }

        DiagnosticsReport? report;
        try
        {
            report = JsonSerializer.Deserialize<DiagnosticsReport>(utf8, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }

        return report is null ? throw new InvalidDataException("the report is null")
            : report.SchemaVersion != SchemaVersion ? throw new InvalidDataException($"schemaVersion {report.SchemaVersion} is not supported")
            : report;
    }
}

/// <summary>diagnostics/&lt;utc&gt;-&lt;roundId&gt;.json, newest 20 kept. Failures are reported, never fatal.</summary>
public sealed class DiagnosticsArchive
{
    public const string DirectoryName = "diagnostics";
    public const int MaxFiles = 20;

    private readonly IFileStore _files;
    private readonly string _directory;

    public DiagnosticsArchive(IFileStore files, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        _files = files;
        _directory = Path.Combine(dataDirectory, DirectoryName);
    }

    public string Directory => _directory;

    public SaveResult Save(DiagnosticsReport report, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(report);
        string path = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"{at.UtcDateTime:yyyyMMddTHHmmssfffZ}-{report.RoundId}.json"));
        string temp = path + ".tmp";
        try
        {
            byte[] bytes = DiagnosticsSerializer.Serialize(report);
            if (bytes.Length > DiagnosticsSerializer.MaxBytes)
            {
                return SaveResult.Failed("the diagnostics report is larger than 8 MiB");
            }

            _files.CreateDirectory(_directory);
            _files.WriteFlushed(temp, bytes);
            _files.Move(temp, path, overwrite: true);
            IReadOnlyList<string> saved = _files.List(_directory, "*.json");
            for (int i = 0; i < saved.Count - MaxFiles; i++)
            {
                _files.Delete(saved[i]);
            }

            return SaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (_files.Exists(temp))
                {
                    _files.Delete(temp);
                }
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // The temp name is unique per round, so a leftover never blocks a later save.
            }

            return SaveResult.Failed(ex.Message);
        }
    }
}
```

- [ ] **Step 4: Run** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → ClientCore `Passed: 231` at 97.39%, `exit=0`.
- [ ] **Step 5: Commit** — `feat: add round diagnostics and the report archive`

### Task 4: Client wiring — protection, diagnostics probes and accumulation

**Files:** Create `client/instrumentation/InputEvidenceTap.cs`, `client/instrumentation/FrameProbe.cs`, `client/instrumentation/DiagnosticsProbe.cs` (and their `*.cs.uid` sidecars) · Replace `client/session/SessionController.cs`, `client/input/InputRouter.cs`, `client/features/practice/PracticeScreen.cs`, `client/app/AppServices.cs`, `client/app/Main.cs`

Behaviour, per the spec's Protection seam and Instrumentation rules:
- **Protection calls:** `Initialize` runs once in `AppServices`. `BeginRound` runs on a round's first `running` snapshot, inside the pump. `EndRound` runs in the deferred record call.
- **Diagnostics reports** are written in that same deferred call.
- **With diagnostics off:** no probe or tap node exists, and `SessionController` takes its old path.
- **Accumulation:** `OffDuringRounds` saves and clears `Input.UseAccumulatedInput` on the first running snapshot. It restores the setting on the terminal snapshot and in `_ExitTree`.

- [ ] **Step 1: Add the probes.**
`client/instrumentation/InputEvidenceTap.cs`:
```csharp
using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>
/// Diagnostics at the samples level only. Sees every mouse event in <c>_Input</c>, before GUI and <c>_UnhandledInput</c>:
/// reads the clock first, records motion, press and release while the round runs, and counts shoot presses for the
/// input consistency check. Never marks events handled, never allocates, never does I/O.
/// </summary>
public partial class InputEvidenceTap : Node
{
    private RoundDiagnostics _diagnostics = null!;
    private ISessionClock _clock = null!;
    private ArenaView _arena = null!;
    private Func<SessionSnapshot?> _presented = null!;

    public void Init(RoundDiagnostics diagnostics, ISessionClock clock, ArenaView arena, Func<SessionSnapshot?> presented)
    {
        _diagnostics = diagnostics;
        _clock = clock;
        _arena = arena;
        _presented = presented;
    }

    public override void _Input(InputEvent @event)
    {
        long now = _clock.NowMicroseconds;
        if (@event is not InputEventMouse mouse || !_diagnostics.Capturing || _presented() is not { State: SessionStates.Running })
        {
            return;
        }

        InputSampleKind kind;
        if (mouse is InputEventMouseMotion)
        {
            kind = InputSampleKind.Motion;
        }
        else if (mouse is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            kind = button.Pressed ? InputSampleKind.Press : InputSampleKind.Release;
            if (button.Pressed && button.IsActionPressed(InputActions.Shoot, false, true))
            {
                _diagnostics.OnTapPress();
            }
        }
        else
        {
            return;
        }

        // The same transform MakeInputLocal applies, without allocating an event copy.
        Vector2 local = _arena.GetGlobalTransformWithCanvas().AffineInverse() * mouse.Position;
        _diagnostics.Sink.Record(new InputSample(kind, now, local.X, local.Y));
    }
}
```

`client/instrumentation/FrameProbe.cs`:
```csharp
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>
/// Diagnostics at the timing level and above: per frame, the interval (session clock) and Godot's process time, plus the
/// renderer's measured CPU/GPU time where it reports one. <c>RenderingServer.FramePostDraw</c> closes decided shots: it marks
/// render submission, not presentation.
/// </summary>
public partial class FrameProbe : Node
{
    private RoundDiagnostics _diagnostics = null!;
    private ISessionClock _clock = null!;
    private Rid _viewport;

    public void Init(RoundDiagnostics diagnostics, ISessionClock clock)
    {
        _diagnostics = diagnostics;
        _clock = clock;
    }

    public override void _Ready()
    {
        // Before the session controller (-10), so the interval is taken at the start of the frame's processing.
        ProcessPriority = -20;
        _viewport = GetViewport().GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(_viewport, true);
        RenderingServer.FramePostDraw += OnFramePostDraw;
    }

    public override void _ExitTree()
    {
        RenderingServer.FramePostDraw -= OnFramePostDraw;
        RenderingServer.ViewportSetMeasureRenderTime(_viewport, false);
    }

    public override void _Process(double delta)
    {
        long now = _clock.NowMicroseconds;
        _diagnostics.OnFrame(now, (long)(Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1_000_000));
        _diagnostics.OnRenderTimes(
            (long)(RenderingServer.ViewportGetMeasuredRenderTimeCpu(_viewport) * 1_000),
            (long)(RenderingServer.ViewportGetMeasuredRenderTimeGpu(_viewport) * 1_000));
    }

    private void OnFramePostDraw() => _diagnostics.Shots.OnPostDraw(_clock.NowMicroseconds);
}
```

`client/instrumentation/DiagnosticsProbe.cs`:
```csharp
using System.Globalization;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Engine and display facts for diagnostics reports, read at round start (never in the input path).</summary>
public static class DiagnosticsProbe
{
    public static DiagnosticsEnvironment Environment(LaunchOptions options, long? startupMs)
    {
        Vector2I size = DisplayServer.WindowGetSize();
        return new DiagnosticsEnvironment(
            OS.HasFeature("editor") ? "editor" : OS.IsDebugBuild() ? "debug" : "release",
            Engine.GetVersionInfo()["string"].AsString(),
            System.Environment.Version.ToString(),
            $"{OS.GetName()} {OS.GetVersion()}",
            OS.GetProcessorName(),
            RenderingServer.GetVideoAdapterName(),
            RenderingServer.GetVideoAdapterVendor(),
            RenderingServer.GetCurrentRenderingDriverName(),
            DisplayServer.WindowGetVsyncMode().ToString(),
            Engine.MaxFps,
            DisplayServer.ScreenGetRefreshRate(),
            DisplayServer.WindowGetMode().ToString(),
            string.Create(CultureInfo.InvariantCulture, $"{size.X}x{size.Y}"),
            DisplayServer.ScreenGetScale(),
            options.Diagnostics.ToString().ToLowerInvariant(),
            options.Accumulation == InputAccumulation.OffDuringRounds ? "off-during-rounds" : "default",
            startupMs);
    }

    public static MemorySnapshot Memory() => MemorySnapshot.Capture((long)OS.GetStaticMemoryUsage());
}
```

- [ ] **Step 2: Time the pump.**
`client/session/SessionController.cs`:
```csharp
using System.Diagnostics;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Pumps one session per frame, before other _Process work, and disposes it when the screen leaves the tree. With diagnostics on, times each pump.</summary>
public partial class SessionController : Node
{
    private RoundDiagnostics? _diagnostics;

    public ISessionClient Session { get; private set; } = null!;

    public void Init(ISessionClient session, RoundDiagnostics? diagnostics = null)
    {
        Session = session;
        _diagnostics = diagnostics;
    }

    public override void _Ready() => ProcessPriority = -10;

    public override void _Process(double delta)
    {
        if (_diagnostics is null)
        {
            Session.Pump();
            return;
        }

        long start = Stopwatch.GetTimestamp();
        Session.Pump();
        _diagnostics.OnPumped((long)Stopwatch.GetElapsedTime(start).TotalMicroseconds);
    }

    public override void _ExitTree() => Session.Dispose();
}
```

- [ ] **Step 3: Report routing.**
`client/input/InputRouter.cs`:
```csharp
using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>Turns left-button presses during Running into shot requests. Reads the session clock first; does no I/O.</summary>
public partial class InputRouter : Node
{
    private readonly ShotRequestFactory _factory = new();
    private ISessionClient _session = null!;
    private ISessionClock _clock = null!;
    private ArenaView _arena = null!;
    private Func<SessionSnapshot?> _presented = null!;
    private RoundDiagnostics? _diagnostics;

    public int Submitted { get; private set; }

    public int IgnoredOutsideArena { get; private set; }

    public ShotRequest? LastRequest { get; private set; }

    public void Init(ISessionClient session, ISessionClock clock, ArenaView arena, Func<SessionSnapshot?> presented, RoundDiagnostics? diagnostics = null)
    {
        _session = session;
        _clock = clock;
        _arena = arena;
        _presented = presented;
        _diagnostics = diagnostics;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } button)
        {
            return;
        }

        long timestamp = _clock.NowMicroseconds;
        if (!button.IsActionPressed(InputActions.Shoot, false, true))
        {
            return;
        }

        SessionSnapshot? presented = _presented();
        if (presented is null || presented.State != SessionStates.Running)
        {
            return;
        }

        GetViewport().SetInputAsHandled();
        if (_factory.RoundId != presented.RoundId)
        {
            _factory.Reset(presented.RoundId);
        }

        if (!CoordinateMapper.TryMap(_arena, button, out int x, out int y))
        {
            IgnoredOutsideArena++;
            _diagnostics?.OnRouted(insideArena: false);
            return;
        }

        ShotRequest request = _factory.Next(timestamp, x, y, presented.SnapshotId);
        LastRequest = request;
        Submitted++;
        _arena.Feedback.Flash(request.Sequence, x, y);
        _session.SubmitShot(request);
        if (_diagnostics is { } diagnostics)
        {
            diagnostics.OnRouted(insideArena: true);
            diagnostics.Shots.OnSubmitted(request.Sequence, timestamp, presented.Tick);
        }
    }
}
```

- [ ] **Step 4: Wire the screen.**
`client/features/practice/PracticeScreen.cs`:
```csharp
using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>One practice screen: owns the session controller, input router and views. Presents DTOs only.</summary>
public partial class PracticeScreen : Node
{
    private SceneRouter _router = null!;
    private AppServices _services = null!;
    private SessionStartRequest _request = null!;
    private PublicRulesetDto _rules = null!;
    private ArenaView _arena = null!;
    private FeedbackAudio _audio = null!;
    private bool _suppressRouting;
    private bool _routed;
    private SessionResultDto? _suppressedResult;
    private int? _lastCountdown;
    private RoundDiagnostics? _diagnostics;
    private bool? _savedAccumulation;

    public ISessionClient Session { get; private set; } = null!;

    public InputRouter Router { get; private set; } = null!;

    public Hud Hud { get; private set; } = null!;

    public SessionSnapshot? LastSnapshot { get; private set; }

    public ShotOutcomeDto? LastOutcome { get; private set; }

    public int ResolvedShots { get; private set; }

    public long RoundId => LastSnapshot?.RoundId ?? LocalPracticeSession.NoRound;

    public bool IsRoundActive => LastSnapshot is null || LastSnapshot.State is SessionStates.Countdown or SessionStates.Running;

    public void Init(SceneRouter router, AppServices services, SessionStartRequest request)
    {
        _router = router;
        _services = services;
        _request = request;
    }

    public override void _Ready()
    {
        _rules = RulesetCatalog.Describe(_request) ?? throw new InvalidOperationException("The practice request is invalid.");
        _arena = new ArenaView();
        AddChild(_arena);
        var hudLayer = new CanvasLayer { Layer = 1 };
        AddChild(hudLayer);
        Hud = new Hud();
        hudLayer.AddChild(Hud);
        _audio = new FeedbackAudio();
        AddChild(_audio);

        Session = _services.CreateSession();
        Session.StateChanged += OnStateChanged;
        Session.ShotResolved += OnShotResolved;
        Session.Completed += OnCompleted;
        Session.Failed += OnFailed;
        _diagnostics = _services.Diagnostics;
        var controller = new SessionController();
        controller.Init(Session, _diagnostics);
        AddChild(controller);
        Router = new InputRouter();
        Router.Init(Session, _services.Clock, _arena, () => LastSnapshot, _diagnostics);
        AddChild(Router);
        if (_diagnostics is not null)
        {
            var frames = new FrameProbe();
            frames.Init(_diagnostics, _services.Clock);
            AddChild(frames);
            if (_diagnostics.Level == DiagnosticsLevel.Samples)
            {
                var tap = new InputEvidenceTap();
                tap.Init(_diagnostics, _services.Clock, _arena, () => LastSnapshot);
                AddChild(tap);
            }
        }

        GetTree().Root.SizeChanged += OnSizeChanged;
        Session.Start(_request);
    }

    public override void _ExitTree()
    {
        GetTree().Root.SizeChanged -= OnSizeChanged;
        RestoreAccumulation();
    }

    /// <summary>Called by Main on application or window focus loss.</summary>
    public void OnFocusLost() => Interrupt(StopReason.FocusLoss);

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event.IsActionPressed(InputActions.Restart))
        {
            GetViewport().SetInputAsHandled();
            Restart();
        }
        else if (@event.IsActionPressed(InputActions.Menu))
        {
            GetViewport().SetInputAsHandled();
            if (StopQuietly(StopReason.Menu) is { } completed)
            {
                ShowResults(completed);
            }
            else
            {
                ShowMenu();
            }
        }
    }

    private void Restart()
    {
        if (StopQuietly(StopReason.Restart) is { } completed)
        {
            ShowResults(completed);
            return;
        }

        Session.Start(_request);
    }

    private void OnSizeChanged() => Interrupt(StopReason.DisplayChange);

    /// <summary>Focus loss or a display change: a running round goes to results; a countdown has no result, so return to the menu.</summary>
    private void Interrupt(StopReason reason)
    {
        if (!IsRoundActive)
        {
            return;
        }

        Session.Stop(reason);
        if (!_routed)
        {
            string why = reason == StopReason.FocusLoss ? DisplayFormat.AbortReason("focusLoss") : DisplayFormat.AbortReason(null, SessionErrorCodes.DisplayChanged);
            ShowMenu("Round cancelled: " + why + ".");
        }
    }

    /// <summary>
    /// Stops without routing to results: the caller decides where to go next. Returns the result when the stop's
    /// final running step reached the deadline, so a round that completed anyway is shown rather than discarded.
    /// </summary>
    private SessionResultDto? StopQuietly(StopReason reason)
    {
        _suppressRouting = true;
        _suppressedResult = null;
        try
        {
            Session.Stop(reason);
        }
        finally
        {
            _suppressRouting = false;
        }

        return _suppressedResult is { Terminal: SessionStates.Completed } completed ? completed : null;
    }

    private void ShowResults(SessionResultDto result)
    {
        // The router attaches the saved record when it builds the screen, after the deferred record has run.
        _router.ShowResults(new ResultsModel(result, _request, _rules, null));
        _routed = true;
    }

    private void ShowMenu(string? message = null)
    {
        _router.ShowMenu(message);
        _routed = true;
    }

    /// <summary>Runs after the frame's events: a failure that ended the round without a result would otherwise leave a dead screen.</summary>
    private void LeaveIfStranded(SessionError error)
    {
        // A null snapshot here means the start itself failed, so no round is coming.
        if (!IsInstanceValid(this) || !IsInsideTree() || _routed || LastSnapshot is { State: SessionStates.Countdown or SessionStates.Running })
        {
            return;
        }

        ShowMenu($"Round stopped ({error.Code}): {error.Message}");
    }

    private void OnStateChanged(SessionSnapshot snapshot)
    {
        if (snapshot.RoundId != RoundId)
        {
            _arena.Feedback.Clear();
            ResolvedShots = 0;
        }

        LastSnapshot = snapshot;
        if (snapshot.State == SessionStates.Running)
        {
            SuspendAccumulation();
        }
        else if (snapshot.State is SessionStates.Completed or SessionStates.Aborted)
        {
            RestoreAccumulation();
        }

        _arena.Target.Apply(snapshot.Targets.Count > 0 ? snapshot.Targets[0] : null);
        Hud.Apply(snapshot, _rules);

        int? countdown = HudStats.From(snapshot, _rules).CountdownSeconds;
        if (countdown != _lastCountdown)
        {
            if (countdown is not null)
            {
                _audio.Tick();
            }
            else if (snapshot.State == SessionStates.Running)
            {
                _audio.Go();
            }

            _lastCountdown = countdown;
        }
    }

    private void OnShotResolved(ShotOutcomeDto outcome)
    {
        if (outcome.RoundId != RoundId)
        {
            return;
        }

        ResolvedShots++;
        LastOutcome = outcome;
        _diagnostics?.Shots.OnResolved(outcome, _services.Clock.NowMicroseconds);
        _arena.Feedback.Resolve(outcome.Sequence, outcome.Status);
        if (outcome.Status == ShotStatuses.Hit)
        {
            _audio.Hit();
        }
        else if (outcome.Status == ShotStatuses.Miss)
        {
            _audio.Miss();
        }
    }

    private void OnCompleted(SessionResultDto result)
    {
        if (result.RoundId != RoundId)
        {
            return;
        }

        if (_suppressRouting)
        {
            _suppressedResult = result;
            return;
        }

        ShowResults(result);
    }

    /// <summary><c>--input-accumulation=off-during-rounds</c>: Godot merges no mouse motion while a round runs.</summary>
    private void SuspendAccumulation()
    {
        if (_services.Options.Accumulation != InputAccumulation.OffDuringRounds || _savedAccumulation is not null)
        {
            return;
        }

        _savedAccumulation = Input.UseAccumulatedInput;
        Input.UseAccumulatedInput = false;
    }

    private void RestoreAccumulation()
    {
        if (_savedAccumulation is { } saved)
        {
            Input.UseAccumulatedInput = saved;
            _savedAccumulation = null;
        }
    }

    private void OnFailed(SessionError error)
    {
        if (error.Code == SessionErrorCodes.InternalError)
        {
            GD.PushError($"Session error: {error.Code}: {error.Message}");
        }
        else
        {
            GD.PushWarning($"Session error: {error.Code}: {error.Message}");
        }

        Callable.From(() => LeaveIfStranded(error)).CallDeferred();
    }
}
```

- [ ] **Step 5: Own the guard and diagnostics.**
`client/app/AppServices.cs`:
```csharp
using System;
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Long-lived services owned by <see cref="Main"/>. Screens get sessions from here and never see the concrete session type, the stores or replays.</summary>
public sealed class AppServices
{
    private readonly ISessionEntropy _entropy;
    private readonly SettingsStore _settings;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly DiagnosticsArchive _diagnosticsArchive;

    public AppServices(ISessionClock clock, ISessionEntropy entropy, string dataDirectory, LaunchOptions options, IProtectionSession protection, Func<DateTimeOffset>? utcNow = null)
    {
        Clock = clock;
        _entropy = entropy;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        DataDirectory = dataDirectory;
        Options = options;
        var files = new PhysicalFileStore();
        _settings = new SettingsStore(dataDirectory);
        (Settings, string? settingsMessage) = _settings.Load();
        HistoryStore = new HistoryStore(files, dataDirectory, _utcNow);
        HistoryLoadResult loaded = HistoryStore.Load();
        Recorder = new PracticeRecorder(loaded.History, HistoryStore, new ReplayArchive(files, dataDirectory));
        StartupMessage = settingsMessage is null ? loaded.Message : loaded.Message is null ? settingsMessage : settingsMessage + " " + loaded.Message;
        Protection = new ProtectionGuard(protection, GD.PushWarning);
        Protection.Initialize();
        _diagnosticsArchive = new DiagnosticsArchive(files, dataDirectory);
        Diagnostics = options.Diagnostics == DiagnosticsLevel.Off
            ? null
            : new RoundDiagnostics(options.Diagnostics, () => DiagnosticsProbe.Environment(Options, StartupMs), DiagnosticsProbe.Memory);
    }

    public ISessionClock Clock { get; }

    public string DataDirectory { get; }

    public LaunchOptions Options { get; }

    public HistoryStore HistoryStore { get; }

    public PracticeRecorder Recorder { get; }

    public PracticeSettings Settings { get; private set; }

    public string? StartupMessage { get; }

    /// <summary>Practice never depends on it; a failure only changes its status.</summary>
    public ProtectionGuard Protection { get; }

    /// <summary>Null unless the game was launched with <c>-- --diagnostics</c>.</summary>
    public RoundDiagnostics? Diagnostics { get; }

    /// <summary>Process start to the first menu frame, set once by Main when diagnostics are on.</summary>
    public long? StartupMs { get; set; }

    /// <summary>The last round that reached Running and ended, for diagnostics and the smoke harness.</summary>
    public CompletedRound? LastRound { get; private set; }

    public RecordOutcome? LastRecord { get; private set; }

    public SaveResult? LastDiagnosticsSave { get; private set; }

    public int RoundsEnded { get; private set; }

    public static void Apply(PracticeSettings settings)
    {
        ApplyVolume(settings);
        ApplyFullscreen(settings);
    }

    public static void ApplyVolume(PracticeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AudioServer.SetBusMute(0, settings.MasterVolumePercent == 0);
        AudioServer.SetBusVolumeDb(0, Mathf.LinearToDb(Math.Max(settings.MasterVolumePercent, 1) / 100f));
    }

    /// <summary>Switches only when fullscreen-ness differs, so a maximized or minimized window is left as it is.</summary>
    public static void ApplyFullscreen(PracticeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool fullscreen = DisplayServer.WindowGetMode() is DisplayServer.WindowMode.Fullscreen or DisplayServer.WindowMode.ExclusiveFullscreen;
        if (fullscreen != settings.Fullscreen)
        {
            DisplayServer.WindowSetMode(settings.Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
        }
    }

    /// <summary>Creates a session and subscribes first, so the deferred record is queued before any screen's deferred switch.</summary>
    public ISessionClient CreateSession()
    {
        var session = new LocalPracticeSession(Clock, _entropy);
        long running = LocalPracticeSession.NoRound;
        session.StateChanged += snapshot =>
        {
            Diagnostics?.OnSnapshot(snapshot);
            if (snapshot.State == SessionStates.Running && snapshot.RoundId != running)
            {
                running = snapshot.RoundId;
                Protection.BeginRound(snapshot.RoundId);
            }
        };
        session.Completed += _ => OnRoundEnded(session);
        return session;
    }

    public RecordOutcome? RecordFor(long roundId) => LastRecord?.Summary.RoundId == roundId ? LastRecord : null;

    /// <summary>Applies and saves settings; null on success, otherwise a message.</summary>
    public string? UpdateSettings(PracticeSettings settings)
    {
        Settings = settings;
        Apply(settings);
        return _settings.Save(settings);
    }

    private void OnRoundEnded(LocalPracticeSession session)
    {
        if (session.LastRound is not { } round)
        {
            return;
        }

        RoundsEnded++;
        LastRound = round;
        if (!round.SelfCheck.Passed)
        {
            GD.PushError($"Replay self-check failed for round {round.Result.RoundId}: {string.Join("; ", round.SelfCheck.Mismatches.Take(5))}");
        }

        // A round can end inside an input callback (R, Escape, focus loss), so the disk writes and the protection
        // EndRound run at the end of the frame instead. This call is queued before any screen's deferred switch.
        DateTimeOffset at = _utcNow();
        bool saveReplay = Settings.SaveReplays;
        Callable.From(() => Record(round, at, saveReplay)).CallDeferred();
    }

    private void Record(CompletedRound round, DateTimeOffset at, bool saveReplay)
    {
        LastRecord = Recorder.Record(round, at, saveReplay);
        if (LastRecord.Message is { } message)
        {
            GD.PushWarning(message);
        }

        Protection.EndRound(round.Result.RoundId);
        if (Diagnostics is { } diagnostics && diagnostics.RoundId == round.Result.RoundId)
        {
            LastDiagnosticsSave = _diagnosticsArchive.Save(diagnostics.Build(round, at), at);
            if (LastDiagnosticsSave.Error is { } error)
            {
                GD.PushWarning("Diagnostics not saved: " + error);
            }
        }
    }
}
```

- [ ] **Step 6: Parse the launch options.** `--m0-smoke` handling is unchanged.
`client/app/Main.cs`:
```csharp
using System;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Simulation;

namespace PrecisionArena.Client;

/// <summary>Composition root. Keeps the M0/M2 probe (<c>--m0-smoke</c>), then builds services and shows the menu.</summary>
public partial class Main : Node
{
    /// <summary>Pinned hash of <see cref="Ruleset.StaticClickV1"/>; see RulesetHashTests.</summary>
    public const string PinnedStaticHash = "ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c";

    private bool _startupPending;

    [Signal]
    public delegate void ProbeCompletedEventHandler(string hash);

    [Export]
    public string ExpectedHash { get; set; } = PinnedStaticHash;

    /// <summary>Set by the smoke harness before the node enters the tree.</summary>
    public ISessionClock? ClockOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree.</summary>
    public ISessionEntropy? EntropyOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree; otherwise the globalized <c>user://</c>.</summary>
    public string? DataDirectoryOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree; otherwise parsed from the user arguments.</summary>
    public LaunchOptions? LaunchOptionsOverride { get; set; }

    /// <summary>Set by the smoke harness before the node enters the tree; otherwise <see cref="UnprotectedSession"/>.</summary>
    public IProtectionSession? ProtectionOverride { get; set; }

    public AppServices Services { get; private set; } = null!;

    public SceneRouter Router { get; private set; } = null!;

    public override void _Ready()
    {
        var hash = RulesetHash.Compute(Ruleset.StaticClickV1);
        var ok = hash == ExpectedHash;
        ProbeCompleted += h => GD.Print($"M2 signal received: hash={h}");
        EmitSignal(SignalName.ProbeCompleted, hash);
        GD.Print($"M2 {(ok ? "OK" : "FAIL")}: ruleset hash={hash}, runtime={System.Environment.Version}, os={OS.GetName()}");

        // --m0-smoke exits with an explicit code so scripts can gate on it.
        if (Array.IndexOf(OS.GetCmdlineUserArgs(), LaunchOptions.M0SmokeArgument) >= 0)
        {
            GetTree().Quit(ok ? 0 : 1);
            return;
        }

        LaunchOptions options = LaunchOptionsOverride ?? LaunchOptions.Parse(OS.GetCmdlineUserArgs());
        foreach (string warning in options.Warnings)
        {
            GD.PushWarning("Launch argument ignored: " + warning);
        }

        InputActions.EnsureRegistered();
        Services = new AppServices(
            ClockOverride ?? new MonotonicSessionClock(),
            EntropyOverride ?? new CryptoSessionEntropy(),
            DataDirectoryOverride ?? UserPaths.DataDirectory(),
            options,
            ProtectionOverride ?? new UnprotectedSession());
        GD.Print(Services.Protection.Status.ToLogLine());
        _startupPending = options.Diagnostics != DiagnosticsLevel.Off;
        AppServices.Apply(Services.Settings);
        Router = new SceneRouter(GetNode<Node>("ScreenRoot"), Services);
        Router.ShowMenu(Services.StartupMessage);
    }

    /// <summary>With diagnostics on: startup time from process start to the first frame that shows the menu.</summary>
    public override void _Process(double delta)
    {
        if (!_startupPending || Router?.Current is not MainMenu)
        {
            return;
        }

        _startupPending = false;
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Services.StartupMs = (long)(DateTime.Now - process.StartTime).TotalMilliseconds;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut || what == NotificationWMWindowFocusOut)
        {
            (Router?.Current as PracticeScreen)?.OnFocusLost();
        }
        else if (what == NotificationPredelete)
        {
            Services?.Protection.Dispose();
        }
    }

    /// <summary>F11 toggles fullscreen between rounds and is ignored during a countdown or round.</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (Services is null || !@event.IsActionPressed(InputActions.ToggleFullscreen))
        {
            return;
        }

        GetViewport().SetInputAsHandled();
        if (Router.Current is PracticeScreen { IsRoundActive: true })
        {
            return;
        }

        if (Services.UpdateSettings(Services.Settings with { Fullscreen = !Services.Settings.Fullscreen }) is { } error)
        {
            GD.PushWarning(error);
        }
    }
}
```

- [ ] **Step 7: Build and check.**
  - `dotnet build client/PrecisionArena.Client.sln` → `0 Warning(s)`.
  - `& $env:PRECISION_ARENA_GODOT --headless --path client --import` creates `*.cs.uid` beside each new script; commit them.
  - `& $env:PRECISION_ARENA_GODOT --headless --path client -- --m0-smoke; "exit=$LASTEXITCODE"` → `exit=0`.
  - `pwsh tools/smoke.ps1` → `SMOKE PASS` (S1–S10 with diagnostics off). The log shows `Protection: unprotected (none)` once per launch.
  - `pwsh tools/test.ps1` → `exit=0`; the new `client/instrumentation` scan passes.
- [ ] **Step 8: Commits**
  - `feat: add diagnostics probes and the input evidence tap` (`client/instrumentation/**`)
  - `feat: wire the protection seam and opt-in diagnostics into the client` (the five replaced files)

### Task 5: Smoke scenarios S11–S13

**Files:** Replace `client/diagnostics/SmokeTest.cs`

The scenarios:
- **S11:** relaunches `Main` at the samples level. It plays one hit, one HUD-band click and one miss, and checks the single report it writes: counts, consistency, six button samples, timing present.
- **S12:** uses a spy session. It checks `init`, then `begin`/`end` once each for a round that reached Running and none for a countdown abort; a spy that throws from `BeginRound` leaves the round completing.
- **S13:** checks that `off-during-rounds` turns accumulation off only while Running, and restores it after Escape and when the screen leaves the tree on a relaunch.

All three run after `Scenarios()`, so S9's headless early exit can't skip them.

- [ ] **Step 1: Replace the harness.**
`client/diagnostics/SmokeTest.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;

namespace PrecisionArena.Client;

/// <summary>
/// Development-only headless harness. Runs Main with a manual clock and injected input, one scripted step per frame
/// (an iterator yields once per frame), and exits 0 with "SMOKE PASS" or 1 with "SMOKE FAIL &lt;scenario&gt;: &lt;reason&gt;".
/// Its _Process runs before every other node, so clock changes and pushed input land before the session pumps.
/// </summary>
public partial class SmokeTest : Node
{
    private const int MaxFrames = 40_000;
    private const long FrameStepUs = 200_000;
    private readonly ManualSessionClock _clock = new();
    private readonly FixedSessionEntropy _entropy = new();
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "precision-arena-smoke-" + Guid.NewGuid().ToString("N"));
    private IEnumerator<bool>? _script;
    private Main _main = null!;
    private string _scenario = "setup";
    private int _frames;

    private SceneRouter Router => _main.Router;

    public override void _Ready()
    {
        ProcessPriority = -100;
        Launch();
        _script = Script().GetEnumerator();
    }

    public override void _ExitTree()
    {
        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }

    /// <summary>A fresh Main on the same clock, entropy and data directory, like relaunching the game.</summary>
    private void Launch(LaunchOptions? options = null, IProtectionSession? protection = null)
    {
        if (_main is not null)
        {
            RemoveChild(_main);
            _main.QueueFree();
        }

        _main = GD.Load<PackedScene>("res://app/main.tscn").Instantiate<Main>();
        _main.ClockOverride = _clock;
        _main.EntropyOverride = _entropy;
        _main.DataDirectoryOverride = _dataDirectory;
        _main.LaunchOptionsOverride = options ?? LaunchOptions.Default;
        _main.ProtectionOverride = protection;
        AddChild(_main);
    }

    public override void _Process(double delta)
    {
        if (_script is null)
        {
            return;
        }

        try
        {
            if (++_frames > MaxFrames)
            {
                throw new SmokeFailure("watchdog: frame limit reached");
            }

            if (!_script.MoveNext())
            {
                _script = null;
                GD.Print("SMOKE PASS");
                GetTree().Quit(0);
            }
        }
        catch (Exception ex)
        {
            _script = null;
            GD.PrintErr($"SMOKE FAIL {_scenario}: {(ex is SmokeFailure ? ex.Message : ex.ToString())}");
            GetTree().Quit(1);
        }
    }

    private IEnumerable<bool> Script()
    {
        foreach (bool step in Scenarios())
        {
            yield return step;
        }

        // S9 may end Scenarios() early on a headless build that ignores window size; these always run.
        foreach (bool step in DiagnosticsReport())
        {
            yield return step;
        }

        foreach (bool step in ProtectionLifecycle())
        {
            yield return step;
        }

        foreach (bool step in AccumulationRestore())
        {
            yield return step;
        }
    }

    /// <summary>S11: at the samples level one round writes exactly one report whose counts match what happened; with diagnostics off nothing is written.</summary>
    private IEnumerable<bool> DiagnosticsReport()
    {
        _scenario = "S11";
        string folder = Path.Combine(_dataDirectory, DiagnosticsArchive.DirectoryName);
        Check(!Directory.Exists(folder), "diagnostics were written while they were off");
        Launch(new LaunchOptions(DiagnosticsLevel.Samples, InputAccumulation.Default, false, Array.Empty<string>()));
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        VisibleTargetDto target = practice.LastSnapshot!.Targets.Single();
        Click(new Vector2(target.Cx / ArenaLayout.SubunitsPerUnit, target.Cy / ArenaLayout.SubunitsPerUnit));
        yield return true;
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot!.Targets.Count == 1, "the next target"))
        {
            yield return s;
        }

        VisibleTargetDto next = practice.LastSnapshot!.Targets.Single();
        Click(new Vector2(500, 40));
        Click(new Vector2(next.Cx > 245_760 ? 20 : 1_900, next.Cy > 145_920 ? 120 : 1_060));
        yield return true;
        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results"))
        {
            yield return s;
        }

        yield return true;
        string[] files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : Array.Empty<string>();
        Check(files.Length == 1, $"expected one diagnostics report, found {files.Length} ({_main.Services.LastDiagnosticsSave?.Error})");
        ClientCore.DiagnosticsReport report = DiagnosticsSerializer.Parse(File.ReadAllBytes(files[0]));
        SessionResultDto result = Screen<ResultsScreen>().Model.Result;
        Check(report.RoundId == result.RoundId && report.Terminal == SessionStates.Completed, $"report is for {report.RoundId}/{report.Terminal}");
        Check(report.Shots is { Submitted: 2, Resolved: 2, Unresolved: 0 }, $"shots {report.Shots.Submitted}/{report.Shots.Resolved}/{report.Shots.Unresolved}");
        Check(report.Shots.Submitted == result.Hits + result.Misses + result.Rejected, "shot counts differ from the result");
        Check(report.Input is { TapPresses: 3, RouterSubmitted: 2, RouterIgnoredOutsideArena: 1, Consistent: true }, $"input {report.Input.TapPresses}/{report.Input.RouterSubmitted}/{report.Input.RouterIgnoredOutsideArena}");
        Check(report.Samples is { Count: 6 } && report.Input.Press!.Total == 3 && report.Input.Release!.Total == 3, $"samples {report.Samples?.Count}");
        Check(report.Frames.IntervalUs.Count > 0 && report.Pumps.DurationUs.Count > 0, "no frame or pump timing");
        Check(report.Environment.Diagnostics == "samples", $"environment says {report.Environment.Diagnostics}");
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }
    }

    /// <summary>S12: Initialize once; BeginRound and EndRound once per round that reached Running; none for a countdown abort; a throwing session leaves practice working.</summary>
    private IEnumerable<bool> ProtectionLifecycle()
    {
        _scenario = "S12";
        var spy = new SpyProtection();
        Launch(protection: spy);
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        long round = Screen<PracticeScreen>().RoundId;
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        yield return true;
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        Check(string.Join(",", spy.Calls) == $"init,begin {round},end {round}", $"calls were {string.Join(",", spy.Calls)}");

        Launch(protection: new SpyProtection { ThrowOnBegin = true });
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results with a failed protection session"))
        {
            yield return s;
        }

        Check(Screen<ResultsScreen>().Model.Result.Terminal == SessionStates.Completed, "the round did not complete");
        Check(_main.Services.Protection.Status.State == ProtectionState.Failed, $"status is {_main.Services.Protection.Status}");
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }
    }

    /// <summary>S13: off-during-rounds turns accumulation off only while Running, and restores it at round end and when the screen leaves.</summary>
    private IEnumerable<bool> AccumulationRestore()
    {
        _scenario = "S13";
        bool original = Input.UseAccumulatedInput;
        Launch(new LaunchOptions(DiagnosticsLevel.Off, InputAccumulation.OffDuringRounds, false, Array.Empty<string>()));
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        Check(!Input.UseAccumulatedInput, "accumulation stayed on during the round");
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(Input.UseAccumulatedInput == original, "accumulation was not restored after the round");
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        Check(!Input.UseAccumulatedInput, "accumulation stayed on during the second round");
        Launch();
        yield return true;
        Check(Input.UseAccumulatedInput == original, "accumulation was not restored when the screen left the tree");
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }
    }

    private IEnumerable<bool> Scenarios()
    {
        // S1 + S3: static round from the menu; the Start click is not a shot; a centre click hits; results match the session.
        _scenario = "S1";
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        MainMenu menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running"))
        {
            yield return s;
        }

        _scenario = "S3";
        Check(practice.Router.Submitted == 0 && practice.ResolvedShots == 0, $"the Start click produced a shot ({practice.Router.Submitted})");

        _scenario = "S1";
        VisibleTargetDto target = practice.LastSnapshot!.Targets.Single();
        Click(new Vector2(target.Cx / ArenaLayout.SubunitsPerUnit, target.Cy / ArenaLayout.SubunitsPerUnit));
        yield return true;
        Check(practice.LastOutcome?.Status == ShotStatuses.Hit, $"centre click was {practice.LastOutcome?.Status ?? "unresolved"}");
        Check(practice.Hud.ScoreText == "Score 100", $"HUD shows '{practice.Hud.ScoreText}'");
        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "results"))
        {
            yield return s;
        }

        ResultsScreen results = Screen<ResultsScreen>();
        CompletedRound round = _main.Services.LastRound!;
        Check(results.Model.Result == round.Result, "results screen differs from the session result");
        Check(results.Model.Result.Terminal == SessionStates.Completed && results.Model.Result.Score == 100, "unexpected static result");
        Check(round.SelfCheck.Passed, "replay self-check failed");
        Check(results.Model.Record is { Saved: true, NewPersonalBest: true }, $"first round not saved as a best: {results.RecordText}");

        // S2: moving round completes.
        _scenario = "S2";
        Click(Ui.Centre(results.MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        menu = Screen<MainMenu>();
        Click(Ui.Centre(menu.MovingButton));
        Click(Ui.Centre(menu.StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        foreach (bool s in AdvanceUntil(() => Router.Current is ResultsScreen, "moving results"))
        {
            yield return s;
        }

        Check(_main.Services.LastRound!.Rules.Mode == Simulation.TargetMode.Moving, "second round was not moving");
        Check(Screen<ResultsScreen>().Model.Result.Terminal == SessionStates.Completed, "moving round did not complete");
        long previousRound = Screen<ResultsScreen>().Model.Result.RoundId;

        // S4: three restarts while running; distinct rounds, one result each, one target node, no orphans afterwards.
        _scenario = "S4";
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        double orphansBefore = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        int endedBefore = _main.Services.RoundsEnded;
        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        practice = Screen<PracticeScreen>();
        var roundIds = new HashSet<long>();
        for (int i = 0; i < 3; i++)
        {
            foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running before restart"))
            {
                yield return s;
            }

            roundIds.Add(practice.RoundId);
            Key(Godot.Key.R);
            yield return true;
        }

        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running after restarts"))
        {
            yield return s;
        }

        roundIds.Add(practice.RoundId);
        Check(roundIds.Count == 4, $"expected 4 distinct rounds, saw {roundIds.Count}");
        Check(_main.Services.RoundsEnded - endedBefore == 3, $"expected 3 restart results, saw {_main.Services.RoundsEnded - endedBefore}");
        int targetViews = CountDescendants<TargetView>(practice);
        Check(targetViews == 1, $"expected one target view, found {targetViews}");

        // S5: a stale callback from an earlier round is ignored by the screen.
        _scenario = "S5";
        int resolved = practice.ResolvedShots;
        practice.Session.SubmitShot(new ShotRequest { RoundId = previousRound, Sequence = 0, CallbackTimestampUs = _clock.NowMicroseconds, X = 1000, Y = 30_000, LastSnapshotId = 0 });
        yield return true;
        Check(practice.ResolvedShots == resolved, "a stale outcome reached the screen");

        _scenario = "S4";
        Key(Godot.Key.Escape);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        yield return true;
        yield return true;
        double orphansAfter = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        Check(orphansAfter <= orphansBefore, $"orphan nodes grew from {orphansBefore} to {orphansAfter}");

        // S6: Escape aborted the round with "menu", and the summary is on disk.
        _scenario = "S6";
        PracticeSummary last = _main.Services.Recorder.History.Entries[^1];
        Check(last is { Terminal: PracticeSummary.Aborted, AbortReason: "menu" }, $"last summary is {last.Terminal}/{last.AbortReason}");
        Check(File.Exists(_main.Services.HistoryStore.MainPath), "history file was not written");

        foreach (bool s in RestartAtTheDeadline())
        {
            yield return s;
        }

        // S7: focus loss aborts a running round to results, and cancels a countdown back to the menu.
        _scenario = "S7";
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        _main.Notification((int)NotificationApplicationFocusOut);
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        Check(Screen<ResultsScreen>().Model.Result.AbortReason == "focusLoss", "focus loss did not abort with focusLoss");
        Click(Ui.Centre(Screen<ResultsScreen>().MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        yield return true;
        _main.Notification((int)NotificationWMWindowFocusOut);
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(Screen<MainMenu>().Message?.Contains("focus lost", StringComparison.Ordinal) == true, $"countdown cancel message was '{Screen<MainMenu>().Message}'");

        // S8: a relaunch lists the saved history; a corrupted file is recovered from the backup with a message.
        _scenario = "S8";
        int saved = _main.Services.Recorder.History.Entries.Count;
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(_main.Services.StartupMessage is null, $"clean relaunch reported '{_main.Services.StartupMessage}'");
        Click(Ui.Centre(Screen<MainMenu>().HistoryButton));
        foreach (bool s in WaitFor<HistoryScreen>())
        {
            yield return s;
        }

        Check(Screen<HistoryScreen>().Entries.ItemCount == saved, $"history lists {Screen<HistoryScreen>().Entries.ItemCount} of {saved}");
        File.WriteAllText(_main.Services.HistoryStore.MainPath, "{ corrupted");
        Launch();
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Check(Screen<MainMenu>().Message?.Contains("restored", StringComparison.Ordinal) == true, $"recovery message was '{Screen<MainMenu>().Message}'");
        Check(_main.Services.Recorder.History.Entries.Count == saved - 1, $"backup held {_main.Services.Recorder.History.Entries.Count}, expected {saved - 1}");

        // S9: window-pixel clicks map to the same logical points at several window sizes; a resize during a round aborts it.
        _scenario = "S9";
        Window root = GetTree().Root;
        Vector2I original = root.Size;
        root.Size = new Vector2I(1280, 720);
        yield return true;
        if (root.Size != new Vector2I(1280, 720))
        {
            GD.Print("SMOKE NOTE S9: headless Godot ignores window size; the display matrix stays on the manual checklist.");
            yield break;
        }

        foreach (Vector2I size in new[] { new Vector2I(1280, 720), new Vector2I(1920, 1080), new Vector2I(2560, 1440), new Vector2I(3840, 2160), new Vector2I(2560, 1080) })
        {
            root.Size = size;
            yield return true;
            foreach (bool s in StartRound())
            {
                yield return s;
            }

            InputRouter input = Screen<PracticeScreen>().Router;
            float scale = Math.Min(size.X / 1920f, size.Y / 1080f);
            var offset = new Vector2((size.X - (1920 * scale)) / 2, (size.Y - (1080 * scale)) / 2);
            foreach (Vector2 logical in new[] { new Vector2(0.5f, 96.5f), new Vector2(1919.5f, 1079.5f), new Vector2(960.25f, 540.75f) })
            {
                int before = input.Submitted;
                ClickWindow(offset + (logical * scale));
                Check(input.Submitted == before + 1, $"{size}: click at logical {logical} was not submitted");
                ShotRequest request = input.LastRequest!;
                Check(Math.Abs(request.X - (logical.X * 256)) <= 1 && Math.Abs(request.Y - (logical.Y * 256)) <= 1, $"{size}: logical {logical} became ({request.X}, {request.Y})");
            }

            int ignored = input.IgnoredOutsideArena;
            ClickWindow(offset + (new Vector2(500, 40) * scale));
            Check(input.IgnoredOutsideArena == ignored + 1, $"{size}: a HUD-band click was not ignored");
            if (offset.X >= 2)
            {
                ClickWindow(new Vector2(offset.X / 2, size.Y / 2f));
                Check(input.IgnoredOutsideArena == ignored + 2, $"{size}: a letterbox click was not ignored");
            }

            Key(Godot.Key.Escape);
            foreach (bool s in WaitFor<MainMenu>())
            {
                yield return s;
            }
        }

        foreach (bool s in StartRound())
        {
            yield return s;
        }

        root.Size = new Vector2I(1600, 900);
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        ResultsScreen resized = Screen<ResultsScreen>();
        Check(resized.Model.Result.AbortReason == "failure" && resized.Model.Record?.Summary.AbortDetail == SessionErrorCodes.DisplayChanged, "a resize did not abort with displayChanged");
        root.Size = original;
    }

    /// <summary>S10: R pressed after the deadline but before the pump that would finish the round shows the completed, recorded result instead of discarding it.</summary>
    private IEnumerable<bool> RestartAtTheDeadline()
    {
        _scenario = "S10";
        int endedBefore = _main.Services.RoundsEnded;
        foreach (bool s in StartRound())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot is { State: SessionStates.Running, Tick: >= 7_170 } || Router.Current is not PracticeScreen, "the last 30 ticks"))
        {
            yield return s;
        }

        Check(practice.LastSnapshot!.State == SessionStates.Running, $"round left Running early ({practice.LastSnapshot.State})");
        _clock.Advance(((7_200L - practice.LastSnapshot.Tick) * 1_000_000 / 120) + 10_000);
        Key(Godot.Key.R);
        foreach (bool s in WaitFor<ResultsScreen>())
        {
            yield return s;
        }

        ResultsScreen results = Screen<ResultsScreen>();
        Check(results.Model.Result.Terminal == SessionStates.Completed, "the deadline round was not shown as completed");
        Check(results.Model.Record?.Summary.RoundId == results.Model.Result.RoundId, "the deadline round's record is missing from the results");
        Check(_main.Services.RoundsEnded - endedBefore == 1, $"expected one result, saw {_main.Services.RoundsEnded - endedBefore}");
        Click(Ui.Centre(results.MenuButton));
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }
    }

    /// <summary>From the menu: Start, then advance to Running.</summary>
    private IEnumerable<bool> StartRound()
    {
        foreach (bool s in WaitFor<MainMenu>())
        {
            yield return s;
        }

        Click(Ui.Centre(Screen<MainMenu>().StartButton));
        foreach (bool s in WaitFor<PracticeScreen>())
        {
            yield return s;
        }

        PracticeScreen practice = Screen<PracticeScreen>();
        foreach (bool s in AdvanceUntil(() => practice.LastSnapshot?.State == SessionStates.Running, "running"))
        {
            yield return s;
        }
    }

    /// <summary>A click in window pixels, transformed by the stretch like real OS input.</summary>
    private void ClickWindow(Vector2 windowPosition)
    {
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = windowPosition, GlobalPosition = windowPosition });
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = windowPosition, GlobalPosition = windowPosition });
    }

    private T Screen<T>()
        where T : Node =>
        Router.Current as T ?? throw new SmokeFailure($"expected {typeof(T).Name}, current is {Router.Current?.GetType().Name ?? "none"}");

    private IEnumerable<bool> WaitFor<T>()
        where T : Node
    {
        for (int i = 0; i < 10 && Router?.Current is not T; i++)
        {
            yield return true;
        }

        _ = Screen<T>();
    }

    private IEnumerable<bool> AdvanceUntil(Func<bool> condition, string what)
    {
        for (int i = 0; !condition(); i++)
        {
            if (i > 2_000)
            {
                throw new SmokeFailure($"timed out waiting for {what}");
            }

            _clock.Advance(FrameStepUs);
            yield return true;
        }
    }

    private void Click(Vector2 viewportPosition)
    {
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = viewportPosition, GlobalPosition = viewportPosition }, true);
        GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = viewportPosition, GlobalPosition = viewportPosition }, true);
    }

    private void Key(Key key)
    {
        GetViewport().PushInput(new InputEventKey { PhysicalKeycode = key, Pressed = true }, true);
        GetViewport().PushInput(new InputEventKey { PhysicalKeycode = key, Pressed = false }, true);
    }

    private static int CountDescendants<T>(Node node)
        where T : Node
    {
        int count = 0;
        foreach (Node child in node.GetChildren())
        {
            count += (child is T ? 1 : 0) + CountDescendants<T>(child);
        }

        return count;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new SmokeFailure(message);
        }
    }

    private sealed class SmokeFailure(string message) : Exception(message);

    /// <summary>Records the seam calls; can throw from BeginRound.</summary>
    private sealed class SpyProtection : IProtectionSession
    {
        public bool ThrowOnBegin { get; init; }

        public List<string> Calls { get; } = new();

        public ProtectionStatus Status { get; } = new(ProtectionState.Active, "spy", null);

        public void Initialize() => Calls.Add("init");

        public void BeginRound(long roundId)
        {
            Calls.Add($"begin {roundId}");
            if (ThrowOnBegin)
            {
                throw new InvalidOperationException("spy");
            }
        }

        public void EndRound(long roundId) => Calls.Add($"end {roundId}");

        public void Dispose() => Calls.Add("dispose");
    }
}
```

- [ ] **Step 2: Run** `pwsh tools/smoke.ps1; "exit=$LASTEXITCODE"` → `SMOKE PASS`, `exit=0`. The log has the expected:
  - `WARNING: Session error: displayChanged …` from S9
  - `WARNING: Protection failed (InvalidOperationException); practice continues unprotected.` from S12
  - `Protection: active (spy)` twice

  No `precision-arena-smoke-*` folder remains under `$env:TEMP`.
- [ ] **Step 3: Exports still pass.** `pwsh tools/export_windows.ps1 -Configuration Debug` and `-Configuration Release` → `EXPORT PASS`. The file lists are unchanged; the PCK gains three 1-byte `res://instrumentation/*.cs` placeholders, now 32 entries.
- [ ] **Step 4: Commit** — `test: add smoke scenarios for diagnostics, protection and accumulation`

### Task 6: DevTools bench and baseline report

**Files:** Create `tools/DevTools/Bench/SimulationBench.cs`, `tools/DevTools/Bench/BaselineReport.cs`, `tests/DevTools.Tests/BenchAndBaselineTests.cs` · Replace `tools/DevTools/Cli.cs`

- [ ] **Step 1: Write the tests.** The tiny run uses 1 round and no warm-up, and asserts counts, never timings.
`tests/DevTools.Tests/BenchAndBaselineTests.cs`:
```csharp
using System;
using System.IO;
using System.Linq;
using PrecisionArena.ClientCore;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class BenchTests
{
    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(240)]
    public void Bench_rulesets_are_valid_sixty_second_rounds(int rate)
    {
        foreach (TargetMode mode in new[] { TargetMode.Static, TargetMode.Moving })
        {
            Ruleset rules = SimulationBench.RulesFor(rate, mode);
            Assert.Empty(RulesetValidator.Validate(rules));
            Assert.Equal(60 * rate, rules.DurationTicks);
        }

        Assert.Equal(Ruleset.StaticClickV1, SimulationBench.RulesFor(120, TargetMode.Static));
        Assert.Equal(Ruleset.MovingClickV1, SimulationBench.RulesFor(120, TargetMode.Moving));
    }

    [Fact]
    public void A_tiny_run_measures_every_configuration_with_the_right_counts()
    {
        BenchReport report = SimulationBench.Run(rounds: 1, warmup: 0, buildId: "test");

        Assert.Equal(6, report.Simulation.Count);
        foreach (SimulationCase c in report.Simulation)
        {
            Assert.Equal((60 * c.TickRate) - 1, c.PerTick.Samples);
            Assert.Equal((60 * c.TickRate - 1) / (c.TickRate / 4), c.ShotsPerRound);
            Assert.True(c.PerTick.P50Ns <= c.PerTick.P99Ns && c.PerTick.P99Ns <= c.PerTick.MaxNs);
        }

        Assert.Equal(12, report.Adapter.Count);
        Assert.Equal(7_199, report.Adapter.Single(c => c.LagTicks == 1 && c.QueuedShots == 0).Pumps);
        Assert.Equal(7_199 / 30, report.Adapter.Single(c => c.LagTicks == 30 && c.QueuedShots == 4).Pumps);
        Assert.True(report.Lag31Aborts);
        Assert.Equal("Debug", report.BuildConfiguration);
    }

    [Fact]
    public void Markdown_has_both_tables_and_the_budget_lines()
    {
        string md = SimulationBench.ToMarkdown(SimulationBench.Run(1, 0, "b"));
        Assert.Contains("WARNING: built in Debug", md, StringComparison.Ordinal);
        Assert.Contains("| 240 Hz | moving |", md, StringComparison.Ordinal);
        Assert.Contains("| 30 | 4 |", md, StringComparison.Ordinal);
        Assert.Contains("BUDGET simulation 120 Hz P99 per tick", md, StringComparison.Ordinal);
        Assert.Contains("BUDGET 30-tick pump P99", md, StringComparison.Ordinal);
        Assert.Contains("BACKLOG 31-tick gap aborts with timingDiscontinuity: yes", md, StringComparison.Ordinal);
    }

    [Fact]
    public void Stats_use_the_ceil_rank_on_exact_samples()
    {
        BenchStats s = BenchStats.Of(Enumerable.Range(1, 100).Select(i => (long)i).Reverse().ToList());
        Assert.Equal(new BenchStats(100, 50, 95, 99, 100), s);
        Assert.Equal(new BenchStats(0, 0, 0, 0, 0), BenchStats.Of(new()));
    }

    [Fact]
    public void Cli_bench_writes_json_and_validates_its_options()
    {
        using var dir = new TempDir();
        string json = Path.Combine(dir.Path, "bench", "b.json");
        var output = new StringWriter();
        Assert.Equal(Cli.Pass, Cli.Run(new[] { "bench", "--rounds", "1", "--warmup", "0", "--out", json, "--build-id", "x" }, output, new StringWriter()));
        Assert.Contains("\"buildId\": \"x\"", File.ReadAllText(json), StringComparison.Ordinal);
        Assert.Contains("BUDGET", output.ToString(), StringComparison.Ordinal);

        var error = new StringWriter();
        Assert.Equal(Cli.UsageOrIo, Cli.Run(new[] { "bench", "--rounds", "0" }, new StringWriter(), error));
        Assert.Contains("--rounds must be an integer in 1..1000", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(Cli.UsageOrIo, Cli.Run(new[] { "bench", "--rounds", "-1" }, new StringWriter(), new StringWriter()));
        Assert.Equal(Cli.UsageOrIo, Cli.Run(new[] { "bench", "extra" }, new StringWriter(), new StringWriter()));
    }
}

public class BaselineReportTests
{
    private static HistogramSummary Hist(params long[] values)
    {
        var h = new LatencyHistogram();
        foreach (long v in values)
        {
            h.Add(v);
        }

        return h.Summarize();
    }

    private static DiagnosticsReport Report(long round, string ruleset, string diagnostics, bool? consistent, long[] frames, string vsync = "Enabled")
    {
        var memory = new MemorySnapshot(1, 0, 0, 1_000, 2_000, 300 * 1024 * 1024, 4_000);
        var kind = new InputKindSection(10, 0, Hist(1_000, 1_000));
        return new DiagnosticsReport(
            1,
            round,
            ruleset,
            new string('c', 64),
            "completed",
            null,
            "2026-11-22T00:00:00.0000000Z",
            new DiagnosticsEnvironment("release", "4.7.2", "10.0.14", "Windows", "cpu", "RTX", "NVIDIA", "opengl3", vsync, 0, 240, "Fullscreen", "2560x1600", 1.5, diagnostics, "default", 900),
            new FrameSection(Hist(frames), Hist(500, 600), 0, 0),
            new PumpSection(Hist(20, 30), new long[34], 2),
            new ShotSection(3, 3, 0, 0, 0, 0, Hist(4_000, 5_000), Hist(100), Hist(9_000), Hist(0, 1)),
            new InputSection(consistent is null ? null : 3, 3, 0, consistent, 6, consistent is null ? null : kind, consistent is null ? null : kind, consistent is null ? null : kind),
            new MemorySection(memory, memory with { Gen0Collections = 3, AllocatedBytesThisThread = 5_000 }),
            null,
            null);
    }

    private static void Save(TempDir dir, string folder, DiagnosticsReport report) =>
        dir.File($"{folder}/{report.RoundId}.json", bytes: DiagnosticsSerializer.Serialize(report));

    [Fact]
    public void Groups_by_configuration_folder_and_mode()
    {
        using var dir = new TempDir();
        Save(dir, "B1", Report(1, "static_click_v1", "timing", null, new long[] { 4_100, 4_200, 4_150 }));
        Save(dir, "B1", Report(2, "moving_click_v1", "timing", null, new long[] { 4_100, 9_000 }));
        Save(dir, "B3", Report(3, "moving_click_v1", "samples", true, new long[] { 4_160 }));

        string md = BaselineReport.Build(dir.Path);

        Assert.Contains("## B1", md, StringComparison.Ordinal);
        Assert.Contains("## B3", md, StringComparison.Ordinal);
        Assert.Contains("2 rounds; release, diagnostics timing, accumulation default, vsync Enabled", md, StringComparison.Ordinal);
        Assert.Contains("| static_click_v1 | 1 | 4200 | 4200 | 4200 | 4200 | yes |", md, StringComparison.Ordinal);
        Assert.Contains("| moving_click_v1 | 1 | 4200 | 9000 | 9000 | 9000 | no |", md, StringComparison.Ordinal);
        Assert.Contains("| Input consistency | not measured (timing level) |", md, StringComparison.Ordinal);
        Assert.Contains("| Input consistency | holds in all 1 rounds |", md, StringComparison.Ordinal);
        Assert.Contains("| Motion events / dropped | 10 / 0 |", md, StringComparison.Ordinal);
        Assert.Contains("| Gen0 / Gen2 collections per round (max) | 2 / 0 |", md, StringComparison.Ordinal);
        Assert.Contains("| Render CPU / GPU P99 µs | unavailable |", md, StringComparison.Ordinal);
        Assert.DoesNotContain("WARNING", md, StringComparison.Ordinal);
    }

    [Fact]
    public void Flags_mixed_options_and_failed_consistency()
    {
        using var dir = new TempDir();
        Save(dir, "B2", Report(1, "moving_click_v1", "samples", false, new long[] { 3_000 }, vsync: "Disabled"));
        Save(dir, "B2", Report(2, "moving_click_v1", "samples", true, new long[] { 3_000 }));
        Directory.CreateDirectory(Path.Combine(dir.Path, "B9"));

        string md = BaselineReport.Build(dir.Path);

        Assert.Contains("WARNING: mixed options in one configuration", md, StringComparison.Ordinal);
        Assert.Contains("| Input consistency | FAILED in 1 of 2 rounds |", md, StringComparison.Ordinal);
        Assert.Contains("## B9\n\nNo reports.", md, StringComparison.Ordinal);
    }

    [Fact]
    public void Bad_input_is_rejected()
    {
        using var empty = new TempDir();
        Assert.Throws<InvalidDataException>(() => BaselineReport.Build(empty.Path));
        Assert.Throws<DirectoryNotFoundException>(() => BaselineReport.Build(Path.Combine(empty.Path, "missing")));

        using var dir = new TempDir();
        dir.File("B1/bad.json", "{ \"schemaVersion\": 1 }");
        Assert.Contains("bad.json", Assert.Throws<InvalidDataException>(() => BaselineReport.Build(dir.Path)).Message, StringComparison.Ordinal);

        using var big = new TempDir();
        big.File("B1/big.json", new string(' ', DiagnosticsSerializer.MaxBytes + 1));
        Assert.Contains("larger than 8 MiB", Assert.Throws<InvalidDataException>(() => BaselineReport.Build(big.Path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_writes_the_markdown()
    {
        using var dir = new TempDir();
        Save(dir, "B1", Report(1, "static_click_v1", "timing", null, new long[] { 4_000 }));
        string outFile = Path.Combine(dir.Path, "out", "baseline.md");
        var output = new StringWriter();

        Assert.Equal(Cli.Pass, Cli.Run(new[] { "baseline-report", dir.Path, "--out", outFile }, output, new StringWriter()));
        Assert.StartsWith("# Baseline report", File.ReadAllText(outFile), StringComparison.Ordinal);
        Assert.Contains("wrote ", output.ToString(), StringComparison.Ordinal);
    }
}
```

- [ ] **Step 2: Implement.**
`tools/DevTools/Bench/SimulationBench.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.DevTools;

/// <summary>Exact order statistics of one measured series, in nanoseconds.</summary>
public sealed record BenchStats(long Samples, long P50Ns, long P95Ns, long P99Ns, long MaxNs)
{
    public static BenchStats Of(List<long> ns)
    {
        ArgumentNullException.ThrowIfNull(ns);
        if (ns.Count == 0)
        {
            return new BenchStats(0, 0, 0, 0, 0);
        }

        ns.Sort();
        long At(double p) => ns[(int)Math.Max(0, Math.Ceiling(p * ns.Count) - 1)];
        return new BenchStats(ns.Count, At(0.50), At(0.95), At(0.99), ns[^1]);
    }
}

public sealed record SimulationCase(int TickRate, string Mode, int Rounds, int TicksPerRound, int ShotsPerRound, BenchStats PerTick);

public sealed record AdapterCase(int LagTicks, int QueuedShots, int Pumps, BenchStats PerPump);

public sealed record BenchReport(
    int SchemaVersion,
    string BuildId,
    string CreatedUtc,
    string Runtime,
    string Os,
    string BuildConfiguration,
    long StopwatchFrequency,
    double StopwatchResolutionNs,
    int Rounds,
    int Warmup,
    IReadOnlyList<SimulationCase> Simulation,
    IReadOnlyList<AdapterCase> Adapter,
    bool Lag31Aborts);

/// <summary>
/// Simulation per-tick cost at 60/120/240 Hz and adapter pump cost under lag. The 60 and 240 Hz rulesets exist only here,
/// to inform P2's server-cost estimate; they never ship.
/// </summary>
public static class SimulationBench
{
    public const int SchemaVersion = 1;
    public static readonly int[] TickRates = { 60, 120, 240 };
    public static readonly int[] Lags = { 1, 2, 4, 8, 16, 30 };
    public static readonly int[] QueuedShots = { 0, 4 };
    private const int EmptyLeft = 2_560;
    private const int EmptyRight = 488_960;

    /// <summary><c>(1, mode, r, 60r, 32, r, moving ? 240 : 0)</c>: 60 s, one-second lifetime, valid because 240 × 256 is divisible by r.</summary>
    public static Ruleset RulesFor(int tickRate, TargetMode mode) =>
        new(1, mode, tickRate, 60 * tickRate, 32, tickRate, mode == TargetMode.Moving ? 240 : 0);

    public static BenchReport Run(int rounds, int warmup, string buildId)
    {
        var simulation = new List<SimulationCase>();
        foreach (int rate in TickRates)
        {
            foreach (TargetMode mode in new[] { TargetMode.Static, TargetMode.Moving })
            {
                Ruleset rules = RulesFor(rate, mode);
                if (RulesetValidator.Validate(rules) is { Count: > 0 } errors)
                {
                    throw new InvalidOperationException($"bench ruleset {rate} Hz {mode} is invalid: {string.Join("; ", errors)}");
                }

                var samples = new List<long>();
                int shots = 0;
                for (int i = 0; i < warmup + rounds; i++)
                {
                    shots = PlayRound(rules, i < warmup ? null : samples);
                }

                simulation.Add(new SimulationCase(rate, mode.ToString().ToLowerInvariant(), rounds, rules.DurationTicks, shots, BenchStats.Of(samples)));
            }
        }

        var adapter = new List<AdapterCase>();
        foreach (int lag in Lags)
        {
            foreach (int queued in QueuedShots)
            {
                var samples = new List<long>();
                for (int i = 0; i < warmup + rounds; i++)
                {
                    PumpRound(lag, queued, i < warmup ? null : samples);
                }

                adapter.Add(new AdapterCase(lag, queued, samples.Count, BenchStats.Of(samples)));
            }
        }

        return new BenchReport(
            SchemaVersion,
            buildId,
            DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Environment.Version.ToString(),
            System.Runtime.InteropServices.RuntimeInformation.OSDescription,
#if DEBUG
            "Debug",
#else
            "Release",
#endif
            Stopwatch.Frequency,
            1e9 / Stopwatch.Frequency,
            rounds,
            warmup,
            simulation,
            adapter,
            Lag31Aborts());
    }

    /// <summary>One shot every r/4 ticks, alternating the active target's centre and an empty point; times AdvanceTo(t) plus any Submit at t.</summary>
    private static int PlayRound(Ruleset rules, List<long>? samples)
    {
        var sim = new RoundSimulation(rules, new PracticeTargetSource(1, rules));
        int every = rules.TickRate / 4;
        int sequence = 0;
        for (int t = 1; t < rules.DurationTicks; t++)
        {
            long start = Stopwatch.GetTimestamp();
            sim.AdvanceTo(t);
            if (t % every == 0)
            {
                TargetSpawn? active = sim.ActiveTarget;
                bool aim = sequence % 2 == 0 && active.HasValue;
                int x = aim ? sim.CenterXOf(active!.Value, t) : (active is { Cx: > 245_760 } ? EmptyLeft : EmptyRight);
                int y = active?.Cy ?? 140_000;
                sim.Submit(new AcceptedShot(sequence++, t, x, y));
            }

            long elapsed = Stopwatch.GetTimestamp() - start;
            samples?.Add(elapsed * 1_000_000_000 / Stopwatch.Frequency);
        }

        sim.AdvanceTo(rules.DurationTicks);
        return sequence;
    }

    /// <summary>A static 120 Hz round on a bench clock, pumped every <paramref name="lag"/> ticks with <paramref name="queued"/> shots per pump.</summary>
    private static void PumpRound(int lag, int queued, List<long>? samples)
    {
        var clock = new BenchClock();
        var session = new LocalPracticeSession(clock, new BenchEntropy());
        SessionSnapshot? last = null;
        session.StateChanged += s => last = s;
        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        long epoch = clock.NowMicroseconds + SessionLimits.Default.CountdownMicroseconds;
        clock.NowMicroseconds = epoch;
        session.Pump();
        var factory = new ShotRequestFactory();
        factory.Reset(session.RoundId);
        for (int tick = lag; session.Phase == SessionPhase.Running && tick < 7_200; tick += lag)
        {
            long now = epoch + TimestampOffset(tick);
            for (int q = 0; q < queued; q++)
            {
                // Ascending within the pump's window, like real clicks; at a lag of 1 they share a tick (tickAlreadyUsed).
                int back = (queued - 1 - q) * lag / queued;
                session.SubmitShot(factory.Next(epoch + TimestampOffset(tick - back), 960 * 256, 540 * 256, last?.SnapshotId ?? 0));
            }

            clock.NowMicroseconds = now;
            long start = Stopwatch.GetTimestamp();
            session.Pump();
            samples?.Add((Stopwatch.GetTimestamp() - start) * 1_000_000_000 / Stopwatch.Frequency);
        }
    }

    /// <summary>The backlog limit: a 31-tick gap at 120 Hz (over 250 ms) must abort with timingDiscontinuity.</summary>
    private static bool Lag31Aborts()
    {
        var clock = new BenchClock();
        var session = new LocalPracticeSession(clock, new BenchEntropy());
        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        long epoch = clock.NowMicroseconds + SessionLimits.Default.CountdownMicroseconds;
        clock.NowMicroseconds = epoch;
        session.Pump();
        clock.NowMicroseconds = epoch + TimestampOffset(31);
        session.Pump();
        return session.LastRound?.Result.AbortReason == "timingDiscontinuity";
    }

    /// <summary>Smallest offset that maps to <paramref name="tick"/> at 120 Hz: ceil(tick × 1e6 / 120).</summary>
    private static long TimestampOffset(int tick) => ((tick * 1_000_000L) + 119) / 120;

    public static string ToMarkdown(BenchReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var md = new StringBuilder();
        md.Append(CultureInfo.InvariantCulture, $"Bench {report.BuildId} ({report.BuildConfiguration}, .NET {report.Runtime}, {report.Os}), {report.Rounds} rounds after {report.Warmup} warm-up, Stopwatch resolution {report.StopwatchResolutionNs:0.#} ns\n\n");
        if (report.BuildConfiguration != "Release")
        {
            md.Append("WARNING: built in Debug; these numbers are not a baseline. Run with -c Release.\n\n");
        }

        md.Append("| Tick rate | Mode | Ticks | Shots/round | P50 ns | P95 ns | P99 ns | Max ns |\n|---|---|---|---|---|---|---|---|\n");
        foreach (SimulationCase c in report.Simulation)
        {
            md.Append(CultureInfo.InvariantCulture, $"| {c.TickRate} Hz | {c.Mode} | {c.PerTick.Samples} | {c.ShotsPerRound} | {c.PerTick.P50Ns} | {c.PerTick.P95Ns} | {c.PerTick.P99Ns} | {c.PerTick.MaxNs} |\n");
        }

        md.Append("\n| Pump lag (ticks) | Queued shots | Pumps | P50 ns | P95 ns | P99 ns | Max ns |\n|---|---|---|---|---|---|---|\n");
        foreach (AdapterCase c in report.Adapter)
        {
            md.Append(CultureInfo.InvariantCulture, $"| {c.LagTicks} | {c.QueuedShots} | {c.Pumps} | {c.PerPump.P50Ns} | {c.PerPump.P95Ns} | {c.PerPump.P99Ns} | {c.PerPump.MaxNs} |\n");
        }

        long simP99 = report.Simulation.Where(c => c.TickRate == 120).Select(c => c.PerTick.P99Ns).DefaultIfEmpty(0).Max();
        long pumpP99 = report.Adapter.Where(c => c.LagTicks == 30).Select(c => c.PerPump.P99Ns).DefaultIfEmpty(0).Max();
        md.Append(CultureInfo.InvariantCulture, $"\nBUDGET simulation 120 Hz P99 per tick {simP99} ns vs 500000 ns: {(simP99 < 500_000 ? "within" : "OVER")}\n");
        md.Append(CultureInfo.InvariantCulture, $"BUDGET 30-tick pump P99 {pumpP99} ns vs 6940000 ns frame: {(pumpP99 < 6_940_000 ? "within" : "OVER")}\n");
        md.Append(CultureInfo.InvariantCulture, $"BACKLOG 31-tick gap aborts with timingDiscontinuity: {(report.Lag31Aborts ? "yes" : "NO")}\n");
        return md.ToString();
    }

    private sealed class BenchClock : ISessionClock
    {
        public long NowMicroseconds { get; set; } = 1_000_000;
    }

    private sealed class BenchEntropy : ISessionEntropy
    {
        private long _id = 1;

        public long NextRoundId() => _id++;

        public ulong NextSeed() => 1;
    }
}
```

`tools/DevTools/Bench/BaselineReport.cs`:
```csharp
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.ClientCore;

namespace PrecisionArena.DevTools;

/// <summary>
/// Aggregates diagnostics reports for <c>research/performance_baseline.md</c>. Each immediate subfolder of the input is one
/// configuration (B1, B2, …) holding that configuration's reports, warm-up round already removed. Reports are untrusted:
/// size-limited and strictly parsed.
/// </summary>
public static class BaselineReport
{
    public const double FrameBudgetUs = 6_940;

    public static string Build(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"baseline folder not found: {directory}");
        }

        var md = new StringBuilder("# Baseline report\n");
        string[] configurations = Directory.GetDirectories(directory).OrderBy(d => d, StringComparer.Ordinal).ToArray();
        if (configurations.Length == 0)
        {
            throw new InvalidDataException($"{directory} has no configuration subfolders");
        }

        foreach (string folder in configurations)
        {
            var reports = new List<DiagnosticsReport>();
            foreach (string file in Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                if (new FileInfo(file).Length > DiagnosticsSerializer.MaxBytes)
                {
                    throw new InvalidDataException($"{file} is larger than 8 MiB");
                }

                try
                {
                    reports.Add(DiagnosticsSerializer.Parse(File.ReadAllBytes(file)));
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException($"{file}: {ex.Message}", ex);
                }
            }

            Section(md, Path.GetFileName(folder), reports);
        }

        return md.ToString();
    }

    private static void Section(StringBuilder md, string name, List<DiagnosticsReport> reports)
    {
        md.Append(CultureInfo.InvariantCulture, $"\n## {name}\n\n");
        if (reports.Count == 0)
        {
            md.Append("No reports.\n");
            return;
        }

        var options = reports.Select(r => $"{r.Environment.BuildKind}, diagnostics {r.Environment.Diagnostics}, accumulation {r.Environment.InputAccumulation}, vsync {r.Environment.Vsync}, max fps {r.Environment.MaxFps}, {r.Environment.WindowMode} {r.Environment.WindowSize}").Distinct(StringComparer.Ordinal).ToList();
        md.Append(CultureInfo.InvariantCulture, $"{reports.Count} rounds; {string.Join(" | ", options)}{(options.Count > 1 ? " — WARNING: mixed options in one configuration" : string.Empty)}\n");
        DiagnosticsEnvironment env = reports[0].Environment;
        md.Append(CultureInfo.InvariantCulture, $"Adapter {env.Adapter} ({env.AdapterVendor}), driver {env.RenderingDriver}, refresh {env.RefreshHz:0.##} Hz, Godot {env.GodotVersion}, .NET {env.Runtime}, startup {Join(reports.Select(r => r.Environment.StartupMs))} ms\n\n");

        md.Append("| Mode | Rounds | Frame P50 µs | P95 | P99 | Max | Within 6.94 ms at P99 | Stalls >50 ms | >250 ms | Process P99 µs |\n|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (IGrouping<string, DiagnosticsReport> mode in reports.GroupBy(r => r.RulesetId).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            Merged frames = Merged.Of(mode.Select(r => r.Frames.IntervalUs));
            Merged process = Merged.Of(mode.Select(r => r.Frames.ProcessUs));
            md.Append(CultureInfo.InvariantCulture, $"| {mode.Key} | {mode.Count()} | {frames.P(0.50)} | {frames.P(0.95)} | {frames.P(0.99)} | {frames.Max} | {(frames.P(0.99) is { } p99 && p99 <= FrameBudgetUs ? "yes" : "no")} | {mode.Sum(r => r.Frames.StallsOver50Ms)} | {mode.Sum(r => r.Frames.StallsOver250Ms)} | {process.P(0.99)} |\n");
        }

        Merged pump = Merged.Of(reports.Select(r => r.Pumps.DurationUs));
        Merged decision = Merged.Of(reports.Select(r => r.Shots.CallbackToDecisionUs));
        Merged postDraw = Merged.Of(reports.Select(r => r.Shots.CallbackToPostDrawUs));
        Merged lag = Merged.Of(reports.Select(r => r.Shots.PresentedLagTicks));
        md.Append("\n| Measure | Value |\n|---|---|\n");
        md.Append(CultureInfo.InvariantCulture, $"| Pump P50 / P99 / max µs | {pump.P(0.50)} / {pump.P(0.99)} / {pump.Max} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Max ticks in one pump | {reports.Max(r => r.Pumps.MaxTicks)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Shots submitted / resolved / unresolved / overflow | {reports.Sum(r => r.Shots.Submitted)} / {reports.Sum(r => r.Shots.Resolved)} / {reports.Sum(r => r.Shots.Unresolved)} / {reports.Sum(r => r.Shots.PendingOverflow)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Callback → decision P50 / P99 µs | {decision.P(0.50)} / {decision.P(0.99)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Callback → render submission P50 / P99 µs | {postDraw.P(0.50)} / {postDraw.P(0.99)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Presented lag P50 / P99 / max ticks | {lag.P(0.50)} / {lag.P(0.99)} / {lag.Max} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Input consistency | {Consistency(reports)} |\n");
        if (reports.Any(r => r.Input.Motion is not null))
        {
            md.Append(CultureInfo.InvariantCulture, $"| Motion events / dropped | {reports.Sum(r => r.Input.Motion?.Total ?? 0)} / {reports.Sum(r => r.Input.Motion?.Dropped ?? 0)} |\n");
            md.Append(CultureInfo.InvariantCulture, $"| Motion interval P50 / P99 µs | {Merged.Of(reports.Where(r => r.Input.Motion is not null).Select(r => r.Input.Motion!.IntervalUs)).P(0.50)} / {Merged.Of(reports.Where(r => r.Input.Motion is not null).Select(r => r.Input.Motion!.IntervalUs)).P(0.99)} |\n");
        }

        md.Append(CultureInfo.InvariantCulture, $"| Gen0 / Gen2 collections per round (max) | {reports.Max(r => r.Memory.End.Gen0Collections - r.Memory.Start.Gen0Collections)} / {reports.Max(r => r.Memory.End.Gen2Collections - r.Memory.Start.Gen2Collections)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Allocated per round on the main thread, max bytes | {reports.Max(r => r.Memory.End.AllocatedBytesThisThread - r.Memory.Start.AllocatedBytesThisThread)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Working set at round end, max MiB | {reports.Max(r => r.Memory.End.WorkingSetBytes) / (1024 * 1024)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Render CPU / GPU P99 µs | {(reports.All(r => r.Render is null) ? "unavailable" : $"{Merged.Of(reports.Where(r => r.Render is not null).Select(r => r.Render!.CpuUs)).P(0.99)} / {Merged.Of(reports.Where(r => r.Render is not null).Select(r => r.Render!.GpuUs)).P(0.99)}")} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Timing aborts | {reports.Count(r => r.AbortReason == "timingDiscontinuity")} |\n");
    }

    private static string Consistency(List<DiagnosticsReport> reports)
    {
        List<bool> checks = reports.Where(r => r.Input.Consistent is not null).Select(r => r.Input.Consistent!.Value).ToList();
        return checks.Count == 0 ? "not measured (timing level)" : checks.All(c => c) ? $"holds in all {checks.Count} rounds" : $"FAILED in {checks.Count(c => !c)} of {checks.Count} rounds";
    }

    private static string Join(IEnumerable<long?> values) => string.Join("/", values.Where(v => v is not null).Distinct().Select(v => v!.Value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Sparse histograms merged by bucket; percentiles by the same ceil-rank rule, capped at the overall exact max.</summary>
    private sealed class Merged
    {
        private readonly SortedDictionary<long, long> _buckets = new();

        public long Count { get; private set; }

        public long? Max { get; private set; }

        public static Merged Of(IEnumerable<HistogramSummary> summaries)
        {
            var merged = new Merged();
            foreach (HistogramSummary s in summaries)
            {
                foreach (long[] bucket in s.Buckets)
                {
                    if (bucket.Length != 2 || bucket[1] < 0)
                    {
                        throw new InvalidDataException("a histogram bucket is not [upperBound, count]");
                    }

                    merged._buckets[bucket[0]] = merged._buckets.GetValueOrDefault(bucket[0]) + bucket[1];
                    merged.Count += bucket[1];
                }

                if (s.Max is { } max)
                {
                    merged.Max = Math.Max(merged.Max ?? max, max);
                }
            }

            return merged;
        }

        public long? P(double p)
        {
            if (Count == 0)
            {
                return null;
            }

            long rank = Math.Max(1, (long)Math.Ceiling(p * Count));
            long seen = 0;
            foreach ((long upper, long count) in _buckets)
            {
                seen += count;
                if (seen >= rank)
                {
                    return Math.Min(upper, Max ?? upper);
                }
            }

            return Max;
        }
    }
}
```

`tools/DevTools/Cli.cs` (adds `bench`, `baseline-report`, `CliArgs.None` and `CliArgs.OptionalInt`):
```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PrecisionArena.DevTools;

/// <summary>Command-line entry. Exit codes: 0 = pass, 1 = a check failed, 2 = usage or I/O error.</summary>
public static class Cli
{
    public const int Pass = 0;
    public const int CheckFailed = 1;
    public const int UsageOrIo = 2;

    public const string Usage = """
        usage:
          devtools inventory <dir> --config debug|release --out <file> [--build-id <id>]
          devtools check-export <dir> --config debug|release --allowlist <file> --out <file> [--build-id <id>]
          devtools allowlist-update <dir> --config debug|release --allowlist <file>
          devtools inspect <assembly.dll>
          devtools bench [--rounds <n>] [--warmup <n>] [--out <file>] [--build-id <id>]
          devtools baseline-report <dir> --out <file.md>
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            if (args.Length == 0)
            {
                throw new UsageException("no command");
            }

            var parsed = CliArgs.Parse(args.Skip(1));
            return args[0] switch
            {
                "inventory" => Inventory(parsed, output),
                "check-export" => CheckExport(parsed, output),
                "allowlist-update" => AllowlistUpdate(parsed, output),
                "inspect" => Inspect(parsed, output),
                "bench" => Bench(parsed, output),
                "baseline-report" => Baseline(parsed, output),
                _ => throw new UsageException($"unknown command '{args[0]}'"),
            };
        }
        catch (UsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            error.WriteLine(Usage);
            return UsageOrIo;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            error.WriteLine($"error: {ex.Message}");
            return UsageOrIo;
        }
    }

    private static int Inventory(CliArgs args, TextWriter output)
    {
        args.Allow("config", "out", "build-id");
        string dir = args.Single("<dir>");
        string config = args.Config();
        string outPath = args.Required("out");
        ExportInventory inventory = ExportInventory.Build(dir, config, args.Optional("build-id") ?? "unknown");
        DevJson.Write(outPath, inventory);
        output.WriteLine($"{inventory.FileCount} files, {inventory.TotalBytes} bytes, PCK {(inventory.Pck is { } p ? $"{p.EntryCount} entries" : inventory.PckError)}");
        return Pass;
    }

    private static int CheckExport(CliArgs args, TextWriter output)
    {
        args.Allow("config", "allowlist", "out", "build-id");
        string dir = args.Single("<dir>");
        string config = args.Config();
        string outPath = args.Required("out");
        ExportAllowlist allowlist = ExportAllowlist.Load(args.Required("allowlist"));
        ExportInventory inventory = ExportInventory.Build(dir, config, args.Optional("build-id") ?? "unknown");
        ExportCheckReport report = ExportChecker.Check(dir, inventory, allowlist);
        DevJson.Write(outPath, report);
        foreach (Violation v in report.Violations)
        {
            output.WriteLine($"VIOLATION {v.Rule} {v.Path}: {v.Detail}");
        }

        output.WriteLine(report.Passed ? $"CHECK PASS {report.Config}" : $"CHECK FAIL {report.Config}: {report.Violations.Count} violation(s)");
        return report.Passed ? Pass : CheckFailed;
    }

    private static int AllowlistUpdate(CliArgs args, TextWriter output)
    {
        args.Allow("config", "allowlist");
        string dir = args.Single("<dir>");
        string config = args.Config();
        string path = args.Required("allowlist");
        ExportAllowlist allowlist = ExportAllowlist.Load(path);
        ExportInventory inventory = ExportInventory.Build(dir, config, "unknown");
        var before = new HashSet<string>(allowlist.FilesFor(config), StringComparer.Ordinal);
        var after = inventory.Files.Select(f => f.Path).ToList();
        DevJson.Write(path, allowlist.WithFiles(config, after));
        output.WriteLine($"{config}: {after.Count} files ({after.Count(p => !before.Contains(p))} added, {before.Count(p => !after.Contains(p, StringComparer.Ordinal))} removed)");
        return Pass;
    }

    /// <summary>R0 evidence: what one shipped assembly exposes, read as metadata without loading it.</summary>
    private static int Inspect(CliArgs args, TextWriter output)
    {
        args.Allow();
        string path = args.Single("<assembly.dll>");
        AssemblyFacts facts;
        try
        {
            facts = AssemblyInspector.Inspect(path);
        }
        catch (BadImageFormatException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }

        output.WriteLine($"assembly {facts.Name}, optimizations {(facts.OptimizationsDisabled ? "disabled" : "enabled")}");
        output.WriteLine($"references ({facts.References.Count}): {string.Join(", ", facts.References)}");
        output.WriteLine($"types ({facts.TypeNames.Count}):");
        foreach (string type in facts.TypeNames)
        {
            output.WriteLine($"  {type}");
        }

        output.WriteLine($"resource paths ({facts.ResourcePaths.Count}):");
        foreach (string resource in facts.ResourcePaths)
        {
            output.WriteLine($"  {resource}");
        }

        return Pass;
    }

    private static int Bench(CliArgs args, TextWriter output)
    {
        args.Allow("rounds", "warmup", "out", "build-id");
        args.None();
        BenchReport report = SimulationBench.Run(args.OptionalInt("rounds", 20, 1, 1_000), args.OptionalInt("warmup", 3, 0, 100), args.Optional("build-id") ?? "unknown");
        if (args.Optional("out") is { } outPath)
        {
            DevJson.Write(outPath, report);
        }

        output.Write(SimulationBench.ToMarkdown(report));
        return Pass;
    }

    private static int Baseline(CliArgs args, TextWriter output)
    {
        args.Allow("out");
        string dir = args.Single("<dir>");
        string outPath = args.Required("out");
        string markdown = BaselineReport.Build(dir);
        string? folder = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        File.WriteAllText(outPath, markdown);
        output.WriteLine($"wrote {outPath}");
        return Pass;
    }
}

public sealed class UsageException(string message) : Exception(message);

/// <summary>Positional arguments plus <c>--name value</c> options. Each option may appear once.</summary>
public sealed class CliArgs
{
    private readonly Dictionary<string, string> _options = new(StringComparer.Ordinal);
    private readonly List<string> _positional = new();

    public static CliArgs Parse(IEnumerable<string> args)
    {
        var parsed = new CliArgs();
        using IEnumerator<string> e = args.GetEnumerator();
        while (e.MoveNext())
        {
            string arg = e.Current;
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                parsed._positional.Add(arg);
                continue;
            }

            string name = arg[2..];
            if (name.Length == 0 || !e.MoveNext())
            {
                throw new UsageException($"option '{arg}' needs a value");
            }

            if (!parsed._options.TryAdd(name, e.Current))
            {
                throw new UsageException($"option '--{name}' is given twice");
            }
        }

        return parsed;
    }

    public void Allow(params string[] names)
    {
        if (_options.Keys.FirstOrDefault(k => !names.Contains(k, StringComparer.Ordinal)) is { } unknown)
        {
            throw new UsageException($"unknown option '--{unknown}'");
        }
    }

    public string Single(string what) =>
        _positional.Count == 1 ? _positional[0] : throw new UsageException($"expected exactly one {what}, got {_positional.Count}");

    public string Required(string name) =>
        _options.TryGetValue(name, out string? value) ? value : throw new UsageException($"missing --{name}");

    public string? Optional(string name) => _options.GetValueOrDefault(name);

    public void None()
    {
        if (_positional.Count > 0)
        {
            throw new UsageException($"unexpected argument '{_positional[0]}'");
        }
    }

    public int OptionalInt(string name, int fallback, int min, int max)
    {
        if (Optional(name) is not { } text)
        {
            return fallback;
        }

        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int value) && value >= min && value <= max
            ? value
            : throw new UsageException($"--{name} must be an integer in {min}..{max}");
    }

    public string Config()
    {
        string config = Required("config");
        return ExportConfigs.IsValid(config) ? config : throw new UsageException($"--config must be debug or release, got '{config}'");
    }
}
```

- [ ] **Step 3: Run** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` → DevTools `Passed: 100` at 96.74%, `exit=0`.
- [ ] **Step 4: Bench on AC power.** `dotnet run --project tools/DevTools -c Release -- bench --build-id <release build id> --out artifacts/bench/<id>.json`. It takes about 4 s. Expected shape, from the dev machine on 2026-11-22:
  - **Simulation:** P99 is 200–300 ns per tick at every rate, with maxima up to about 0.3 ms from OS interrupts.
  - **Adapter:** pumps P99 0.5–4.5 µs.
  - **Budget lines:**
    - `BUDGET simulation 120 Hz P99 per tick 200 ns vs 500000 ns: within`
    - `BUDGET 30-tick pump P99 900 ns vs 6940000 ns frame: within`
    - `BACKLOG 31-tick gap aborts with timingDiscontinuity: yes`
  - Numbers at or near the 100 ns Stopwatch resolution are reported as measured, never as exact.
- [ ] **Step 5: Commit** — `feat: add the simulation bench and baseline report to DevTools`

### Task 7: Performance and input baseline (user runs, agent records)

**Files:** Create `research/performance_baseline.md` · Modify `docs/phase_1_test_checklist.md`

- [ ] **Step 1 (user): Name the hardware.**
  - Mouse model and polling rate, and whether its software can set 125/500/1000 Hz (spec Open Question 4).
  - AC power and Windows power mode.
  - Close other heavy apps.
- [ ] **Step 2: Preserve the release build.** Run `pwsh tools/export_windows.ps1 -Configuration Release -Preserve` and note `<id>`. Create `artifacts/baseline-runs/<id>/B1` … `B4`.
- [ ] **Step 3 (user): Play each configuration from a fresh launch.**
  - Each launch's first round is a warm-up, in either mode.
  - Play normally and aim at the targets.
  - Reports land in `%APPDATA%\Godot\app_userdata\Precision Arena\diagnostics\`. After each configuration, move them into its folder and delete the oldest, which is the warm-up.

  | ID | Launch (from the repository root) | Rounds after the warm-up |
  |---|---|---|
  | B1 | `& artifacts\windows-x64-release\PrecisionArena.exe -- --diagnostics` (F11 for fullscreen in the menu; VSync on by default) | 5 Static + 5 Moving |
  | B2 | `& artifacts\windows-x64-release\PrecisionArena.exe --disable-vsync -- --diagnostics` | 3 Moving |
  | B3 | `& artifacts\windows-x64-release\PrecisionArena.exe -- --diagnostics=samples` | 3 Moving |
  | B4 | `& artifacts\windows-x64-release\PrecisionArena.exe -- --diagnostics=samples --input-accumulation=off-during-rounds` | 3 Moving |
- [ ] **Step 4: D11.** If the mouse software can set the rate, run B3 once at each of 125, 500 and 1000 Hz into `B3-125`, `B3-500` and `B3-1000`. The motion-interval P50 should be close to 8,000, 2,000 and 1,000 µs.
- [ ] **Step 5: Aggregate.** `dotnet run --project tools/DevTools -c Release -- baseline-report artifacts/baseline-runs/<id> --out artifacts/baseline-runs/<id>/baseline.md`.
  - Check that no section says `WARNING: mixed options`.
  - Check that every adapter row says the GPU that actually rendered; the laptop has NVIDIA and Intel GPUs.
- [ ] **Step 6: Write the report.**
`research/performance_baseline.md`:
````markdown
# Phase 1 performance and input baseline

| Field | Value |
|---|---|
| Date / build ID / zip SHA-256 | <date> / `<id>` / `<sha256>` (`artifacts/baselines/<id>/`) |
| Machine | ASUS ROG Strix SCAR 16 (G635LR): Intel Core Ultra 9 275HX; RTX 5070 Ti Laptop (32.0.15.9191) + Intel Graphics (32.0.101.8826); 32 GB; Windows 11 Pro 26200 |
| GPU that rendered / driver | <adapter (vendor), rendering driver from the reports> |
| Power | AC; Windows power mode <mode> |
| Panel | built-in 2560×1600 at 240 Hz, 150% scaling |
| Mouse | <model>, <polling rate> |
| VSync / frame cap | B1/B3/B4 VSync on, uncapped; B2 VSync off |
| Engine / runtime | Godot 4.7.2.stable.mono.official.ed1daf0bf, .NET 10.0.14, Compatibility renderer |
| Startup (process start → first menu frame) | <ms per launch> |

## Procedure
Fresh launch per configuration, one discarded warm-up round, then the rounds in the table. Software timing only: `FramePostDraw` marks render submission, not photons.

## Results
<paste artifacts/baseline-runs/<id>/baseline.md sections B1–B4 (and B3-125/500/1000 if run)>

## Bench
<paste the bench tables and budget lines>

## Decisions
| Decision | Rule | Numbers | Outcome |
|---|---|---|---|
| 144 FPS target | B1 frame-interval P99 ≤ 6.94 ms in both modes | static <p99>, moving <p99> | met / not met → <optimization or revised target> |
| Simulation budget | bench 120 Hz P99 per tick < 0.5 ms | <ns> | met / not met |
| No silent loss | every round: unresolved 0 and input consistency holds | <counts> | met / not met |
| Recorder | B3 − B1 process-time P99 delta; B3 drops | <µs>, <drops> | recorded (drops are a P4 capacity note) |
| Accumulation | keep Default unless B4 vs B3 improves callback → decision P99 or presented lag by ≥ 8.33 ms with frame P99 in budget | <deltas> | keep Default / switch to OffDuringRounds |
| Catch-up and backlog | keep 32 ticks / 250 ms if no `timingDiscontinuity` abort and the 30-tick pump fits the frame | <aborts>, <pump P99> | keep / finding for P2 |
| Tick rate | 120 Hz stays for practice v1 | 60/120/240 Hz bench rows | 120 Hz; 60/240 Hz numbers to the handoff |
````
- [ ] **Step 7: Apply the accumulation decision only if its rule fires.**
  - In `shared/ClientCore/Instrumentation/LaunchOptions.cs`:
    - `Default` becomes `new(DiagnosticsLevel.Off, InputAccumulation.OffDuringRounds, false, Array.Empty<string>())`
    - the `Parse` fallback becomes `accumulation ?? InputAccumulation.OffDuringRounds`
  - In `LaunchOptionsTests.Defaults_are_off_and_default_accumulation`, assert `InputAccumulation.OffDuringRounds`.
  - Run `pwsh tools/test.ps1` and `pwsh tools/smoke.ps1`.
  - Commit as `feat: turn input accumulation off during rounds by default`. ADR 0002 (C4) records it.
- [ ] **Step 8: Update the checklist.**
  - In `docs/phase_1_test_checklist.md`, set D11's result from Step 4. Use `pass at 125/500/1000 Hz (recorder: motion-interval P50 …)`, or keep `not tested: polling rate not adjustable (recorder run at <rate> Hz: …)`.
  - Add a "Baseline run" record under the run record: date, build ID, machine, mouse.
- [ ] **Step 9: Commit** — `docs: record the Phase 1 performance and input baseline`

### Task 8: Final verification (Branch C2)

**Files:** none (fix any failure in the task that owns the file)

- [ ] **Step 1:** `pwsh tools/test.ps1; "exit=$LASTEXITCODE"` →
  - Simulation `Passed: 295, Skipped: 1`, Protocol `Passed: 69`
  - ClientCore `Passed: 231` (≥ 80%), DevTools `Passed: 100` (≥ 80%)
  - `exit=0`
- [ ] **Step 2:** `dotnet build PrecisionArena.sln -warnaserror` and `dotnet build client/PrecisionArena.Client.sln -c Release` → both `0 Warning(s)`.
- [ ] **Step 3:** `--m0-smoke` → `exit=0`. `pwsh tools/smoke.ps1` → `SMOKE PASS` (S1–S13).
- [ ] **Step 4:** Both exports → `EXPORT PASS`. Then run the release export with `-- --diagnostics=samples --bogus`; it logs `Launch argument ignored: unknown argument '--bogus'` and `Protection: unprotected (none)`.
- [ ] **Step 5:** `git diff main -- shared/Simulation shared/Protocol tests/fixtures` → empty. `git status --short` → clean.
- [ ] **Step 6:** `research/performance_baseline.md` names the hardware and has an outcome for every decision row.

### Branch C2 done when
- [ ] Tasks 1–8 are checked, each commit listed above is on `feature/m6-baseline`
- [ ] With diagnostics off nothing changes (S1–S10 and exports unchanged); no shot is silently lost in any baseline round
- [ ] The PR states the smoke, export and bench results and links the baseline, and both CI jobs are green

## Branch C3 — feature/r1-spikes

**Base:** `main` after C1 merges. It runs in parallel with C2 and touches only `research/` and the experiment log.
**Delivers:** the spec's R1 spikes (NativeAOT, native bridge, custom .NET templates with PCK encryption coverage), one report each, and their experiment-log lines.
**Out of scope:** shipping any of it.
- Nothing in `client/`, `shared/`, `tests/` or `tools/` references `research/`.
- Spike outputs go to `artifacts/spikes/`.
- No key, engine source or binary is committed.

**Verification status:**
- Verified: the prerequisites check, the NativeAOT spike's JIT control run, both bridge hosts' failure paths, and the parsing of every script.
- Not verified: the AOT export, the C++ builds and the template builds. They need tools this machine lacks.
- Each spike's first run is therefore the experiment itself, and a spike whose prerequisite is missing reports **time-box exhausted** with that reason (parent §6.1).

**Every report has:**
- date, time box and time spent
- toolchain and build IDs
- question
- setup with exact commands
- observations
- result (**passed**, **failed** or **time-box exhausted**) and the next decision
- an `experiment_log.md` line

### Task 1: Research isolation and prerequisites

**Files:** Create `research/Directory.Build.props`, `research/Directory.Build.targets`, `research/spikes/check_prereqs.ps1`

- [ ] **Step 1: Isolate lab code from the root build settings.** MSBuild stops at the nearest `Directory.Build.*`, so these keep the root's warnings-as-errors and analyzers away from spikes.
`research/Directory.Build.props` and `research/Directory.Build.targets`, each:
```xml
<Project />
```
- [ ] **Step 2: Add the prerequisites check.**
`research/spikes/check_prereqs.ps1`:
```powershell
[CmdletBinding()]
param()
# Reports which R1 spikes can run on this machine. Changes nothing; installs nothing.
$ErrorActionPreference = 'Continue'
function Has([string]$command) { [bool](Get-Command $command -ErrorAction SilentlyContinue) }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = $null
if (Test-Path -LiteralPath $vswhere) {
    $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
$vcvars = if ($vs) { Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat' } else { $null }
$msvc = [bool]($vcvars -and (Test-Path -LiteralPath $vcvars))
$sdk = Test-Path -LiteralPath (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Include')
$python = Has 'python'
$scons = Has 'scons'
$cmake = Has 'cmake'
# Present only when the Windows Sandbox feature is enabled; checking the feature itself needs elevation.
$sandbox = Test-Path -LiteralPath (Join-Path $env:windir 'System32\WindowsSandbox.exe')

$found = [ordered]@{
    'MSVC C++ x64 tools (vcvars64.bat)' = $msvc
    'Windows SDK'                       = $sdk
    'Python'                            = $python
    'SCons'                             = $scons
    'CMake (optional)'                  = $cmake
    'Windows Sandbox'                   = $sandbox
}
$found.GetEnumerator() | ForEach-Object { '{0,-36} {1}' -f $_.Key, ($_.Value ? 'yes' : 'NO') }

''
"nativeaot:        $(if ($msvc -and $sdk) { 'can run' } else { 'blocked: NativeAOT links with the MSVC linker and the Windows SDK' })"
"native_bridge:    $(if ($msvc -and $sdk) { 'can run' } else { 'blocked: needs cl.exe and the Windows SDK' })$(if (-not $sandbox) { ' (the /MD clean-machine row also needs Windows Sandbox or a VM)' })"
"custom_templates: $(if ($msvc -and $sdk -and $python -and $scons) { 'can run' } else { 'blocked: needs MSVC, the Windows SDK, Python and SCons' })"
if ($vcvars) { "vcvars64: $vcvars" }
```

- [ ] **Step 3:** `pwsh research/spikes/check_prereqs.ps1`. On 2026-11-22 it reported Python only, so all three spikes were blocked.
- [ ] **Step 4 (user): Install the prerequisites** (spec Open Question 2), then re-run the check until the spikes you intend to run say `can run`:
  - Visual Studio 2022 Build Tools with "Desktop development with C++", which brings the MSVC x64 tools and a Windows SDK:
    `winget install Microsoft.VisualStudio.2022.BuildTools --override "--quiet --wait --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"`
  - SCons: `python -m pip install --user scons`, with the user `Scripts` folder on `PATH`
  - CMake (optional): `winget install Kitware.CMake`
- [ ] **Step 5: Commit** — `build: isolate research spikes and add the R1 prerequisites check`

### Task 2: NativeAOT spike (1-day box)

**Files:** Create `research/spikes/nativeaot/project.godot`, `NativeAotSpike.csproj`, `NativeAotSpike.sln`, `SpikeMain.cs` (+ `.uid`), `main.tscn`, `export_presets.cfg`, `run.ps1`, `research/nativeaot_feasibility.md` · Modify `research/experiment_log.md`

The questions (spec R1):
- Does the pinned stack export an AOT build for Windows x64?
- Do the exported property, the signal and a scene reload still work?
- Does `ReplaySerializer`'s reflection-based `System.Text.Json` survive trimming?

The spike also compares file count, size and startup time with the ordinary export.

- [ ] **Step 1: Create the spike project.**
`research/spikes/nativeaot/project.godot`:
```ini
; Engine configuration file.
config_version=5

[application]

config/name="NativeAOT Spike"
run/main_scene="res://main.tscn"
config/features=PackedStringArray("4.7", "C#", "GL Compatibility")

[dotnet]

project/assembly_name="NativeAotSpike"

[rendering]

renderer/rendering_method="gl_compatibility"
renderer/rendering_method.mobile="gl_compatibility"
```

`research/spikes/nativeaot/NativeAotSpike.csproj`:
```xml
<Project Sdk="Godot.NET.Sdk/4.7.2">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <EnableDynamicLoading>true</EnableDynamicLoading>
    <Nullable>enable</Nullable>
    <RootNamespace>PrecisionArena.Research.NativeAot</RootNamespace>
    <!-- The experiment: with this set, Godot's export publishes the game assembly with NativeAOT. -->
    <PublishAot>true</PublishAot>
    <!-- List every trimming/AOT warning (IL2026, IL3050, …) instead of one per assembly. -->
    <TrimmerSingleWarn>false</TrimmerSingleWarn>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../../shared/Simulation/PrecisionArena.Simulation.csproj" />
  </ItemGroup>
</Project>
```

`research/spikes/nativeaot/main.tscn` (sets the exported property, so deserializing it is tested):
```ini
[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://SpikeMain.cs" id="1"]

[node name="SpikeMain" type="Node"]
script = ExtResource("1")
Label = "exported"
```

`research/spikes/nativeaot/SpikeMain.cs`:
```csharp
using System;
using System.IO;
using Godot;
using PrecisionArena.Simulation;

namespace PrecisionArena.Research.NativeAot;

/// <summary>
/// R1 NativeAOT spike: an exported property set by the scene, a signal, one scene reload, then a replay round trip of a
/// golden fixture through the reflection-based <see cref="ReplaySerializer"/>. Exits 0 only when every step passed.
/// </summary>
public partial class SpikeMain : Node
{
    private static int _loads;
    private static bool _ok = true;

    [Signal]
    public delegate void ProbedEventHandler(int value);

    [Export]
    public string Label { get; set; } = "default";

    public override void _Ready()
    {
        _loads++;
        GD.Print($"AOT load {_loads}: label={Label}, runtime={System.Environment.Version}, dynamicCode={System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported}");
        if (_loads == 1)
        {
            int received = 0;
            Probed += v => received = v;
            EmitSignal(SignalName.Probed, 42);
            _ok &= received == 42 && Label == "exported";
            GD.Print($"AOT signal {(received == 42 ? "OK" : "FAIL")}, export {(Label == "exported" ? "OK" : "FAIL")}");
            Callable.From(() => GetTree().ReloadCurrentScene()).CallDeferred();
            return;
        }

        GD.Print("AOT reload OK");
        string? fixture = Array.Find(OS.GetCmdlineUserArgs(), a => a.StartsWith("--fixture=", StringComparison.Ordinal))?["--fixture=".Length..];
        if (fixture is null)
        {
            GD.PrintErr("AOT replay FAIL: pass -- --fixture=<path to a golden replay>");
            _ok = false;
        }
        else
        {
            try
            {
                ReplayReport report = ReplayRunner.Run(ReplaySerializer.Deserialize(File.ReadAllBytes(fixture)));
                GD.Print($"AOT replay {(report.Passed ? "OK" : "FAIL")}: {Path.GetFileName(fixture)}");
                _ok &= report.Passed;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"AOT replay FAIL: {ex.GetType().Name}: {ex.Message}");
                _ok = false;
            }
        }

        GetTree().Quit(_ok ? 0 : 1);
    }
}
```

`research/spikes/nativeaot/export_presets.cfg` (the client's preset with nothing excluded and no PDBs):
```ini
[preset.0]

name="Windows Desktop"
platform="Windows Desktop"
runnable=true
advanced_options=false
dedicated_server=false
custom_features=""
export_filter="all_resources"
include_filter=""
exclude_filter=""
export_path=""
patch_list=PackedStringArray()
encryption_include_filters=""
encryption_exclude_filters=""
seed=0
encrypt_pck=false
encrypt_directory=false
script_export_mode=2

[preset.0.options]

custom_template/debug=""
custom_template/release=""
debug/export_console_wrapper=1
binary_format/embed_pck=false
binary_format/architecture="x86_64"
dotnet/include_scripts_content=false
dotnet/include_debug_symbols=false
dotnet/embed_build_outputs=false
```

Then create the solution the Godot exporter requires:
```powershell
dotnet new sln --name NativeAotSpike --format sln --output research/spikes/nativeaot
dotnet sln research/spikes/nativeaot/NativeAotSpike.sln add research/spikes/nativeaot/NativeAotSpike.csproj
```
- [ ] **Step 2: Control run on the JIT runtime** (verified on 2026-11-22):
```powershell
& $env:PRECISION_ARENA_GODOT --headless --path research/spikes/nativeaot --import
& $env:PRECISION_ARENA_GODOT --headless --path research/spikes/nativeaot -- "--fixture=$PWD\tests\fixtures\golden_rounds\static_zero_shots.json"; "exit=$LASTEXITCODE"
```
→ `AOT signal OK, export OK`, `AOT reload OK`, `AOT replay OK: static_zero_shots.json`, `exit=0` (with `dynamicCode=True`). Commit the generated `SpikeMain.cs.uid`.
- [ ] **Step 3: Write the export-and-run script.**
`research/spikes/nativeaot/run.ps1`:
```powershell
[CmdletBinding()]
param()
# Exports the spike as a NativeAOT release build into artifacts/spikes/nativeaot/<runId>/, runs it headless on a golden
# replay, times process start to exit, and inventories the output for comparison with the ordinary release export.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot) { throw 'Set PRECISION_ARENA_GODOT' }
$runId = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", [Globalization.CultureInfo]::InvariantCulture)
$out = Join-Path $root "artifacts/spikes/nativeaot/$runId"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$log = Join-Path $out 'export.log'

if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'NativeAotSpike.sln'))) {
    dotnet new sln --name NativeAotSpike --format sln --output $PSScriptRoot
    dotnet sln (Join-Path $PSScriptRoot 'NativeAotSpike.sln') add (Join-Path $PSScriptRoot 'NativeAotSpike.csproj')
}

& $godot --headless --path $PSScriptRoot --import 2>&1 | Out-Host
& $godot --headless --path $PSScriptRoot --export-release 'Windows Desktop' (Join-Path $out 'NativeAotSpike.exe') --log-file $log 2>&1 | Out-Host
$exportCode = $LASTEXITCODE
$warnings = Select-String -LiteralPath $log -Pattern 'IL\d{4}' | ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique
Write-Output "export exit $exportCode; $($warnings.Count) distinct trimming/AOT warning lines (see $log)"
if ($exportCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $out 'NativeAotSpike.exe'))) { Write-Output 'RESULT export failed'; exit 1 }

$fixture = Join-Path $root 'tests/fixtures/golden_rounds/static_zero_shots.json'
$runLog = Join-Path $out 'run.log'
$psi = [Diagnostics.ProcessStartInfo]::new((Join-Path $out 'NativeAotSpike.exe'))
foreach ($a in '--headless', '--log-file', $runLog, '--', "--fixture=$fixture") { $psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false
$timer = [Diagnostics.Stopwatch]::StartNew()
$p = [Diagnostics.Process]::Start($psi)
if (-not $p.WaitForExit(60000)) { $p.Kill($true); Write-Output 'RESULT run timed out'; exit 1 }
$timer.Stop()
Get-Content -LiteralPath $runLog | Select-String 'AOT' | ForEach-Object { $_.Line }
Write-Output "run exit $($p.ExitCode), process start to exit $([int]$timer.Elapsed.TotalMilliseconds) ms"

dotnet run --project (Join-Path $root 'tools/DevTools') -c Release -- inventory $out --config release --build-id "nativeaot-$runId" --out "$out.inventory.json"
$files = Get-ChildItem -LiteralPath $out -Recurse -File | Where-Object { $_.Name -notin 'export.log', 'run.log' }
Write-Output "files $($files.Count), bytes $(($files | Measure-Object Length -Sum).Sum)"
Write-Output "RESULT $(if ($p.ExitCode -eq 0) { 'passed' } else { 'failed' })"
```

- [ ] **Step 4: Run the experiment.** Run `pwsh research/spikes/nativeaot/run.ps1` and record:
  - the export exit code, plus every distinct `IL2026`/`IL3050` line (expected from `ReplaySerializer`'s reflection-based `JsonSerializer`)
  - whether `NativeAotSpike.exe` runs, and each `AOT` line, with `dynamicCode=False`
  - startup (process start to exit), file count and bytes, against `artifacts/windows-x64-release.inventory.json`
  - `devtools inspect` on any managed assembly still shipped, as what an inspector still sees
- [ ] **Step 5: If the replay step fails under trimming, try source generation in the spike only.**
  - Copy `ReplaySerializer`'s options and its `ulong` converter into a `JsonSerializerContext` (`[JsonSerializable(typeof(ReplayRecord))]`) under `research/spikes/nativeaot/`, deserialize through it, and re-run.
  - Never change `shared/Simulation`: the spike shows whether a source-generated serializer would be needed. ADR work in P3 decides.
- [ ] **Step 6: Write `research/nativeaot_feasibility.md`** with the common fields above and these sections:
  - **Toolchain:** the MSVC version used.
  - **Results:** a table of export, property, signal, reload, replay (reflection), replay (source-generated), files, bytes and startup, each against the ordinary export.
  - **Exposure:** what an inspector still sees.
  - **Decision:** standard export remains the default (parent §6.1). Record what AOT would need before P3 could rely on it.

  Add the experiment-log line.
- [ ] **Step 7: Commits**
  - `feat: add the NativeAOT spike`
  - `docs: record the NativeAOT feasibility result`

### Task 3: Native bridge spike (1-day box)

**Files:**
- Create `research/spikes/native_bridge/native/pa_bridge.h` and `native/pa_bridge.cpp`, `build.ps1`
- Create `managed/NativeBridgeHarness.csproj`, `managed/PaBridge.cs`, `managed/Program.cs`
- Create `godot/project.godot`, `godot/NativeBridgeGodot.csproj`, `godot/NativeBridgeGodot.sln`, `godot/BridgeMain.cs` (+ `.uid`), `godot/main.tscn`, `godot/export_presets.cfg`
- Create `research/native_bridge.md`
- Modify `research/experiment_log.md`

The ABI (spec R1):
- `extern "C"`, x64 `__cdecl` matched by `CallConvCdecl`, fixed-width arguments.
- The caller owns every buffer: no allocation, callback or string crosses the boundary.
- `pa_bridge_checksum` is FNV-1a, so results are checkable: `"123456789"` → `0xbb86b11c`, empty input → `0x811c9dc5`.

- [ ] **Step 1: The native side.**
`research/spikes/native_bridge/native/pa_bridge.h`:
```c
/* R1 native bridge spike: one fixed-width, versioned C function behind a C ABI. Lab code; never shipped. */
#pragma once
#include <stdint.h>

#ifdef PA_BRIDGE_EXPORTS
#define PA_BRIDGE_API __declspec(dllexport)
#else
#define PA_BRIDGE_API __declspec(dllimport)
#endif

/* The build sets 2 for the mismatch test DLL. */
#ifndef PA_BRIDGE_ABI_VERSION
#define PA_BRIDGE_ABI_VERSION 1
#endif

#define PA_BRIDGE_OK 0
#define PA_BRIDGE_NULL_POINTER (-1)
#define PA_BRIDGE_NEGATIVE_LENGTH (-2)

#ifdef __cplusplus
extern "C" {
#endif

/* The ABI version this DLL implements. The managed side refuses anything but 1. */
PA_BRIDGE_API uint32_t __cdecl pa_bridge_abi_version(void);

/*
 * FNV-1a (32-bit) over data[0..length). The caller owns every buffer; nothing is allocated, retained or called back.
 * Returns PA_BRIDGE_OK, PA_BRIDGE_NULL_POINTER (out is null, or data is null with length > 0) or PA_BRIDGE_NEGATIVE_LENGTH.
 * *out is written only on PA_BRIDGE_OK.
 */
PA_BRIDGE_API int32_t __cdecl pa_bridge_checksum(const uint8_t* data, int32_t length, uint32_t* out);

#ifdef __cplusplus
}
#endif
```

`research/spikes/native_bridge/native/pa_bridge.cpp`:
```cpp
#define PA_BRIDGE_EXPORTS
#include "pa_bridge.h"

extern "C" PA_BRIDGE_API uint32_t __cdecl pa_bridge_abi_version(void)
{
    return PA_BRIDGE_ABI_VERSION;
}

extern "C" PA_BRIDGE_API int32_t __cdecl pa_bridge_checksum(const uint8_t* data, int32_t length, uint32_t* out)
{
    if (out == nullptr || (data == nullptr && length > 0))
    {
        return PA_BRIDGE_NULL_POINTER;
    }

    if (length < 0)
    {
        return PA_BRIDGE_NEGATIVE_LENGTH;
    }

    uint32_t hash = 2166136261u;
    for (int32_t i = 0; i < length; i++)
    {
        hash ^= data[i];
        hash *= 16777619u;
    }

    *out = hash;
    return PA_BRIDGE_OK;
}
```

`research/spikes/native_bridge/build.ps1`:
```powershell
[CmdletBinding()]
param()
# Builds three x64 DLLs with MSVC into artifacts/spikes/native_bridge/: mt/ (static CRT), md/ (dynamic CRT) and
# v2/ (static CRT, ABI version 2 for the mismatch test), then records `dumpbin /dependents` for each.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$out = Join-Path $root 'artifacts/spikes/native_bridge'
$source = Join-Path $PSScriptRoot 'native/pa_bridge.cpp'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'MSVC x64 tools not found (see research/spikes/check_prereqs.ps1)' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'

$variants = [ordered]@{ mt = '/MT'; md = '/MD'; v2 = '/MT /DPA_BRIDGE_ABI_VERSION=2' }
foreach ($name in $variants.Keys) {
    $dir = Join-Path $out $name
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $cl = "cl /nologo /O2 /W4 /WX /LD /EHsc $($variants[$name]) `"$source`" /Fo`"$dir\\`" /Fe`"$dir\pa_bridge.dll`""
    cmd /c "call `"$vcvars`" >nul && $cl && dumpbin /nologo /dependents `"$dir\pa_bridge.dll`" > `"$dir\dependents.txt`""
    if ($LASTEXITCODE -ne 0) { throw "build $name failed ($LASTEXITCODE)" }
    Write-Output "$name -> $dir\pa_bridge.dll"
    Get-Content (Join-Path $dir 'dependents.txt') | Select-String '\.dll' | ForEach-Object { "  depends on $($_.Line.Trim())" }
}
```

- [ ] **Step 2: The managed side and the console harness.**
  - `LibraryImport` is source-generated and AOT-friendly.
  - The spike-only `NativeProbeSession : IProtectionSession` maps a missing file to `"missing"`, a file that won't load to `"load failed"`, and a version other than 1 to `"abi mismatch"`.

`research/spikes/native_bridge/managed/NativeBridgeHarness.csproj`:
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <!-- LibraryImport generates unsafe marshalling code. -->
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <IsAotCompatible>true</IsAotCompatible>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../../../shared/ClientCore/PrecisionArena.ClientCore.csproj" />
  </ItemGroup>
</Project>
```

`research/spikes/native_bridge/managed/PaBridge.cs`:
```csharp
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Research.NativeBridge;

/// <summary>Source-generated P/Invoke (AOT-friendly). The resolver maps "pa_bridge" to whichever DLL the spike loaded.</summary>
internal static partial class PaBridge
{
    public const string Library = "pa_bridge";

    [LibraryImport(Library, EntryPoint = "pa_bridge_abi_version")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static partial uint AbiVersion();

    [LibraryImport(Library, EntryPoint = "pa_bridge_checksum")]
    [UnmanagedCallConv(CallConvs = new[] { typeof(CallConvCdecl) })]
    internal static unsafe partial int Checksum(byte* data, int length, uint* result);

    internal static unsafe int Checksum(ReadOnlySpan<byte> data, int length, out uint result)
    {
        uint value = 0;
        fixed (byte* p = data)
        {
            int code = Checksum(p, length, &value);
            result = value;
            return code;
        }
    }
}

/// <summary>Spike-only <see cref="IProtectionSession"/>: proves the seam can carry a native component. Never shipped.</summary>
internal sealed class NativeProbeSession : IProtectionSession
{
    public const string Provider = "native-bridge";
    private readonly string _dllPath;
    private nint _handle;

    public NativeProbeSession(string dllPath) => _dllPath = dllPath;

    public ProtectionStatus Status { get; private set; } = new(ProtectionState.Initializing, Provider, null);

    public void Initialize()
    {
        if (!NativeLibrary.TryLoad(_dllPath, out _handle))
        {
            // A present file that will not load usually lacks a dependency, such as the VC++ runtime for a /MD build.
            Status = new ProtectionStatus(ProtectionState.Failed, Provider, System.IO.File.Exists(_dllPath) ? "load failed" : "missing");
            return;
        }

        NativeLibrary.SetDllImportResolver(Assembly.GetExecutingAssembly(), (name, _, _) => name == PaBridge.Library ? _handle : 0);
        uint version = PaBridge.AbiVersion();
        Status = version == 1
            ? new ProtectionStatus(ProtectionState.Active, Provider, "abi 1")
            : new ProtectionStatus(ProtectionState.Failed, Provider, "abi mismatch");
    }

    public void BeginRound(long roundId)
    {
        if (Status.State != ProtectionState.Active)
        {
            return;
        }

        Span<byte> id = stackalloc byte[8];
        BitConverter.TryWriteBytes(id, roundId);
        if (PaBridge.Checksum(id, id.Length, out _) != 0)
        {
            Status = new ProtectionStatus(ProtectionState.Degraded, Provider, "checksum failed");
        }
    }

    public void EndRound(long roundId)
    {
    }

    public void Dispose()
    {
        if (_handle != 0)
        {
            NativeLibrary.Free(_handle);
            _handle = 0;
        }
    }
}
```

`research/spikes/native_bridge/managed/Program.cs`:
```csharp
using System;
using System.Text;
using PrecisionArena.ClientCore;
using PrecisionArena.Research.NativeBridge;

// Usage: NativeBridgeHarness <path to pa_bridge.dll>. Prints one line per check. Exits 0 when the DLL loads and every
// check passes, 3 when it fails cleanly (missing, load failed, ABI mismatch), 1 on a wrong result. Never crashes.
if (args.Length != 1)
{
    Console.Error.WriteLine("usage: NativeBridgeHarness <pa_bridge.dll>");
    return 2;
}

using var session = new NativeProbeSession(args[0]);
session.Initialize();
Console.WriteLine(session.Status.ToLogLine());
if (session.Status.State != ProtectionState.Active)
{
    return session.Status.Detail is "missing" or "load failed" or "abi mismatch" ? 3 : 1;
}

int failures = 0;
void Expect(string what, int code, int expectedCode, uint value = 0, uint? expected = null)
{
    bool ok = code == expectedCode && (expected is null || value == expected);
    failures += ok ? 0 : 1;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}: code {code}{(expected is null ? string.Empty : $", 0x{value:x8}")}");
}

byte[] vector = Encoding.ASCII.GetBytes("123456789");
Expect("FNV-1a of \"123456789\"", PaBridge.Checksum(vector, vector.Length, out uint h1), 0, h1, 0xbb86b11cu);
Expect("FNV-1a of empty input", PaBridge.Checksum(ReadOnlySpan<byte>.Empty, 0, out uint h2), 0, h2, 0x811c9dc5u);
Expect("null data with length 5", PaBridge.Checksum(ReadOnlySpan<byte>.Empty, 5, out _), -1);
Expect("negative length", PaBridge.Checksum(vector, -1, out _), -2);
session.BeginRound(42);
Console.WriteLine(session.Status.ToLogLine());
return failures == 0 && session.Status.State == ProtectionState.Active ? 0 : 1;
```

- [ ] **Step 3: A minimal Godot scene calling the same code.**
`research/spikes/native_bridge/godot/project.godot`:
```ini
; Engine configuration file.
config_version=5

[application]

config/name="Native Bridge Spike"
run/main_scene="res://main.tscn"
config/features=PackedStringArray("4.7", "C#", "GL Compatibility")

[dotnet]

project/assembly_name="NativeBridgeGodot"

[rendering]

renderer/rendering_method="gl_compatibility"
renderer/rendering_method.mobile="gl_compatibility"
```

`research/spikes/native_bridge/godot/NativeBridgeGodot.csproj`:
```xml
<Project Sdk="Godot.NET.Sdk/4.7.2">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <EnableDynamicLoading>true</EnableDynamicLoading>
    <Nullable>enable</Nullable>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <RootNamespace>PrecisionArena.Research.NativeBridge</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="../managed/PaBridge.cs" Link="PaBridge.cs" />
    <ProjectReference Include="../../../../shared/ClientCore/PrecisionArena.ClientCore.csproj" />
  </ItemGroup>
  <!-- The question "does a Godot export copy the DLL at all?": this item asks dotnet publish to; the export shows whether it lands in data_*/. -->
  <ItemGroup Condition="Exists('../../../../artifacts/spikes/native_bridge/mt/pa_bridge.dll')">
    <None Include="../../../../artifacts/spikes/native_bridge/mt/pa_bridge.dll" Link="pa_bridge.dll" CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
```

`research/spikes/native_bridge/godot/BridgeMain.cs`:
```csharp
using System;
using System.IO;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Research.NativeBridge;

/// <summary>R1 native bridge inside Godot: loads pa_bridge.dll from beside the game assembly through the spike's session and exits 0 (active), 3 (clean failure) or 1.</summary>
public partial class BridgeMain : Node
{
    public override void _Ready()
    {
        string dll = Path.Combine(AppContext.BaseDirectory, "pa_bridge.dll");
        using var session = new NativeProbeSession(dll);
        session.Initialize();
        session.BeginRound(42);
        GD.Print($"BRIDGE {session.Status.ToLogLine()} (looked for {dll})");
        GetTree().Quit(session.Status.State == ProtectionState.Active ? 0 : session.Status.State == ProtectionState.Failed ? 3 : 1);
    }
}
```

`research/spikes/native_bridge/godot/main.tscn`:
```ini
[gd_scene load_steps=2 format=3]

[ext_resource type="Script" path="res://BridgeMain.cs" id="1"]

[node name="BridgeMain" type="Node"]
script = ExtResource("1")
```

`research/spikes/native_bridge/godot/export_presets.cfg`: the same content as `research/spikes/nativeaot/export_presets.cfg`. Then:
```powershell
dotnet new sln --name NativeBridgeGodot --format sln --output research/spikes/native_bridge/godot
dotnet sln research/spikes/native_bridge/godot/NativeBridgeGodot.sln add research/spikes/native_bridge/godot/NativeBridgeGodot.csproj
```
- [ ] **Step 4: Failure paths without a compiler** (verified on 2026-11-22):
  - `dotnet run --project research/spikes/native_bridge/managed -- C:\nope\pa_bridge.dll` → `Protection: failed (native-bridge): missing`, exit 3.
  - Pointing it at any existing non-DLL file → `load failed`, exit 3.
  - `& $env:PRECISION_ARENA_GODOT --headless --path research/spikes/native_bridge/godot` (after `--import`) → `BRIDGE Protection: failed (native-bridge): missing …`, exit 3.
- [ ] **Step 5: The experiment.** Run `pwsh research/spikes/native_bridge/build.ps1`, then:
  - **`mt`:** `dotnet run --project research/spikes/native_bridge/managed -- artifacts/spikes/native_bridge/mt/pa_bridge.dll` → four `PASS` lines, `Protection: active (native-bridge): abi 1` twice, exit 0.
  - **`v2`:** → `abi mismatch`, exit 3.
  - **Missing:** a missing path → `missing`, exit 3.
  - **`/MT` against `/MD` on the clean Sandbox:** `dotnet publish research/spikes/native_bridge/managed -c Release -r win-x64 --self-contained -o artifacts/spikes/native_bridge/harness`. Copy `harness\` and both `mt\` and `md\` DLLs into a Sandbox input folder (the C1 `sandbox.wsb` pattern), then run the harness on each. Expected: `/MT` passes and `/MD` reports `load failed` without the VC++ runtime.
  - **Dependencies:** record `dependents.txt` for every build.
  - **Godot export:** export the Godot scene (`--export-release 'Windows Desktop' artifacts/spikes/native_bridge/godot-export/NativeBridgeGodot.exe`). Record whether `pa_bridge.dll` lands in `data_*/` (the csproj asks `dotnet publish` to copy it) and the exported run's `BRIDGE` line.
- [ ] **Step 6: Write `research/native_bridge.md`** with the common fields and:
  - the ABI, ownership and error codes as above
  - a results table: `mt`, `v2`, missing, `md`-on-Sandbox, Godot export copy, Godot exported run
  - the `dumpbin` dependents
  - the decision: is a C ABI library enough for P3's first routines, or is an engine module justified (parent R1)?

  Add the experiment-log line.
- [ ] **Step 7: Commits**
  - `feat: add the native bridge spike`
  - `docs: record the native bridge result`

### Task 4: Custom .NET templates and PCK encryption coverage (2-day box)

**Files:** Create `research/spikes/custom_templates/build_templates.ps1`, `research/spikes/custom_templates/recipe.md`, `research/custom_template_pck_coverage.md` · Modify `research/experiment_log.md`

- [ ] **Step 1: The recipe as a script.** It builds everything under `artifacts/spikes/` and writes a per-run `summary.json` that holds key fingerprints only.
`research/spikes/custom_templates/build_templates.ps1`:
```powershell
[CmdletBinding()]
param(
    # Skip the engine builds and reuse the templates from an earlier run of this script.
    [switch]$ExportOnly
)
# R1 custom .NET templates + PCK encryption coverage. Everything lands under artifacts/spikes/: the engine checkout in
# godot-src/, a throwaway key in keys/, and one folder per run. Nothing here is committed except this recipe.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$spikes = Join-Path $root 'artifacts/spikes'
$src = Join-Path $spikes 'godot-src'
$runId = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", [Globalization.CultureInfo]::InvariantCulture)
$run = Join-Path $spikes "custom_templates/$runId"
New-Item -ItemType Directory -Force -Path $run, (Join-Path $spikes 'keys') | Out-Null
$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot) { throw 'Set PRECISION_ARENA_GODOT to the pinned editor' }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'MSVC x64 tools not found (see research/spikes/check_prereqs.ps1)' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'

function New-Key([string]$name) {
    $bytes = [byte[]]::new(32)
    [Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $hex = [Convert]::ToHexStringLower($bytes)
    Set-Content -LiteralPath (Join-Path $spikes "keys/$runId-$name.key") -Value $hex -NoNewline
    return [pscustomobject]@{ Hex = $hex; Fingerprint = [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($hex))) }
}

function Invoke-Vc([string]$command, [string]$key) {
    cmd /c "call `"$vcvars`" >nul && cd /d `"$src`" && set SCRIPT_AES256_ENCRYPTION_KEY=$key&& $command"
    if ($LASTEXITCODE -ne 0) { throw "failed ($LASTEXITCODE): $command" }
}

# 1. Engine source at the pinned tag.
if (-not (Test-Path -LiteralPath $src)) { git clone --depth 1 --branch 4.7.2-stable https://github.com/godotengine/godot.git $src }
$tag = (git -C $src describe --tags --exact-match).Trim()
if ($tag -ne '4.7.2-stable') { throw "godot-src is at $tag, not 4.7.2-stable" }

# 2. A key generated for this run; only its SHA-256 fingerprint leaves artifacts/spikes/keys/.
$key = New-Key 'template'
$wrong = New-Key 'wrong'
$templates = Join-Path $spikes 'custom_templates/templates'
if (-not $ExportOnly) {
    # 3. .NET editor, glue, managed assemblies, then debug and release templates with the key compiled in.
    Invoke-Vc 'scons platform=windows target=editor module_mono_enabled=yes' $key.Hex
    & (Join-Path $src 'bin/godot.windows.editor.x86_64.mono.exe') --headless --generate-mono-glue (Join-Path $src 'modules/mono/glue')
    python (Join-Path $src 'modules/mono/build_scripts/build_assemblies.py') --godot-output-dir=(Join-Path $src 'bin') --godot-platform=windows
    Invoke-Vc 'scons platform=windows target=template_debug module_mono_enabled=yes' $key.Hex
    Invoke-Vc 'scons platform=windows target=template_release module_mono_enabled=yes' $key.Hex
    New-Item -ItemType Directory -Force -Path $templates | Out-Null
    Copy-Item (Join-Path $src 'bin/godot.windows.template_*.x86_64.mono.exe') -Destination $templates -Force
    Set-Content -LiteralPath (Join-Path $templates 'key.fingerprint') -Value $key.Fingerprint -NoNewline
}
else {
    $key = [pscustomobject]@{ Hex = (Get-Content (Get-ChildItem (Join-Path $spikes 'keys/*-template.key') | Sort-Object Name | Select-Object -Last 1).FullName -Raw); Fingerprint = (Get-Content (Join-Path $templates 'key.fingerprint') -Raw) }
}

# 4. Export matrix on a copy of the client: encrypt_directory off/on, each exported with the template's key and with a wrong key.
$client = Join-Path $run 'client'
Copy-Item (Join-Path $root 'client') $client -Recurse
Remove-Item -LiteralPath (Join-Path $client '.godot') -Recurse -Force -ErrorAction SilentlyContinue
$release = (Join-Path $templates 'godot.windows.template_release.x86_64.mono.exe').Replace('\', '/')
$debug = (Join-Path $templates 'godot.windows.template_debug.x86_64.mono.exe').Replace('\', '/')
$results = @()
foreach ($dir in 'false', 'true') {
    foreach ($case in @(@{ Name = 'right'; Key = $key }, @{ Name = 'wrong'; Key = $wrong })) {
        $preset = (Get-Content (Join-Path $root 'client/export_presets.cfg') -Raw) `
            -replace 'encrypt_pck=false', 'encrypt_pck=true' `
            -replace 'encrypt_directory=false', "encrypt_directory=$dir" `
            -replace 'encryption_include_filters=""', 'encryption_include_filters="*"' `
            -replace 'custom_template/debug=""', "custom_template/debug=`"$debug`"" `
            -replace 'custom_template/release=""', "custom_template/release=`"$release`""
        Set-Content -LiteralPath (Join-Path $client 'export_presets.cfg') -Value $preset -NoNewline
        $out = Join-Path $run "dir-$dir-$($case.Name)"
        New-Item -ItemType Directory -Force -Path $out | Out-Null
        $env:GODOT_SCRIPT_ENCRYPTION_KEY = $case.Key.Hex
        & $godot --headless --path $client --import 2>&1 | Out-Null
        & $godot --headless --path $client --export-release 'Windows Desktop' (Join-Path $out 'PrecisionArena.exe') --log-file (Join-Path $out 'export.log') 2>&1 | Out-Null
        Remove-Item Env:GODOT_SCRIPT_ENCRYPTION_KEY
        $smoke = Join-Path $out 'smoke.log'
        $p = Start-Process -FilePath (Join-Path $out 'PrecisionArena.exe') -ArgumentList '--headless', '--log-file', "`"$smoke`"", '--', '--m0-smoke' -PassThru
        $null = $p.Handle
        $null = $p.WaitForExit(60000)
        dotnet run --project (Join-Path $root 'tools/DevTools') -c Release -- inventory $out --config release --build-id "templates-$runId" --out "$out.inventory.json" | Out-Null
        $inventory = Get-Content "$out.inventory.json" -Raw | ConvertFrom-Json
        $results += [pscustomobject]@{
            EncryptDirectory = $dir
            Key              = $case.Name
            SmokeExit        = $p.ExitCode
            M2Ok             = (Test-Path $smoke) -and ((Get-Content $smoke -Raw) -match 'M2 OK')
            PckEntries       = $inventory.pck.entryCount
            EncryptedEntries = @($inventory.pck.entries | Where-Object encrypted).Count
            PckError         = $inventory.pckError
            OutsidePck       = $inventory.fileCount - 1
        }
    }
}

# 5. Summary: fingerprints only, never key material.
$summary = [ordered]@{ runId = $runId; tag = $tag; templateKeySha256 = $key.Fingerprint; wrongKeySha256 = $wrong.Fingerprint; results = $results }
$summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $run 'summary.json')
$results | Format-Table -AutoSize | Out-String | Write-Output
Write-Output "Files outside the PCK (executable and every data_* file, managed DLLs included) are never encrypted; see each *.inventory.json."
```

- [ ] **Step 2: Write `research/spikes/custom_templates/recipe.md`.** It lists the same steps in prose, so a reader can follow them without PowerShell:
  - **Prerequisites:** see `check_prereqs.ps1`.
  - **Source:** `git clone --depth 1 --branch 4.7.2-stable https://github.com/godotengine/godot.git artifacts/spikes/godot-src`.
  - **Key:** 32 random bytes as 64 hex characters in `artifacts/spikes/keys/`, exported as `SCRIPT_AES256_ENCRYPTION_KEY` for the template builds and as `GODOT_SCRIPT_ENCRYPTION_KEY` for the export.
  - **Editor and glue:** `scons platform=windows target=editor module_mono_enabled=yes`, then `--generate-mono-glue modules/mono/glue`, then `modules/mono/build_scripts/build_assemblies.py --godot-output-dir=bin --godot-platform=windows`.
  - **Templates:** `scons … target=template_debug|template_release module_mono_enabled=yes`.
  - **Export matrix:** `encrypt_pck=true`, `encryption_include_filters="*"`, `encrypt_directory` false/true, each exported with the template's key and with a wrong key.
  - **Never committed:** the key, the engine source and the binaries.
- [ ] **Step 3: Run** `pwsh research/spikes/custom_templates/build_templates.ps1`. The first build takes hours; `-ExportOnly` re-runs only the matrix. The expected results:

  | Case | Expectation |
  |---|---|
  | Template key, `encrypt_directory` false | `--m0-smoke` exits 0 with `M2 OK`. DevTools lists every entry with `encrypted: true`. |
  | Template key, `encrypt_directory` true | `--m0-smoke` passes. DevTools reports `the directory is encrypted (pack flags 0x3)`, so the inventory has no entries; the reader never guesses. |
  | Wrong key | The game fails to load the PCK. Record the error line from the log. |
  | Always | The executable and every `data_*` file, managed DLLs included, sit outside the PCK and are never encrypted. List them from the inventory. |
- [ ] **Step 4: Write `research/custom_template_pck_coverage.md`** with the common fields and:
  - the engine tag and build commands with their durations
  - the key fingerprints (SHA-256 of the hex), never keys
  - the matrix table from `summary.json`
  - the explicit list of unencrypted files
  - the decision: PCK encryption protects selected packaged resources at rest, not exported managed or native libraries (parent §6.1). Does P3 need it, and with what key handling?

  Add the experiment-log line.
- [ ] **Step 5: Commits**
  - `feat: add the custom template and PCK encryption recipe`
  - `docs: record the custom template and PCK coverage result`

### Task 5: Final verification (Branch C3)

**Files:** none

- [ ] **Step 1:** `pwsh tools/test.ps1` and `pwsh tools/smoke.ps1` pass unchanged. `dotnet build PrecisionArena.sln -warnaserror` → `0 Warning(s)`, so the spikes are outside the solution.
- [ ] **Step 2:** `git grep -n "research/" -- client shared tests tools` → no project or script references the spikes.
- [ ] **Step 3:** No secrets or binaries are committed:
  - `git ls-files research | Select-String '\.(key|exe|dll|pdb|zip|tpz)$'` → nothing.
  - `git grep -nE '[0-9a-f]{64}' -- research/spikes` → no key material; fingerprints live only in the reports, labelled as SHA-256.
- [ ] **Step 4:** Each of the three reports has a result and a next decision, and `research/experiment_log.md` has a line for every run.

### Branch C3 done when
- [ ] Tasks 1–5 are checked, each commit listed above is on `feature/r1-spikes`
- [ ] Every spike reports passed, failed or time-box exhausted with its reason; none blocks Phase 1

## Branch C4 — feature/m7-acceptance

**Base:** `main` after C2 and C3 merge.
**Delivers:** the spec's M7 units: two ADRs that lock the toolchain and rules, the acceptance record against parent §7.3 and §7.1, the research synthesis, the P2/P3 handoff with re-estimates, the locked manifest and the README links.
**Out of scope:** new code. If acceptance finds a defect, fix it on its own branch first, with its own tests and PR, and cite that PR here.

Every claim below links its evidence: a commit, CI run, log path, report section or checklist row. A row the hardware couldn't exercise stays **not tested** and goes to the unresolved table.

### Task 1: ADR 0001 and ADR 0002

**Files:** Create `docs/decisions/0001-engine-runtime-renderer.md`, `docs/decisions/0002-rules-time-and-session-boundary.md`

- [ ] **Step 1: Write ADR 0001.** It supersedes the unmerged Windows M0 draft in `E:\Project\PrecisionArena_local_backup\…\docs\decisions\0001-engine-runtime-renderer.md`; don't copy that file.
`docs/decisions/0001-engine-runtime-renderer.md`:
````markdown
# 0001 — Engine, runtime and renderer

**Date:** <date> · **Status:** accepted; locks the Phase 1 toolchain. Supersedes the unmerged Windows M0 draft.

## Decision
- **Engine:** Godot 4.7.2 .NET (`4.7.2.stable.mono.official.ed1daf0bf`) with `Godot.NET.Sdk/4.7.2`. Editor and Windows templates are pinned by SHA-256 in `tools/godot-pins.json` and match the publisher's `SHA512-SUMS.txt`.
- **.NET:** SDK 10.0.403 (`global.json`, `rollForward: disable`), `net10.0`; exports bundle runtime 10.0.14, so no installed .NET is needed (clean-machine E1–E3).
- **Platform and renderer:** Windows x64 only; Compatibility (`gl_compatibility`). Observed drivers: dev laptop <driver/adapter from the baseline>, clean machine <driver from E8>.
- **Export:** the standard .NET export. NativeAOT (<result>), custom templates and PCK encryption (<result>) stay research.
- **Release hygiene:** `Optimize=true` for `ExportRelease`; PDBs moved to the private symbol archive; `check-export` gates both configurations in CI.

## Evidence
[toolchain manifest](../toolchain-manifest.md) (M0 closed) · [clean-machine record](../phase_1_test_checklist.md#exported-build) · CI `godot` job <run link> · [NativeAOT](../../research/nativeaot_feasibility.md) · [templates and PCK](../../research/custom_template_pck_coverage.md)

## Consequences
- Changing any pinned version needs a new ADR, then `godot-pins.json`, the manifest and the allowlist updated, and test, smoke, both exports and the golden fixtures re-run.
- Revisit if a supported Godot or .NET release fixes a blocker found here, or if P3 evidence makes AOT or custom templates necessary.
````
- [ ] **Step 2: Write ADR 0002.** Fill each measurement from `research/performance_baseline.md` and the bench.
`docs/decisions/0002-rules-time-and-session-boundary.md`:
````markdown
# 0002 — Rules, time and the session boundary

**Date:** <date> · **Status:** accepted; locks rules v1 and the Phase 1 limits.

## Decision
| Item | Value | Measurement |
|---|---|---|
| Rules v1 | `static_click_v1` `ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c`; `moving_click_v1` `5f92777218e8c00094c8843123846d74515832f804d9c8c73a2fbf4405a6abc3` | golden corpus `tests/fixtures/golden_rounds/` passes unchanged, also under `ExportRelease` |
| Versions | ruleset 1, simulation 1, generator 1, arithmetic 1, replay schema 1, protocol 1 | — |
| Tick rate | 120 Hz | bench 120 Hz P99 <ns> per tick (budget 0.5 ms); 60/240 Hz rows in the handoff |
| Catch-up / backlog | 32 ticks per pump; 250 ms (30 ticks); 31 ticks aborts `timingDiscontinuity` | baseline aborts <n>; 30-tick pump P99 <ns> vs 6.94 ms |
| Countdown / shot queue | 3 s; 256 shots, overflow aborts | — |
| Input accumulation | <Default / OffDuringRounds> | B4 − B3: callback → decision P99 <Δ>, presented lag <Δ> |
| Session boundary | `ISessionClient` in ClientCore; local adapter `LocalPracticeSession`; views see DTOs only | architecture and source-scan tests |
| Display and focus | a display change ends a running round as `failure`/`displayChanged`; focus loss as `focusLoss`; a countdown returns to the menu | smoke S7, S9; checklist D1–D6 |

## Consequences
After M7, changing a ruleset, version or limit needs a new ADR plus the version bump the parent's versioning rules call for. A rules change gets a new ruleset version and regenerated fixtures under it; the v1 fixtures stay as they are.
````
- [ ] **Step 3: Commit** — `docs: add ADRs locking the toolchain and the rules and session limits`

### Task 2: Phase 1 acceptance record

**Files:** Create `docs/phase_1_acceptance.md`

- [ ] **Step 1: Write the record.** One evidence link per item; nothing is ticked without one.
`docs/phase_1_acceptance.md`:
````markdown
# Phase 1 acceptance

Reviewed <date> at commit `<sha>`. Exit checklist from `Phase_1_Development_Plan.md` §7.3; verification matrix from §7.1.

## Exit checklist (§7.3)
| Item | Status | Evidence |
|---|---|---|
| Toolchain passes M0 and is pinned reproducibly | | manifest (M0 closed), `tools/godot-pins.json`, ADR 0001 |
| Both 60-second modes run menu → results in an exported Windows x64 build | | checklist E4, E10 |
| Hit/miss, expiry, restart, focus, deadline, zero-shot accuracy, replacement as specified | | Simulation tests, smoke S1–S10, checklist P1–P7, D1–D2 |
| Shared libraries build/test without the engine; scenes only present and route | | architecture tests, CI `test` |
| Golden fixtures: zero mismatches; version changes explicit | | `GoldenReplayTests`, ADR 0002 |
| Coordinate/UI input checks pass; no silent shot loss or click-through | | smoke S3, S9, S11; baseline "no silent loss" |
| History and configuration bests persist; corruption preserves data | | smoke S6, S8; checklist S1–S5, E5 |
| Release output runs on a clean machine; inventory excludes dev/server/research | | checklist E1–E8; `check-export` release report |
| Performance/input measurements name the hardware and budget changes | | `research/performance_baseline.md` |
| Every protection experiment has a result, reproduction and decision | | R0 + three R1 reports, experiment log |
| P2/P3 handoff records versions, boundaries, risks, estimates | | `docs/phase_1_handoff.md` |

## Verification matrix (§7.1)
| Area | How covered | Result / evidence |
|---|---|---|
| Geometry | automated | `GeometryTests` |
| Target generation/motion | automated | `GenerationAndMotionTests`, golden fixtures |
| Tick semantics | automated | `TimingAndOrderingTests`, `ScoringTests` |
| Scheduling (30/60/144/240 FPS, hitches, >250 ms) | automated | `SchedulingIndependenceTests`, `SessionSchedulingTests`, bench lag 31 |
| Replay | automated | `GoldenReplayTests`, `ReplayValidatorTests` |
| Contracts | automated | Protocol tests, `SessionShotTests` |
| Scene integration | automated + manual | smoke S1–S13; checklist P1–P7 |
| Display/input | automated + manual | smoke S9; checklist D7–D10 (D9, D10 not tested: <reason>) |
| Mouse sampling | manual + recorder | checklist D11; baseline B3/B4 |
| Persistence | automated + manual | persistence tests, smoke S6/S8; checklist S1–S5 |
| Export | automated + manual | `check-export` (CI), checklist E1–E10 |
| Architecture/distribution | automated | architecture tests, `check-export` assembly and file rules |

## Unresolved
| Item | Why open | Owner | Next step |
|---|---|---|---|
| D9 display matrix | only the built-in 2560×1600 panel | P6 | run on 1080p/1440p/4K/ultrawide hardware |
| D10 multi-monitor | no second monitor | P6 | run with two monitors |
| D11 polling rates | <if not run: rate not adjustable> | P4 | run B3 at 125/500/1000 Hz |
| <any not-met baseline decision or spike blocker> | | | |
````
- [ ] **Step 2: Commit** — `docs: add the Phase 1 acceptance record`

### Task 3: Handoff and research synthesis

**Files:** Create `docs/phase_1_handoff.md` · Modify `research/experiment_log.md`

- [ ] **Step 1: Write the handoff.**
`docs/phase_1_handoff.md`:
````markdown
# Phase 1 handoff (P2/P3)

## Bundle
| Item | Where |
|---|---|
| Pinned toolchain | `docs/toolchain-manifest.md`, `tools/godot-pins.json`, `global.json`, ADR 0001 |
| Source and builds | commit `<sha>`; baselines `artifacts/baselines/<debug id>/`, `<release id>/` (zip SHA-256 <…>, <…>); kept off-repo by the user at <location> |
| Public DTOs | piece A spec, "Data & API"; `shared/Protocol` |
| Rules snapshots and hashes | ADR 0002 |
| Golden replay corpus | `tests/fixtures/golden_rounds/` |
| Export allowlist | `tools/export_allowlist.json` |
| Bench and baseline | `research/performance_baseline.md`, `artifacts/bench/<id>.json` |
| Spike results | `research/export_inventory.md`, `nativeaot_feasibility.md`, `native_bridge.md`, `custom_template_pck_coverage.md` |
| P2 replay-trust requirements | piece A spec, recorded there |

## Boundaries to preserve
- **P2:** separate headless host and server-private target generation; connection-derived identity; validated inputs; authenticated encrypted transport before ranked play; server-produced immutable results. Sharing `shared/Simulation` replaces none of these.
- **P3:** versioned native ABI (`pa_bridge` pattern) and selective protected routines outside scoring, input and rendering hot paths; the `--m0-smoke` exported-property/signal fixture binds future protection; `IProtectionSession` is the seam.
- **P4:** evidence through a bounded sink (`IInputEvidenceSink`); an unprotected, missing or failed component is a status, never proof of cheating.
- **P5:** client observations stay separate from server decisions, labelled by provenance; Phase 1 samples support no detection-accuracy claim.
- **P6:** rerun release-equivalent replay, packaging (`check-export`), clean-machine and performance checks with the integrated systems.

## Risk register (updated)
| Risk | Status after Phase 1 | Next owner |
|---|---|---|
| Engine/runtime compatibility | <closed by M0 + ADR 0001> | — |
| Local code mistaken for trusted code | labels and storage unchanged; no uploader | P2 |
| Presented vs evaluated mismatch (moving target) | presented lag measured: <P99 ticks> | P2 |
| Custom templates/AOT absorbing schedule | boxed; <results> | P3 |
| Engine bindings breaking under protection | `--m0-smoke` fixture kept | P3 |
| Diagnostics hurting input | measured: <B3 − B1 process P99> | P4 |
| <new risks found in piece C> | | |

## Re-estimates
| Workstream | Parent estimate | Re-estimate | Why (measured) |
|---|---|---|---|
| P2 | 5–8 person-weeks | <…> | <e.g. per-tick cost 60/120/240 Hz, adapter boundary proven> |
| P3 | 16–30+ person-weeks | <…> | <AOT, native bridge and template outcomes> |
````
- [ ] **Step 2: Add the synthesis to the experiment log.** Append a `## Synthesis` section to `research/experiment_log.md` with one paragraph per experiment (R0, NativeAOT, native bridge, templates): what it changed in the plan, citing its report.
- [ ] **Step 3: Optional (user decides): issues.** Create GitHub issues from the unresolved table only on the user's go-ahead; otherwise leave the table as the record.
- [ ] **Step 4: Commit** — `docs: add the P2/P3 handoff and research synthesis`

### Task 4: Lock the manifest; README

**Files:** Modify `docs/toolchain-manifest.md`, `README.md`

- [ ] **Step 1: Lock the manifest.** Change the manifest's title to `# Toolchain manifest (locked)` and add after it: `Locked by ADR 0001 on <date>. Changing a pinned version, ruleset or limit needs a new ADR.`
- [ ] **Step 2: Link the documents.** In `README.md`:
  - In the piece C line, change `(M6–M7)` to `(M6–M7, complete)`.
  - Then add, after it:
```markdown
- [Phase 1 acceptance](docs/phase_1_acceptance.md) and [handoff](docs/phase_1_handoff.md) — exit checklist with evidence, unresolved items, boundaries and re-estimates for P2/P3.
- [Decisions](docs/decisions/) — ADR 0001 (engine, runtime, renderer) and ADR 0002 (rules, time, session boundary).
- [Research](research/) — threat model, R0 export inventory, R1 spike reports, performance baseline and experiment log.
```
  - Update the toolchain-manifest line to say M0 is complete and the manifest locked.
- [ ] **Step 3: Commit** — `docs: lock the toolchain manifest and link the Phase 1 documents`

### Task 5: Final verification (piece C)

**Files:** none

- [ ] **Step 1:** The whole "Verification (all of piece C)" list at the top of this plan passes on `main` after C4 merges.
- [ ] **Step 2:** Every §7.3 row in `docs/phase_1_acceptance.md` has an evidence link or sits in the unresolved table.
- [ ] **Step 3:** The README links resolve (`Test-Path` each relative link).

### Verification (piece C)

| Spec requirement | Branch / task |
|---|---|
| DevTools project, CLI and exit codes, the 80% gate, the architecture boundary | C1 / 1–3 |
| PCK reader (pinned layout, limits, encrypted/unsupported reported by value) | C1 / 1, 4 |
| Assembly rules: set, engine-free, denied references and types, optimized, case-exact `res://` | C1 / 2–3, 5 |
| File rules: exact lists, denied patterns win; PCK rules | C1 / 3–5 |
| Export pipeline rules 1–8, symbols archive, exported smoke, zip and preserve | C1 / 4 |
| `Optimize` for `ExportRelease`, golden fixtures unchanged | C1 / 5 |
| Pinned install, CI `godot` job, publisher checksums | C1 / 6 |
| Clean-machine procedure, E1–E10, M0 closed | C1 / 7 |
| R0 export exposure, tamper demonstrations, threat model, experiment log | C1 / 8 |
| Protection seam, guard, lifecycle | C2 / 1, 4, 5 (S12) |
| Launch options, histogram, recorder, shot timing, frame/pump stats, reports, archive | C2 / 2–3 |
| Godot probes, pump timing, router reports, accumulation | C2 / 4, 5 (S11, S13) |
| Bench and baseline report | C2 / 6 |
| Performance and input baseline B1–B4, decisions, D11 | C2 / 7 |
| Research isolation and R1 spikes, one report each | C3 / 1–4 |
| ADRs, acceptance, handoff, synthesis, manifest locked, README | C4 / 1–4 |
