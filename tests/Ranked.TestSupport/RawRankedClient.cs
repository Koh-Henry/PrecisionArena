using System;
using System.Buffers;
using System.IO;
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
/// A bare WebSocket client for driving the server frame by frame. It accepts any certificate. A background loop
/// answers and skips pings while <see cref="AutoPong"/> is on. By default offers wait for <see cref="OfferAsync"/>
/// and everything else waits for <see cref="ReceiveAsync{T}"/>.
/// </summary>
public sealed class RawRankedClient : IAsyncDisposable
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    private readonly ClientWebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly Channel<Received> _inbox = Channel.CreateUnbounded<Received>();
    private readonly Channel<ChannelOfferMessage> _offers = Channel.CreateUnbounded<ChannelOfferMessage>();
    private readonly bool _separateOffers;
    private readonly Task _receiving;
    private volatile bool _autoPong = true;
    private int _disposed;

    private RawRankedClient(ClientWebSocket socket, bool separateOffers)
    {
        _socket = socket;
        _separateOffers = separateOffers;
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
    /// from that address, so the server sees a different client address. Set <paramref name="separateOffers"/> to false
    /// to read offers in wire order with the other messages via <see cref="ReceiveAsync{T}"/>.
    /// </summary>
    public static async Task<RawRankedClient> ConnectAsync(int port, IPAddress? sourceAddress = null, bool separateOffers = true)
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

        return new RawRankedClient(socket, separateOffers);
    }

    public Task SendAsync(RankedClientMessage message) => SendFrameAsync(RankedCodec.Encode(message), WebSocketMessageType.Text);

    /// <summary>Optionally split the message at a byte offset, including an empty final continuation at the end.</summary>
    public Task SendRawAsync(string text, int? splitAfterBytes = null) =>
        SendFrameAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, splitAfterBytes);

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
            if (_socket.CloseStatus is null)
            {
                throw new EndOfStreamException($"the connection dropped before a {typeof(T).Name} arrived");
            }

            throw new InvalidOperationException($"the connection closed ({_socket.CloseStatus}) before a {typeof(T).Name} arrived");
        }

        if (received.Message is T message)
        {
            LastReceiptUs = received.ReceiptUs;
            return message;
        }

        if (received.Message is null)
        {
            throw new InvalidDataException($"expected {typeof(T).Name}, but the server sent a bad frame: {received.Error}");
        }

        throw new InvalidCastException($"expected {typeof(T).Name}, but received {received.Message.GetType().Name}");
    }

    /// <summary>The next <c>channelOffer</c> when offers are read separately; a timeout or a close throws.</summary>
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

    public static HelloMessage Hello(ulong steamId, byte[]? ticket = null) => new()
    {
        ProtocolVersion = RankedProtocol.Version,
        BuildId = "integration-test",
        ProtectionStatus = "none",
        SteamId = steamId,
        Ticket = Convert.ToHexStringLower(ticket ?? FakeIdentityVerifier.TicketFor(steamId)),
    };

    public async Task<WelcomeMessage> SignInAsync(ulong steamId)
    {
        await SendAsync(Hello(steamId) with { BuildId = "raw-ranked-client" });
        return await ReceiveAsync<WelcomeMessage>(TimeSpan.FromSeconds(5));
    }

    /// <summary>Waits for the server to close the connection; null when it dropped without a close frame.</summary>
    public async Task<WebSocketCloseStatus?> WaitForCloseAsync(TimeSpan timeout)
    {
        await _receiving.WaitAsync(timeout);
        return _socket.CloseStatus;
    }

    /// <summary>The next thing in the inbox must be its end. Even an undecodable frame fails this check.</summary>
    public async Task<WebSocketCloseStatus?> ReceiveCloseAsync(TimeSpan timeout)
    {
        var status = await WaitForCloseAsync(timeout);
        if (_inbox.Reader.TryPeek(out var pending))
        {
            throw new InvalidDataException($"expected WebSocket close, but received {pending.Message?.GetType().Name ?? pending.Error}");
        }

        return status;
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

    private async Task SendFrameAsync(byte[] bytes, WebSocketMessageType type, int? splitAfterBytes = null)
    {
        await _sendLock.WaitAsync();
        try
        {
            if (splitAfterBytes is int split)
            {
                await _socket.SendAsync(bytes.AsMemory(0, split), type, endOfMessage: false, CancellationToken.None);
            }

            await _socket.SendAsync(bytes.AsMemory(splitAfterBytes ?? 0), type, endOfMessage: true, CancellationToken.None);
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

        if (_separateOffers && decoded.Message is ChannelOfferMessage offer)
        {
            _offers.Writer.TryWrite(offer);
            return;
        }

        _inbox.Writer.TryWrite(new Received(decoded.Message, receiptUs, decoded.Error));
    }

    private readonly record struct Received(RankedServerMessage? Message, long ReceiptUs, string? Error);
}
