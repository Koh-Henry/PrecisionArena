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
            var connection = new PlayerConnection(
                socket,
                options,
                new AcceptingVerifier(),
                new NoRoundStore(),
                scheduler,
                new ConnectionRegistry<PlayerConnection>(8, 8, 8),
                new ServerStats(),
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
        public Admission CheckIn(ulong steamId, DateTimeOffset now) => new(false, null);

        public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc) => throw new NotSupportedException();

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
