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
        AssertViolation(badHash, "steam.sha256", "steam_api64.dll");
        AssertViolation(unexpectedPfx, "files.unexpected", "server.pfx");
        AssertViolation(changedGameFile, "files.changed", "data_game/Game.dll");
    }

    [Theory]
    [InlineData("PrecisionArena.exe")]
    [InlineData("PrecisionArena.pck")]
    [InlineData("data_game/Game.dll")]
    [InlineData("HOW-TO-PLAYTEST.txt")]
    [InlineData("Run with diagnostics.bat")]
    [InlineData("THIRD-PARTY-NOTICES.txt")]
    [InlineData("steam_api64.dll")]
    [InlineData("steam_appid.txt")]
    [InlineData(Config)]
    public void Missing_files_fail(string path) =>
        AssertViolation(Check(_files.Where(f => f.Path != path)), "files.missing", path);

    [Theory]
    [InlineData("PrecisionArena.exe", "files.duplicate")]
    [InlineData("STEAM_API64.DLL", "files.duplicate")]
    [InlineData("logs/game.log", "files.unexpected")]
    [InlineData("extra.exe", "files.unexpected")]
    public void Duplicates_aliases_and_extras_fail(string path, string rule) =>
        AssertViolation(Check([.. _files, (path, "extra")]), rule, path);

    [Theory]
    [InlineData("../escape", "files.path")]
    [InlineData(@"data_game\..\escape", "files.path")]
    [InlineData(@"data_game\extra.dll", "files.path")]
    [InlineData("C:/escape", "files.path")]
    [InlineData("/rooted", "files.path")]
    [InlineData("data_game/./extra.dll", "files.path")]
    [InlineData("data_game./extra.dll", "files.path")]
    [InlineData("data_game/extra.dll ", "files.path")]
    [InlineData("precisionarena.exe", "files.duplicate")]
    public void Both_archives_reject_the_same_invalid_entry(string path, string rule)
    {
        var entry = (path, "extra");
        AssertViolation(Check([.. _files, entry]), rule, path);
        var violations = RankedPackage.Check(Zip([.. _files, entry]), Zip([.. Game, entry]), Build, FakeDigest);
        Assert.Equal(new[] { (rule, path), (rule, path) }, violations.Select(v => (v.Rule, v.Path)));
    }

    [Fact]
    public void An_approved_build_id_cannot_authorize_a_different_endpoint()
    {
        string json = _files.Single(f => f.Path == Config).Text;
        var expected = new PrecisionArena.ClientCore.RankedServerEndpoint("127.0.0.1", 7443, Pin);
        Assert.Empty(RankedPackage.Check(Zip(_files), Zip(Game), Build, FakeDigest, expected));
        foreach (string changed in new[] { json.Replace("7443", "8443"), json.Replace("127.0.0.1", "127.0.0.2"), json.Replace(Pin, new string('b', 64)) })
        {
            var violations = RankedPackage.Check(Zip(Replace(Config, changed)), Zip(Game), Build, FakeDigest, expected);
            AssertViolation(violations, "ranked.endpoint", Config);
        }
    }

    [Fact]
    public void Endpoint_build_and_app_id_must_match()
    {
        string json = _files.Single(f => f.Path == Config).Text;
        AssertViolation(Check(Replace(Config, json.Replace(Pin, "bad", StringComparison.Ordinal))), "ranked.config", Config);
        AssertViolation(Check(Replace(Config, json.Replace(Build, "dev", StringComparison.Ordinal))), "ranked.buildId", Config);
        AssertViolation(Check(Replace("steam_appid.txt", "481")), "steam.appId", "steam_appid.txt");
    }

    [Fact]
    public void Cli_enforces_the_manifest_digest_and_requires_the_baseline_and_build()
    {
        string[] args = ["check-ranked-package", Zip(_files), "--baseline", Zip(Game), "--build-id", Build];
        using var output = new StringWriter();
        Assert.Equal(Cli.CheckFailed, Cli.Run(args, output, TextWriter.Null));
        Assert.Contains("VIOLATION steam.sha256 steam_api64.dll:", output.ToString(), StringComparison.Ordinal);
        AssertUsageError(args[..4], "missing --build-id");
        AssertUsageError([.. args[..2], .. args[4..]], "missing --baseline");
        AssertUsageError([.. args, "--digest", FakeDigest], "unknown option '--digest'");
        AssertUsageError([.. args, "--host", "127.0.0.1"], "missing --port");
        AssertUsageError([.. args, "--port", "65536"], "invalid --port");
        using var mismatch = new StringWriter();
        Assert.Equal(Cli.CheckFailed, Cli.Run([.. args, "--host", "127.0.0.1", "--port", "7444", "--pin", Pin], mismatch, TextWriter.Null));
        Assert.Contains($"VIOLATION ranked.endpoint {Config}:", mismatch.ToString(), StringComparison.Ordinal);
    }

    private static void AssertUsageError(string[] args, string reason)
    {
        using var error = new StringWriter();
        Assert.Equal(Cli.UsageOrIo, Cli.Run(args, TextWriter.Null, error));
        Assert.StartsWith($"error: {reason}{Environment.NewLine}", error.ToString(), StringComparison.Ordinal);
    }

    private static void AssertViolation(IReadOnlyList<Violation> violations, string rule, string path)
    {
        Violation violation = Assert.Single(violations);
        Assert.Equal((rule, path), (violation.Rule, violation.Path));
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
