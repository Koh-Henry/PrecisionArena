using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using PrecisionArena.ClientCore;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public sealed class SignedPackageTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        _key.Dispose();
        _dir.Dispose();
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("loopback")]
    [InlineData("hosted")]
    public void Signed_profile_still_requires_the_preserved_game_expected_policy_and_approved_endpoint(string kind)
    {
        string publicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
        var trust = new PackageTrust("test", kind, publicKey, "");
        string stage = Path.Combine(_dir.Path, "stage");
        string baseline = Path.Combine(_dir.Path, "baseline.zip");
        string archive = Path.Combine(_dir.Path, "package.zip");
        string host = kind == "hosted" ? "game.example.test" : "127.0.0.1";
        string pin = new('a', 64);
        var endpoint = kind == "offline" ? null : new RankedServerEndpoint(host, 7443, pin);
        Directory.CreateDirectory(Path.Combine(stage, PackageManifest.Library));
        string FileAt(string file) => Path.Combine(stage, file);
        foreach (var file in new[] { "PrecisionArena.exe", "PrecisionArena.pck", PackageManifest.Client })
            File.WriteAllText(FileAt(file), "game");
        ZipFile.CreateFromDirectory(stage, baseline);
        foreach (string path in PackageManifest.Paths(kind).Where(f => !File.Exists(FileAt(f))))
            File.WriteAllText(FileAt(path), path switch
            {
                "ranked_server.json" => $$"""{"host":"{{host}}","port":7443,"pin":"{{pin}}","buildId":"test"}""",
                "steam_appid.txt" => "480",
                _ => path,
            });

        void Package(bool sign = true)
        {
            if (sign)
            {
                var bytes = PackageManifest.Create(trust, stage);
                File.WriteAllBytes(FileAt(PackageManifest.Name), bytes);
                File.WriteAllBytes(FileAt(PackageManifest.Signature), _key.SignData(bytes, HashAlgorithmName.SHA256));
            }
            File.Delete(archive);
            ZipFile.CreateFromDirectory(stage, archive);
        }

        static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(text)));
        bool Valid(string? sdk = null, string? policy = null, PackageTrust? expected = null, RankedServerEndpoint? server = null) =>
            RankedPackage.CheckSigned(archive, baseline, expected ?? trust, policy ?? Digest(PackageManifest.Policy),
                server ?? endpoint, sdk ?? Digest("steam_api64.dll")).Count == 0;

        Package();
        Assert.True(Valid());
        Assert.False(Valid(policy: Digest("other")));
        Assert.False(Valid(expected: trust with { BuildId = "other" }));
        Assert.False(Valid(expected: trust with { Kind = kind == "loopback" ? "hosted" : "loopback" }));
        Assert.NotEmpty(RankedPackage.Check(archive, baseline, "test"));
        if (endpoint is not null)
        {
            Assert.False(Valid(sdk: Digest("other")));
            Assert.False(Valid(server: endpoint with { Port = 8443 }));
        }

        File.WriteAllText(FileAt("THIRD-PARTY-NOTICES.txt"), "edit");
        Package(false);
        Assert.False(Valid());
        Package();
        Assert.True(Valid());
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update)) zip.CreateEntry("../outside");
        Assert.False(Valid());
        Package();
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update)) zip.CreateEntry("PACKAGE.sig");
        Assert.False(Valid());
        File.WriteAllText(FileAt("PrecisionArena.pck"), "edit");
        Package();
        Assert.False(Valid());
    }
}
