using System;
using System.Diagnostics;
using System.Globalization;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Drain_includes_already_pending_save(bool onChannel)
    {
        var records = new InMemoryRoundStore();
        var store = new GatedRoundStore(records);
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 30_000, roundStore: store);
        await using var idle = await SignedInAsync(server, OtherPlayer);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = onChannel ? await SwitchToChannelAsync(server, wss, server.ChannelPort) : null;
        long id = channel is null ? await StartRoundAsync(wss, waitForTarget: false) : await StartRoundAsync(channel);
        Task stop;
        var sinceRelease = new Stopwatch();
        try
        {
            var message = new StopRoundMessage { RoundId = id, Reason = RankedStopReasons.Menu };
            await (channel?.SendAsync(message) ?? wss.SendAsync(message));
            await store.Entered.WaitAsync(Timeout);
            stop = server.StopAsync();
            Assert.Equal(RankedErrorCodes.ServerShutdown, (await NextAsync<ServerErrorMessage>(idle)).Code);
            if (channel is not null)
            {
                // Part of a grace period started before commit would already have elapsed.
                await Task.Delay(500);
                channel.Acknowledge = false;
            }

            Assert.False(stop.IsCompleted);
            Assert.Equal(1, server.RunningRounds);
        }
        finally
        {
            sinceRelease.Start();
            store.Release();
        }

        var end = channel is null ? await NextAsync<RoundEndedMessage>(wss) : await NextAsync<RoundEndedMessage>(channel);
        Assert.Equal((id, "menu"), (end.RoundId, end.AbortReason));
        Assert.Equal(RankedErrorCodes.ServerShutdown, (await NextAsync<ServerErrorMessage>(wss)).Code);
        if (channel is not null)
        {
            Assert.InRange(sinceRelease.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(7));
            Assert.Equal(RawChannelClient.ServerClosed, await channel.ReceiveCloseAsync(Timeout));
        }

        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await wss.WaitForCloseAsync(Timeout));
        await stop.WaitAsync(Timeout);
        Assert.Equal(id, Assert.Single(records.Snapshot()).Envelope.RoundId);
        Assert.Equal(0, server.RunningRounds);
        Assert.False(server.Shutdown.Failed);
        Assert.Empty(server.Shutdown.UnfinishedIds);
    }

    [Fact]
    public async Task Cutoff_delivers_the_saved_abort_before_stopping_the_listener()
    {
        var records = new InMemoryRoundStore();
        var store = new GatedRoundStore(records);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = await SwitchToChannelAsync(server, wss, server.ChannelPort);
        long id = await StartRoundAsync(channel);
        Task stop = server.StopAsync();
        try
        {
            await store.Entered.WaitAsync(Timeout);
            Assert.Equal(1, server.ChannelListener!.SessionCount);
            Assert.False(stop.IsCompleted);
        }
        finally
        {
            store.Release();
        }

        var end = await NextAsync<RoundEndedMessage>(channel);
        Assert.Equal((id, "serverShutdown"), (end.RoundId, end.AbortReason));
        Assert.Equal(RankedErrorCodes.ServerShutdown, (await NextAsync<ServerErrorMessage>(wss)).Code);
        await stop.WaitAsync(Timeout);
        Assert.Equal(id, Assert.Single(records.Snapshot()).Envelope.RoundId);
        Assert.Equal(0, server.RunningRounds);
        Assert.False(server.Shutdown.Failed);
    }

    [Fact]
    public async Task Cutoff_keeps_ticking_a_closing_channel_even_after_the_save_releases_its_place()
    {
        const int shots = 16;
        var store = new GatedRoundStore(new InMemoryRoundStore());
        await using var server = await TestServer.StartAsync(configure: o => o.MaxShotsPerRound = shots, roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = await SwitchToChannelAsync(server, wss, server.ChannelPort);
        long id = await StartRoundAsync(channel);
        channel.Acknowledge = false;
        Task stop;
        try
        {
            // More decisions than one datagram can carry. The last shot causes a forced close.
            for (int i = 0; i <= shots; i++)
            {
                await channel.SendAsync(ShotAtTargetZero(id) with { Sequence = i });
            }

            await store.Entered.WaitAsync(Timeout);
            stop = server.StopAsync();
        }
        finally
        {
            store.Release();
        }

        await WaitUntilAsync(() => server.RunningRounds == 0, "the abort to commit");
        Assert.False(stop.IsCompleted);
        Assert.Equal(1, server.ChannelListener!.SessionCount);
        channel.Acknowledge = true;
        for (int i = 0; i < shots; i++)
        {
            Assert.Equal(i, (await NextAsync<ShotDecidedMessage>(channel)).Sequence);
        }

        Assert.Equal(id, (await NextAsync<RoundEndedMessage>(channel)).RoundId);
        Assert.Equal(RankedErrorCodes.RateLimited, (await NextAsync<ServerErrorMessage>(wss)).Code);
        await stop.WaitAsync(Timeout);
        Assert.False(server.Shutdown.Failed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cutoff_waits_for_abort_delivery_but_bounds_flush(bool shortenHostDeadline)
    {
        using var logs = new CapturingLoggerProvider();
        using var deadline = new CancellationTokenSource();
        var records = new InMemoryRoundStore();
        var store = new GatedRoundStore(records);
        var server = await TestServer.StartAsync(roundStore: store, logs: logs);
        var status = server.Shutdown;
        Task? disposing = null;
        long id;
        long otherId;
        try
        {
            await using var wss = await SignedInAsync(server, Player);
            await using var channel = await SwitchToChannelAsync(server, wss, server.ChannelPort);
            await using var other = await SignedInAsync(server, OtherPlayer);
            id = await StartRoundAsync(channel);
            otherId = await StartRoundAsync(other, waitForTarget: false);
            var elapsed = Stopwatch.StartNew();
            Task stop = server.StopAsync(deadline.Token);
            await store.Entered.WaitAsync(Timeout);
            bool listenerOpenAtFlush = server.ChannelListener!.SessionCount == 1;
            Assert.True(listenerOpenAtFlush);
            Assert.False(stop.IsCompleted);
            if (shortenHostDeadline)
            {
                await deadline.CancelAsync();
                await stop.WaitAsync(TimeSpan.FromSeconds(3));
            }
            else
            {
                Assert.Equal(RankedErrorCodes.ServerShutdown, (await NextAsync<ServerErrorMessage>(wss)).Code);
                Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(5));
                Assert.Equal(RawChannelClient.ServerClosed, await channel.ReceiveCloseAsync(Timeout));
                Assert.False(stop.IsCompleted);
                await stop.WaitAsync(TimeSpan.FromSeconds(12));
                // The two-second delivery window overlaps the 12 s flush, leaving time for other services.
                Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds(11.8), TimeSpan.FromSeconds(13.8));
            }

            // A second join during disposal would hang until the blocked save returns.
            disposing = server.DisposeAsync().AsTask();
            await disposing.WaitAsync(OneSecond);
            Assert.True(status.Failed);
            Assert.Contains(id, status.UnfinishedIds);
            Assert.Contains(otherId, status.UnfinishedIds);
            Assert.Contains(logs.Lines, line => line.Contains(id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
            Assert.Empty(records.Snapshot());
            Assert.Equal(2, server.RunningRounds);
        }
        finally
        {
            store.Release();
            await (disposing ?? server.DisposeAsync().AsTask());
        }

        await WaitUntilAsync(() => server.RunningRounds == 0, "late settlement after teardown");
        var saved = records.Snapshot();
        Assert.Equal(2, saved.Count);
        Assert.Contains(saved, record => record.Envelope.RoundId == id);
        Assert.Contains(saved, record => record.Envelope.RoundId == otherId);
        Assert.True(status.Failed);
        Assert.Equal(2, status.UnfinishedIds.Length);
    }

    [Fact]
    public async Task A_dead_socket_does_not_delay_teardown_or_cancel_the_flush()
    {
        var records = new InMemoryRoundStore();
        var store = new GatedRoundStore(records);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = await SwitchToChannelAsync(server, wss, server.ChannelPort);
        long id = await StartRoundAsync(channel);
        Task stop = server.StopAsync();
        try
        {
            await store.Entered.WaitAsync(Timeout);
            await wss.DisposeAsync().AsTask().WaitAsync(OneSecond);
            Assert.Equal(0, server.ChannelListener!.SessionCount);
            Assert.Equal(1, server.RunningRounds);
            Assert.False(stop.IsCompleted);
        }
        finally
        {
            store.Release();
        }

        await stop.WaitAsync(Timeout);
        Assert.False(server.Shutdown.Failed);
        Assert.Equal(id, Assert.Single(records.Snapshot()).Envelope.RoundId);
        Assert.Equal(0, server.RunningRounds);
    }

    [Fact]
    public async Task Failed_abort_during_flush_preserves_the_shutdown_error_and_fails_the_host()
    {
        using var logs = new CapturingLoggerProvider();
        var store = new GatedRoundStore(new FailingStore());
        await using var server = await TestServer.StartAsync(roundStore: store, logs: logs);
        await using var wss = await SignedInAsync(server, Player);
        long id = await StartRoundAsync(wss, waitForTarget: false);
        Task stop = server.StopAsync();
        try
        {
            await store.Entered.WaitAsync(Timeout);
        }
        finally
        {
            store.Release();
        }

        Assert.Equal(RankedErrorCodes.ServerShutdown, (await NextAsync<ServerErrorMessage>(wss)).Code);
        await stop.WaitAsync(Timeout);
        Assert.True(server.Shutdown.Failed);
        Assert.Empty(server.Shutdown.UnfinishedIds);
        Assert.Equal(0, server.RunningRounds);
        Assert.Contains(logs.Lines, line => line.Contains(id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Lines, line => line.Contains("private detail", StringComparison.Ordinal));
    }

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
    public async Task A_channel_player_gets_the_result_of_a_round_that_ends_during_the_drain()
    {
        RankedServerOptions? options = null;
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.ShutdownDrainMs = LongDrainMs;
            options = o;
        });

        // The server's datagrams take longer than WSS, so an error that doesn't wait for the result gets there first. Each
        // connection reads the advertised port as it signs in, so it can be set once the relay has one.
        using var relay = new UdpRelay(
            server.ChannelPort,
            datagram => [datagram],
            datagram =>
            {
                Thread.Sleep(20);
                return [datagram];
            });
        options!.ChannelAdvertisedPort = relay.Port;
        await using var idle = await SignedInAsync(server, OtherPlayer);
        var clock = new StopwatchClock();
        var transport = new ChannelRankedTransport(clock);
        using var connection = new RankedConnection(transport);
        await connection.SignInAsync(server.Endpoint, new FakeSteamIdentity(Player), "shutdown-tests", "none", default);
        await WaitUntilAsync(() => transport.ChannelState == ChannelState.Bound, "the channel to be bound");
        using var session = new RankedSessionClient(connection, clock);
        SessionResultDto? result = null;
        SessionError? failure = null;
        session.Completed += r => result = r;
        session.Failed += e => failure ??= e;
        session.Start(new SessionStartRequest { SchemaVersion = 1, RulesetId = "chaos_click_v1", InputCategory = "bot", CustomRules = null });
        await WaitUntilAsync(
            () =>
            {
                session.Pump();
                return session.RoundId != RankedSessionClient.NoRound;
            },
            "the round to start");
        long roundId = session.RoundId;

        // Past the session, whose own Stop would no longer expect a result: to the session the round ends as if it had run out.
        Task stopping = server.StopAsync();
        await NextAsync<ServerErrorMessage>(idle);
        var watch = Stopwatch.StartNew();
        connection.Post(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        await WaitUntilAsync(
            () =>
            {
                // Read first, so the pump takes whatever came before the close.
                bool closed = connection.State == RankedConnectionState.Closed;
                session.Pump();
                return closed;
            },
            "the connection to close");
        var waited = watch.Elapsed;

        Assert.True(failure is null, $"the round failed with {failure?.Code}: {failure?.Message}");
        Assert.Equal((roundId, RankedTerminals.Aborted, "restart"), (result?.RoundId, result?.Terminal, result?.AbortReason));

        // The acknowledgement closes it, not the end of the 2 s grace.
        Assert.True(waited < TimeSpan.FromSeconds(1.8), $"the connection took {waited} to close");
        await stopping.WaitAsync(Timeout);
    }

    [Fact]
    public async Task A_result_lost_on_the_channel_is_resent_before_the_connection_closes_for_the_drain()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = LongDrainMs);
        bool dropping = false;
        int dropped = 0;
        using var relay = new UdpRelay(
            server.ChannelPort,
            datagram => [datagram],
            datagram =>
            {
                if (!Volatile.Read(ref dropping))
                {
                    return [datagram];
                }

                Interlocked.Increment(ref dropped);
                return [];
            });
        await using var idle = await SignedInAsync(server, OtherPlayer);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = await SwitchToChannelAsync(server, wss, relay.Port);
        long roundId = await StartRoundAsync(channel);

        Task stopping = server.StopAsync();
        await NextAsync<ServerErrorMessage>(idle);
        Volatile.Write(ref dropping, true);
        await channel.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        await WaitUntilAsync(() => server.Store.Snapshot().Count == 1, "the round to end");

        // Two, because one may be a ping that was already on its way; the datagram with the result is among them.
        await WaitUntilAsync(() => Volatile.Read(ref dropped) >= 2, "the result to be sent and lost");
        Volatile.Write(ref dropping, false);
        var ended = await NextAsync<RoundEndedMessage>(channel);
        var error = await NextAsync<ServerErrorMessage>(wss);

        Assert.Equal((roundId, RankedTerminals.Aborted, "restart"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        Assert.Equal((RankedErrorCodes.ServerShutdown, "the server is stopping"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await wss.WaitForCloseAsync(Timeout));
        await stopping.WaitAsync(Timeout);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task A_game_that_never_acknowledges_the_result_is_closed_within_the_grace()
    {
        // The drain is far longer than every wait here, so only the grace can end them in time.
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 60_000);
        await using var idle = await SignedInAsync(server, OtherPlayer);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = await SwitchToChannelAsync(server, wss, server.ChannelPort);
        long roundId = await StartRoundAsync(channel);

        Task stopping = server.StopAsync();
        await NextAsync<ServerErrorMessage>(idle);
        channel.Acknowledge = false;
        var watch = Stopwatch.StartNew();
        await channel.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        var error = await NextAsync<ServerErrorMessage>(wss);
        var waited = watch.Elapsed;

        // The grace is 2 s from the round's end; the rest of the range is for a slow machine.
        Assert.InRange(waited, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(7));
        Assert.Equal((RankedErrorCodes.ServerShutdown, "the server is stopping"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, await wss.WaitForCloseAsync(Timeout));
        await stopping.WaitAsync(Timeout);
        Assert.Equal("restart", Assert.Single(server.Store.Snapshot()).Envelope.End.AbortReason);
    }

    [Fact]
    public async Task A_game_that_leaves_before_acknowledging_the_result_does_not_hold_up_the_stop()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 60_000);
        await using var idle = await SignedInAsync(server, OtherPlayer);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = await SwitchToChannelAsync(server, wss, server.ChannelPort);
        long roundId = await StartRoundAsync(channel);

        Task stopping = server.StopAsync();
        await NextAsync<ServerErrorMessage>(idle);
        channel.Acknowledge = false;
        await channel.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        Assert.Equal(roundId, (await NextAsync<RoundEndedMessage>(channel)).RoundId);
        Assert.Equal(roundId, Assert.Single(server.Store.Snapshot()).Envelope.RoundId);
        Assert.Equal(1, server.RunningRounds);
        Assert.False(stopping.IsCompleted);

        // The unacknowledged result holds the reservation. Departure must release it before the 2 s grace.
        await wss.DisposeAsync().AsTask().WaitAsync(OneSecond);
        Assert.Equal(0, server.RunningRounds);

        await stopping.WaitAsync(Timeout);
    }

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
        using var connection = new RankedConnection(transport);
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

        // What the game sees of the round's end is A_channel_player_gets_the_result_of_a_round_that_ends_during_the_drain's.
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

    /// <summary>Binds a channel to <paramref name="port"/> for a signed-in player; whatever it sends next switches the server to it.</summary>
    private static async Task<RawChannelClient> SwitchToChannelAsync(TestServer server, RawRankedClient wss, int port)
    {
        var offer = await wss.OfferAsync(Timeout);
        var channel = await RawChannelClient.ConnectAsync("127.0.0.1", port, server.Pin);
        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);
        return channel;
    }

    /// <summary>Starts a round on the channel, without waiting for its countdown.</summary>
    private static async Task<long> StartRoundAsync(RawChannelClient channel)
    {
        await channel.SendAsync(new StartRoundMessage());
        return (await NextAsync<RoundStartingMessage>(channel)).RoundId;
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
    private static Task<T> NextAsync<T>(RawRankedClient client) where T : RankedServerMessage =>
        NextAsync<T>(() => client.ReceiveAsync<RankedServerMessage>(Timeout));

    /// <summary>As <see cref="NextAsync{T}(RawRankedClient)"/>, from the channel.</summary>
    private static Task<T> NextAsync<T>(RawChannelClient channel) where T : RankedServerMessage =>
        NextAsync<T>(() => channel.ReceiveAsync<RankedServerMessage>(Timeout));

    private static async Task<T> NextAsync<T>(Func<Task<RankedServerMessage>> receive) where T : RankedServerMessage
    {
        while (true)
        {
            var message = await receive();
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

    private sealed class FailingStore : IRoundStore
    {
        public Admission? CheckIn(ulong steamId, DateTimeOffset now, Func<bool> canAdmit) => canAdmit() ? new(false, null) : null;
        public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc) => throw new InvalidOperationException("private detail");
        public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds) => throw new NotSupportedException();
        public void Probe() => throw new NotSupportedException();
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
