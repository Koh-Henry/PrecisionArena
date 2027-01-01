using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using PrecisionArena.ClientCore;
using PrecisionArena.RankedBot;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;
using Xunit.Abstractions;

namespace PrecisionArena.Ranked.IntegrationTests;

/// <summary>The game's real connection, <see cref="RankedConnection"/> over a <see cref="ChannelRankedTransport"/>, against the real server.</summary>
public class ChannelTransportTests(ITestOutputHelper output)
{
    private const ulong Player = 76561198000000001;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TwoSeconds = TimeSpan.FromSeconds(2);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_orderly_channel_close_without_a_final_WSS_error_stops_play_and_waits_only_briefly(bool dispose)
    {
        RankedServerOptions? options = null;
        var store = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.ReadBoard);
        await using var server = await TestServer.StartAsync(configure: o => options = o, roundStore: store);
        using var peer = StartPeer(server, options!, out var sink);
        using var game = new Game();
        int closes = 0;
        game.Transport.Closed += _ => Interlocked.Increment(ref closes);
        await game.SignInAsync(server);
        var session = await WaitForBindAsync(sink);
        session.Send(BoundReply());
        await WaitForChannelAsync(game, ChannelState.Bound, TwoSeconds);

        // The replacement listener can close DTLS while the actual WSS server remains open.
        var elapsed = Stopwatch.StartNew();
        session.Close("closed by test");
        await WaitUntilAsync(() => game.Transport.ChannelState != ChannelState.Bound
            || game.Connection.State == RankedConnectionState.Closed, TwoSeconds, "the channel to close");
        Assert.Equal(0, Volatile.Read(ref closes));
        try
        {
            if (dispose)
            {
                game.Dispose();
                await Task.Delay(TimeSpan.FromSeconds(2.2));
                Assert.Equal(0, Volatile.Read(ref closes));
                return;
            }

            game.Connection.Post(new StartRoundMessage());
            new LeaderboardClient(game.Connection).Begin(null);
            await WaitUntilAsync(() => Volatile.Read(ref closes) > 0, TimeSpan.FromSeconds(3), "the final control deadline");
            Assert.InRange(elapsed.Elapsed, TimeSpan.FromSeconds(1.8), TimeSpan.FromSeconds(3));
            Assert.Equal(1, Volatile.Read(ref closes));
            Assert.Contains("channel", game.Connection.CloseReason, StringComparison.Ordinal);
            Assert.Equal(0, store.Reads);
            Assert.Equal(0, store.Submissions);
            Assert.Equal(0, server.RunningRounds);
        }
        finally
        {
            store.Release();
        }
    }

    [Fact]
    public async Task Leaderboard_uses_WSS_even_when_the_round_channel_is_bound()
    {
        await using var server = await TestServer.StartAsync();
        using var game = new Game();
        await game.SignInAsync(server);
        await WaitForChannelAsync(game, ChannelState.Bound, TwoSeconds);

        var board = new LeaderboardClient(game.Connection);
        var friends = new ulong[126];
        Array.Fill(friends, ulong.MaxValue);
        int id = board.Begin(friends);
        BoardReply? reply = null;
        await WaitUntilAsync(() => (reply = board.Pump()) is not null, TwoSeconds, "the WSS leaderboard reply");

        Assert.NotNull(reply);
        Assert.Equal((id, RankedLeaderboardKinds.Friends, false), (reply.RequestId, reply.Kind, reply.Busy));
        Assert.Empty(reply.Entries);
        Assert.Equal(RankedConnectionState.Ready, game.Connection.State);
        Assert.Equal(ChannelState.Bound, game.Transport.ChannelState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lobby_replies_on_the_bound_channel_close_without_delivery(bool busy)
    {
        RankedServerOptions? options = null;
        await using var server = await TestServer.StartAsync(configure: o => options = o);
        // A loopback peer with the server's test certificate can send a valid frame on the wrong path.
        using var peer = StartPeer(server, options!, out var sink);
        using var game = new Game();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        game.Transport.Received += (message, _) =>
        {
            if (message is LeaderboardPageMessage or LeaderboardBusyMessage)
                received.TrySetResult();
        };
        await game.SignInAsync(server);
        var session = await WaitForBindAsync(sink);
        session.Send(BoundReply());
        await WaitForChannelAsync(game, ChannelState.Bound, TwoSeconds);

        RankedServerMessage reply = busy
            ? new LeaderboardBusyMessage { RequestId = 1 }
            : new LeaderboardPageMessage
            {
                RequestId = 1, Kind = RankedLeaderboardKinds.Top, BoardId = game.Connection.Welcome!.BoardId,
                Page = 0, Last = true, Entries = [], YourEntry = null,
            };
        session.Send(ChannelFrame.Encode(1, [new(1, RankedCodec.Encode(reply))]));
        await WaitUntilAsync(() => received.Task.IsCompleted || game.Connection.State == RankedConnectionState.Closed,
            TwoSeconds, "the channel to reject the lobby reply");

        Assert.False(received.Task.IsCompleted);
        Assert.Equal(RankedConnectionState.Closed, game.Connection.State);
        Assert.Contains("channel", game.Connection.CloseReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signing_in_binds_the_channel_and_a_round_runs_on_it()
    {
        await using var server = await TestServer.StartAsync();
        using var game = new Game();
        await game.SignInAsync(server);

        await WaitForChannelAsync(game, ChannelState.Bound, TwoSeconds);
        var round = await game.PlayRoundAsync(shots: 3);

        Assert.Equal(3, round.Decisions);
        var envelope = Assert.Single(server.Store.Snapshot()).Envelope;
        Assert.Equal((round.Id, RankedTransports.Channel), (envelope.RoundId, envelope.Transport));
        Assert.Equal(3, envelope.Shots.Count);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
        Assert.Equal(RankedConnectionState.Ready, game.Connection.State);
    }

    [Fact]
    public async Task With_the_channel_disabled_rounds_run_over_wss()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ChannelEnabled = false);
        using var game = new Game();
        await game.SignInAsync(server);

        var round = await game.PlayRoundAsync(shots: 0);

        Assert.Equal(ChannelState.None, game.Transport.ChannelState);
        var envelope = Assert.Single(server.Store.Snapshot()).Envelope;
        Assert.Equal((round.Id, RankedTransports.Wss), (envelope.RoundId, envelope.Transport));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact]
    public async Task With_udp_blocked_the_round_starts_over_wss_after_the_give_up_time_and_pongs_keep_flowing()
    {
        using var blackHole = new UdpBlackHole();
        await using var server = await TestServer.StartAsync(configure: o => o.ChannelAdvertisedPort = blackHole.Port);
        using var game = new Game();

        // The give-up time counts from the offer, which arrives just after welcome, so it is timed from before signing in.
        var watch = Stopwatch.StartNew();
        await game.SignInAsync(server);

        // The offer is handled on the network task, which may lag the sign-in's return by a moment; a startRound posted
        // before it would simply go over WSS at once.
        await WaitForChannelAsync(game, ChannelState.Attempting, TwoSeconds);
        game.Connection.Post(new StartRoundMessage());
        var starting = await game.NextAsync<RoundStartingMessage>(Timeout);
        var elapsed = watch.Elapsed;
        output.WriteLine($"roundStarting {elapsed.TotalMilliseconds:F0} ms after signing in began");

        // The server drops a game that misses a pong for 3 s, so still Ready after 5 s proves pongs kept flowing over WSS.
        Assert.InRange(elapsed, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(7));
        Assert.Equal(ChannelState.GaveUp, game.Transport.ChannelState);
        Assert.Equal(RankedConnectionState.Ready, game.Connection.State);
        Assert.True(blackHole.Dropped > 0, "the game never tried the channel");

        game.Connection.Post(new StopRoundMessage { RoundId = starting.RoundId, Reason = RankedStopReasons.Restart });
        await game.NextAsync<RoundEndedMessage>(Timeout);
        var envelope = Assert.Single(server.Store.Snapshot()).Envelope;
        Assert.Equal((starting.RoundId, RankedTransports.Wss), (envelope.RoundId, envelope.Transport));
        Assert.Equal(RankedConnectionState.Ready, game.Connection.State);
    }

    [Fact]
    public async Task A_round_started_before_the_offer_stays_on_wss_and_its_shots_are_not_held()
    {
        // UDP is blocked, so a channel tried after this round has started would hold its shots until the give-up time.
        using var blackHole = new UdpBlackHole();
        await using var server = await TestServer.StartAsync(configure: o => o.ChannelAdvertisedPort = blackHole.Port);
        using var game = new Game();

        // Raised on WSS's receive task, which reads the channelOffer just behind welcome only once welcome's handlers
        // have returned: this startRound is routed while the transport has no offer yet, every time.
        var startRound = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        game.Transport.Received += (message, _) =>
        {
            if (message is WelcomeMessage)
            {
                startRound.TrySetResult(game.Transport.SendAsync(new StartRoundMessage(), CancellationToken.None));
            }
        };
        await game.SignInAsync(server);
        await await startRound.Task.WaitAsync(Timeout);

        var round = await game.PlayStartedRoundAsync(shots: 1);
        output.WriteLine($"shot decided {round.SlowestDecision.TotalMilliseconds:F0} ms after it was posted");

        Assert.Equal(1, round.Decisions);
        Assert.InRange(round.SlowestDecision, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.Equal(ChannelState.GaveUp, game.Transport.ChannelState);
        // Not one datagram towards the channel: no handshake, so no channel session was ever established.
        Assert.Equal(0, blackHole.Dropped);
        var envelope = Assert.Single(server.Store.Snapshot()).Envelope;
        Assert.Equal((round.Id, RankedTransports.Wss), (envelope.RoundId, envelope.Transport));
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
        Assert.Equal(RankedConnectionState.Ready, game.Connection.State);
    }

    [Fact]
    public async Task A_wrong_pin_on_the_channel_closes_the_whole_connection()
    {
        using var otherCertificate = TestCertificates.CreateServer();
        using var impostor = new ChannelListener(
            new ChannelListenerOptions(IPAddress.Loopback, 0),
            ChannelCredentials.FromCertificate(otherCertificate),
            new RecordingChannelSink(),
            NullLogger.Instance);
        impostor.Start();
        await using var server = await TestServer.StartAsync(configure: o => o.ChannelAdvertisedPort = impostor.Port);
        using var game = new Game();

        await game.SignInAsync(server);

        await WaitUntilAsync(() => game.Connection.State == RankedConnectionState.Closed, Timeout, "the connection to close");
        Assert.Equal(RankedTransportFailure.PinMismatch, game.Connection.TransportFailure);
        Assert.Contains("pin", game.Connection.CloseReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_giving_up_the_channel_never_carries_rounds(bool timerFiresFirst)
    {
        RankedServerOptions? options = null;
        await using var server = await TestServer.StartAsync(configure: o => options = o);
        using var peer = StartPeer(server, options!, out var sink);
        var clock = new AdjustableClock();
        var deadline = new ChannelTransportOptions(GiveUpMs: timerFiresFirst ? 1500 : 30_000);
        using var game = new Game(deadline, clock);
        await game.SignInAsync(server);

        var session = await WaitForBindAsync(sink);
        var held = BoundReply();
        Assert.Equal(ChannelState.Attempting, game.Transport.ChannelState);
        if (timerFiresFirst)
        {
            await WaitForChannelAsync(game, ChannelState.GaveUp, Timeout);
        }
        else
        {
            // The reply crosses the session-clock deadline while the real timer is still pending.
            clock.AdvancePast(deadline.GiveUpMs);
        }

        session.Send(held);
        await WaitForChannelAsync(game, ChannelState.GaveUp, TwoSeconds);
        var round = await game.PlayRoundAsync(shots: 0);

        Assert.Equal(ChannelState.GaveUp, game.Transport.ChannelState);
        Assert.All(sink.Datagrams, d =>
        {
            var frame = ChannelFrame.Decode(d.Datagram);
            Assert.True(frame.Ok, frame.Error);
            Assert.Equal(0u, frame.Acknowledged);
        });
        var envelope = Assert.Single(server.Store.Snapshot()).Envelope;
        Assert.Equal((round.Id, RankedTransports.Wss), (envelope.RoundId, envelope.Transport));
        Assert.Equal(RankedConnectionState.Ready, game.Connection.State);
    }

    [Fact]
    public async Task Loopback_rtt_over_the_channel_stays_under_five_milliseconds()
    {
        await using var server = await TestServer.StartAsync();
        using var game = new Game();
        await game.SignInAsync(server);
        await WaitForChannelAsync(game, ChannelState.Bound, TwoSeconds);

        var pings = Channel.CreateUnbounded<PingMessage>();
        game.Transport.Received += (message, _) =>
        {
            if (message is PingMessage ping)
            {
                pings.Writer.TryWrite(ping);
            }
        };

        // The first pong pays for first use of the ping handlers. Let it age out of the server's maximum.
        // Each ping reports the preceding replies, so read one more ping than the number of samples we need.
        using var deadline = new CancellationTokenSource(Timeout);
        var warmup = await pings.Reader.ReadAsync(deadline.Token);
        var latest = await pings.Reader.ReadAsync(deadline.Token);
        Assert.Equal(warmup.PingId + 1, latest.PingId);
        server.Stats.TakeSnapshot(1);
        for (int i = 0; i < game.Connection.Welcome!.Timing.PingWindow; i++)
        {
            var next = await pings.Reader.ReadAsync(deadline.Token);
            Assert.Equal(latest.PingId + 1, next.PingId);
            latest = next;
        }

        Assert.NotNull(server.Stats.TakeSnapshot(1).RttP50Ms);
        Assert.True(game.Connection.HasRttSample);
        int rttMs = game.Connection.LastRttMs;
        output.WriteLine($"LastRttMs {rttMs}");
        Assert.Equal(latest.RttMs, rttMs);
        Assert.Equal(ChannelState.Bound, game.Transport.ChannelState);
        Assert.Equal(RankedConnectionState.Ready, game.Connection.State);
        Assert.InRange(rttMs, 0, 5);
    }

    private static ChannelListener StartPeer(TestServer server, RankedServerOptions options, out RecordingChannelSink sink)
    {
        sink = new RecordingChannelSink();
        var peer = new ChannelListener(new ChannelListenerOptions(IPAddress.Loopback, 0),
            ChannelCredentials.FromCertificate(server.Certificate), sink, NullLogger.Instance);
        peer.Start();
        options.ChannelAdvertisedPort = peer.Port;
        return peer;
    }

    private static async Task<ChannelSession> WaitForBindAsync(RecordingChannelSink sink)
    {
        await sink.WaitForAsync(() => sink.Datagrams.Count > 0, TwoSeconds);
        var (session, datagram, _) = sink.Datagrams[0];
        Assert.Same(Assert.Single(sink.Established), session);
        var frame = ChannelFrame.Decode(datagram);
        Assert.True(frame.Ok, frame.Error);
        var message = Assert.Single(frame.Messages);
        Assert.Equal(0u, message.Sequence);
        Assert.IsType<BindMessage>(RankedCodec.DecodeClient(message.Payload).Message);
        return session;
    }

    private static byte[] BoundReply() => ChannelFrame.Encode(1, [new(0, RankedCodec.Encode(new BoundMessage()))]);

    private sealed class AdjustableClock : ISessionClock
    {
        private readonly StopwatchClock _clock = new();
        private long _offsetUs;

        public long NowMicroseconds => _clock.NowMicroseconds + Volatile.Read(ref _offsetUs);

        public void AdvancePast(int milliseconds) => Interlocked.Add(ref _offsetUs, milliseconds * 1000L + 1);
    }

    private static async Task WaitForChannelAsync(Game game, ChannelState state, TimeSpan timeout)
    {
        try
        {
            await WaitUntilAsync(() => game.Transport.ChannelState == state, timeout, $"the channel to be {state}");
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException($"{e.Message} It is {game.Transport.ChannelState}; the connection is {game.Connection.State} ({game.Connection.CloseReason}).", e);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > timeout)
            {
                throw new TimeoutException($"Waited {timeout} for {what}.");
            }

            await Task.Delay(1);
        }
    }

    /// <summary>One played round: its id, how many of its shots were decided, and the longest any shot waited for its decision.</summary>
    private sealed record PlayedRound(long Id, int Decisions, TimeSpan SlowestDecision);

    /// <summary>The game's side: a <see cref="RankedConnection"/> over a <see cref="ChannelRankedTransport"/>, read as the session client would.</summary>
    private sealed class Game : IDisposable
    {
        private readonly ISessionClock _clock;
        private readonly RawTargetFollower _target = new();

        public Game(ChannelTransportOptions? options = null, ISessionClock? clock = null)
        {
            _clock = clock ?? new StopwatchClock();
            Transport = new ChannelRankedTransport(_clock, options);
            Connection = new RankedConnection(Transport);
        }

        public ChannelRankedTransport Transport { get; }

        public RankedConnection Connection { get; }

        public Task SignInAsync(TestServer server) =>
            Connection.SignInAsync(server.Endpoint, new FakeSteamIdentity(Player), "channel-transport-tests", "none", default);

        /// <summary>
        /// Starts a round, fires <paramref name="shots"/> aimed shots once the first target shows, each waiting for its
        /// decision, then stops it.
        /// </summary>
        public Task<PlayedRound> PlayRoundAsync(int shots)
        {
            Connection.Post(new StartRoundMessage());
            return PlayStartedRoundAsync(shots);
        }

        /// <summary>As <see cref="PlayRoundAsync"/>, for a round whose <c>startRound</c> has already been sent.</summary>
        public async Task<PlayedRound> PlayStartedRoundAsync(int shots)
        {
            long roundId = (await NextAsync<RoundStartingMessage>(Timeout)).RoundId;
            int decisions = 0;
            var slowest = TimeSpan.Zero;
            if (shots > 0)
            {
                await NextAsync<TargetSpawnedMessage>(Timeout);
                for (int sequence = 0; sequence < shots; sequence++)
                {
                    var (targetId, tick, x, y) = _target.AimNow(ServerClock.NowUs);
                    var wait = Stopwatch.StartNew();
                    Connection.Post(new ShotMessage { RoundId = roundId, Sequence = sequence, TargetId = targetId, TargetTick = tick, X = x, Y = y });
                    var decided = await NextAsync<ShotDecidedMessage>(Timeout);
                    slowest = TimeSpan.FromTicks(Math.Max(slowest.Ticks, wait.Elapsed.Ticks));
                    Assert.Equal((roundId, sequence), (decided.RoundId, decided.Sequence));
                    decisions++;
                }
            }

            Connection.Post(new StopRoundMessage { RoundId = roundId, Reason = RankedStopReasons.Restart });
            var ended = await NextAsync<RoundEndedMessage>(Timeout);
            Assert.Equal(roundId, ended.RoundId);
            return new PlayedRound(roundId, decisions, slowest);
        }

        /// <summary>
        /// The next <typeparamref name="T"/> from the connection's queue. Target spawns and changes on the way feed the
        /// target follower; an error, a close or a timeout throws.
        /// </summary>
        public async Task<T> NextAsync<T>(TimeSpan timeout) where T : RankedServerMessage
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                while (Connection.TryDequeue(out var message, out long receiptUs))
                {
                    switch (message)
                    {
                        case T wanted:
                            Take(wanted, receiptUs);
                            return wanted;
                        case ServerErrorMessage error:
                            throw new InvalidOperationException($"expected {typeof(T).Name}, but the server sent {error.Code}: {error.Message}");
                        default:
                            Take(message, receiptUs);
                            break;
                    }
                }

                if (Connection.State == RankedConnectionState.Closed)
                {
                    throw new InvalidOperationException($"the connection closed ({Connection.CloseReason}) before a {typeof(T).Name} arrived");
                }

                if (watch.Elapsed > timeout)
                {
                    throw new TimeoutException($"no {typeof(T).Name} within {timeout}");
                }

                await Task.Delay(1);
            }
        }

        public void Dispose() => Connection.Dispose();

        private void Take(RankedServerMessage message, long receiptUs)
        {
            switch (message)
            {
                case TargetSpawnedMessage spawned:
                    // The follower runs on the server's clock; the receipt is on the game's, so carry it across by its age.
                    _target.OnSpawned(spawned, ServerClock.NowUs - (_clock.NowMicroseconds - receiptUs));
                    break;
                case TargetChangedMessage changed:
                    _target.OnChanged(changed);
                    break;
            }
        }
    }

    /// <summary>A bound UDP port that reads and drops everything, so a sender gets neither a reply nor an ICMP error.</summary>
    private sealed class UdpBlackHole : IDisposable
    {
        private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        private readonly Thread _thread;
        private volatile bool _stopping;
        private int _dropped;

        public UdpBlackHole()
        {
            _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            Port = ((IPEndPoint)_socket.LocalEndPoint!).Port;
            _thread = new Thread(Drop) { IsBackground = true, Name = "UDP black hole" };
            _thread.Start();
        }

        public int Port { get; }

        public int Dropped => Volatile.Read(ref _dropped);

        public void Dispose()
        {
            _stopping = true;
            _thread.Join();
            _socket.Dispose();
        }

        private void Drop()
        {
            var buffer = new byte[ushort.MaxValue];
            while (!_stopping)
            {
                try
                {
                    if (_socket.Poll(100_000, SelectMode.SelectRead))
                    {
                        _socket.Receive(buffer);
                        Interlocked.Increment(ref _dropped);
                    }
                }
                catch (SocketException)
                {
                }
            }
        }
    }
}
