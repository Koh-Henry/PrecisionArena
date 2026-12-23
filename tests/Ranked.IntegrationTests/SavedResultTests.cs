using System;
using System.Diagnostics;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

/// <summary>
/// A result is shown only once it is stored (spec "Saving off the tick thread"). Only a completed round's save is waited
/// for, and playing one takes about 63 s, so <see cref="SavedResultRounds"/> plays those rounds all at once.
/// </summary>
public class SavedResultTests(SavedResultRounds rounds) : IClassFixture<SavedResultRounds>
{
    private const ulong Player = SavedResultRounds.Player;
    private const ulong OtherPlayer = SavedResultRounds.OtherPlayer;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    [Fact]
    public Task A_completed_result_waits_for_the_save() => rounds.CompletedWaits;

    [Fact]
    public Task A_failed_save_gives_internalError_and_no_result() => rounds.FailedSave;

    [Fact]
    public Task StartRound_while_a_save_is_pending_is_busy() => rounds.StartWhilePending;

    [Fact]
    public Task A_channel_switch_while_a_save_is_pending_is_refused() => rounds.SwitchWhilePending;

    [Fact]
    public Task A_late_shot_while_pending_keeps_the_rounds_counts() => rounds.LateShot;

    [Fact]
    public Task The_round_place_is_held_until_the_save_ends_even_after_a_disconnect() => rounds.PlaceHeld;

    [Fact]
    public Task The_drain_delivers_a_pending_result_over_WSS() => rounds.DrainOverWss;

    [Fact]
    public Task The_drain_delivers_a_pending_result_over_the_channel() => rounds.DrainOverChannel;

    [Fact]
    public Task A_save_finishing_as_the_drain_starts_still_delivers_the_result_on_the_channel() => rounds.DrainGap;

    [Fact]
    public Task A_round_aborted_as_the_drain_starts_still_delivers_the_result_on_the_channel() => rounds.DrainGapAborted;

