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
    [InlineData(new[] { "inventory", "dir", "--config", "Debug", "--out", "x" }, "--config must be debug, release or nativeaot, got 'Debug'")]
    [InlineData(new[] { "inventory", "dir", "--config", "debug" }, "missing --out")]
    [InlineData(new[] { "check-export", "dir", "--config", "debug", "--allowlist", "rules.json", "--out", "report.json", "--inventory-out", "./report.json" }, "--out and --inventory-out must be different files")]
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
    public void Invalid_argument_values_exit_2_without_usage()
    {
        using var dir = new TempDir();
        FakeExport.Create(dir);

        (int code, _, string err) = Run("inventory", dir.Path, "--config", "debug", "--out", "");

        Assert.Equal(Cli.UsageOrIo, code);
        Assert.StartsWith("error: ", err, System.StringComparison.Ordinal);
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
        Assert.Equal("10 files", output.Split(',')[0]);
        Assert.EndsWith("PCK 3 entries\n", output.Replace("\r\n", "\n", System.StringComparison.Ordinal), System.StringComparison.Ordinal);
        string json = File.ReadAllText(outFile);
        Assert.DoesNotContain("\r", json, System.StringComparison.Ordinal);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.Equal("20261121T000000Z-abc1234", doc.RootElement.GetProperty("buildId").GetString());
        Assert.Equal(10, doc.RootElement.GetProperty("fileCount").GetInt32());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Check_export_can_save_the_checked_inventory_even_on_a_violation(bool extraFile)
    {
        using var dir = new TempDir();
        using var work = new TempDir();
        FakeExport.Create(dir);
        string allowlist = Path.Combine(work.Path, "allowlist.json");
        DevJson.Write(allowlist, FakeExport.Allowlist(dir, "debug"));
        if (extraFile)
        {
            dir.File("extra.txt", "extra");
        }

        string standalone = Path.Combine(work.Path, "standalone.json");
        string inventory = Path.Combine(work.Path, "checked.json");
        string report = Path.Combine(work.Path, "report.json");
        Assert.Equal(Cli.Pass, Run("inventory", dir.Path, "--config", "debug", "--out", standalone, "--build-id", "b1").Code);
        (int code, string output, string error) = Run("check-export", dir.Path, "--config", "debug", "--allowlist", allowlist,
            "--out", report, "--inventory-out", inventory, "--build-id", "b1");

        Assert.Empty(error);
        Assert.Equal(extraFile ? Cli.CheckFailed : Cli.Pass, code);
        Assert.Equal(File.ReadAllText(standalone), File.ReadAllText(inventory));
        Assert.Contains("PCK 3 entries", output, System.StringComparison.Ordinal);
        ExportCheckReport result = DevJson.Read<ExportCheckReport>(report, 4096);
        Assert.Equal("b1", result.BuildId);
        Assert.Equal("debug", result.Config);
        Assert.Equal(!extraFile, result.Passed);
        if (extraFile)
        {
            Violation violation = Assert.Single(result.Violations);
            Assert.Equal(("files.unexpected", "extra.txt"), (violation.Rule, violation.Path));
        }
        else
        {
            Assert.Empty(result.Violations);
        }
    }

    [Fact]
    public void Native_check_uses_the_supplied_build_record_when_saving_the_inventory()
    {
        using var dir = new TempDir();
        using var work = new TempDir();
        string pck = dir.File("PrecisionArena.pck", bytes: FakeExport.DefaultPck().Build());
        string hash = ExportInventory.Sha256Of(pck);
        work.File("native-build.json", $$"""
            {
                "buildId": "b1",
                "outputs": { "PrecisionArena.pck": "{{hash}}" },
                "inputs": {}
            }
            """);
        string allowlist = Path.Combine(work.Path, "allowlist.json");
        DevJson.Write(allowlist, FakeExport.DefaultAllowlist());
        string inventory = Path.Combine(work.Path, "inventory.json");
        string report = Path.Combine(work.Path, "report.json");

        (int code, _, string error) = Run("check-export", dir.Path, "--config", "nativeaot", "--allowlist", allowlist,
            "--out", report, "--inventory-out", inventory, "--build-id", "b1", "--native-inputs", work.Path);

        Assert.Empty(error);
        Assert.Equal(Cli.CheckFailed, code);
        ExportInventory saved = DevJson.Read<ExportInventory>(inventory, 4096);
        Assert.Equal(("nativeaot", "b1"), (saved.Config, saved.BuildId));
        InventoryFile file = Assert.Single(saved.Files);
        Assert.Equal(("PrecisionArena.pck", hash), (file.Path, file.Sha256));
        ExportCheckReport result = DevJson.Read<ExportCheckReport>(report, 4096);
        Assert.Equal((saved.Config, saved.BuildId, false), (result.Config, result.BuildId, result.Passed));
        // The record matches the PCK. The missing linker assemblies must still fail inspection.
        Assert.DoesNotContain(result.Violations, v => v.Rule == "native.evidence");
        Assert.Contains(result.Violations, v => v.Rule == "assemblies.set" && v.Path == "PrecisionArena.Client");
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
        Assert.Contains("CHECK FAIL debug: 10 violation(s)", failOut, System.StringComparison.Ordinal);

        (int updateCode, string updateOut, _) = Run("allowlist-update", dir.Path, "--config", "debug", "--allowlist", allowlist);
        Assert.Equal(Cli.Pass, updateCode);
        Assert.StartsWith("debug: 10 files (10 added, 0 removed)", updateOut, System.StringComparison.Ordinal);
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
