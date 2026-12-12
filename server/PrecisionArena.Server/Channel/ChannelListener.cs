using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Tls;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>Where the round channel listens, and how many sessions and datagrams it allows.</summary>
public sealed record ChannelListenerOptions(
    IPAddress Address,
    int Port,
    int MaxSessions = ChannelLimits.MaxSessions,
    int MaxSessionsPerAddress = ChannelLimits.MaxSessionsPerAddress,
    int MaxDatagramsPerSecond = ChannelLimits.MaxDatagramsPerSecond,
    int MaxUnverifiedPerAddressPerSecond = 10);

/// <summary>
/// What the listener reports. Each call comes from the session's own thread, never under a listener lock, in order:
/// <see cref="OnEstablished"/>, its datagrams, then <see cref="OnClosed"/>. A session whose handshake never finished
/// isn't reported at all.
/// </summary>
public interface IChannelSessionSink
{
    void OnEstablished(ChannelSession session);

    /// <summary>One plaintext datagram, with the <see cref="ServerClock"/> time its UDP datagram arrived.</summary>
    void OnDatagram(ChannelSession session, byte[] datagram, long arrivalUs);

    void OnClosed(ChannelSession session, string reason);
}

public static class ChannelCloseReasons
{
    /// <summary>
    /// The peer sent more records that DTLS authenticated in a second than the listener allows, or, while handshaking,
    /// more datagrams. Datagrams DTLS drops never count once the session is established: anyone can spoof them.
    /// </summary>
    public const string Flooded = "flooded";

    /// <summary>The peer closed the session with a DTLS close.</summary>
    public const string Closed = "closed";

    /// <summary>The handshake or a receive failed.</summary>
    public const string Failed = "failed";

    /// <summary>The listener was disposed.</summary>
    public const string Stopped = "stopped";

    /// <summary>
    /// A new handshake from the same address and port passed the cookie exchange, so it takes the endpoint over. A copy of
    /// the hello the session began from is no new handshake, and replaces nothing.
    /// </summary>
    public const string Replaced = "replaced";
}

/// <summary>
/// The round channel's UDP socket. A sender that hasn't passed the DTLS cookie exchange gets at most one small reply and
/// no state; one that has gets a <see cref="ChannelSession"/> keyed by its address and port, with a thread of its own.
/// </summary>
public sealed class ChannelListener : IDisposable
{
    private const int PollMicroseconds = 100_000;

    // DTLS 1.2: a record header is type (1), version (2), epoch (2), sequence (6) and length (2); a handshake header is
    // msg_type (1), length (3), message_seq (2), fragment_offset (3) and fragment_length (3).
    private const int RecordHeaderBytes = 13;
    private const int HandshakeHeaderBytes = 12;

    // A ClientHello's body opens with client_version (2), then the random (32).
    private const int ClientRandomAt = RecordHeaderBytes + HandshakeHeaderBytes + 2;
    private const int ClientRandomBytes = 32;

    // Room for bursts from every session while the receive thread catches up; the OS may cap it lower.
    private const int ReceiveBufferBytes = 1 << 20;

    // SIO_UDP_CONNRESET: stops Windows failing the next receive when an ICMP port-unreachable comes back for a send.
    private const int SioUdpConnReset = unchecked((int)0x9800000C);

    private readonly ChannelListenerOptions _options;
    private readonly ChannelCredentials _credentials;
    private readonly IChannelSessionSink _sink;
    private readonly ILogger _logger;
    private readonly DtlsVerifier _verifier = ChannelDtlsServer.CreateVerifier();

    // Only the listener thread calls Verify, so only it touches the limiter and the backoff: neither takes a lock.
    private readonly UnverifiedDatagramLimiter _unverified;
    private readonly ReceiveBackoff _backoff = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<IPEndPoint, ChannelSession> _sessions = [];
    private readonly HashSet<ChannelSession> _running = [];
    private Socket? _socket;
    private Thread? _thread;
    private volatile bool _stopping;