    [Fact]
    public async Task StartRound_while_the_drain_waits_for_a_results_acknowledgement_is_busy()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 20_000);
        await using var idle = await SavedResultRounds.SignedInAsync(server, OtherPlayer);
        await using var wss = await SavedResultRounds.SignedInAsync(server, Player);
        var offer = await wss.OfferAsync(Timeout);
        await using var channel = await RawChannelClient.ConnectAsync("127.0.0.1", server.ChannelPort, server.Pin);
        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);
        await channel.SendAsync(new StartRoundMessage());
        long roundId = (await channel.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;

        // Idle signed in first, so it hears of the drain after the player's connection has.
        Task stopping = server.StopAsync();
        await idle.ReceiveAsync<ServerErrorMessage>(Timeout);
        channel.Acknowledge = false;
        await channel.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        await channel.ReceiveAsync<RoundEndedMessage>(Timeout);
        await channel.SendAsync(new StartRoundMessage());
        var busy = await channel.ReceiveAsync<ServerErrorMessage>(OneSecond);
        channel.Acknowledge = true;
        var error = await wss.ReceiveAsync<ServerErrorMessage>(Timeout);

        Assert.Equal(RankedErrorCodes.Busy, busy.Code);
        Assert.Equal(RankedErrorCodes.ServerShutdown, error.Code);
        await stopping.WaitAsync(Timeout);
    }

    [Fact]
    public Task A_drain_that_runs_out_stores_the_round_without_showing_it() => rounds.DrainRanOut;

    [Fact]
    public Task A_replaced_players_pending_round_is_still_stored() => rounds.Replaced;

    [Fact]
    public async Task A_slow_save_does_not_delay_another_players_pings()
    {
        await using var server = await TestServer.StartAsync();
        server.Store.SavesMayRun.Reset();
        await using var a = await SavedResultRounds.SignedInAsync(server, Player);
        await StartAndStopAsync(a);
        Assert.True(await server.Store.SaveStarted.WaitAsync(Timeout), "the aborted round's save never started");

        await using var b = await SavedResultRounds.SignedInAsync(server, OtherPlayer);
        b.AutoPong = false;
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < 3; i++)
        {
            var ping = await b.ReceiveAsync<PingMessage>(OneSecond);
            await b.SendAsync(new PongMessage { PingId = ping.PingId });
        }

        Assert.True(watch.Elapsed < OneSecond, $"three pings took {watch.Elapsed}");
    }

    [Fact]
    public async Task Restart_is_not_held_up_by_an_aborted_rounds_save()
    {
        await using var server = await TestServer.StartAsync();
        server.Store.SavesMayRun.Reset();
        await using var client = await SavedResultRounds.SignedInAsync(server, Player);
        await client.SendAsync(new StartRoundMessage());
        var first = await client.ReceiveAsync<RoundStartingMessage>(Timeout);

        await client.SendAsync(new StopRoundMessage { RoundId = first.RoundId, Reason = RankedStopReasons.Restart });
        await client.SendAsync(new StartRoundMessage());

        var ended = await client.ReceiveAsync<RoundEndedMessage>(OneSecond);
        var next = await client.ReceiveAsync<RoundStartingMessage>(OneSecond);
        Assert.Equal(first.RoundId, ended.RoundId);
        Assert.NotEqual(first.RoundId, next.RoundId);
    }

    [Fact]
    public async Task Welcome_carries_the_stored_best_after_a_restart()
    {
        using var folder = new TempFolder();
        string path = folder.File("ranked.db");
        await using (var first = await TestServer.StartAsync(configure: o => o.DatabasePath = path))
        {
            first.Store.Save(first.Store.SignIn(Player).PlayerId, StoreRecords.Completed(Player, score: 700, misses: 1));
        }

        await using var second = await TestServer.StartAsync(configure: o => o.DatabasePath = path);
        await using var client = await RawRankedClient.ConnectAsync(second.Port);
        var welcome = await client.SignInAsync(Player);

        Assert.Equal(new BestEntryDto { Score = 700, Misses = 1, Rank = 1 }, welcome.Best);
    }

    [Fact]
    public async Task A_failed_best_read_fails_sign_in_with_internalError()
    {
        await using var server = await TestServer.StartAsync();
        server.Store.FailReads = true;
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(new HelloMessage
        {
            ProtocolVersion = RankedProtocol.Version,
            BuildId = "integration-test",
            ProtectionStatus = "none",
            SteamId = Player,
            Ticket = Convert.ToHexStringLower(FakeIdentityVerifier.TicketFor(Player)),
        });

        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);

        Assert.Equal(RankedErrorCodes.InternalError, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
    }

    [Fact]
    public async Task Stopping_the_server_flushes_aborted_rounds()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 0);
        server.Store.SavesMayRun.Reset();
        await using var client = await SavedResultRounds.SignedInAsync(server, Player);
        await client.SendAsync(new StartRoundMessage());
        await client.ReceiveAsync<RoundStartingMessage>(Timeout);

        Task stopping = server.StopAsync();
        Assert.True(await server.Store.SaveStarted.WaitAsync(Timeout), "the aborted round's save never started");
        await Task.Delay(300);
        Assert.False(stopping.IsCompleted, "the host stopped without waiting for the save");
        server.Store.SavesMayRun.Set();
        await stopping.WaitAsync(Timeout);

        Assert.Equal("serverShutdown", Assert.Single(server.Store.Snapshot()).Envelope.End.AbortReason);
    }

    /// <summary>
    /// Hosted services stop in the reverse of this order, so the writer, registered first, stops after Kestrel and the
    /// scheduler, and is still there for whatever they end on the way down.
    /// </summary>
    [Fact]
    public async Task The_round_writer_is_the_first_hosted_service_and_Kestrel_the_last()
    {
        using var certificate = TestCertificates.CreateServer();
        using var folder = new TempFolder();
        using var store = new TestStore(folder.File("ranked.db"));
        await using var app = RankedServerHost.Build(
            new RankedServerOptions { ListenAddress = "127.0.0.1", Port = 0, DatabasePath = folder.File("ranked.db") },
            certificate, new FakeIdentityVerifier(), store);

        var hosted = app.Services.GetServices<IHostedService>().Select(s => s.GetType().Name).ToArray();

        Assert.Equal((nameof(RoundWriter), "GenericWebHostService"), (hosted[0], hosted[^1]));
    }

    [Theory]
    [InlineData(nameof(RankedServerOptions.MinFreeDiskMb), -1)]
    [InlineData(nameof(RankedServerOptions.RoundStartBurst), 0)]
    [InlineData(nameof(RankedServerOptions.RoundStartIntervalMs), 0)]
    [InlineData(nameof(RankedServerOptions.StoreWatchIntervalMs), 0)]
    public async Task A_storage_limit_out_of_range_fails_the_start(string option, int value)
    {
        var error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => TestServer.StartAsync(
            configure: o => typeof(RankedServerOptions).GetProperty(option)!.SetValue(o, value)));

        Assert.Contains("Ranked:" + option, error.Message, StringComparison.Ordinal);
    }

    private static async Task StartAndStopAsync(RawRankedClient client)
    {
        await client.SendAsync(new StartRoundMessage());
        var starting = await client.ReceiveAsync<RoundStartingMessage>(Timeout);
        await client.SendAsync(new StopRoundMessage { RoundId = starting.RoundId, Reason = RankedStopReasons.Restart });
        await client.ReceiveAsync<RoundEndedMessage>(Timeout);
    }
}

