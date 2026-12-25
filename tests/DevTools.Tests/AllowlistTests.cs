using System;
using System.IO;
using System.Linq;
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
        Assert.Equal(new[] { "SmokeTest", "ManualSessionClock", "FixedSessionEntropy", "SmokeRankedEnvironment" }, allowlist.Assemblies.ReleaseDeniedTypes);
        Assert.Contains("res://diagnostics/**", allowlist.Pck.Denied);
    }

    [Theory]
    [InlineData("debug")]
    [InlineData("release")]
    public void Ranked_exports_require_both_adapters_and_managed_dependencies(string config)
    {
        ExportAllowlist allowlist = FakeExport.DefaultAllowlist();
        var files = allowlist.FilesFor(config);
        Assert.Contains($"{FakeExport.Data}/Steamworks.NET.dll", files);
        Assert.Contains($"{FakeExport.Data}/BouncyCastle.Cryptography.dll", files);
        foreach (string adapter in new[] { "PrecisionArena.ClientCore.Channel", "PrecisionArena.ClientCore.Steam" })
        {
            Assert.Contains(adapter, allowlist.Assemblies.Expected);
            Assert.Contains(adapter, allowlist.Assemblies.EngineFree);
            Assert.Contains($"{FakeExport.Data}/{adapter}.dll", files);
            Assert.Equal(config == "debug", files.Contains($"{FakeExport.Data}/{adapter}.pdb"));
        }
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
