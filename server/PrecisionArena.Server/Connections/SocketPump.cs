using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>What a <see cref="SocketPump"/> reports to its connection. Each call comes from the pump's own loops.</summary>
internal interface IFrameSink
{
    /// <summary>One complete text frame, with the server-clock time at which its last part arrived.</summary>
    void OnFrame(ReadOnlySpan<byte> utf8, long arrivalUs);

    /// <summary>A frame that breaks the framing rules: binary, or longer than the frame limit.</summary>
    void OnBadFrame(string detail);

    /// <summary>The socket is done: the client closed it, or receiving or sending failed.</summary>
    void OnLost(string detail, WebSocketCloseStatus status);
}

/// <summary>
/// The socket side of a player connection: a receive loop that hands complete text frames to an
/// <see cref="IFrameSink"/>, a send loop that drains the <see cref="Outbox"/> one frame at a time, and the close
/// sequence. It keeps no connection state.
/// </summary>
internal sealed class SocketPump
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

    private readonly WebSocket _socket;
    private readonly Outbox _outbox;
    private readonly IFrameSink _sink;
    private readonly ILogger _logger;

    public SocketPump(WebSocket socket, Outbox outbox, IFrameSink sink, ILogger logger)
    {
        _socket = socket;
        _outbox = outbox;
        _sink = sink;
        _logger = logger;
    }

    public async Task ReceiveLoopAsync(CancellationToken aborted)
    {
        // A full message may still have an empty final continuation. Read one byte beyond the limit to tell.
        byte[] buffer = new byte[RankedProtocol.MaxFrameBytes + 1];
        int count = 0;
        try
        {
            while (true)
            {
                ValueWebSocketReceiveResult result = await _socket.ReceiveAsync(buffer.AsMemory(count), aborted);
                long arrivalUs = ServerClock.NowUs;
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _sink.OnLost("the client closed the connection", WebSocketCloseStatus.NormalClosure);
                    return;
                }

                // After a violation the connection is closed and the rest of the frame is read and ignored.
                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    _sink.OnBadFrame("binary frame");
                    count = 0;
                    continue;
                }

                count += result.Count;
                if (count > RankedProtocol.MaxFrameBytes)
                {
                    _sink.OnBadFrame($"frame larger than {RankedProtocol.MaxFrameBytes} bytes");
                    count = 0;
                }
                else if (result.EndOfMessage)
                {
                    _sink.OnFrame(buffer.AsSpan(0, count), arrivalUs);
                    count = 0;
                }
            }
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Receiving stopped");
            _sink.OnLost("the connection dropped", WebSocketCloseStatus.PolicyViolation);
        }
    }

    public async Task SendLoopAsync(CancellationToken aborted)
    {
        try
        {
            await foreach (byte[] frame in _outbox.Reader.ReadAllAsync(aborted))
            {
                await _socket.SendAsync(frame.AsMemory(), WebSocketMessageType.Text, endOfMessage: true, aborted);
            }
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Sending stopped");
            _sink.OnLost("sending failed", WebSocketCloseStatus.PolicyViolation);
        }
    }

    /// <summary>Drains the outbox for up to 1 s, sends the close frame, waits briefly for the client's, then drops the socket.</summary>
    public async Task FinishAsync(Task sending, Task receiving, WebSocketCloseStatus status, CancellationTokenSource abort)
    {
        if (await CompletesWithin(sending, DrainTimeout) && _socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                using var timeout = new CancellationTokenSource(CloseTimeout);
                await _socket.CloseOutputAsync(status, null, timeout.Token);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The client is already gone.
            }
        }

        await CompletesWithin(receiving, CloseTimeout);
        await abort.CancelAsync();
        _socket.Abort();
        await Task.WhenAll(sending, receiving);
    }

    private static async Task<bool> CompletesWithin(Task task, TimeSpan timeout) =>
        await Task.WhenAny(task, Task.Delay(timeout)) == task;
}