/// <summary>
/// The scenarios that need a completed round, each on a server of its own, all started together. Each test awaits its own.
/// </summary>
public sealed class SavedResultRounds : IAsyncLifetime
{
    public const ulong Player = 76561198000000001;
    public const ulong OtherPlayer = 76561198000000002;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>A round is 3 s of countdown and 60 s of play; the rest is for a slow machine.</summary>
    private static readonly TimeSpan RoundTimeout = TimeSpan.FromSeconds(100);

    public Task CompletedWaits { get; private set; } = Task.CompletedTask;

    public Task FailedSave { get; private set; } = Task.CompletedTask;

    public Task StartWhilePending { get; private set; } = Task.CompletedTask;

    public Task SwitchWhilePending { get; private set; } = Task.CompletedTask;

    public Task LateShot { get; private set; } = Task.CompletedTask;

    public Task PlaceHeld { get; private set; } = Task.CompletedTask;

    public Task DrainOverWss { get; private set; } = Task.CompletedTask;

    public Task DrainOverChannel { get; private set; } = Task.CompletedTask;

    public Task DrainGap { get; private set; } = Task.CompletedTask;

    public Task DrainGapAborted { get; private set; } = Task.CompletedTask;

    public Task DrainRanOut { get; private set; } = Task.CompletedTask;

    public Task Replaced { get; private set; } = Task.CompletedTask;

    public Task InitializeAsync()
    {
        CompletedWaits = Task.Run(PlayCompletedWaitsAsync);
        FailedSave = Task.Run(PlayFailedSaveAsync);
        StartWhilePending = Task.Run(PlayStartWhilePendingAsync);
        SwitchWhilePending = Task.Run(PlaySwitchWhilePendingAsync);
        LateShot = Task.Run(PlayLateShotAsync);
        PlaceHeld = Task.Run(PlayPlaceHeldAsync);
        DrainOverWss = Task.Run(PlayDrainOverWssAsync);
        DrainOverChannel = Task.Run(() => PlayDrainOnChannelAsync(saveAsTheDrainStarts: false));
        DrainGap = Task.Run(() => PlayDrainOnChannelAsync(saveAsTheDrainStarts: true));
        DrainGapAborted = Task.Run(() => PlayDrainOnChannelAsync(saveAsTheDrainStarts: true, abort: true));
        DrainRanOut = Task.Run(PlayDrainRanOutAsync);
        Replaced = Task.Run(PlayReplacedAsync);
        return Task.CompletedTask;
    }

    // Each test reports its own scenario's failure; this only keeps a server from outliving the class.
    public Task DisposeAsync() => Task.WhenAny(Task.WhenAll(
        CompletedWaits, FailedSave, StartWhilePending, SwitchWhilePending, LateShot, PlaceHeld, DrainOverWss, DrainOverChannel,
        DrainGap, DrainGapAborted, DrainRanOut, Replaced));

    public static async Task<RawRankedClient> SignedInAsync(TestServer server, ulong steamId)
    {
        var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(steamId);
        return client;
    }

