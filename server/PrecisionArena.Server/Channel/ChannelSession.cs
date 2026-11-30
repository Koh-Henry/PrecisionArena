using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Tls;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>
/// One game's DTLS session on the round channel, keyed by its address and port. Its thread runs the handshake, then
/// receives; sends come from callers. After the handshake, sends and DTLS receives both run under the session's lock,
/// so BouncyCastle only ever sees one thread at a time.
/// </summary>
public sealed class ChannelSession
{
    private const int ReceiveWaitMs = 100;
    private const int LockedReceiveWaitMs = 1;
    private const long FloodWindowUs = 1_000_000;

    private readonly ChannelListener _listener;
    private readonly ChannelCredentials _credentials;
    private readonly IChannelSessionSink _sink;
    private readonly ILogger _logger;
    private readonly DtlsRequest _request;
    private readonly PeerDatagramTransport _transport;
    private readonly Thread _thread;
    private readonly Lock _gate = new();

    // The arrival times of the last MaxDatagramsPerSecond datagrams, oldest at _nextArrival. Listener thread only.
    private readonly long[] _arrivals;
    private int _nextArrival;
    private bool _arrivalsFull;

    private DtlsTransport? _dtls;
    private volatile bool _established;
    private volatile string? _closeReason;

    internal ChannelSession(
        ChannelListener listener,
        ChannelCredentials credentials,
        IChannelSessionSink sink,
        ILogger logger,
        Socket socket,
        IPEndPoint remote,
        DtlsRequest request,
        int maxDatagramsPerSecond)
    {
        _listener = listener;
        _credentials = credentials;
        _sink = sink;
        _logger = logger;
        _request = request;
        Remote = remote;
        _transport = new PeerDatagramTransport(socket, remote);
        _arrivals = new long[maxDatagramsPerSecond];
        _thread = new Thread(Run) { IsBackground = true, Name = $"ChannelSession {remote}" };
    }

    public IPEndPoint Remote { get; }

    /// <summary>The <see cref="ServerClock"/> time the handshake finished.</summary>
    public long EstablishedUs { get; private set; }

    /// <summary>Sends one datagram of at most <see cref="ChannelLimits.MaxDatagramBytes"/>. Thread-safe; a no-op once closed.</summary>
    public void Send(ReadOnlySpan<byte> datagram)
    {
        if (datagram.Length > ChannelLimits.MaxDatagramBytes)
        {
            throw new ArgumentException($"A channel datagram holds at most {ChannelLimits.MaxDatagramBytes} bytes.", nameof(datagram));
        }

        Exception? failure = null;
        lock (_gate)
        {
            if (_closeReason is not null || _dtls is null)
            {
                return;
            }

            try
            {
                _dtls.Send(datagram);
            }
            catch (Exception e)
            {
                failure = e;
            }
        }

        if (failure is not null)
        {
            _logger.LogWarning(failure, "Sending on round channel session {Remote} failed", Remote);
            Close(ChannelCloseReasons.Failed);
        }
    }

    /// <summary>
    /// Closes the session: it leaves the listener at once, and its thread sends the DTLS close and raises
    /// <see cref="IChannelSessionSink.OnClosed"/> within one receive wait. Idempotent; the first reason wins.
    /// </summary>
    public void Close(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        Close(reason, abort: false);
    }

    /// <summary>True once the handshake has finished and the session is open.</summary>
    internal bool IsEstablished => _established;

    /// <summary>
    /// Closes the session as <see cref="ChannelCloseReasons.Replaced"/>. The endpoint now belongs to a new handshake, so no
    /// DTLS close goes to it: the transport is stopped at once and the session's thread ends without sending.
    /// </summary>
    internal void Replace() => Close(ChannelCloseReasons.Replaced, abort: true);

    private void Close(string reason, bool abort)
    {
        bool handshaking;
        lock (_gate)
        {
            if (_closeReason is not null)
            {
                return;
            }

            _closeReason = reason;
            handshaking = _dtls is null;
        }

        _listener.Remove(this);
        if (handshaking || abort)
        {
            // Failing the transport ends a handshake at once, and drops anything an established session would send.
            _transport.Abort();
        }
    }

    internal void Start() => _thread.Start();

    internal void Join()
    {
        if (_thread != Thread.CurrentThread)
        {
            _thread.Join();
        }
    }

