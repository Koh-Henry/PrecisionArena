using System;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public class RoundStartTests
{
    private const ulong Player = 76561198000000001;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Reconnecting_does_not_reset_the_start_limit_or_occupy_a_round_place()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.RoundStartIntervalMs = 60_000);
        await using (var first = await RawRankedClient.ConnectAsync(server.Port))
        {
            await first.SignInAsync(Player);
            for (int i = 0; i < 10; i++)
            {
                await StartAndStopAsync(first);
            }
        }

        await using var second = await RawRankedClient.ConnectAsync(server.Port);
        await second.SignInAsync(Player);
        await second.SendAsync(new StartRoundMessage());
        var refused = await second.ReceiveAsync<RankedServerMessage>(Timeout);
        Assert.Equal(RankedErrorCodes.Busy, Assert.IsType<ServerErrorMessage>(refused).Code);
        Assert.Equal(0, server.RunningRounds);

        await using var other = await RawRankedClient.ConnectAsync(server.Port);
        await other.SignInAsync(Player + 1);
        await StartAndStopAsync(other);
    }

    private static async Task StartAndStopAsync(RawRankedClient client)
    {
        await client.SendAsync(new StartRoundMessage());
        long roundId = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
        await client.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        await client.ReceiveAsync<RoundEndedMessage>(Timeout);
    }
}
