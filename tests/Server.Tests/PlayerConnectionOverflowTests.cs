using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class PlayerConnectionOverflowTests
{
    private const ulong Player = 76561198000000001;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Drain_during_check_in_refuses_the_welcome_even_before_the_connection_callback(bool alreadyAdmitted)
    {
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var store = new TestStore();
        if (alreadyAdmitted)
        {
            store.AfterAdmission = Pause;
        }
        else
        {
            store.BeforeAdmission = Pause;
        }

        await using var game = new ControlledConnection(stalled: false, store);
        await paused.Task.WaitAsync(Wait);
        // Cancellation runs in reverse registration order. Let verification post its reply while
        // the registry is draining but the connection's own callback is still waiting.
        using var first = game.Registry.DrainStarted.Register(() =>
        {
            resume.Set();
            Assert.True(SpinWait.SpinUntil(() => !game.Socket.Sent.IsEmpty, Wait));
        });

        game.Registry.BeginDrain();

        Assert.Equal(alreadyAdmitted, store.Admitted);
        Assert.Equal(RankedErrorCodes.ServerShutdown, Assert.IsType<ServerErrorMessage>(Assert.Single(game.Socket.Sent)).Code);
        Assert.Equal(0, game.Stats.TakeSnapshot(0).SignInFailures);
        Assert.Null(game.Registry.SignedInConnection(Player));

        void Pause()
        {
            paused.SetResult();
            if (!resume.Wait(Wait))
            {
                throw new TimeoutException();
            }
        }
    }

    [Fact]
    public async Task A_client_that_never_reads_is_closed_when_its_outbox_overflows()
    {
        // Every other timeout is far past the 5 s limit below, so only the overflow can close the connection in time.
        var options = new RankedServerOptions
        {
            OutboxCapacity = 2,
            ChannelEnabled = false,
            HelloTimeoutMs = 120_000,
            VerifyTimeoutMs = 120_000,
            PongTimeoutMs = 120_000,
        };
        var store = new TestStore();
        var stats = new ServerStats();
        var writer = new RankedWriter(store, options.MaxRounds, stats, NullLogger<RankedWriter>.Instance);
        var scheduler = new RoundScheduler(NullLogger<RoundScheduler>.Instance);
        await scheduler.StartAsync(default);
        try
        {
            var socket = new TestSocket(stalled: true);
            var logger = new RecordingLogger();
            var connection = new PlayerConnection(
                socket,
                options,
                new AcceptingVerifier(),
                store,
                writer,
                new RoundStartLimiter(options.RoundStartBurst, options.RoundStartIntervalMs),
                watch: null,
                scheduler,
                new ConnectionRegistry<PlayerConnection>(8, 8, 8),
                stats,
                EmptyBlockList.Instance,
                channelTokens: null,
                channelPort: 0,
                logger);

            Task run = connection.RunAsync(CancellationToken.None);
            Task finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5)));

            Assert.True(finished == run, "the connection was still open after 5 s");
            await run;
            Assert.True(socket.Aborted, "the socket was never aborted");
            Assert.Contains(logger.Messages, m => m.Contains("the outbox overflowed", StringComparison.Ordinal));
        }
        finally
        {
            await scheduler.StopAsync(default);
            await writer.FinishAsync(default);
        }
    }

    [Fact]
    public async Task Outbox_loss_during_a_save_keeps_the_reservation_but_does_not_wait_to_disconnect()
    {
        await using var game = new ControlledConnection(stalled: true);
        await game.StartAsync();
        game.Send(new StopRoundMessage { RoundId = game.RoundId, Reason = RankedStopReasons.Menu });
        await game.Store.Entered.Task.WaitAsync(Wait);
        game.Send(new StartRoundMessage());
        game.Send(new StartRoundMessage());
        game.Send(new StartRoundMessage());

        await game.Run.WaitAsync(Wait);
        Assert.True(game.Socket.Aborted);
        Assert.Equal(1, game.Registry.RunningRounds);
        await game.ReleaseAsync();
        Assert.Equal("menu", Assert.Single(game.Store.Saved.Snapshot()).Envelope.End.AbortReason);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("saveFailed")]
    [InlineData("timeout")]
    public async Task Close_during_a_completed_save_prefers_its_outcome_to_the_policy_error(string outcome)
    {
        await using var game = new ControlledConnection(stalled: false);
        game.Store.Fail = outcome == "saveFailed";
        await game.StartAsync();
        // Drive the real round to completion without waiting a minute on a wall clock.
        long spawnUs = ServerClock.NowUs + RankedRound.CountdownUs;
        game.Connection.OnTick(spawnUs);
        game.Connection.OnTick(spawnUs + 65_000_000);
        await game.Store.Entered.Task.WaitAsync(Wait);

        ((IFrameSink)game.Connection).OnBadFrame("malformed");
        if (outcome != "timeout")
        {
            await game.ReleaseAsync();
        }

        await game.Run.WaitAsync(Wait);
        var terminals = game.Socket.Sent.Where(m => m is RoundEndedMessage or ServerErrorMessage).ToArray();
        if (outcome == "success")
        {
            Assert.Collection(terminals,
                first =>
                {
                    var end = Assert.IsType<RoundEndedMessage>(first);
                    Assert.Equal((game.RoundId, "completed", true, 7), (end.RoundId, end.Terminal, end.NewBest, end.Rank));
                },
                last => Assert.Equal("protocolViolation", Assert.IsType<ServerErrorMessage>(last).Code));
        }
        else
        {
            string expected = outcome == "timeout" ? "saveUnconfirmed" : "saveFailed";
            Assert.Equal(expected, Assert.IsType<ServerErrorMessage>(Assert.Single(terminals)).Code);
        }

        if (outcome == "timeout")
        {
            Assert.Equal(1, game.Registry.RunningRounds);
            await game.ReleaseAsync();
        }

        if (!game.Store.Fail)
        {
            Assert.Null(Assert.Single(game.Store.Saved.Snapshot()).Envelope.End.AbortReason);
        }
    }

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private sealed class ControlledConnection : IAsyncDisposable
    {
        private readonly RankedWriter _writer;
        public TestSocket Socket { get; }
        public TestStore Store { get; }
        public ServerStats Stats { get; } = new();
        public ConnectionRegistry<PlayerConnection> Registry { get; } = new(1, 1, 1);
        public PlayerConnection Connection { get; }
        public Task Run { get; }
        public long RoundId { get; private set; }

        public ControlledConnection(bool stalled, TestStore? store = null)
        {
            Store = store ?? new TestStore();
            Socket = new TestSocket(stalled, allowWelcome: true);
            var options = new RankedServerOptions { OutboxCapacity = stalled ? 2 : 512, PongTimeoutMs = 120_000 };
            _writer = new RankedWriter(Store, 1, Stats, NullLogger<RankedWriter>.Instance);
            Connection = new PlayerConnection(Socket, options, new AcceptingVerifier(), Store, _writer,
                new RoundStartLimiter(options.RoundStartBurst, options.RoundStartIntervalMs), watch: null,
                new RoundScheduler(NullLogger<RoundScheduler>.Instance), Registry, Stats, EmptyBlockList.Instance,
                null, 0, NullLogger<PlayerConnection>.Instance);
            Run = Connection.RunAsync(default);
        }

        public void Send(RankedClientMessage message) =>
            ((IFrameSink)Connection).OnFrame(RankedCodec.Encode(message), ServerClock.NowUs);

        public async Task StartAsync()
        {
            await Socket.Welcome.Task.WaitAsync(Wait);
            Send(new StartRoundMessage());
            RoundId = await Socket.Starting.Task.WaitAsync(Wait);
        }

        public async Task ReleaseAsync()
        {
            Store.Release.TrySetResult();
            await Registry.WhenNoRoundsAsync(default).WaitAsync(Wait);
        }

        public async ValueTask DisposeAsync()
        {
            Store.Release.TrySetResult();
            ((IFrameSink)Connection).OnLost("test ended", WebSocketCloseStatus.NormalClosure);
            await _writer.FinishAsync(default);
            await Run.WaitAsync(Wait);
        }
    }

    private sealed class TestSocket(bool stalled, bool allowWelcome = false) : WebSocket
    {
        private int _receives;
        private volatile bool _aborted;

        public ConcurrentQueue<RankedServerMessage> Sent { get; } = new();
        public TaskCompletionSource Welcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<long> Starting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Aborted => _aborted;

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => _aborted ? WebSocketState.Aborted : WebSocketState.Open;

        public override string? SubProtocol => null;

        public override void Abort() => _aborted = true;

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public override void Dispose()
        {
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _receives) == 1)
            {
                byte[] hello = RankedCodec.Encode(new HelloMessage
                {
                    ProtocolVersion = RankedProtocol.Version,
                    BuildId = "overflow-test",
                    ProtectionStatus = "none",
                    SteamId = Player,
                    Ticket = "00",
                });
                hello.CopyTo(buffer);
                return new ValueWebSocketReceiveResult(hello.Length, WebSocketMessageType.Text, endOfMessage: true);
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            var message = RankedCodec.DecodeServer(buffer.Span).Message!;
            Sent.Enqueue(message);
            if (message is WelcomeMessage)
            {
                Welcome.TrySetResult();
            }
            else if (message is RoundStartingMessage round)
            {
                Starting.TrySetResult(round.RoundId);
            }

            return stalled && (!allowWelcome || message is not WelcomeMessage)
                ? new ValueTask(Task.Delay(Timeout.Infinite, cancellationToken))
                : ValueTask.CompletedTask;
        }
    }

    private sealed class AcceptingVerifier : IIdentityVerifier
    {
        public Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken) =>
            Task.FromResult(IdentityResult.Accepted(new NoSession()));
    }

    private sealed class TestStore : IRoundStore
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public InMemoryRoundStore Saved { get; } = new();
        public bool Fail { get; set; }
        public Action? BeforeAdmission { get; set; }
        public Action? AfterAdmission { get; set; }
        public bool? Admitted { get; private set; }

        public Admission? CheckIn(ulong steamId, DateTimeOffset now, Func<bool> canAdmit)
        {
            BeforeAdmission?.Invoke();
            Admitted = canAdmit();
            AfterAdmission?.Invoke();
            return Admitted.Value ? new(false, null) : null;
        }

        public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc)
        {
            Entered.SetResult();
            Release.Task.GetAwaiter().GetResult();
            if (Fail)
            {
                throw new InvalidOperationException();
            }

            Saved.Save(record, finishedUtc);
            return new SaveReceipt(true, 7);
        }

        public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds) => throw new NotSupportedException();

        public void Probe() => throw new NotSupportedException();
    }

    private sealed class NoSession : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class RecordingLogger : ILogger<PlayerConnection>
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public string[] Messages => _messages.ToArray();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _messages.Enqueue(formatter(state, exception));
    }
}
