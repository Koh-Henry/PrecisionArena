using System;
using System.IO;
using Microsoft.Extensions.Configuration;
using PrecisionArena.Ranked;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class RankedServerOptionsTests
{
    /// <summary>Every limit the spec names, as (name, value read from the options).</summary>
    private static (string Name, int Value)[] Limits(RankedServerOptions o) =>
    [
        (nameof(o.MaxTcpConnections), o.MaxTcpConnections),
        (nameof(o.MaxTcpConnectionsPerAddress), o.MaxTcpConnectionsPerAddress),
        (nameof(o.TlsHandshakeTimeoutMs), o.TlsHandshakeTimeoutMs),
        (nameof(o.MaxConnections), o.MaxConnections),
        (nameof(o.MaxConnectionsPerAddress), o.MaxConnectionsPerAddress),
        (nameof(o.MaxRounds), o.MaxRounds),
        (nameof(o.MaxMessagesPerSecond), o.MaxMessagesPerSecond),
        (nameof(o.MaxShotsPerSecond), o.MaxShotsPerSecond),
        (nameof(o.MaxShotsPerRound), o.MaxShotsPerRound),
        (nameof(o.ShutdownDrainMs), o.ShutdownDrainMs),
        (nameof(o.StatsIntervalMs), o.StatsIntervalMs),
        (nameof(o.ChannelMaxUnverifiedPerAddressPerSecond), o.ChannelMaxUnverifiedPerAddressPerSecond),
        (nameof(o.HelloTimeoutMs), o.HelloTimeoutMs),
        (nameof(o.VerifyTimeoutMs), o.VerifyTimeoutMs),
    ];

    private static readonly (string Name, int Value)[] Spec =
    [
        ("MaxTcpConnections", 96),
        ("MaxTcpConnectionsPerAddress", 8),
        ("TlsHandshakeTimeoutMs", 10000),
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
    ];

    [Fact]
    public void RankedServerOptions_defaults_match_the_spec()
    {
        Assert.Equal(Spec, Limits(new RankedServerOptions()));
    }

    [Fact]
    public void The_shipped_appsettings_bind_to_the_same_limits()
    {
        var path = Path.Combine(RepositoryRoot(), "server", "PrecisionArena.Server", "appsettings.json");
        var section = new ConfigurationBuilder().AddJsonFile(path, optional: false).Build().GetSection("Ranked");

        // A key missing from the file would bind to the default and match by accident, so each must be present.
        foreach (var (name, _) in Spec)
        {
            Assert.True(section[name] is not null, $"appsettings.json has no Ranked:{name}.");
        }

        var bound = section.Get<RankedServerOptions>();
        Assert.NotNull(bound);
        Assert.Equal(Spec, Limits(bound));
    }

    [Fact]
    public void The_shipped_appsettings_hold_every_review_limit_at_its_default()
    {
        var path = Path.Combine(RepositoryRoot(), "server", "PrecisionArena.Server", "appsettings.json");
        var section = new ConfigurationBuilder().AddJsonFile(path, optional: false).Build().GetSection("Ranked:Review");

        Assert.All(typeof(ReviewLimits).GetProperties(), p => Assert.NotNull(section[p.Name]));
        Assert.Equal(new ReviewLimits(), section.Get<ReviewLimits>());
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PrecisionArena.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("PrecisionArena.sln not found above the test output directory.");
    }
}
