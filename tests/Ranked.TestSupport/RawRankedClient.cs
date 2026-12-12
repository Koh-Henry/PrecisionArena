using System;
using System.Buffers;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>
/// A bare WebSocket client for driving the server frame by frame. It accepts any certificate: these tests are
/// about the server. A background loop reads every frame; pings are answered and skipped while
/// <see cref="AutoPong"/> is on, a <c>channelOffer</c> waits for <see cref="OfferAsync"/>, and everything else waits
/// for <see cref="ReceiveAsync{T}"/>.
/// </summary>
public sealed class RawRankedClient : IAsyncDisposable
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    private readonly ClientWebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly Channel<Received> _inbox = Channel.CreateUnbounded<Received>();
    private readonly Channel<ChannelOfferMessage> _offers = Channel.CreateUnbounded<ChannelOfferMessage>();
    private readonly Task _receiving;
    private volatile bool _autoPong = true;
    private int _disposed;

    private RawRankedClient(ClientWebSocket socket)
    {
        _socket = socket;
        _receiving = ReceiveLoopAsync();
    }

    /// <summary>Default true: pings are answered and never reach <see cref="ReceiveAsync{T}"/>.</summary>
    public bool AutoPong
    {
        get => _autoPong;
        set => _autoPong = value;
    }

    /// <summary>The server-clock time at which the message last returned by <see cref="ReceiveAsync{T}"/> arrived.</summary>
    public long LastReceiptUs { get; private set; }

    /// <summary>
    /// Connects to the server on loopback. With <paramref name="sourceAddress"/> (any 127.x.x.x) the connection comes
    /// from that address, so the server sees a different client address.
    /// </summary>
    public static async Task<RawRankedClient> ConnectAsync(int port, IPAddress? sourceAddress = null)
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var uri = new Uri($"wss://127.0.0.1:{port}{RankedProtocol.Path}");
        try
        {
            if (sourceAddress is null)
            {
                socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                await socket.ConnectAsync(uri, timeout.Token);
            }
            else
            {
                using var handler = new SocketsHttpHandler();
                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                handler.ConnectCallback = async (context, cancellationToken) =>
                {
                    var tcp = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        tcp.Bind(new IPEndPoint(sourceAddress, 0));
                        await tcp.ConnectAsync(context.DnsEndPoint, cancellationToken);
                        return new NetworkStream(tcp, ownsSocket: true);
                    }
                    catch
                    {
                        tcp.Dispose();
                        throw;
                    }
                };
                using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
                await socket.ConnectAsync(uri, invoker, timeout.Token);
            }
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new RawRankedClient(socket);
    }

    public Task SendAsync(RankedClientMessage message) => SendFrameAsync(RankedCodec.Encode(message), WebSocketMessageType.Text);

    public Task SendRawAsync(string text) => SendFrameAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text);

    public Task SendBinaryAsync(byte[] bytes) => SendFrameAsync(bytes, WebSocketMessageType.Binary);

    /// <summary>The next message, which must be a <typeparamref name="T"/>; anything else, a timeout or a close throws.</summary>
    public async Task<T> ReceiveAsync<T>(TimeSpan timeout) where T : RankedServerMessage
    {
        using var cancel = new CancellationTokenSource(timeout);
        Received received;
        try
        {
            received = await _inbox.Reader.ReadAsync(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"no {typeof(T).Name} within {timeout}");
        }
        catch (ChannelClosedException)
        {
            throw new InvalidOperationException($"the connection closed ({_socket.CloseStatus}) before a {typeof(T).Name} arrived");
        }

        if (received.Message is T message)
        {
            LastReceiptUs = received.ReceiptUs;
            return message;
        }

        throw new InvalidOperationException(received.Message is null
            ? $"expected {typeof(T).Name}, but the server sent a bad frame: {received.Error}"
            : $"expected {typeof(T).Name}, but received {received.Message}");
    }

    /// <summary>The next <c>channelOffer</c>, which never reaches <see cref="ReceiveAsync{T}"/>; a timeout or a close throws.</summary>
    public async Task<ChannelOfferMessage> OfferAsync(TimeSpan timeout)
    {
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            return await _offers.Reader.ReadAsync(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"no {nameof(ChannelOfferMessage)} within {timeout}");
        }
        catch (ChannelClosedException)
        {
            throw new InvalidOperationException($"the connection closed ({_socket.CloseStatus}) before a {nameof(ChannelOfferMessage)} arrived");
        }
    }

    public async Task<WelcomeMessage> SignInAsync(ulong steamId)
    {
        await SendAsync(new HelloMessage
        {
            ProtocolVersion = RankedProtocol.Version,
            BuildId = "raw-ranked-client",
            ProtectionStatus = "none",
            SteamId = steamId,
            Ticket = Convert.ToHexStringLower(FakeIdentityVerifier.TicketFor(steamId)),
        });
        return await ReceiveAsync<WelcomeMessage>(TimeSpan.FromSeconds(5));
    }

    /// <summary>Waits for the server to close the connection; null when it dropped without a close frame.</summary>
    public async Task<WebSocketCloseStatus?> WaitForCloseAsync(TimeSpan timeout)
    {
        await _receiving.WaitAsync(timeout);
        return _socket.CloseStatus;
    }

    /// <summary>Closes the connection; calling it again does nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        if (_socket.State == WebSocketState.Open)
        {
            await CloseOutputAsync(WebSocketCloseStatus.NormalClosure);
        }

        await Task.WhenAny(_receiving, Task.Delay(CloseTimeout));
        _socket.Abort();
        await _receiving;
        _socket.Dispose();
        _sendLock.Dispose();
    }

    private async Task SendFrameAsync(byte[] bytes, WebSocketMessageType type)
    {
        await _sendLock.WaitAsync();
        try
        {
            await _socket.SendAsync(bytes.AsMemory(), type, endOfMessage: true, CancellationToken.None);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task CloseOutputAsync(WebSocketCloseStatus status)
    {
        await _sendLock.WaitAsync();
        try
        {
            using var timeout = new CancellationTokenSource(CloseTimeout);
            await _socket.CloseOutputAsync(status, null, timeout.Token);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // Already closing or gone: nothing left to say.
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[RankedProtocol.MaxFrameBytes];
        var frame = new ArrayBufferWriter<byte>();
        try
        {
            while (true)
            {
                ValueWebSocketReceiveResult result = await _socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
                long receiptUs = ServerClock.NowUs;
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (_socket.State == WebSocketState.CloseReceived)
                    {
                        await CloseOutputAsync(WebSocketCloseStatus.NormalClosure);
                    }

                    return;
                }

                frame.Write(buffer.AsSpan(0, result.Count));
                if (!result.EndOfMessage)
                {
                    continue;
                }

                await DeliverAsync(frame.WrittenSpan.ToArray(), result.MessageType, receiptUs);
                frame.ResetWrittenCount();
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The connection dropped without a close frame.
        }
        finally
        {
            _inbox.Writer.TryComplete();
            _offers.Writer.TryComplete();
        }
    }

    private async Task DeliverAsync(byte[] bytes, WebSocketMessageType type, long receiptUs)
    {
        if (type != WebSocketMessageType.Text)
        {
            _inbox.Writer.TryWrite(new Received(null, receiptUs, $"{type} frame"));
            return;
        }

        var decoded = RankedCodec.DecodeServer(bytes);
        if (decoded.Message is PingMessage ping && AutoPong)
        {
            await SendAsync(new PongMessage { PingId = ping.PingId });
            return;
        }

        if (decoded.Message is ChannelOfferMessage offer)
        {
            _offers.Writer.TryWrite(offer);
            return;
        }

        _inbox.Writer.TryWrite(new Received(decoded.Message, receiptUs, decoded.Error));
    }

    private readonly record struct Received(RankedServerMessage? Message, long ReceiptUs, string? Error);
}