    private static async Task PlayCompletedWaitsAsync()
    {
        await using var server = await TestServer.StartAsync();
        server.Store.SavesMayRun.Reset();
        await using var client = await SignedInAsync(server, Player);
        long roundId = await PlayUntilSavingAsync(server, client);

        await AssertNoResultAsync(client);
        server.Store.SavesMayRun.Set();
        var ended = await NextAsync<RoundEndedMessage>(client);

        Assert.Equal((roundId, RankedTerminals.Completed, true, 1), (ended.RoundId, ended.Terminal, ended.NewBest, ended.Rank));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    private static async Task PlayFailedSaveAsync()
    {
        await using var server = await TestServer.StartAsync();
        server.Store.FailSaves = true;
        await using var client = await SignedInAsync(server, Player);
        await PlayUntilSavingAsync(server, client);

        var error = await NextAsync<ServerErrorMessage>(client);

        Assert.Equal(RankedErrorCodes.InternalError, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
        Assert.Empty(server.Store.Snapshot());
    }

    private static async Task PlayStartWhilePendingAsync()
    {
        await using var server = await TestServer.StartAsync();
        server.Store.SavesMayRun.Reset();
        await using var client = await SignedInAsync(server, Player);
        long roundId = await PlayUntilSavingAsync(server, client);

        // A stop for the round that is waiting is ignored, as for any that has ended: the next answer is the start's.
        await client.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
        await client.SendAsync(new StartRoundMessage());
        var error = await NextAsync<ServerErrorMessage>(client);
        server.Store.SavesMayRun.Set();
        var ended = await NextAsync<RoundEndedMessage>(client);

        Assert.Equal(RankedErrorCodes.Busy, error.Code);
        Assert.Equal(roundId, ended.RoundId);
    }

    /// <summary>
    /// A token lasts 10 s, so the channel is bound before the round, but its <c>bound</c> is left unacknowledged until the
    /// save is pending: the switch then comes too late, as it would during the round.
    /// </summary>
    private static async Task PlaySwitchWhilePendingAsync()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ChannelSwitchWindowMs = 200_000);
        server.Store.SavesMayRun.Reset();
        await using var client = await SignedInAsync(server, Player);
        var offer = await client.OfferAsync(Timeout);
        await using var channel = await RawChannelClient.ConnectAsync("127.0.0.1", server.ChannelPort, server.Pin);
        channel.Acknowledge = false;
        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);
        await PlayUntilSavingAsync(server, client);
        var closed = channel.WaitForCloseAsync(RoundTimeout);
        Assert.False(closed.IsCompleted, "the channel was gone before the switch was tried");

        channel.Acknowledge = true;
        await closed.WaitAsync(Timeout);
        server.Store.SavesMayRun.Set();

