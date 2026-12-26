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
    public void Native_export_rejects_managed_substitution_private_material_and_missing_build_evidence()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir, FakeExport.DefaultPck()
            .Add("diagnostics/SmokeTest.Ranked.cs", "\n")
            .Add("private.map", "map")
            .Add("tests/fixture.json", "{}"), withPdb: true);
        dir.File("private.map", "map");
        dir.File("server.pfx", "secret");

        List<string> rules = Rules(Check(dir, "nativeaot", FakeExport.DefaultAllowlist()));

        Assert.Contains($"native.image {FakeExport.Data}/PrecisionArena.Client.dll", rules);
        Assert.Contains("native.image PrecisionArena.exe", rules);
        Assert.Contains("native.evidence test", rules);
        Assert.Contains($"files.unexpected {FakeExport.Data}/PrecisionArena.Simulation.dll", rules);
        Assert.Contains($"files.denied {FakeExport.Data}/PrecisionArena.Client.pdb", rules);
        Assert.Contains("files.denied private.map", rules);
        Assert.Contains("files.denied server.pfx", rules);
        Assert.Contains("pck.denied res://diagnostics/SmokeTest.Ranked.cs", rules);
        Assert.Contains("pck.denied res://private.map", rules);
        Assert.Contains("pck.denied res://tests/fixture.json", rules);
    }

    [Fact]
    public void Native_build_binds_all_inputs_and_applies_the_release_checks_before_linking()
    {
        using var dir = new TempDir();
        using var inputs = new TempDir();
        FakeExport.Create(dir);
        foreach (string source in Directory.GetFiles(Path.Combine(dir.Path, FakeExport.Data), "PrecisionArena.*.dll"))
        {
            File.Copy(source, Path.Combine(inputs.Path, Path.GetFileName(source)));
        }

        var inventory = ExportInventory.Build(dir.Path, "nativeaot", "test");
        var rules = FakeExport.DefaultAllowlist();
        var outputs = inventory.Files.ToDictionary(f => f.Path, f => f.Sha256);
        var hashes = Directory.GetFiles(inputs.Path).ToDictionary(p => Path.GetFileName(p), ExportInventory.Sha256Of);
        DevJson.Write(Path.Combine(inputs.Path, "native-build.json"), new { buildId = "test", outputs, inputs = hashes });

        // The fixture is deliberately managed, with a smoke type and a wrong-case scene path.
        var result = ExportChecker.Check(dir.Path, inventory, rules, inputs.Path);
        Assert.DoesNotContain(result.Violations, v => v.Rule == "native.evidence");
        Assert.Contains(result.Violations, v => v.Rule == "assemblies.deniedType");
        Assert.Contains(result.Violations, v => v.Rule == "assemblies.resourcePath");
        Assert.Contains(ExportChecker.Check(dir.Path, inventory with { BuildId = "wrong" }, rules, inputs.Path).Violations,
            v => v.Rule == "native.evidence");

        File.Delete(Path.Combine(inputs.Path, "PrecisionArena.Protocol.dll"));
        var incomplete = ExportChecker.Check(dir.Path, inventory, rules, inputs.Path);
        Assert.Contains(incomplete.Violations, v => v.Rule == "native.evidence");
        Assert.Contains(incomplete.Violations, v => v.Rule == "assemblies.set" && v.Path == "PrecisionArena.Protocol");
    }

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

    [Theory]
    [InlineData("debug")]
    [InlineData("release")]
    public void Missing_ranked_dependencies_and_extra_libraries_fail_the_export(string config)
    {
        using var dir = new TempDir();
        FakeExport.Create(dir);
        ExportAllowlist allowlist = FakeExport.Allowlist(dir, config);
        File.Delete(Path.Combine(dir.Path, FakeExport.Data, "BouncyCastle.Cryptography.dll"));
        File.Delete(Path.Combine(dir.Path, FakeExport.Data, "Steamworks.NET.dll"));
        dir.File($"{FakeExport.Data}/unexpected.dll", "extra");
        dir.File("steam_api64.dll", "native");

        List<string> rules = Rules(Check(dir, config, allowlist));

        Assert.Contains($"files.missing {FakeExport.Data}/BouncyCastle.Cryptography.dll", rules);
        Assert.Contains($"files.missing {FakeExport.Data}/Steamworks.NET.dll", rules);
        Assert.Contains($"files.unexpected {FakeExport.Data}/unexpected.dll", rules);
        Assert.Contains("files.denied steam_api64.dll", rules);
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
        Assert.Equal(debugLibraries ? 5 : 0, report.Violations.Count(v => v.Rule == "assemblies.unoptimized"));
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