    /// <summary>A datagram from this session's endpoint, on the listener's thread: counted, then queued for DTLS.</summary>
    internal void OnArrival(ReadOnlySpan<byte> datagram, long arrivalUs)
    {
        if (IsFlooding(arrivalUs))
        {
            _logger.LogInformation("Round channel session {Remote} sent more than {Limit} datagrams in a second", Remote, _arrivals.Length);
            Close(ChannelCloseReasons.Flooded);
            return;
        }

        _transport.Enqueue(datagram, arrivalUs);
    }

    /// <summary>True when this datagram would make more than the limit within one second, counted over a sliding second.</summary>
    private bool IsFlooding(long arrivalUs)
    {
        if (_arrivalsFull && arrivalUs - _arrivals[_nextArrival] < FloodWindowUs)
        {
            return true;
        }

        _arrivals[_nextArrival] = arrivalUs;
        _nextArrival = (_nextArrival + 1) % _arrivals.Length;
        _arrivalsFull |= _nextArrival == 0;
        return false;
    }

    private void Run()
    {
        var established = false;
        try
        {
            var dtls = ChannelDtlsServer.Accept(_credentials, _transport, _request);
            _transport.StopBlocking();
            lock (_gate)
            {
                _dtls = dtls;
                established = _closeReason is null;
                if (established)
                {
                    EstablishedUs = ServerClock.NowUs;
                    _established = true;
                }
            }

            if (established)
            {
                _sink.OnEstablished(this);
                Receive(dtls);
            }
        }
        catch (Exception e)
        {
            if (_closeReason is null)
            {
                _logger.Log(established ? LogLevel.Warning : LogLevel.Debug, e, "Round channel session {Remote} failed", Remote);
            }

            Close(ChannelCloseReasons.Failed);
        }
        finally
        {
            Finish(established);
        }
    }

    /// <summary>
    /// A DTLS receive can also write (it resends the final flight when the game retransmits its own, and answers alerts),
    /// and BouncyCastle doesn't guard its write epoch across threads. So <see cref="Send"/> and the receive never run at
    /// once: the wait for a datagram happens outside the lock, and DTLS runs under it only once a datagram is queued.
    /// </summary>
    private void Receive(DtlsTransport dtls)
    {
        var buffer = new byte[ChannelLimits.UdpPayloadLimit];
        while (_closeReason is null)
        {
            if (_transport.IsClosed)
            {
                // DTLS closes the transport when the game's close_notify arrives.
                Close(ChannelCloseReasons.Closed);
                return;
            }

            if (!_transport.WaitForDatagram(ReceiveWaitMs))
            {
                continue;
            }

            int length;
            lock (_gate)
            {
                if (_closeReason is not null)
                {
                    return;
                }

                // The transport no longer blocks, so DTLS spins at most until this deadline; 0 would mean forever.
                length = dtls.Receive(buffer, 0, buffer.Length, LockedReceiveWaitMs);
            }

            if (_closeReason is not null)
            {
                return;
            }

            if (length >= 0)
            {
                _sink.OnDatagram(this, buffer.AsSpan(0, length).ToArray(), _transport.LastArrivalUs);
            }
        }
    }

    private void Finish(bool established)
    {
        // Every way here has already set the reason; this only guards the invariant.
        Close(ChannelCloseReasons.Failed);
        lock (_gate)
        {
            try
            {
                // Sends the DTLS close, unless DTLS already ended the session.
                _dtls?.Close();
            }
            catch (Exception e)
            {
                _logger.LogDebug(e, "Closing round channel session {Remote} failed", Remote);
            }
        }

        _transport.Abort();
        try
        {
            if (established)
            {
                _sink.OnClosed(this, _closeReason!);
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Reporting the close of round channel session {Remote} failed", Remote);
        }
        finally
        {
            _listener.Finished(this);
        }
    }
}

/// <summary>
/// One peer's side of the listener's shared socket, as a BouncyCastle <see cref="DatagramTransport"/>: the listener
/// queues the peer's datagrams, and sends go to the peer's endpoint only. DTLS calls <see cref="Close"/> when it ends the
/// session; the session calls <see cref="Abort"/> when it ends.
/// </summary>
internal sealed class PeerDatagramTransport : DatagramTransport
{
    // Datagrams waiting for the session thread; beyond this they're dropped, as a full socket buffer would drop them.
    private const int QueueLimit = 256;

    private readonly Socket _socket;
    private readonly IPEndPoint _remote;
    private readonly object _queueGate = new(); // Monitor.Wait needs an object, not a Lock.
    private readonly Queue<(byte[] Datagram, long ArrivalUs)> _queue = new();
    private volatile bool _closed;
    private volatile bool _aborted;
    private volatile bool _nonBlocking;

