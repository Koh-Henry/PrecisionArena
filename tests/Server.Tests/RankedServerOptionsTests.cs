using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using PrecisionArena.Server;
using PrecisionArena.Tests;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class RankedServerOptionsTests
{
    private static readonly (string Name, int Value)[] Spec =
    [
        ("Port", 7443),
        ("MaxTcpConnections", 96),
        ("MaxTcpConnectionsPerAddress", 8),
        ("TlsHandshakeTimeoutMs", 10000),
        ("MinFreeDiskMb", 1024),
        ("RoundStartBurst", 10),
        ("RoundStartIntervalMs", 3000),
        ("StoreWatchIntervalMs", 1000),
        ("MaxConnections", 64),
        ("MaxConnectionsPerAddress", 4),
        ("MaxRounds", 32),
        ("MaxMessagesPerSecond", 40),
        ("MaxShotsPerSecond", 20),
        ("MaxShotsPerRound", 1500),
        ("ShutdownDrainMs", 70000),
        ("StatsIntervalMs", 60000),
        ("ChannelMaxUnverifiedPerAddressPerSecond", 10),
        ("HelloTimeoutMs", 5000),
        ("VerifyTimeoutMs", 10000),
        ("PongTimeoutMs", 3000),
        ("OutboxCapacity", 256),
        ("ChannelSwitchWindowMs", 10000),
        ("KeepAliveIntervalMs", 5000),
        ("KeepAliveTimeoutMs", 15000),
    ];

    // Enumerate the required numeric options so a newly added one must appear in the table too.
    private static void AssertLimits(RankedServerOptions options)
    {
        var actual = typeof(RankedServerOptions).GetProperties()
            .Where(p => p.PropertyType == typeof(int))
            .Select(p => (p.Name, Value: (int)p.GetValue(options)!));
        Assert.Equal(Spec.OrderBy(limit => limit.Name), actual.OrderBy(limit => limit.Name));
    }

    [Fact]
    public void RankedServerOptions_defaults_match_the_spec()
    {
        var options = new RankedServerOptions();
        AssertLimits(options);
        Assert.False(options.RequireExistingDatabase);
        Assert.True(options.ChannelEnabled);
        Assert.Null(options.ChannelPort);
        Assert.Null(options.ChannelAdvertisedPort);
    }

    [Fact]
    public void The_shipped_appsettings_bind_to_the_same_limits()
    {
        var path = Path.Combine(TestRepository.FindRoot(), "server", "PrecisionArena.Server", "appsettings.json");
        var section = new ConfigurationBuilder().AddJsonFile(path, optional: false).Build().GetSection("Ranked");

        // A key missing from the file would bind to the default and match by accident, so each must be present.
        foreach (var (name, _) in Spec)
        {
            Assert.True(section[name] is not null, $"appsettings.json has no Ranked:{name}.");
        }

        var bound = section.Get<RankedServerOptions>();
        Assert.NotNull(bound);
        AssertLimits(bound);
        Assert.NotNull(section[nameof(bound.RequireExistingDatabase)]);
        Assert.False(bound.RequireExistingDatabase);
        Assert.NotNull(section[nameof(bound.ChannelEnabled)]);
        Assert.True(bound.ChannelEnabled);
        Assert.Null(bound.ChannelPort);
        Assert.Null(bound.ChannelAdvertisedPort);
    }

    [Fact]
    public async Task Host_build_rejects_invalid_limits_before_any_connection()
    {
        using var key = ECDsa.Create();
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddHours(-1), now.AddHours(1));

        // Zero selects ephemeral listening ports, aborts immediately on drain and disables the disk reserve.
        var valid = new RankedServerOptions
        {
            ChannelEnabled = false, Port = 0, ChannelPort = 0, ShutdownDrainMs = 0, MinFreeDiskMb = 0,
        };
        await using var host = RankedServerHost.Build(valid, certificate, new UnusedVerifier(), new InMemoryRoundStore());

        foreach (var (name, _) in Spec)
        {
            Reject(name, name is "Port" or "ShutdownDrainMs" or "MinFreeDiskMb" ? -1 : 0);
        }

        Reject(nameof(valid.Port), 65536);
        Reject(nameof(valid.ChannelPort), -1);
        Reject(nameof(valid.ChannelPort), 65536);
        Reject(nameof(valid.ChannelAdvertisedPort), 0);
        Reject(nameof(valid.ChannelAdvertisedPort), 65536);

        void Reject(string name, int value)
        {
            var options = new RankedServerOptions { ChannelEnabled = false };
            typeof(RankedServerOptions).GetProperty(name)!.SetValue(options, value);
            var failure = Assert.Throws<ArgumentOutOfRangeException>(() =>
                RankedServerHost.Build(options, certificate, new UnusedVerifier(), new InMemoryRoundStore()));
            // The start limiter validates its burst and intervalMs arguments during host construction.
            string parameter = name.StartsWith("RoundStart", StringComparison.Ordinal) ? name["RoundStart".Length..] : name;
            Assert.Equal(parameter, failure.ParamName, ignoreCase: true);
        }
    }

    private sealed class UnusedVerifier : IIdentityVerifier
    {
        public Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
