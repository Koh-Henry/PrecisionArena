using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public sealed class PackageIntegrityTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("pa-package-");
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private PackageTrust Trust => new("build-1", "offline", Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()), "");
    private string PathOf(string file) => Path.Combine(_directory.FullName, file);

    [Fact]
    public void Missing_policy_does_not_hide_differences_or_block_practice()
    {
        Stage(Trust);
        File.Delete(PathOf(PackageManifest.Policy));
        using var guard = new ProtectionGuard(new FixedSession(Check()), _ => { });
        Assert.Equal("files_changed", guard.Status.Claim);
        Assert.Null(guard.Status.Repair);
        guard.BeginRound(42);
        guard.EndRound(42);
        Assert.Equal("Some game files are missing or changed. Extract a fresh copy into an empty folder. You can still practice.", guard.TakeMenuWarning());
        Assert.Null(guard.TakeMenuWarning());

        File.WriteAllBytes(PathOf(PackageManifest.Signature), new byte[64]);
        Assert.Equal("check_unavailable", Check().Claim);
    }

    private ProtectionStatus Check() => PackageInspection.Check(_directory.FullName, Trust, CancellationToken.None);

    [Theory]
    [InlineData("PrecisionArena.pck")]
    [InlineData(PackageManifest.Client)]
    [InlineData("Run with diagnostics.bat")]
    [InlineData(PackageManifest.Policy)]
    public void A_known_difference_beats_an_unreadable_file_and_unrelated_user_data_is_ignored(string name)
    {
        Stage(Trust);
        using var denyRead = File.Open(PathOf("HOW-TO-PLAYTEST.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var policy = name == PackageManifest.Policy ? null :
            File.Open(PathOf(PackageManifest.Policy), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        File.WriteAllText(PathOf("practice_history_v1.json"), "ignored");
        Directory.CreateDirectory(PathOf("saves"));
        File.WriteAllText(PathOf("saves/ignored.exe"), "ignored");
        if (policy is not null) Assert.Equal("check_unavailable", Check().Claim);
        File.WriteAllText(PathOf(name), new string('x', name.Length));
        var check = Check();
        Assert.Equal("files_changed", check.Claim);
        Assert.Null(check.Repair);
    }

    [Theory]
    [InlineData("extra.exe")]
    [InlineData(PackageManifest.Library + "/OTHER.DLL")]
    public void Unexpected_executables_are_only_checked_in_controlled_directories(string path)
    {
        Stage(Trust);
        using var policy = File.Open(PathOf(PackageManifest.Policy), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        File.WriteAllText(PathOf(path), "unknown");
        Assert.Equal("files_changed", Check().Claim);
    }

    [Fact]
    public void A_different_signed_build_never_activates_its_module()
    {
        Stage(Trust with { BuildId = "build-2" });
        var check = Check();
        Assert.Equal("files_changed", check.Claim);
        Assert.Equal("wrong_version", check.Detail);
        Assert.Null(check.Repair);
    }

    private sealed class FixedSession(ProtectionStatus status) : IProtectionSession
    {
        public ProtectionStatus Status => status;
        public void Initialize() { }
        public void BeginRound(long id) { }
        public void EndRound(long id) { }
        public void Dispose() { }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Timeout_or_shutdown_discards_late_completions(bool dispose)
    {
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new PackageSession(async _ =>
        {
            await finish.Task;
            returned.SetResult();
            return UnprotectedSession.UnprotectedStatus;
        }, TimeSpan.FromMilliseconds(dispose ? 5000 : 80));
        session.Initialize();
        Assert.Equal("checking", session.Status.Claim);
        if (dispose) session.Dispose();
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        finish.SetResult();
        await returned.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(dispose ? "checking" : "check_unavailable", session.Status.Claim);
    }

    [Fact]
    public void Even_a_valid_signature_cannot_extend_the_layout_or_the_work_budget()
    {
        string text = Encoding.ASCII.GetString(Stage(Trust));
        foreach (string invalid in new[] { "../game", @"C:\copy", "/path", "game:stream", "Game.", "CON", PackageManifest.Policy, "PA_POLICY.DLL" })
            Reject(text.Replace("PrecisionArena.exe", invalid));
        Reject(text.Replace("abi-1", "abi-2"));
        Reject(text.Replace("|1|build", "|2|build"));
        Reject(text.Replace("policy-1", "policy-2"));
        Reject(text.Replace("PrecisionArena.exe|18|", "PrecisionArena.exe|999999999|"));
        Reject(text + new string('x', 4096));

        void Reject(string value)
        {
            Assert.NotEqual(text, value);
            var bytes = Encoding.ASCII.GetBytes(value);
            Assert.Throws<InvalidDataException>(() =>
                PackageManifest.Authenticate(Trust, bytes, _key.SignData(bytes, HashAlgorithmName.SHA256)));
        }
    }

    [Fact]
    public void A_signed_export_cannot_change_endpoint_build_or_pin_through_local_config()
    {
        string pin = new('a', 64);
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes($"127.0.0.1|7443|{pin}")));
        var trust = Trust with { Kind = "loopback", EndpointDigest = digest };
        var config = new RankedConfig(new("127.0.0.1", 7443, pin), Trust.BuildId);
        string path = PathOf("ranked_server.json");
        string json = $$"""{"host":"127.0.0.1","port":7443,"pin":"{{pin}}","buildId":"build-1"}""";
        File.WriteAllText(path, json);
        Assert.Equal(config, RankedConfig.ReadPinned(_directory.FullName, trust));
        Assert.Throws<InvalidDataException>(() => RankedConfig.ReadPinned(_directory.FullName, Trust));
        foreach (string changed in new[] { json.Replace("build-1", "other"), json.Replace("127.0.0.1", "127.0.0.2"),
                     json.Replace("7443", "8443"), json.Replace(pin, new string('b', 64)) })
        {
            File.WriteAllText(path, changed);
            Assert.Throws<InvalidDataException>(() => RankedConfig.ReadPinned(_directory.FullName, trust));
        }
    }

    public void Dispose()
    {
        _key.Dispose();
        _directory.Delete(true);
    }

    private byte[] Stage(PackageTrust trust)
    {
        foreach (string file in PackageManifest.Paths(trust.Kind))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(file))!);
            File.WriteAllText(PathOf(file), file);
        }

        var bytes = PackageManifest.Create(trust, _directory.FullName);
        Sign(bytes);
        return bytes;
    }

    private void Sign(byte[] bytes)
    {
        File.WriteAllBytes(PathOf(PackageManifest.Name), bytes);
        File.WriteAllBytes(PathOf(PackageManifest.Signature), _key.SignData(bytes, HashAlgorithmName.SHA256));
    }

    [Fact]
    public void Signed_inventory_is_repeatable_and_authenticates_every_predefined_file()
    {
        var bytes = Stage(Trust);
        Assert.Equal(bytes, PackageManifest.Create(Trust, _directory.FullName));
        var signature = File.ReadAllBytes(PathOf(PackageManifest.Signature));
        var inventory = PackageManifest.Authenticate(Trust, bytes, signature);
        Assert.Equal(7, inventory.Files.Count);
        Assert.False(inventory.WrongVersion);
        Assert.True(PackageManifest.Authenticate(Trust with { BuildId = "build-2" }, bytes, signature).WrongVersion);
        Assert.Throws<InvalidDataException>(() => PackageManifest.Authenticate(Trust, [.. bytes, 0], signature));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<InvalidDataException>(() => PackageManifest.Authenticate(
            Trust with { PublicKey = Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()) }, bytes, signature));
    }
}
