using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public sealed class RankedPackageTests : IDisposable
{
    private const string Build = "20261221T000000Z-abc1234";
    private const string Config = "ranked_server.json";
    private static readonly string Pin = new('a', 64);
    private static readonly string FakeDigest = Convert.ToHexStringLower(SHA256.HashData("fake sdk"u8));
    private static readonly (string Path, string Text)[] Game =
    [
        ("PrecisionArena.exe", "app"),
        ("PrecisionArena.pck", "pck"),
        ("data_game/Game.dll", "game"),
    ];

    private readonly TempDir _dir = new();
    private readonly List<(string Path, string Text)> _files =
    [
        .. Game,
        ("HOW-TO-PLAYTEST.txt", "guide"),
        ("Run with diagnostics.bat", "launcher"),
        ("THIRD-PARTY-NOTICES.txt", "notices"),
        ("steam_api64.dll", "fake sdk"),
        ("steam_appid.txt", "480"),
        (Config, $$"""{"host":"127.0.0.1","port":7443,"pin":"{{Pin}}","buildId":"{{Build}}"}"""),
    ];

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Ranked_package_keeps_only_verified_files()
    {
        var valid = Check(_files);
        var badHash = Check(Replace("steam_api64.dll", "other sdk"));
        var unexpectedPfx = Check([.. _files, ("server.pfx", "private")]);
        var changedGameFile = Check(Replace("data_game/Game.dll", "edit")); // Same length as the original.

        Assert.Empty(valid);
        Assert.Contains(badHash, v => v.Path == "steam_api64.dll");
        Assert.NotEmpty(unexpectedPfx);
        Assert.NotEmpty(changedGameFile);
    }

    [Theory]
    [InlineData("PrecisionArena.pck")]
    [InlineData("data_game/Game.dll")]
    [InlineData("HOW-TO-PLAYTEST.txt")]
    [InlineData("Run with diagnostics.bat")]
    [InlineData("THIRD-PARTY-NOTICES.txt")]
    [InlineData("steam_api64.dll")]
    [InlineData("steam_appid.txt")]
    [InlineData(Config)]
    public void Missing_files_fail(string path) =>
        Assert.Contains(Check(_files.Where(f => f.Path != path)), v => v.Path == path);

    [Theory]
    [InlineData("PrecisionArena.exe")]
    [InlineData("precisionarena.exe")]
    [InlineData("STEAM_API64.DLL")]
    [InlineData("../escape")]
    [InlineData(@"data_game\..\escape")]
    [InlineData("logs/game.log")]
    [InlineData("extra.exe")]
    public void Duplicates_aliases_and_extras_fail(string path) =>
        Assert.NotEmpty(Check([.. _files, (path, "extra")]));

    [Fact]
    public void Baseline_cannot_authorize_traversal_or_case_aliases()
    {
        foreach (var entry in new[] { ("../escape", "text"), ("precisionarena.exe", "app") })
        {
            Assert.NotEmpty(RankedPackage.Check(Zip([.. _files, entry]), Zip([.. Game, entry]), Build, FakeDigest));
        }
    }

    [Fact]
    public void An_approved_build_id_cannot_authorize_a_different_endpoint()
    {
        string json = _files.Single(f => f.Path == Config).Text;
        var expected = new PrecisionArena.ClientCore.RankedServerEndpoint("127.0.0.1", 7443, Pin);
        foreach (string changed in new[] { json.Replace("7443", "8443"), json.Replace("127.0.0.1", "127.0.0.2"), json.Replace(Pin, new string('b', 64)) })
        {
            var violations = RankedPackage.Check(Zip(Replace(Config, changed)), Zip(Game), Build, FakeDigest, expected);
            Assert.Contains(violations, v => v.Rule == "ranked.endpoint");
        }
    }

    [Fact]
    public void Endpoint_build_and_app_id_must_match()
    {
        string json = _files.Single(f => f.Path == Config).Text;
        Assert.NotEmpty(Check(Replace(Config, json.Replace(Pin, "bad", StringComparison.Ordinal))));
        Assert.NotEmpty(Check(Replace(Config, json.Replace(Build, "dev", StringComparison.Ordinal))));
        Assert.NotEmpty(Check(Replace("steam_appid.txt", "481")));
    }

    [Fact]
    public void Cli_enforces_the_manifest_digest_and_requires_the_baseline_and_build()
    {
        string[] args = ["check-ranked-package", Zip(_files), "--baseline", Zip(Game), "--build-id", Build];
        using var output = new StringWriter();
        Assert.Equal(Cli.CheckFailed, Cli.Run(args, output, TextWriter.Null));
        Assert.Contains("steam_api64.dll", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(Cli.UsageOrIo, Cli.Run(args[..4], TextWriter.Null, TextWriter.Null));
        Assert.Equal(Cli.UsageOrIo, Cli.Run([.. args[..2], .. args[4..]], TextWriter.Null, TextWriter.Null));
        Assert.Equal(Cli.UsageOrIo, Cli.Run([.. args, "--digest", FakeDigest], TextWriter.Null, TextWriter.Null));
        Assert.Equal(Cli.UsageOrIo, Cli.Run([.. args, "--host", "127.0.0.1"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(Cli.UsageOrIo, Cli.Run([.. args, "--port", "65536"], TextWriter.Null, TextWriter.Null));
        using var mismatch = new StringWriter();
        Assert.Equal(Cli.CheckFailed, Cli.Run([.. args, "--host", "127.0.0.1", "--port", "7444", "--pin", Pin], mismatch, TextWriter.Null));
        Assert.Contains("ranked.endpoint", mismatch.ToString(), StringComparison.Ordinal);
    }

    private IEnumerable<(string, string)> Replace(string path, string text) =>
        _files.Select(f => f.Path == path ? (path, text) : f);

    private IReadOnlyList<Violation> Check(IEnumerable<(string, string)> files) =>
        RankedPackage.Check(Zip(files), Zip(Game), Build, FakeDigest);

    private string Zip(IEnumerable<(string Path, string Text)> files)
    {
        string path = Path.Combine(_dir.Path, Path.GetRandomFileName());
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var file in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(file.Path).Open());
            writer.Write(file.Text);
        }

        return path;
    }
}
