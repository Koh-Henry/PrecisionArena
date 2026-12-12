using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

/// <summary>What the stats count, read straight from <see cref="ServerStats"/>: the log's interval is left at its long default.</summary>
public class StatsCountingTests
{
    private const ulong Player = 76561198000000001;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task A_connection_over_the_cap_raises_the_refused_count()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.HelloTimeoutMs = 60_000);
        var clients = new List<RawRankedClient>();
        try
        {
            for (int i = 0; i < 4; i++)
            {
                clients.Add(await RawRankedClient.ConnectAsync(server.Port));
            }

            await using var fifth = await RawRankedClient.ConnectAsync(server.Port);
            Assert.Equal(RankedErrorCodes.Busy, (await fifth.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);

            var snapshot = server.Stats.TakeSnapshot(0);
            Assert.Equal((1, 0), (snapshot.ConnectionsRefused, snapshot.SignInFailures));
        }
        finally
        {
            foreach (var client in clients)
            {
                await client.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_rejected_ticket_is_a_sign_in_failure()
    {
        await using var server = await TestServer.StartAsync(new FakeIdentityVerifier { ForcedVerdict = IdentityVerdict.Rejected });
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(new HelloMessage { ProtocolVersion = RankedProtocol.Version, BuildId = "stats-test", ProtectionStatus = "none", SteamId = Player, Ticket = Convert.ToHexStringLower(FakeIdentityVerifier.TicketFor(Player)) });
        Assert.Equal(RankedErrorCodes.AuthFailed, (await client.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);

        Assert.Equal(1, server.Stats.TakeSnapshot(0).SignInFailures);
    }

    [Fact]
    public async Task A_round_is_counted_started_and_aborted_once_stopped()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new StartRoundMessage());
        long roundId = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
        await client.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        while (await client.ReceiveAsync<RankedServerMessage>(Timeout) is not RoundEndedMessage)
        {
        }

        var snapshot = server.Stats.TakeSnapshot(0);
        Assert.Equal((1, 0, 1), (snapshot.RoundsStarted, snapshot.RoundsCompleted, snapshot.RoundsAborted));
    }

    [Fact]
    public async Task Answered_pings_are_sampled_as_round_trip_times()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);

        // The client answers pings by itself; the snapshots are summed, as each one resets the samples.
        double? p50 = null;
        using var cancel = new System.Threading.CancellationTokenSource(Timeout);
        while (p50 is null && !cancel.IsCancellationRequested)
        {
            await Task.Delay(50);
            p50 = server.Stats.TakeSnapshot(0).RttP50Ms;
        }

        Assert.NotNull(p50);
        Assert.InRange(p50.Value, 0, 1000);
    }

    [Fact]
    public async Task A_stats_interval_below_one_fails_the_build()
    {
        var ex = await Record.ExceptionAsync(() => TestServer.StartAsync(configure: o => o.StatsIntervalMs = 0));
        Assert.IsType<ArgumentOutOfRangeException>(ex);
    }

    [Theory]
    [InlineData(nameof(RankedServerOptions.MaxMessagesPerSecond))]
    [InlineData(nameof(RankedServerOptions.MaxShotsPerSecond))]
    [InlineData(nameof(RankedServerOptions.MaxShotsPerRound))]
    [InlineData(nameof(RankedServerOptions.ChannelMaxUnverifiedPerAddressPerSecond))]
    public async Task A_limit_below_one_fails_the_build(string option)
    {
        var ex = await Record.ExceptionAsync(() => TestServer.StartAsync(configure: o =>
            typeof(RankedServerOptions).GetProperty(option)!.SetValue(o, 0)));

        var failure = Assert.IsType<ArgumentOutOfRangeException>(ex);
        Assert.Contains($"Ranked:{option} must be at least 1.", failure.Message);
    }
}
