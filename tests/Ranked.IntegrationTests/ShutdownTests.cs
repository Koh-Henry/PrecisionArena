using System;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.RankedBot;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

/// <summary>Stopping the server while clients stay connected. A round left running is what keeps the drain from ending at once.</summary>
public class ShutdownTests
{
    private const ulong Player = 76561198000000001;
    private const ulong OtherPlayer = 76561198000000002;
    private const int LongDrainMs = 5000;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task An_idle_connection_is_closed_with_serverShutdown_as_the_drain_starts()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = LongDrainMs);
        await using var playing = await SignedInAsync(server, Player);
        await using var idle = await SignedInAsync(server, OtherPlayer);
        long roundId = await StartRoundAsync(playing);

        Task stopping = server.StopAsync();
        var error = await idle.ReceiveAsync<ServerErrorMessage>(OneSecond);

        Assert.Equal((RankedErrorCodes.ServerShutdown, "the server is stopping"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await idle.WaitForCloseAsync(Timeout));

        // It was the start of the drain, not its end, that closed it: the other player's round is still running.
        await AssertStillPlayingAsync(playing, roundId);
        await StopRoundAsync(playing, roundId);
        await stopping.WaitAsync(Timeout);
    }

    [Fact]
    public async Task A_round_running_at_stop_plays_on_and_its_connection_closes_once_it_ends()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = LongDrainMs);
        await using var client = await SignedInAsync(server, Player);
        await using var other = await SignedInAsync(server, OtherPlayer);
        long[] roundIds = await Task.WhenAll(StartRoundAsync(client), StartRoundAsync(other));
        long roundId = roundIds[0];

        var watch = Stopwatch.StartNew();
        Task stopping = server.StopAsync();
        await Task.Delay(300);
        await AssertStillPlayingAsync(client, roundId);

        var ended = await StopRoundAsync(client, roundId);
        var error = await NextAsync<ServerErrorMessage>(client);

        Assert.Equal((roundId, RankedTerminals.Aborted, "restart"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        Assert.Equal((RankedErrorCodes.ServerShutdown, "the server is stopping"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await client.WaitForCloseAsync(Timeout));
        var envelope = Assert.Single(server.Store.Snapshot()).Envelope;
        Assert.Equal((roundId, "restart"), (envelope.RoundId, envelope.End.AbortReason));
        Assert.Single(envelope.Shots);

        // It was its own round's end that closed it: the other round is still running, and the stop ends with that one.
        await AssertStillPlayingAsync(other, roundIds[1]);
        Assert.False(stopping.IsCompleted);
        await StopRoundAsync(other, roundIds[1]);
        await stopping.WaitAsync(Timeout);
        Assert.True(watch.Elapsed < TimeSpan.FromMilliseconds(LongDrainMs), $"stopping took {watch.Elapsed}, though the last round had ended");
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_round_still_running_when_the_drain_ends_is_aborted_as_serverShutdown()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 300);
        await using var client = await SignedInAsync(server, Player);
        await StartRoundAsync(client, waitForTarget: false);

        var watch = Stopwatch.StartNew();
        Task stopping = server.StopAsync();
        var ended = await NextAsync<RoundEndedMessage>(client);
        var playedOn = watch.Elapsed;
        var error = await NextAsync<ServerErrorMessage>(client);

        // A timer may fire a tick of the system clock, up to 16 ms, before its time.
        Assert.True(playedOn >= TimeSpan.FromMilliseconds(280), $"the round was cut off after {playedOn.TotalMilliseconds:F0} ms");
        Assert.Equal((RankedTerminals.Aborted, "serverShutdown"), (ended.Terminal, ended.AbortReason));
        Assert.Equal(RankedErrorCodes.ServerShutdown, error.Code);
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await client.WaitForCloseAsync(Timeout));
        await stopping.WaitAsync(Timeout);
        Assert.Equal("serverShutdown", Assert.Single(server.Store.Snapshot()).Envelope.End.AbortReason);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_connection_during_the_drain_is_refused_with_serverShutdown()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = LongDrainMs);
        await using var playing = await SignedInAsync(server, Player);
        await using var idle = await SignedInAsync(server, OtherPlayer);
        long roundId = await StartRoundAsync(playing);

        // The idle connection's error says the drain has started.
        Task stopping = server.StopAsync();
        await idle.ReceiveAsync<ServerErrorMessage>(Timeout);
        await using var late = await RawRankedClient.ConnectAsync(server.Port);
        var error = await late.ReceiveAsync<ServerErrorMessage>(Timeout);

        Assert.Equal((RankedErrorCodes.ServerShutdown, "the server is stopping"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await late.WaitForCloseAsync(Timeout));
        await AssertStillPlayingAsync(playing, roundId);
        await StopRoundAsync(playing, roundId);
        await stopping.WaitAsync(Timeout);
    }

    [Fact]
    public Task A_round_on_the_channel_plays_on_during_the_drain() => AssertChannelRoundPlaysOnAsync(server => server.StopAsync());

    /// <summary>On the channel, so it fails if either a connection or the channel's listener acts on ApplicationStopping.</summary>
    [Fact]
    public Task A_round_plays_on_when_the_host_is_stopped_the_way_ctrl_c_does() =>
        AssertChannelRoundPlaysOnAsync(server => server.StopAsCtrlCDoesAsync());

    [Fact]
    public async Task The_drain_ends_early_when_the_host_gives_up_waiting()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 60_000);
        await using var playing = await SignedInAsync(server, Player);
        await using var idle = await SignedInAsync(server, OtherPlayer);
        await StartRoundAsync(playing, waitForTarget: false);

        // The idle connection's error says the drain has started.
        using var giveUp = new CancellationTokenSource();
        Task stopping = server.StopAsync(giveUp.Token);
        await NextAsync<ServerErrorMessage>(idle);
        Assert.Empty(server.Store.Snapshot());
        await giveUp.CancelAsync();
        await stopping.WaitAsync(Timeout);

        Assert.Equal("serverShutdown", Assert.Single(server.Store.Snapshot()).Envelope.End.AbortReason);
    }

    /// <summary>.NET gives a stopping host 30 s by default, which would cut the default 70 s drain short.</summary>
    [Fact]
    public async Task The_hosts_shutdown_timeout_is_the_drain_and_fifteen_seconds()
    {
        using var certificate = TestCertificates.CreateServer();
        await using var app = RankedServerHost.Build(
            new RankedServerOptions { ListenAddress = "127.0.0.1", Port = 0 }, certificate, new FakeIdentityVerifier(), new InMemoryRoundStore());

        Assert.Equal(TimeSpan.FromSeconds(70 + 15), app.Services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout);
    }

    /// <summary>The game's own connection plays a round on the channel; a second into the drain a shot is still decided there.</summary>
    private static async Task AssertChannelRoundPlaysOnAsync(Func<TestServer, Task> stop)
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = LongDrainMs);
        var clock = new StopwatchClock();
        var transport = new ChannelRankedTransport(clock);
        using var connection = new RankedConnection(transport, clock);
        await connection.SignInAsync(server.Endpoint, new FakeSteamIdentity(Player), "shutdown-tests", "none", default);
        await WaitUntilAsync(() => transport.ChannelState == ChannelState.Bound, "the channel to be bound");
        connection.Post(new StartRoundMessage());
        long roundId = (await NextAsync<RoundStartingMessage>(connection)).RoundId;
        await NextAsync<TargetSpawnedMessage>(connection);

        Task stopping = stop(server);
        await Task.Delay(OneSecond);
        var shot = ShotAtTargetZero(roundId);
        connection.Post(shot);
        var decided = await NextAsync<ShotDecidedMessage>(connection);

        Assert.Equal((roundId, shot.Sequence), (decided.RoundId, decided.Sequence));
        Assert.NotEqual(RankedRejectReasons.NotRunning, decided.Reason);
        Assert.Equal(ChannelState.Bound, transport.ChannelState);
        Assert.False(stopping.IsCompleted);

        // The channel's closing flush is best effort, so the round's end is read from the store, not from the game.
        connection.Post(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        await stopping.WaitAsync(Timeout);
        var envelope = Assert.Single(server.Store.Snapshot()).Envelope;
        Assert.Equal((roundId, RankedTransports.Channel, "restart"), (envelope.RoundId, envelope.Transport, envelope.End.AbortReason));
        Assert.Single(envelope.Shots);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    private static async Task<RawRankedClient> SignedInAsync(TestServer server, ulong steamId)
    {
        var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(steamId);
        return client;
    }

    /// <summary>Starts a round and, unless told not to, waits for target 0: the countdown is over then, and shots are judged.</summary>
    private static async Task<long> StartRoundAsync(RawRankedClient client, bool waitForTarget = true)
    {
        await client.SendAsync(new StartRoundMessage());
        long roundId = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
        if (waitForTarget)
        {
            await client.ReceiveAsync<TargetSpawnedMessage>(Timeout);
        }

        return roundId;
    }

    /// <summary>The server still judges the round's shots, and still ticks: a ping comes, which only the scheduler sends.</summary>
    private static async Task AssertStillPlayingAsync(RawRankedClient client, long roundId)
    {
        var shot = ShotAtTargetZero(roundId);
        await client.SendAsync(shot);
        var decided = await NextAsync<ShotDecidedMessage>(client);
        Assert.Equal((roundId, shot.Sequence), (decided.RoundId, decided.Sequence));
        Assert.NotEqual(RankedRejectReasons.NotRunning, decided.Reason);

        client.AutoPong = false;
        var ping = await NextAsync<PingMessage>(client);
        client.AutoPong = true;
        await client.SendAsync(new PongMessage { PingId = ping.PingId });
    }

    private static async Task<RoundEndedMessage> StopRoundAsync(RawRankedClient client, long roundId)
    {
        await client.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        return await NextAsync<RoundEndedMessage>(client);
    }

    /// <summary>A shot that names the round's first target. It's too old to score, but a running round decides it.</summary>
    private static ShotMessage ShotAtTargetZero(long roundId) =>
        new() { RoundId = roundId, Sequence = 0, TargetId = 0, TargetTick = 0, X = 100_000, Y = 100_000 };

    /// <summary>
    /// The next <typeparamref name="T"/>; only target spawns and changes, and pings that came while they weren't answered
    /// automatically, may come before it, so an early end or error fails.
    /// </summary>
    private static async Task<T> NextAsync<T>(RawRankedClient client) where T : RankedServerMessage
    {
        while (true)
        {
            var message = await client.ReceiveAsync<RankedServerMessage>(Timeout);
            if (message is T wanted)
            {
                return wanted;
            }

            Assert.True(
                message is TargetSpawnedMessage or TargetChangedMessage or PingMessage, $"expected {typeof(T).Name}, but received {message}");
        }
    }

    /// <summary>As <see cref="NextAsync{T}(RawRankedClient)"/>, from the game's own connection.</summary>
    private static async Task<T> NextAsync<T>(RankedConnection connection) where T : RankedServerMessage
    {
        RankedServerMessage? message = null;
        while (true)
        {
            await WaitUntilAsync(
                () => connection.TryDequeue(out message, out _) || connection.State == RankedConnectionState.Closed, $"a {typeof(T).Name}");
            if (message is T wanted)
            {
                return wanted;
            }

            Assert.True(
                message is TargetSpawnedMessage or TargetChangedMessage,
                $"expected {typeof(T).Name}, but received {message?.ToString() ?? $"a close ({connection.CloseReason})"}");
            message = null;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < Timeout, $"waited {Timeout} for {what}");
            await Task.Delay(1);
        }
    }
}