    public PeerDatagramTransport(Socket socket, IPEndPoint remote)
    {
        _socket = socket;
        _remote = remote;
    }

    /// <summary>The arrival of the datagram last handed to DTLS. Read it on the session thread.</summary>
    public long LastArrivalUs { get; private set; }

    /// <summary>True once DTLS or the session closed the transport.</summary>
    public bool IsClosed => _closed || _aborted;

    public static void SendTo(Socket socket, IPEndPoint remote, ReadOnlySpan<byte> datagram)
    {
        try
        {
            socket.SendTo(datagram, SocketFlags.None, remote);
        }
        catch (SocketException)
        {
            // UDP: a failed send is a lost datagram.
        }
        catch (ObjectDisposedException)
        {
            // The listener has stopped.
        }
    }

    public void Enqueue(ReadOnlySpan<byte> datagram, long arrivalUs)
    {
        if (datagram.Length > ChannelLimits.UdpPayloadLimit)
        {
            return;
        }

        lock (_queueGate)
        {
            if (IsClosed || _queue.Count >= QueueLimit)
            {
                return;
            }

            _queue.Enqueue((datagram.ToArray(), arrivalUs));
            Monitor.Pulse(_queueGate);
        }
    }

    public int GetReceiveLimit() => ChannelLimits.UdpPayloadLimit;

    public int GetSendLimit() => ChannelLimits.UdpPayloadLimit;

    public int Receive(byte[] buf, int off, int len, int waitMillis) => Receive(buf.AsSpan(off, len), waitMillis);

    /// <summary>
    /// After the handshake DTLS only runs under the session's lock, so from then on a receive takes what is queued and
    /// never waits.
    /// </summary>
    public void StopBlocking() => _nonBlocking = true;

    /// <summary>Waits, outside any lock, until a datagram is queued. False on timeout or once the transport has ended.</summary>
    public bool WaitForDatagram(int waitMillis)
    {
        lock (_queueGate)
        {
            var deadline = Environment.TickCount64 + waitMillis;
            while (_queue.Count == 0)
            {
                var remaining = deadline - Environment.TickCount64;
                if (IsClosed || remaining <= 0)
                {
                    return false;
                }

                Monitor.Wait(_queueGate, (int)remaining);
            }

            return true;
        }
    }

    public int Receive(Span<byte> buffer, int waitMillis)
    {
        (byte[] Datagram, long ArrivalUs) next;
        lock (_queueGate)
        {
            // During the handshake a waitMillis of 0 means wait forever, as BouncyCastle's DatagramReceiver defines it.
            // Once DTLS has closed the transport nothing more is queued, but the wait still runs out: a closed transport
            // returning at once would make DTLS spin until its own timeout.
            var deadline = waitMillis > 0 ? Environment.TickCount64 + waitMillis : long.MaxValue;
            while (_queue.Count == 0)
            {
                if (_aborted)
                {
                    throw new IOException("The round channel session has ended.");
                }

                if (_nonBlocking)
                {
                    return -1;
                }

                if (_closed && waitMillis <= 0)
                {
                    throw new IOException("The round channel session has ended.");
                }

                var remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    return -1;
                }

                Monitor.Wait(_queueGate, (int)Math.Min(remaining, int.MaxValue));
            }

            next = _queue.Dequeue();
        }

        LastArrivalUs = next.ArrivalUs;
        var count = Math.Min(buffer.Length, next.Datagram.Length);
        next.Datagram.AsSpan(0, count).CopyTo(buffer);
        return count;
    }

    public void Send(byte[] buf, int off, int len) => Send(buf.AsSpan(off, len));

    public void Send(ReadOnlySpan<byte> buffer)
    {
        if (!IsClosed)
        {
            SendTo(_socket, _remote, buffer);
        }
    }

    /// <summary>DTLS ending the session, after a close_notify or a failure.</summary>
    public void Close() => Shut(abort: false);

    /// <summary>The session ending: a pending or later receive throws, so a handshake ends at once.</summary>
    public void Abort() => Shut(abort: true);

    private void Shut(bool abort)
    {
        lock (_queueGate)
        {
            if (abort)
            {
                _aborted = true;
            }
            else
            {
                _closed = true;
            }

            _queue.Clear();
            Monitor.PulseAll(_queueGate);
        }
    }
}
