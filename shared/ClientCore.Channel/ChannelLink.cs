using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Tls;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore.Channel;

/// <summary>
/// The game's DTLS link to the server's round channel, over one connected UDP socket. After <see cref="Start"/>, datagrams
/// arrive on the link's own thread with the session clock's time their UDP datagram arrived. Sends and DTLS receives
/// both run under the link's lock, so BouncyCastle only ever sees one thread at a time.
/// </summary>
public sealed class ChannelLink : IDisposable
{
    internal const string ServerClosed = "closed by the server";
    private const int ReceiveWaitMs = 100;
    private const int LockedReceiveWaitMs = 1;

    private readonly UdpDatagramTransport _transport;
    private readonly DtlsTransport _dtls;
    private readonly Lock _gate = new();
    private Thread? _thread;
    private Action<string>? _closed;
    private Exception? _sendFailure;
    private bool _ended;
    private volatile bool _disposed;

    private ChannelLink(UdpDatagramTransport transport, DtlsTransport dtls)
    {
        _transport = transport;
        _dtls = dtls;
        _transport.StopBlocking();
    }

    /// <summary>The link's own address and port: the server sees it as the session's remote end.</summary>
    public IPEndPoint LocalEndPoint => _transport.LocalEndPoint;

    /// <summary>
    /// Resolves <paramref name="host"/> and runs the handshake on a dedicated thread. Throws <see cref="ChannelPinMismatchException"/>
    /// when the server's key doesn't match <paramref name="pin"/>, and <see cref="OperationCanceledException"/> once
    /// <paramref name="cancellationToken"/> is cancelled, which closes the socket and so aborts the handshake.
    /// </summary>
    public static async Task<ChannelLink> ConnectAsync(string host, int port, string pin, ISessionClock clock, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(host);
        ArgumentNullException.ThrowIfNull(pin);
        ArgumentNullException.ThrowIfNull(clock);

        var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        // The server listens on IPv4 by default, so an IPv4 address goes first.
        var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault()
            ?? throw new SocketException((int)SocketError.HostNotFound);

        var transport = UdpDatagramTransport.Connect(new IPEndPoint(address, port), clock);
        var handshake = new TaskCompletionSource<DtlsTransport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                handshake.TrySetResult(ChannelDtlsClient.Connect(transport, pin));
            }
            catch (Exception e)
            {
                handshake.TrySetException(e);
            }
        })
        {
            IsBackground = true,
            Name = "ChannelLink handshake",
        };

        DtlsTransport dtls;
        try
        {
            using (cancellationToken.Register(static state => ((UdpDatagramTransport)state!).Abort(), transport))
            {
                thread.Start();
                dtls = await handshake.Task.ConfigureAwait(false);
            }

            // A cancellation that raced the handshake's end has already closed the socket.
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // Whatever the closed socket made BouncyCastle throw, the caller asked to stop.
            transport.Abort();
            throw new OperationCanceledException("Connecting the round channel was cancelled.", cancellationToken);
        }
        catch
        {
            transport.Abort();
            throw;
        }

        return new ChannelLink(transport, dtls);
    }

    /// <summary>
    /// Starts the receive thread. <paramref name="received"/> gets each plaintext datagram with its arrival time.
    /// <paramref name="closed"/> is raised once when the server closes the link or it fails, and never after <see cref="Dispose"/>.
    /// </summary>
    public void Start(Action<byte[], long> received, Action<string> closed)
    {
        ArgumentNullException.ThrowIfNull(received);
        ArgumentNullException.ThrowIfNull(closed);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_thread is not null)
            {
                throw new InvalidOperationException("The link has already started.");
            }

            _closed = closed;
            _thread = new Thread(() => Run(received)) { IsBackground = true, Name = "ChannelLink" };
            _thread.Start();
        }
    }

    /// <summary>Sends one datagram of at most <see cref="ChannelLimits.MaxDatagramBytes"/>. Thread-safe; a no-op once the link has ended.</summary>
    public void Send(ReadOnlySpan<byte> datagram)
    {
        if (datagram.Length > ChannelLimits.MaxDatagramBytes)
        {
            throw new ArgumentException($"A channel datagram holds at most {ChannelLimits.MaxDatagramBytes} bytes.", nameof(datagram));
        }

        lock (_gate)
        {
            if (_ended || _sendFailure is not null)
            {
                return;
            }

            try
            {
                _dtls.Send(datagram);
            }
            catch (Exception e)
            {
                // DTLS has failed the session; stopping the transport ends the receive thread, which reports it.
                _sendFailure = e;
                _transport.Abort();
            }
        }
    }

    /// <summary>
    /// Closes the socket without a DTLS close, as a game that quits would: the server learns of it from the connection
    /// above or its own timeouts. Waits for the receive thread unless called on it.
    /// </summary>
    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _ended = true;
            thread = _thread;
        }

        _transport.Abort();
        if (thread is not null && thread != Thread.CurrentThread)
        {
            thread.Join();
        }
    }

    /// <summary>
    /// A DTLS receive can also write (it answers alerts), and BouncyCastle doesn't guard its write epoch across threads.
    /// So <see cref="Send"/> and the receive never run at once: the wait for a datagram happens outside the lock, and DTLS
    /// runs under it only once a datagram is there.
    /// </summary>
    private void Run(Action<byte[], long> received)
    {
        var buffer = new byte[ChannelLimits.UdpPayloadLimit];
        string reason;
        try
        {
            while (true)
            {
                if (_disposed)
                {
                    return;
                }

                if (_transport.IsClosed)
                {
                    // DTLS closes the transport when the server's close_notify arrives; a failed send aborts it.
                    var failure = Volatile.Read(ref _sendFailure);
                    reason = failure is null ? ServerClosed : "failed: " + failure.Message;
                    break;
                }

                if (!_transport.WaitForDatagram(ReceiveWaitMs))
                {
                    continue;
                }

                int length;
                lock (_gate)
                {
                    if (_ended)
                    {
                        return;
                    }

                    // The transport no longer blocks, so DTLS spins at most until this deadline; 0 would mean forever.
                    length = _dtls.Receive(buffer, 0, buffer.Length, LockedReceiveWaitMs);
                }

                if (_disposed)
                {
                    return;
                }

                if (length >= 0)
                {
                    received(buffer.AsSpan(0, length).ToArray(), _transport.LastArrivalUs);
                }
            }
        }
        catch (Exception e)
        {
            reason = "failed: " + (Volatile.Read(ref _sendFailure) ?? e).Message;
        }

        End(reason);
    }

    private void End(string reason)
    {
        Action<string>? closed;
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            closed = _closed;
        }

        _transport.Abort();
        closed?.Invoke(reason);
    }
}
