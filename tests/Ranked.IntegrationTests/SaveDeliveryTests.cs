using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.RankedBot;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public class SaveDeliveryTests
{
    private const ulong Player = 76561198000000001;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData("saveFailed")]
    [InlineData("saveUnconfirmed")]
    public async Task Game_receives_the_save_error_when_channel_close_overtakes_WSS(string code)
    {
        await using var server = await TestServer.StartAsync(roundStore: new FailedStore(code));
        var clock = new StopwatchClock();
        var transport = new ChannelRankedTransport(clock);
        using var game = new RankedConnection(transport);
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        var started = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Closed += _ => closed.TrySetResult();
        transport.Received += (message, _) =>
        {
            if (message is LeaderboardPageMessage)
            {
                // Hold only the WSS reader. The DTLS receive thread can still process close_notify.
                holding.TrySetResult();
                release.Wait(Timeout + Timeout);
            }
            else if (message is RoundStartingMessage round)
            {
                started.TrySetResult(round.RoundId);
            }
        };

        await game.SignInAsync(server.Endpoint, new FakeSteamIdentity(Player), "test", "none", default);
        using var timeout = new CancellationTokenSource(Timeout);
        while (transport.ChannelState != ChannelState.Bound)
        {
            await Task.Delay(5, timeout.Token);
        }

        try
        {
            new LeaderboardClient(game).Begin(null);
            await holding.Task.WaitAsync(Timeout);
            game.Post(new StartRoundMessage());
            long id = await started.Task.WaitAsync(Timeout);
            game.Post(new StopRoundMessage { RoundId = id, Reason = RankedStopReasons.Restart });
            while (!closed.Task.IsCompleted && transport.ChannelState == ChannelState.Bound)
            {
                await Task.Delay(5, timeout.Token);
            }
        }
        finally
        {
            release.Set();
        }

        await closed.Task.WaitAsync(Timeout);
        Assert.True(game.TryDequeue(out var first, out _));
        Assert.IsType<RoundStartingMessage>(first);
        Assert.True(game.TryDequeue(out var final, out _));
        Assert.Equal(code, Assert.IsType<ServerErrorMessage>(final).Code);
        Assert.False(game.TryDequeue(out _, out _));
        Assert.Equal(RankedConnectionState.Closed, game.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task No_result_until_commit_on_either_path(bool onChannel)
    {
        using var file = new TestDatabase();
        var store = new GatedRoundStore(file.Store);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = onChannel ? await BindAsync(server, wss) : null;
        var game = new RoundPath(wss, channel);
        long id = await game.StartAsync();
        await using var other = await SignedInAsync(server, Player + 1);
        try
        {
            var target = await game.NextAsync<TargetSpawnedMessage>();
            Assert.Equal((id, 0, 0), (target.RoundId, target.TargetId, target.StartTick));
            // The change proves the preceding tick is old enough to judge. The corner is outside every target.
            var changed = await game.NextAsync<TargetChangedMessage>();
            await game.SendAsync(Shot(id, 0) with { TargetTick = changed.TargetTick - 1, X = PayloadLimits.MinX, Y = PayloadLimits.MinY });
            await game.StopAsync(id);
            await store.Entered.WaitAsync(Timeout);

            // Each read requires this exact next frame. An early result fails on either path.
            var decision = await game.NextAsync<ShotDecidedMessage>();
            Assert.Equal((id, 0, "miss", 0, 1), (decision.RoundId, decision.Sequence, decision.Status, decision.Hits, decision.Misses));
            await game.AnswerPingAsync();
            await game.SendAsync(Shot(id, 1));
            await game.SendAsync(Shot(id ^ 1, 2));
            await game.SendAsync(new StopRoundMessage { RoundId = id, Reason = RankedStopReasons.Menu });
            await game.SendAsync(new StartRoundMessage());
            var late = await game.NextAsync<ShotDecidedMessage>();
            Assert.Equal((id, 1, "rejected", "notRunning", 0, 1),
                (late.RoundId, late.Sequence, late.Status, late.Reason, late.Hits, late.Misses));
            var unrelated = await game.NextAsync<ShotDecidedMessage>();
            Assert.Equal((id ^ 1, 2, "notRunning", 0, 0),
                (unrelated.RoundId, unrelated.Sequence, unrelated.Reason, unrelated.Hits, unrelated.Misses));
            var refusal = await game.NextAsync<ServerErrorMessage>();
            Assert.Equal("busy", refusal.Code);

            await other.SendAsync(new StartRoundMessage());
            var started = await other.ReceiveAsync<RoundStartingMessage>(Timeout);
            Assert.Equal(started.RoundId, (await other.ReceiveAsync<TargetSpawnedMessage>(Timeout)).RoundId);
            await game.AnswerPingAsync();
            Assert.False(file.Verifies(id));
        }
        finally
        {
            store.Release();
        }

        var ended = await game.NextAsync<RoundEndedMessage>();
        Assert.Equal((id, "aborted", "restart"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        Assert.Equal((0, 1, 0), (ended.Hits, ended.Misses, ended.Rejected));
        Assert.True(file.Verifies(id));
        // A duplicate result would arrive before the next roundStarting.
        await game.StartAsync();
        Assert.Equal(1, store.Submissions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replacement_cannot_receive_old_result(bool onChannel)
    {
        var memory = new InMemoryRoundStore();
        var store = new GatedRoundStore(memory);
        await using var server = await TestServer.StartAsync(configure: o => o.MaxRounds = 2, roundStore: store);
        await using var old = await SignedInAsync(server, Player);
        await using var channel = onChannel ? await BindAsync(server, old) : null;
        long oldId = await new RoundPath(old, channel).StartAsync();

        var elapsed = Stopwatch.StartNew();
        try
        {
            await using var replacement = await SignedInAsync(server, Player);
            await using var replacementChannel = onChannel ? await BindAsync(server, replacement) : null;
            var game = new RoundPath(replacement, replacementChannel);
            await store.Entered.WaitAsync(Timeout);
            long newId = await game.StartAsync();
            Assert.Equal(2, server.RunningRounds);
            Assert.Equal("replaced", (await old.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
            Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds(1.9), Timeout);
            Assert.Equal(WebSocketCloseStatus.PolicyViolation, await old.ReceiveCloseAsync(Timeout));
            if (channel is not null)
            {
                Assert.Equal(RawChannelClient.ServerClosed, await channel.ReceiveCloseAsync(Timeout));
            }

            Assert.Equal(2, server.RunningRounds);
            Assert.Empty(memory.Snapshot());
            store.Release();

            await WaitForRoundsAsync(server, 1);
            var record = Assert.Single(memory.Snapshot());
            Assert.Equal((oldId, "replaced"), (record.Envelope.RoundId, record.Envelope.End.AbortReason));
            // The replacement's next response must belong to its own live round, even after the old save completes.
            await game.SendAsync(Shot(newId, 0));
            Assert.Equal(newId, (await game.NextAsync<ShotDecidedMessage>()).RoundId);
            Assert.Equal(1, server.RunningRounds);
            await game.StopAsync(newId);
            Assert.Equal(newId, (await game.NextAsync<RoundEndedMessage>()).RoundId);
            await WaitForRoundsAsync(server, 0);
            Assert.Equal(2, store.Submissions);
        }
        finally
        {
            store.Release();
        }
    }

    [Theory]
    [InlineData(false, "authFailed", "steamInvalid")]
    [InlineData(true, "authFailed", "steamInvalid")]
    [InlineData(false, "protocolViolation", "protocolViolation")]
    [InlineData(true, "protocolViolation", "protocolViolation")]
    [InlineData(false, "rateLimited", "protocolViolation")]
    [InlineData(true, "rateLimited", "protocolViolation")]
    public async Task Committed_abort_uses_original_path_before_teardown(bool onChannel, string code, string reason)
    {
        var memory = new InMemoryRoundStore();
        var store = new GatedRoundStore(memory);
        await using var server = await TestServer.StartAsync(configure: o => o.MaxShotsPerRound = 1, roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = onChannel ? await BindAsync(server, wss) : null;
        var game = new RoundPath(wss, channel);
        long id = await game.StartAsync();
        try
        {
            switch (code)
            {
                case "authFailed":
                    server.Verifier.Withdraw(Player, "cancelled");
                    break;
                case "rateLimited":
                    await game.SendAsync(Shot(id, 0));
                    await game.NextAsync<ShotDecidedMessage>();
                    await game.SendAsync(Shot(id, 1));
                    break;
                default:
                    await wss.SendRawAsync("{");
                    break;
            }

            await store.Entered.WaitAsync(Timeout);
            Assert.Equal(1, server.RunningRounds);
            // Play is already revoked. A later violation cannot change the reason or submit again.
            await game.SendAsync(new StartRoundMessage());
            await wss.SendRawAsync("{");
        }
        finally
        {
            store.Release();
        }

        var ended = await game.NextAsync<RoundEndedMessage>();
        Assert.Equal((id, "aborted", reason), (ended.RoundId, ended.Terminal, ended.AbortReason));
        Assert.Equal(code, (await wss.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await wss.WaitForCloseAsync(Timeout));
        var envelope = Assert.Single(memory.Snapshot()).Envelope;
        Assert.Equal((id, reason, onChannel ? "channel" : "wss"), (envelope.RoundId, envelope.End.AbortReason, envelope.Transport));
        Assert.Equal(0, server.RunningRounds);
        Assert.Equal(1, store.Submissions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Disconnect_keeps_the_place_until_the_original_save_finishes(bool onChannel, bool alreadyStopped)
    {
        var memory = new InMemoryRoundStore();
        var store = new GatedRoundStore(memory);
        await using var server = await TestServer.StartAsync(configure: o => o.MaxRounds = 1, roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = onChannel ? await BindAsync(server, wss) : null;
        var game = new RoundPath(wss, channel);
        long id = await game.StartAsync();
        await using var other = await SignedInAsync(server, Player + 1);
        try
        {
            if (alreadyStopped)
            {
                await game.StopAsync(id);
                await store.Entered.WaitAsync(Timeout);
            }

            await wss.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1.5));
            await store.Entered.WaitAsync(Timeout);
            await other.SendAsync(new StartRoundMessage());
            Assert.Equal("busy", (await other.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
            Assert.Equal(1, server.RunningRounds);
        }
        finally
        {
            store.Release();
        }

        await WaitForRoundsAsync(server, 0);
        var envelope = Assert.Single(memory.Snapshot()).Envelope;
        Assert.Equal((id, alreadyStopped ? "restart" : "connectionLost"), (envelope.RoundId, envelope.End.AbortReason));
        Assert.Equal(1, store.Submissions);
        await other.SendAsync(new StartRoundMessage());
        await other.ReceiveAsync<RoundStartingMessage>(Timeout);
    }

    [Theory]
    [InlineData(false, "saveFailed", false)]
    [InlineData(true, "saveFailed", false)]
    [InlineData(false, "saveUnconfirmed", false)]
    [InlineData(true, "saveUnconfirmed", false)]
    [InlineData(false, "saveFailed", true)]
    [InlineData(true, "saveUnconfirmed", true)]
    public async Task Failed_saves_close_over_wss_and_preserve_forced_abort_policy(bool onChannel, string failure, bool forced)
    {
        var store = new GatedRoundStore(new FailedStore(failure));
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        await using var other = await SignedInAsync(server, Player + 1);
        await using var channel = onChannel ? await BindAsync(server, wss) : null;
        var game = new RoundPath(wss, channel);
        long id = await game.StartAsync();
        try
        {
            if (forced)
            {
                await wss.SendRawAsync("{");
            }
            else
            {
                await game.StopAsync(id);
            }

            await store.Entered.WaitAsync(Timeout);
        }
        finally
        {
            store.Release();
        }

        var error = await wss.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(forced ? "protocolViolation" : failure, error.Code);
        Assert.DoesNotContain("private", error.Message);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await wss.ReceiveCloseAsync(Timeout));
        if (channel is not null)
        {
            Assert.Equal(RawChannelClient.ServerClosed, await channel.ReceiveCloseAsync(Timeout));
        }

        Assert.Equal(1, server.Stats.TakeSnapshot(0).SaveFailures);
        Assert.Equal(0, server.RunningRounds);
        Assert.Equal(1, store.Submissions);
        await other.SendAsync(new StartRoundMessage());
        Assert.Equal("busy", (await other.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_wss_round_cannot_bind_or_switch_while_saving(bool alreadyBound)
    {
        var store = new GatedRoundStore(new InMemoryRoundStore());
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        var offer = await wss.OfferAsync(Timeout);
        await using var channel = await RawChannelClient.ConnectAsync("127.0.0.1", offer.Port, server.Pin);
        var bind = new BindMessage { Token = offer.Token };
        if (alreadyBound)
        {
            channel.Acknowledge = false;
            await channel.SendAsync(bind);
            await channel.ReceiveAsync<BoundMessage>(Timeout);
        }

        var game = new RoundPath(wss, null);
        long id = await game.StartAsync();
        try
        {
            await game.StopAsync(id);
            await store.Entered.WaitAsync(Timeout);
            channel.Acknowledge = true;
            await channel.SendAsync(alreadyBound ? new StartRoundMessage() : bind);
            await channel.WaitForCloseAsync(Timeout);
        }
        finally
        {
            store.Release();
        }

        Assert.Equal(id, (await game.NextAsync<RoundEndedMessage>()).RoundId);
        await game.AnswerPingAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_closing_channel_flushes_past_a_backlog_within_the_original_deadline(bool resumeAcknowledgements)
    {
        const int shots = 16;
        var memory = new InMemoryRoundStore();
        var store = new GatedRoundStore(memory);
        await using var server = await TestServer.StartAsync(configure: o => o.MaxShotsPerRound = shots, roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = await BindAsync(server, wss);
        var game = new RoundPath(wss, channel);
        long id = await game.StartAsync();
        channel.Acknowledge = false;
        var elapsed = Stopwatch.StartNew();
        try
        {
            // Sixteen decisions exceed a datagram. The following shot closes the round in that same ordered stream.
            for (int i = 0; i <= shots; i++)
            {
                await game.SendAsync(Shot(id, i));
            }

            await store.Entered.WaitAsync(Timeout);
            if (!resumeAcknowledgements)
            {
                // Consume part of the close window while saving. The flush must not restart that window.
                await Task.Delay(1_300);
            }
        }
        finally
        {
            store.Release();
        }

        // Keep the first datagram outstanding until the server has already committed and enqueued the result.
        await WaitForRoundsAsync(server, 0);
        if (!resumeAcknowledgements)
        {
            Assert.Equal("rateLimited", (await wss.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
            Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(3));
            return;
        }

        channel.Acknowledge = true;
        for (int i = 0; i < shots; i++)
        {
            var decision = await game.NextAsync<ShotDecidedMessage>();
            Assert.Equal((id, i), (decision.RoundId, decision.Sequence));
        }

        var ended = await game.NextAsync<RoundEndedMessage>();
        Assert.Equal((id, "protocolViolation"), (ended.RoundId, ended.AbortReason));
        Assert.Equal("rateLimited", (await wss.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await wss.WaitForCloseAsync(Timeout));
        Assert.Equal(shots, Assert.Single(memory.Snapshot()).Envelope.Shots.Count);
    }

    [Fact]
    public async Task Channel_overflow_while_saving_drops_the_connection_but_keeps_the_record_and_place()
    {
        var memory = new InMemoryRoundStore();
        var store = new GatedRoundStore(memory);
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.PongTimeoutMs = 30_000;
            o.MaxMessagesPerSecond = 100;
        }, roundStore: store);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = await BindAsync(server, wss);
        var game = new RoundPath(wss, channel);
        long id = await game.StartAsync();
        try
        {
            await game.StopAsync(id);
            await store.Entered.WaitAsync(Timeout);
            channel.Acknowledge = false;
            // Fill most of the delivery window with busy replies. Pings fill the remaining slots.
            for (int i = 0; i < 48; i++)
            {
                await game.SendAsync(new StartRoundMessage());
                if (i % 8 == 7)
                {
                    await Task.Delay(20);
                }
            }

            Assert.Equal(WebSocketCloseStatus.PolicyViolation, await wss.ReceiveCloseAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(1, server.RunningRounds);
        }
        finally
        {
            store.Release();
        }

        await WaitForRoundsAsync(server, 0);
        var envelope = Assert.Single(memory.Snapshot()).Envelope;
        Assert.Equal((id, "restart"), (envelope.RoundId, envelope.End.AbortReason));
        Assert.Equal(1, store.Submissions);
    }

    [Fact]
    public async Task A_save_already_pending_at_drain_start_waits_for_its_channel_acknowledgement()
    {
        var store = new GatedRoundStore(new InMemoryRoundStore());
        await using var server = await TestServer.StartAsync(configure: o => o.ShutdownDrainMs = 30_000, roundStore: store);
        await using var idle = await SignedInAsync(server, Player + 1);
        await using var wss = await SignedInAsync(server, Player);
        await using var channel = await BindAsync(server, wss);
        var game = new RoundPath(wss, channel);
        long id = await game.StartAsync();
        Task stopping;
        try
        {
            await game.StopAsync(id);
            await store.Entered.WaitAsync(Timeout);
            channel.Acknowledge = false;
            stopping = server.StopAsync();
            Assert.Equal("serverShutdown", (await idle.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
            await game.AnswerPingAsync();
        }
        finally
        {
            store.Release();
        }

        Assert.Equal(id, (await game.NextAsync<RoundEndedMessage>()).RoundId);
        Assert.Equal(1, server.RunningRounds);
        Assert.False(stopping.IsCompleted);
        channel.Acknowledge = true;
        Assert.Equal("serverShutdown", (await wss.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
        await stopping.WaitAsync(Timeout);
        Assert.Equal(0, server.RunningRounds);
    }

    private static async Task WaitForRoundsAsync(TestServer server, int expected)
    {
        var watch = Stopwatch.StartNew();
        while (server.RunningRounds != expected && watch.Elapsed < Timeout)
        {
            await Task.Delay(5);
        }

        Assert.Equal(expected, server.RunningRounds);
    }

    private static ShotMessage Shot(long id, int sequence) =>
        new() { RoundId = id, Sequence = sequence, TargetId = 0, TargetTick = 0, X = 100_000, Y = 100_000 };

    private static async Task<RawRankedClient> SignedInAsync(TestServer server, ulong steamId)
    {
        var wss = await RawRankedClient.ConnectAsync(server.Port);
        await wss.SignInAsync(steamId);
        return wss;
    }

    private static async Task<RawChannelClient> BindAsync(TestServer server, RawRankedClient wss)
    {
        var offer = await wss.OfferAsync(Timeout);
        var channel = await RawChannelClient.ConnectAsync("127.0.0.1", offer.Port, server.Pin);
        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);
        return channel;
    }

    private sealed class RoundPath(RawRankedClient wss, RawChannelClient? channel)
    {
        public Task SendAsync(RankedClientMessage message) => channel?.SendAsync(message) ?? wss.SendAsync(message);

        public Task<T> NextAsync<T>() where T : RankedServerMessage =>
            channel?.ReceiveAsync<T>(Timeout) ?? wss.ReceiveAsync<T>(Timeout);

        public async Task<long> StartAsync()
        {
            await SendAsync(new StartRoundMessage());
            return (await NextAsync<RoundStartingMessage>()).RoundId;
        }

        public Task StopAsync(long id) => SendAsync(new StopRoundMessage { RoundId = id, Reason = RankedStopReasons.Restart });

        public async Task AnswerPingAsync()
        {
            SetAutoPong(false);
            var ping = await NextAsync<PingMessage>();
            SetAutoPong(true);
            await SendAsync(new PongMessage { PingId = ping.PingId });
        }

        private void SetAutoPong(bool enabled)
        {
            if (channel is null)
            {
                wss.AutoPong = enabled;
            }
            else
            {
                channel.AutoPong = enabled;
            }
        }
    }

    private sealed class TestDatabase : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
        private string DatabasePath => Path.Combine(_directory.FullName, "ranked.db");
        public RankedStore Store { get; }

        public TestDatabase()
        {
            var database = new RankedDatabase(DatabasePath);
            database.Initialize();
            Store = new RankedStore(database);
        }

        public bool Verifies(long id) =>
            AdminCommand.Run(["verify", id.ToString(CultureInfo.InvariantCulture)], DatabasePath, TextWriter.Null, TextWriter.Null) == 0;

        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class FailedStore(string failure) : IRoundStore
    {
        public Admission? CheckIn(ulong steamId, DateTimeOffset now, Func<bool> canAdmit) => canAdmit() ? new(false, null) : null;
        public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc) =>
            throw (failure == "saveUnconfirmed" ? new SaveUnconfirmedException() : new IOException("private"));
        public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds) => new(RankedBoard.CurrentId, [], null);
        public void Probe() => throw new IOException();
    }
}
