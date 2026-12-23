using System;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

/// <summary>What refuses a round start: the start limit, a block, a forgotten player and a full disk.</summary>
public class RoundStartTests
{
    private const ulong Player = 76561198000000001;
    private const ulong Probe = 76561198000000002;
    private const int WatchMs = 50;

    // For the retry loops: a slow runner must not reach the start limit instead of the refusal under test.
    private const int NoStartLimit = 10_000;
    private const string TooMany = "too many round starts: wait a few seconds";
    private const string DiskLow = "the server can't store rounds right now";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    // Slow enough that a retry loop stays under the message limit.
    private static readonly TimeSpan RetryPace = TimeSpan.FromMilliseconds(100);

    [Fact]
    public async Task The_11th_quick_start_gets_busy_and_a_later_one_works()
    {
        // Long enough that a slow runner makes all 11 starts before one comes back.
        var interval = TimeSpan.FromSeconds(5);
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.RoundStartIntervalMs = (int)interval.TotalMilliseconds;
            o.StoreWatchIntervalMs = WatchMs;
        });
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);

        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++)
        {
            await StartAndStopAsync(client);
        }

        await client.SendAsync(new StartRoundMessage());
        var answer = await client.ReceiveAsync<RankedServerMessage>(Timeout);

        // Past one interval a start has come back, and the 11th would rightly work.
        Assert.False(answer is RoundStartingMessage && watch.Elapsed >= interval, $"11 starts took {watch.Elapsed}: too slow to test the limit");
        var refused = Assert.IsType<ServerErrorMessage>(answer);
        Assert.Equal((RankedErrorCodes.Busy, TooMany), (refused.Code, refused.Message));

        var retry = Stopwatch.StartNew();
        while (await TryStartAsync(client) is { } error)
        {
            Assert.Equal((RankedErrorCodes.Busy, TooMany), (error.Code, error.Message));
            Assert.True(retry.Elapsed < interval + Timeout, "no start came back");
            await Task.Delay(RetryPace);
        }
    }

    [Fact]
    public async Task Reconnecting_does_not_reset_the_start_limit()
    {
        // An interval no reconnect can outlast.
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.RoundStartIntervalMs = 60_000;
            o.StoreWatchIntervalMs = WatchMs;
        });
        await using (var first = await RawRankedClient.ConnectAsync(server.Port))
        {
            await first.SignInAsync(Player);
            for (int i = 0; i < 10; i++)
            {
                await StartAndStopAsync(first);
            }
        }

        // Connected only now, so that the hello timeout doesn't run while the first plays.
        await using var second = await RawRankedClient.ConnectAsync(server.Port);
        await second.SignInAsync(Player);
        await second.SendAsync(new StartRoundMessage());
        var refused = await second.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal((RankedErrorCodes.Busy, TooMany), (refused.Code, refused.Message));
    }

    [Fact]
    public async Task A_player_blocked_while_connected_finishes_the_round_and_cannot_start_another()
    {
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.StoreWatchIntervalMs = WatchMs;
            o.RoundStartBurst = NoStartLimit;
        });
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new StartRoundMessage());
        var starting = await client.ReceiveAsync<RoundStartingMessage>(Timeout);

        await WaitUntilWatchedAsync(server, server.Store.Block, RankedErrorCodes.Blocked);

        // The watcher has seen the block, and the round goes on: its target comes and it ends as the game asks.
        Assert.Equal(starting.RoundId, (await client.ReceiveAsync<TargetSpawnedMessage>(Timeout)).RoundId);
        await client.SendAsync(new StopRoundMessage { RoundId = starting.RoundId, Reason = RankedStopReasons.Restart });
        var ended = await ReadToRoundEndAsync(client);
        Assert.Equal((starting.RoundId, RankedStopReasons.Restart), (ended.RoundId, ended.AbortReason));

        await client.SendAsync(new StartRoundMessage());
        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal((RankedErrorCodes.Blocked, "this player is blocked"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
    }

    [Fact]
    public async Task A_forgotten_player_must_sign_in_again()
    {
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.StoreWatchIntervalMs = WatchMs;
            o.RoundStartBurst = NoStartLimit;
        });
        long playerId = server.Store.SignIn(Player).PlayerId;
        server.Store.Save(playerId, StoreRecords.Completed(Player, 500, 0));
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        Assert.NotNull((await client.SignInAsync(Player)).Best);

        await WaitUntilWatchedAsync(server, server.Store.Forget, RankedErrorCodes.AuthFailed);

        await client.SendAsync(new StartRoundMessage());
        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal((RankedErrorCodes.AuthFailed, "sign in again"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));

        await using var again = await RawRankedClient.ConnectAsync(server.Port);
        Assert.Null((await again.SignInAsync(Player)).Best);
        await again.SendAsync(new StartRoundMessage());
        await again.ReceiveAsync<RoundStartingMessage>(Timeout);
    }

    [Fact]
    public async Task Forgetting_a_player_mid_round_leaves_nothing_behind()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.StoreWatchIntervalMs = WatchMs);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new StartRoundMessage());
        var starting = await client.ReceiveAsync<RoundStartingMessage>(Timeout);

        server.Store.Forget(Player);
        await client.SendAsync(new StopRoundMessage { RoundId = starting.RoundId, Reason = RankedStopReasons.Restart });
        await client.ReceiveAsync<RoundEndedMessage>(Timeout);

        // The save was tried, so what Snapshot finds once the writer is idle is all it left.
        Assert.True(await server.Store.SaveStarted.WaitAsync(Timeout), "the round was never saved");
        Assert.Empty(server.Store.Snapshot());
        Assert.Equal(
            (0L, 0L, 0L),
            (server.Store.CountRows("rounds"), server.Store.CountRows("replays"), server.Store.CountRows("players")));
    }

    [Fact]
    public async Task Low_disk_space_refuses_new_rounds_and_recovers()
    {
        long freeBytes = 0;
        await using var server = await TestServer.StartAsync(
            configure: o =>
            {
                o.StoreWatchIntervalMs = WatchMs;
                o.RoundStartBurst = NoStartLimit;
            },
            freeBytes: () => Interlocked.Read(ref freeBytes));
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);

        // The first check may not have run yet, so a round can still begin.
        var watch = Stopwatch.StartNew();
        ServerErrorMessage? refused;
        while ((refused = await TryStartAsync(client)) is null)
        {
            Assert.True(watch.Elapsed < Timeout, "the low disk never refused a start");
            await Task.Delay(RetryPace);
        }

        Assert.Equal((RankedErrorCodes.Busy, DiskLow), (refused.Code, refused.Message));

        Interlocked.Exchange(ref freeBytes, long.MaxValue);
        watch.Restart();
        while (await TryStartAsync(client) is { } error)
        {
            Assert.Equal((RankedErrorCodes.Busy, DiskLow), (error.Code, error.Message));
            Assert.True(watch.Elapsed < Timeout, "starts never came back");
            await Task.Delay(RetryPace);
        }
    }

    /// <summary>The round's end, past its target's messages; an error fails.</summary>
    private static async Task<RoundEndedMessage> ReadToRoundEndAsync(RawRankedClient client)
    {
        while (true)
        {
            var message = await client.ReceiveAsync<RankedServerMessage>(Timeout);
            if (message is RoundEndedMessage ended)
            {
                return ended;
            }

            Assert.True(message is TargetSpawnedMessage or TargetChangedMessage, $"expected roundEnded, but received {message}");
        }
    }

    /// <summary>Starts a round and stops it at once; null, or the error that refused the start.</summary>
    private static async Task<ServerErrorMessage?> TryStartAsync(RawRankedClient client)
    {
        await client.SendAsync(new StartRoundMessage());
        var answer = await client.ReceiveAsync<RankedServerMessage>(Timeout);
        if (answer is ServerErrorMessage error)
        {
            return error;
        }

        long roundId = Assert.IsType<RoundStartingMessage>(answer).RoundId;
        await client.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        await client.ReceiveAsync<RoundEndedMessage>(Timeout);
        return null;
    }

    private static async Task StartAndStopAsync(RawRankedClient client) => Assert.Null(await TryStartAsync(client));

    /// <summary>
    /// Returns once the server's watcher has seen <paramref name="change"/> made to the player. Nothing tells a client that,
    /// so a second player gets the same change just after: once that one is refused, a check that saw both has run.
    /// </summary>
    private static async Task WaitUntilWatchedAsync(TestServer server, Action<ulong> change, string refusal)
    {
        await using var probe = await RawRankedClient.ConnectAsync(server.Port);
        await probe.SignInAsync(Probe);
        change(Player);
        change(Probe);

        var watch = Stopwatch.StartNew();
        ServerErrorMessage? error;
        while ((error = await TryStartAsync(probe)) is null)
        {
            Assert.True(watch.Elapsed < Timeout, "the watcher never saw the change");
            await Task.Delay(RetryPace);
        }

        Assert.Equal(refusal, error.Code);
    }
}
