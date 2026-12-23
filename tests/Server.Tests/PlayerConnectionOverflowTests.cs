using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Channels;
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
        var scheduler = new RoundScheduler(NullLogger<RoundScheduler>.Instance);
        await scheduler.StartAsync(default);
        try
        {
            var socket = new NeverReadingSocket();
            var logger = new RecordingLogger();
            var store = new NoRoundStore();
            var writer = new RoundWriter(store.Save, NullLogger<RoundWriter>.Instance);
            var watch = new StoreWatch(
                () => [], store.BlockedById, () => long.MaxValue, 0, TimeSpan.FromSeconds(1), NullLogger<StoreWatch>.Instance);
            var connection = new PlayerConnection(
                socket,
                options,
                new AcceptingVerifier(),
                store,
                scheduler,
                new ConnectionRegistry<PlayerConnection>(8, 8, 8),
                new ServerStats(),
                writer,
                new RoundStartLimiter(10, 3000),
                watch,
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
        }
    }

    [Fact]
    public async Task A_completed_round_the_writer_refuses_fails_the_connection_and_frees_its_place()
    {
        var options = new RankedServerOptions { ChannelEnabled = false, PongTimeoutMs = 3_600_000 };
        var store = new NoRoundStore();
        var writer = new RoundWriter(store.Save, NullLogger<RoundWriter>.Instance);
        await writer.StopAsync(default); // a stopped writer refuses every round
        var registry = new ConnectionRegistry<PlayerConnection>(8, 8, maxRounds: 1);
        var watch = new StoreWatch(
            () => [], store.BlockedById, () => long.MaxValue, 0, TimeSpan.FromSeconds(1), NullLogger<StoreWatch>.Instance);
        var socket = new ScriptedSocket();
        var logger = new RecordingLogger();

        // The scheduler is never started, so only the test ticks the connection.
        var connection = new PlayerConnection(
            socket, options, new AcceptingVerifier(), store, new RoundScheduler(NullLogger<RoundScheduler>.Instance), registry,
            new ServerStats(), writer, new RoundStartLimiter(10, 3000), watch, channelTokens: null, channelPort: 0, logger);
        Task run = connection.RunAsync(CancellationToken.None);

        socket.Send(Hello());
        await socket.ReceiveAsync<WelcomeMessage>();
        socket.Send(new StartRoundMessage());
        await socket.ReceiveAsync<RoundStartingMessage>();
        long later = ServerClock.NowUs;
        connection.OnTick(later + 10_000_000); // past the countdown: the round starts to run
        connection.OnTick(later + 600_000_000); // past its end
        ServerErrorMessage error = await socket.ReceiveAsync<ServerErrorMessage>();
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(RankedErrorCodes.InternalError, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, socket.SentCloseStatus);
        Assert.DoesNotContain(socket.Received, m => m is RoundEndedMessage);
        Assert.Contains(logger.Messages, m => m.Contains("the writer refused it", StringComparison.Ordinal));
        Assert.True(registry.TryStartRound(), "the round's place was not released");
    }

    private static HelloMessage Hello() => new()
    {
        ProtocolVersion = RankedProtocol.Version,
        BuildId = "overflow-test",
        ProtectionStatus = "none",
        SteamId = Player,
        Ticket = "00",
    };

    /// <summary>Gives the connection what the test sends, and keeps what the connection sends back.</summary>
    private sealed class ScriptedSocket : WebSocket
    {
        private readonly Channel<byte[]> _inbound = Channel.CreateUnbounded<byte[]>();
        private readonly Channel<RankedServerMessage> _outbound = Channel.CreateUnbounded<RankedServerMessage>();
        private readonly ConcurrentQueue<RankedServerMessage> _received = new();

        public RankedServerMessage[] Received => _received.ToArray();

        public WebSocketCloseStatus? SentCloseStatus { get; private set; }

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => WebSocketState.Open;

        public override string? SubProtocol => null;

        public void Send(RankedClientMessage message) => _inbound.Writer.TryWrite(RankedCodec.Encode(message));

        /// <summary>The next <typeparamref name="T"/>, past any other message.</summary>
        public async Task<T> ReceiveAsync<T>() where T : RankedServerMessage
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                if (await _outbound.Reader.ReadAsync(timeout.Token) is T wanted)
                {
                    return wanted;
                }
            }
        }

        public override void Abort()
        {
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            CloseOutputAsync(closeStatus, statusDescription, cancellationToken);

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            SentCloseStatus ??= closeStatus;
            _inbound.Writer.TryComplete(); // the client answers the close
            return Task.CompletedTask;
        }

        public override void Dispose()
        {
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (!await _inbound.Reader.WaitToReadAsync(cancellationToken) || !_inbound.Reader.TryRead(out byte[]? frame))
            {
                return new ValueWebSocketReceiveResult(0, WebSocketMessageType.Close, endOfMessage: true);
            }

            frame.CopyTo(buffer);
            return new ValueWebSocketReceiveResult(frame.Length, WebSocketMessageType.Text, endOfMessage: true);
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
            SendAsync((ReadOnlyMemory<byte>)buffer, messageType, endOfMessage, cancellationToken).AsTask();

        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            RankedServerMessage message = RankedCodec.DecodeServer(buffer.Span).Message!;
            _received.Enqueue(message);
            _outbound.Writer.TryWrite(message);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class NeverReadingSocket : WebSocket
    {
        private int _receives;
        private volatile bool _aborted;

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

        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
            new(Task.Delay(Timeout.Infinite, cancellationToken));
    }

    private sealed class AcceptingVerifier : IIdentityVerifier
    {
        public Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken) =>
            Task.FromResult(IdentityResult.Accepted(new NoSession()));
    }

    private sealed class NoRoundStore : IRoundStore
    {
        public PlayerSignIn SignIn(ulong steamId) => new(1, false, null);

        public SavedRound Save(long playerId, RankedRoundRecord record) => new(false, null);

        public BoardPage Top(string boardId, long playerId, int offset, int count) => new([], null);

        public BoardPage Friends(string boardId, long playerId, IReadOnlyList<ulong> steamIds) => new([], null);

        public IReadOnlyDictionary<long, bool> BlockedById(IReadOnlyCollection<long> playerIds) => new Dictionary<long, bool>();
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
