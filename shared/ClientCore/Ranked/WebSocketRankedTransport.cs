using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>
/// The ranked connection over a TLS WebSocket. The server's certificate is trusted by its pin alone: chain and
/// name errors are ignored on purpose, because the server presents a self-signed certificate.
/// </summary>
public sealed class WebSocketRankedTransport : IRankedTransport
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    private readonly ISessionClock _clock;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private ClientWebSocket? _socket;
    private int _closed;
    private int _disposed;

    public WebSocketRankedTransport(ISessionClock clock)
    {
        _clock = clock;
    }

    public event Action<RankedServerMessage, long>? Received;

    public event Action<string>? Closed;

    public async Task ConnectAsync(RankedServerEndpoint endpoint, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_socket is not null)
        {
            throw new InvalidOperationException("The transport is already connected.");
        }

        var pin = endpoint.CertificatePin;
        var socket = new ClientWebSocket();
        bool keyRejected = false;
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
        {
            bool matches = CertificatePin.Matches(certificate, pin);
            keyRejected |= certificate is not null && !matches;
            return matches;
        };
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        _socket = socket;
        try
        {
            await socket.ConnectAsync(endpoint.Uri, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (keyRejected && e is not OperationCanceledException)
        {
            throw new RankedPinMismatchException(e);
        }

        _ = Task.Run(() => ReceiveLoopAsync(socket));
    }

    public async Task SendAsync(RankedClientMessage message, CancellationToken cancellationToken)
    {
        var socket = _socket ?? throw new InvalidOperationException("The transport is not connected.");
        var frame = RankedCodec.Encode(message);
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(frame, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // A disposed transport is silent: whoever disposed it already knows the connection is over.
        Interlocked.Exchange(ref _closed, 1);
        _lifetime.Cancel();
        _socket?.Abort();
        _socket?.Dispose();
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket)
    {
        var buffer = new byte[RankedProtocol.MaxFrameBytes];
        try
        {
            while (true)
            {
                int length = 0;
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), _lifetime.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        RaiseClosed("server closed" + (string.IsNullOrEmpty(result.CloseStatusDescription) ? string.Empty : ": " + result.CloseStatusDescription));
                        return;
                    }

                    if (result.MessageType != WebSocketMessageType.Text)
                    {
                        await ViolationAsync(socket, "protocol: binary frame", WebSocketCloseStatus.InvalidMessageType).ConfigureAwait(false);
                        return;
                    }

                    length += result.Count;
                    if (!result.EndOfMessage && length == buffer.Length)
                    {
                        await ViolationAsync(socket, "protocol: frame too large", WebSocketCloseStatus.MessageTooBig).ConfigureAwait(false);
                        return;
                    }
                }
                while (!result.EndOfMessage);

                long receiptUs = _clock.NowMicroseconds;
                var decoded = RankedCodec.DecodeServer(buffer.AsSpan(0, length));
                if (!decoded.Ok)
                {
                    await ViolationAsync(socket, "protocol: " + decoded.Error, WebSocketCloseStatus.InvalidPayloadData).ConfigureAwait(false);
                    return;
                }

                Received?.Invoke(decoded.Message!, receiptUs);
            }
        }
        catch (Exception e)
        {
            RaiseClosed("connection lost: " + e.Message);
        }
    }

    private async Task ViolationAsync(ClientWebSocket socket, string reason, WebSocketCloseStatus status)
    {
        // Tell the game first: closing the socket may wait for the peer.
        RaiseClosed(reason);
        try
        {
            using var timeout = new CancellationTokenSource(CloseTimeout);
            await socket.CloseOutputAsync(status, "protocol violation", timeout.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            socket.Abort();
        }
    }

    private void RaiseClosed(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            Closed?.Invoke(reason);
        }
    }
}