        // Still on WSS, where the result then arrives.
        await NextAsync<RoundEndedMessage>(client);
    }

    private static async Task PlayLateShotAsync()
    {
        await using var server = await TestServer.StartAsync();
        server.Store.SavesMayRun.Reset();
        await using var client = await SignedInAsync(server, Player);
        await client.SendAsync(new StartRoundMessage());
        long roundId = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
        var follower = new RawTargetFollower();
        follower.OnSpawned(await client.ReceiveAsync<TargetSpawnedMessage>(Timeout), client.LastReceiptUs);

        // One miss, so that the round's counts can't be mistaken for the 0/0 of no round at all.
        await Task.Delay(300);
        var aim = follower.AimNow(ServerClock.NowUs);
        int x = aim.X < PayloadLimits.MaxXExclusive / 2 ? aim.X + 51_200 : aim.X - 51_200;
        await client.SendAsync(new ShotMessage { RoundId = roundId, Sequence = 0, TargetId = aim.TargetId, TargetTick = aim.Tick, X = x, Y = aim.Y });
        var miss = await NextAsync<ShotDecidedMessage>(client);
        Assert.Equal((RankedShotStatuses.Miss, 0, 1), (miss.Status, miss.Hits, miss.Misses));
        Assert.True(await server.Store.SaveStarted.WaitAsync(RoundTimeout), "the round never ended");

        await client.SendAsync(new ShotMessage { RoundId = roundId, Sequence = 1, TargetId = aim.TargetId, TargetTick = aim.Tick, X = x, Y = aim.Y });
        var late = await NextAsync<ShotDecidedMessage>(client);

        Assert.Equal((RankedShotStatuses.Rejected, RankedRejectReasons.NotRunning, 0, 1), (late.Status, late.Reason, late.Hits, late.Misses));
    }

    private static async Task PlayPlaceHeldAsync()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.MaxRounds = 1);
        server.Store.SavesMayRun.Reset();
        await using var a = await SignedInAsync(server, Player);
        await PlayUntilSavingAsync(server, a);
        await a.DisposeAsync();

        // The server has ended A's connection once its login session has ended.
        var watch = Stopwatch.StartNew();
        while (!server.Verifier.Ended.Contains(Player))
        {
            Assert.True(watch.Elapsed < Timeout, "the server never saw the disconnect");
            await Task.Delay(10);
        }

        await using var b = await SignedInAsync(server, OtherPlayer);
        await b.SendAsync(new StartRoundMessage());
        var error = await NextAsync<ServerErrorMessage>(b);
        Assert.Equal((RankedErrorCodes.Busy, "the server is full"), (error.Code, error.Message));

        server.Store.SavesMayRun.Set();
        Assert.Single(server.Store.Snapshot());

        // The place is given back just after the save, on the writer's thread, which Snapshot has waited for.
        await b.SendAsync(new StartRoundMessage());
        await NextAsync<RoundStartingMessage>(b);
    }

    private static async Task PlayDrainOverWssAsync()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 20_000);
        server.Store.SavesMayRun.Reset();
        await using var idle = await SignedInAsync(server, OtherPlayer);
        await using var client = await SignedInAsync(server, Player);
        long roundId = await PlayUntilSavingAsync(server, client);

        Task stopping = server.StopAsync();
        await NextAsync<ServerErrorMessage>(idle);
        await AssertNoResultAsync(client);
        Assert.False(stopping.IsCompleted);
        server.Store.SavesMayRun.Set();
        var ended = await NextAsync<RoundEndedMessage>(client);
        var error = await NextAsync<ServerErrorMessage>(client);

        Assert.Equal(roundId, ended.RoundId);
        Assert.Equal(RankedErrorCodes.ServerShutdown, error.Code);
        await stopping.WaitAsync(Timeout);
    }

    /// <summary>
    /// The server's datagrams are dropped while the result goes out, so a connection that doesn't wait for the game to
    /// acknowledge it closes while the game still doesn't have it. With <paramref name="saveAsTheDrainStarts"/> the save
    /// finishes after the registry has started draining and before the connection has heard of it. With
    /// <paramref name="abort"/> the game stops the round in that same gap, rather than the round completing before it.
    /// </summary>
    private static async Task PlayDrainOnChannelAsync(bool saveAsTheDrainStarts, bool abort = false)
    {
        RankedServerOptions? options = null;
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.ShutdownDrainMs = 20_000;
            options = o;
        });
        server.Store.SavesMayRun.Reset();
        bool dropping = false;
        using var relay = new UdpRelay(
            server.ChannelPort,
            datagram => [datagram],
            datagram => Volatile.Read(ref dropping) ? [] : [datagram]);
        options!.ChannelAdvertisedPort = relay.Port;
        await using var idle = await SignedInAsync(server, OtherPlayer);
        await using var wss = await SignedInAsync(server, Player);
        var offer = await wss.OfferAsync(Timeout);
        await using var channel = await RawChannelClient.ConnectAsync("127.0.0.1", offer.Port, server.Pin);
        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);
        await channel.SendAsync(new StartRoundMessage());
        long roundId = (await NextAsync<RoundStartingMessage>(channel, Timeout)).RoundId;
        if (!abort)
        {
            Assert.True(await server.Store.SaveStarted.WaitAsync(RoundTimeout), "the round never ended");
        }

        Volatile.Write(ref dropping, true);

        // Registered after the connection's own callback, so it runs before it.
        int storedBeforeTheConnectionHeard = 0;
        using var finishing = !saveAsTheDrainStarts
            ? default
            : server.DrainStarted.Register(() =>
            {
                if (abort)
                {
                    // The save starting says the server has the stop; the count below fails if it never did.
                    channel.SendAsync(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart }).GetAwaiter().GetResult();
                    server.Store.SaveStarted.Wait(Timeout);
                }

                server.Store.SavesMayRun.Set();
                storedBeforeTheConnectionHeard = server.Store.Snapshot().Count;
            });
        Task stopping = server.StopAsync();
        await NextAsync<ServerErrorMessage>(idle);
        if (!saveAsTheDrainStarts)
        {
            server.Store.SavesMayRun.Set();
        }

        // Well within the 2 s the server waits for the acknowledgement: nothing closes while the result is still lost.
        await Assert.ThrowsAsync<TimeoutException>(() => wss.ReceiveAsync<RankedServerMessage>(TimeSpan.FromMilliseconds(500)));
        Assert.Equal(saveAsTheDrainStarts ? 1 : 0, storedBeforeTheConnectionHeard);
        Volatile.Write(ref dropping, false);
        var ended = await NextAsync<RoundEndedMessage>(channel, Timeout);
        var error = await NextAsync<ServerErrorMessage>(wss);

        Assert.Equal((roundId, abort ? RankedTerminals.Aborted : RankedTerminals.Completed), (ended.RoundId, ended.Terminal));
        Assert.Equal(RankedErrorCodes.ServerShutdown, error.Code);
        await stopping.WaitAsync(Timeout);
    }

    private static async Task PlayDrainRanOutAsync()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 500);
        server.Store.SavesMayRun.Reset();
        await using var client = await SignedInAsync(server, Player);
        await PlayUntilSavingAsync(server, client);

        Task stopping = server.StopAsync();
        await Task.Delay(TimeSpan.FromSeconds(1));
        server.Store.SavesMayRun.Set();
        var error = await NextAsync<ServerErrorMessage>(client);

        Assert.Equal(RankedErrorCodes.ServerShutdown, error.Code);
        await client.WaitForCloseAsync(Timeout);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ReceiveAsync<RankedServerMessage>(Timeout));
        await stopping.WaitAsync(Timeout);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    private static async Task PlayReplacedAsync()
    {
        await using var server = await TestServer.StartAsync();
        server.Store.SavesMayRun.Reset();
        await using var first = await SignedInAsync(server, Player);
        await PlayUntilSavingAsync(server, first);

        await using var second = await SignedInAsync(server, Player);
        var error = await NextAsync<ServerErrorMessage>(first);
        server.Store.SavesMayRun.Set();

        Assert.Equal(RankedErrorCodes.Replaced, error.Code);
        Assert.Single(server.Store.Snapshot());
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
        await second.SendAsync(new StartRoundMessage());
        await NextAsync<RoundStartingMessage>(second);
    }

    /// <summary>Plays a round to its end without a shot, and returns once the writer has begun to save it.</summary>
    private static async Task<long> PlayUntilSavingAsync(TestServer server, RawRankedClient client)
    {
        await client.SendAsync(new StartRoundMessage());
        long roundId = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
        Assert.True(await server.Store.SaveStarted.WaitAsync(RoundTimeout), "the round never ended");
        return roundId;
    }

    /// <summary>For a second nothing but the targets the round spawned before it ended: no result, and no error.</summary>
    private static async Task AssertNoResultAsync(RawRankedClient client)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(1))
        {
            try
            {
                var message = await client.ReceiveAsync<RankedServerMessage>(TimeSpan.FromMilliseconds(100));
                Assert.True(message is TargetSpawnedMessage or TargetChangedMessage, $"expected no result yet, but received {message}");
            }
            catch (TimeoutException)
            {
            }
        }
    }

    /// <summary>The next <typeparamref name="T"/>, past target spawns and changes only: any other message fails.</summary>
    private static Task<T> NextAsync<T>(RawRankedClient client) where T : RankedServerMessage =>
        NextAsync<T>(() => client.ReceiveAsync<RankedServerMessage>(Timeout));

    private static Task<T> NextAsync<T>(RawChannelClient channel, TimeSpan timeout) where T : RankedServerMessage =>
        NextAsync<T>(() => channel.ReceiveAsync<RankedServerMessage>(timeout));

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
                message is TargetSpawnedMessage or TargetChangedMessage, $"expected {typeof(T).Name}, but received {message}");
        }
    }
}