    public ChannelListener(ChannelListenerOptions options, ChannelCredentials credentials, IChannelSessionSink sink, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Address);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxSessions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxSessionsPerAddress);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxDatagramsPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxUnverifiedPerAddressPerSecond);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(logger);
        _options = options;
        _credentials = credentials;
        _sink = sink;
        _logger = logger;
        _unverified = new UnverifiedDatagramLimiter(options.MaxUnverifiedPerAddressPerSecond);
    }

    /// <summary>The bound UDP port, valid after <see cref="Start"/>.</summary>
    public int Port { get; private set; }

    /// <summary>Sessions handshaking or established.</summary>
    public int SessionCount
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Count;
            }
        }
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (_socket is not null)
        {
            throw new InvalidOperationException("The listener has already started.");
        }

        var socket = new Socket(_options.Address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                socket.IOControl(SioUdpConnReset, new byte[4], null);
            }

            socket.ReceiveBufferSize = ReceiveBufferBytes;
            socket.Bind(new IPEndPoint(_options.Address, _options.Port));
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        _socket = socket;
        Port = ((IPEndPoint)socket.LocalEndPoint!).Port;
        _thread = new Thread(() => Run(socket)) { IsBackground = true, Name = "ChannelListener" };
        _thread.Start();
        _logger.LogInformation("Round channel listening on UDP {Address} port {Port}", _options.Address, Port);
    }

    /// <summary>Closes every session as <see cref="ChannelCloseReasons.Stopped"/>, waits for their threads, then closes the socket.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopping)
            {
                return;
            }

            _stopping = true;
        }

        if (_thread is not null && _thread != Thread.CurrentThread)
        {
            _thread.Join();
        }

        ChannelSession[] running;
        lock (_gate)
        {
            running = [.. _running];
        }

        foreach (var session in running)
        {
            session.Close(ChannelCloseReasons.Stopped);
        }

        foreach (var session in running)
        {
            session.Join();
        }

        _socket?.Dispose();
    }

    internal void Remove(ChannelSession session)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(session.Remote, out var current) && ReferenceEquals(current, session))
            {
                _sessions.Remove(session.Remote);
            }
        }
    }

    internal void Finished(ChannelSession session)
    {
        lock (_gate)
        {
            _running.Remove(session);
        }
    }

    private void Run(Socket socket)
    {
        var buffer = new byte[ushort.MaxValue];
        var anyAddress = socket.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;
        while (!_stopping)
        {
            int length;
            EndPoint from = new IPEndPoint(anyAddress, 0);
            try
            {
                if (!socket.Poll(PollMicroseconds, SelectMode.SelectRead))
                {
                    continue;
                }

                length = socket.ReceiveFrom(buffer, ref from);
                _backoff.Succeeded();
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset)
            {
                // An ICMP port-unreachable for an earlier send, from a game that has gone: not this socket's failure.
                continue;
            }
            catch (SocketException e)
            {
                var delay = _backoff.Failed(out var log);
                if (log)
                {
                    _logger.LogWarning(e, "Receiving on the round channel failed; waiting {DelayMs} ms before the next try", delay.TotalMilliseconds);
                }

                // Sleeps on the listener thread: at most 100 ms, so Dispose still finishes promptly.
                Thread.Sleep(delay);
                continue;
            }

            var arrivalUs = ServerClock.NowUs;
            try
            {
                Dispatch(socket, (IPEndPoint)from, buffer, length, arrivalUs);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Handling a round channel datagram from {Remote} failed", from);
            }
        }
    }

    private void Dispatch(Socket socket, IPEndPoint remote, byte[] buffer, int length, long arrivalUs)
    {
        ChannelSession? known;
        bool admitted;
        lock (_gate)
        {
            admitted = !_sessions.TryGetValue(remote, out known)
                && _sessions.Count < _options.MaxSessions
                && CountFromLocked(remote.Address) < _options.MaxSessionsPerAddress;
        }

        if (known is not null)
        {
            // A ClientHello at an established session's endpoint may be that address and port reconnecting (RFC 6347
            // §4.2.8): the OS reusing a port, or a NAT keeping its mapping. It goes through the cookie exchange like any
            // new hello, and replacing a session adds none, so the session limits don't apply. A session still
            // handshaking keeps its hellos: BouncyCastle handles retransmitted ones itself.
            if (known.IsEstablished && length <= ChannelLimits.UdpPayloadLimit && IsClientHello(buffer.AsSpan(0, length)))
            {
                // A cookie never expires, so a copy of the hello the session began from verifies too: a retransmission
                // that arrives late, or a replay. Only a hello with a new random starts a new handshake.
                if (Verify(socket, remote, buffer, length) is { } reconnection && !known.BeganFrom(ClientRandom(buffer.AsSpan(0, length))))
                {
                    Begin(socket, remote, reconnection, buffer.AsSpan(0, length), replacing: known);
                }

                return;
            }

            known.OnArrival(buffer.AsSpan(0, length), arrivalUs);
            return;
        }

        // Over a session limit, or too large for DTLS: dropped without a reply.
        if (!admitted || length > ChannelLimits.UdpPayloadLimit)
        {
            return;
        }

        if (Verify(socket, remote, buffer, length) is { } request)
        {
            Begin(socket, remote, request, buffer.AsSpan(0, length), replacing: null);
        }
    }

    /// <summary>
    /// The cookie exchange: either a HelloVerifyRequest goes back and nothing is kept (null), or the cookie checks out,
    /// which proves the sender receives at that address and port. Every datagram that gets here counts against the
    /// address's unverified limit; over it, the datagram is dropped with no reply and no log above Debug.
    /// </summary>
    private DtlsRequest? Verify(Socket socket, IPEndPoint remote, byte[] buffer, int length)
    {
        if (!_unverified.TryCount(remote.Address, ServerClock.NowUs))
        {
            _logger.LogDebug("Dropped an unverified round channel datagram from {Remote}: over the per-address limit", remote);
            return null;
        }

        try
        {
            return _verifier.VerifyRequest(ClientId(remote), buffer, 0, length, new EndpointSender(socket, remote));
        }
        catch (Exception e)
        {
            // The verifier lets some malformed hellos escape as exceptions other than IOException (a reserved
            // version, say). It's still only a bad datagram, and logging it louder would let anyone flood the log.
            _logger.LogDebug(e, "Dropped a malformed round channel datagram from {Remote}", remote);
            return null;
        }
    }

    /// <summary>
    /// Starts a session from a verified request and the ClientHello it was made from. Only this thread adds sessions, so
    /// limits checked earlier still hold.
    /// </summary>
    private void Begin(Socket socket, IPEndPoint remote, DtlsRequest request, ReadOnlySpan<byte> verifiedHello, ChannelSession? replacing)
    {
        var session = new ChannelSession(this, _credentials, _sink, _logger, socket, remote, request, verifiedHello, _options.MaxDatagramsPerSecond);
        lock (_gate)
        {
            if (_stopping)
            {
                return;
            }

            _sessions[remote] = session;
            _running.Add(session);
        }

        if (replacing is not null)
        {
            // Only now that the map points at the new session: the old one's removal then can't evict it.
            _logger.LogInformation("Round channel session {Remote} was replaced by a new handshake from the same endpoint", remote);
            replacing.Replace();
        }

        session.Start();
    }

    /// <summary>A record of type handshake in epoch 0 carrying a ClientHello. The headers' bounds are checked before reading.</summary>
    private static bool IsClientHello(ReadOnlySpan<byte> datagram) =>
        datagram.Length >= RecordHeaderBytes + HandshakeHeaderBytes
        && datagram[0] == ContentType.handshake
        && datagram[3] == 0
        && datagram[4] == 0
        && datagram[RecordHeaderBytes] == HandshakeType.client_hello;

    /// <summary>
    /// The random of a ClientHello the cookie exchange verified. The verifier takes only a whole hello, unfragmented, in
    /// the datagram's first record, and it read past the random to reach the cookie, so the random is there.
    /// </summary>
    internal static ReadOnlySpan<byte> ClientRandom(ReadOnlySpan<byte> verifiedHello) =>
        verifiedHello.Slice(ClientRandomAt, ClientRandomBytes);

    private int CountFromLocked(IPAddress address)
    {
        var count = 0;
        foreach (var remote in _sessions.Keys)
        {
            if (remote.Address.Equals(address))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>The cookie is bound to the sender's address and port, so it only verifies from where it was sent.</summary>
    private static byte[] ClientId(IPEndPoint remote)
    {
        var address = remote.Address.GetAddressBytes();
        var id = new byte[address.Length + 2];
        address.CopyTo(id, 0);
        id[^2] = (byte)(remote.Port >> 8);
        id[^1] = (byte)remote.Port;
        return id;
    }

    /// <summary>The verifier's only way out: one datagram, to the endpoint that sent the ClientHello.</summary>
    private sealed class EndpointSender : DatagramSender
    {
        private readonly Socket _socket;
        private readonly IPEndPoint _remote;

        public EndpointSender(Socket socket, IPEndPoint remote)
        {
            _socket = socket;
            _remote = remote;
        }

        public int GetSendLimit() => ChannelLimits.UdpPayloadLimit;

        public void Send(byte[] buf, int off, int len) => Send(buf.AsSpan(off, len));

        public void Send(ReadOnlySpan<byte> buffer) => PeerDatagramTransport.SendTo(_socket, _remote, buffer);
    }
}
