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

    private readonly ChannelListener _listener;
    private readonly ChannelCredentials _credentials;
    private readonly IChannelSessionSink _sink;
    private readonly ILogger _logger;
    private readonly DtlsRequest _request;
    private readonly byte[] _clientRandom;
    private readonly PeerDatagramTransport _transport;
    private readonly Thread _thread;
    private readonly Lock _gate = new();

    // The flood limit. Until the handshake finishes every datagram counts, on the listener's thread; after that only the
    // records DTLS authenticated count, on the session's thread. Each counter belongs to its one thread.
    private readonly ArrivalRate _handshakeDatagrams;
    private readonly ArrivalRate _records;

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
        ReadOnlySpan<byte> verifiedHello,
        int maxDatagramsPerSecond)
    {
        _listener = listener;
        _credentials = credentials;
        _sink = sink;
        _logger = logger;
        _request = request;
        _clientRandom = ChannelListener.ClientRandom(verifiedHello).ToArray();
        Remote = remote;
        _transport = new PeerDatagramTransport(socket, remote, verifiedHello);
        _handshakeDatagrams = new ArrivalRate(maxDatagramsPerSecond);
        _records = new ArrivalRate(maxDatagramsPerSecond);
        _thread = new Thread(Run) { IsBackground = true, Name = $"ChannelSession {remote}" };
    }

    public IPEndPoint Remote { get; }

    /// <summary>The <see cref="ServerClock"/> time the handshake finished.</summary>
    public long EstablishedUs { get; private set; }

    /// <summary>Sends one datagram of at most <see cref="ChannelLimits.MaxDatagramBytes"/>. Thread-safe; a no-op once closed.</summary>
    public void Send(ReadOnlySpan<byte> datagram)
    {
        CheckSize(datagram);
        Exception? failure;
        lock (_gate)
        {
            failure = SendLocked(datagram);
        }

        CloseIfFailed(failure);
    }

    /// <summary>
    /// <see cref="Send"/> for the round scheduler, which ticks every connection on its one thread and so must never wait
    /// on one session. <paramref name="next"/> makes the datagram from <paramref name="state"/>, and both it and the send
    /// run under the session's lock, but only if that lock is free at once. While a DTLS receive holds it, as it does for
    /// up to a millisecond on a datagram that yields no record, neither runs and this returns false: the caller tries
    /// again on its next tick, and what was due then is still due. Once closed, <paramref name="next"/> doesn't run.
    /// </summary>
    internal bool TrySend<TState>(Func<TState, byte[]?> next, TState state)
    {
        if (!_gate.TryEnter())
        {
            return false;
        }

        Exception? failure = null;
        try
        {
            if (_closeReason is null && next(state) is { } datagram)
            {
                CheckSize(datagram);
                failure = SendLocked(datagram);
            }
        }
        finally
        {
            _gate.Exit();
        }

        CloseIfFailed(failure);
        return true;
    }

    private static void CheckSize(ReadOnlySpan<byte> datagram)
    {
        if (datagram.Length > ChannelLimits.MaxDatagramBytes)
        {
            throw new ArgumentException($"A channel datagram holds at most {ChannelLimits.MaxDatagramBytes} bytes.", nameof(datagram));
        }
    }

    /// <summary>Sends under the session's lock, unless closed. A failure is returned, to close the session once the lock is released.</summary>
    private Exception? SendLocked(ReadOnlySpan<byte> datagram)
    {
        if (_closeReason is not null || _dtls is null)
        {
            return null;
        }

        try
        {
            _dtls.Send(datagram);
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private void CloseIfFailed(Exception? failure)
    {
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
    /// True when <paramref name="clientRandom"/> is the random of the ClientHello this session's handshake began from: a
    /// game sends a fresh one with each new handshake, and the same one in every copy of a hello.
    /// </summary>
    internal bool BeganFrom(ReadOnlySpan<byte> clientRandom) => clientRandom.SequenceEqual(_clientRandom);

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

    /// <summary>
    /// A datagram from this session's endpoint, on the listener's thread, queued for DTLS. During the handshake it counts
    /// toward the flood limit. Once the session is established it doesn't: anyone can send from a spoofed address, so
    /// only the records DTLS authenticates count (see <see cref="Receive"/>), and the transport's bounded queue drops
    /// whatever else overflows it.
    /// </summary>
    internal void OnArrival(ReadOnlySpan<byte> datagram, long arrivalUs)
    {
        if (!_established && _handshakeDatagrams.Exceeds(arrivalUs))
        {
            _logger.LogInformation(
                "Round channel session {Remote} sent more than {Limit} datagrams in a second while handshaking", Remote, _handshakeDatagrams.Limit);
            Close(ChannelCloseReasons.Flooded);
            return;
        }

        _transport.Enqueue(datagram, arrivalUs);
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

            if (length < 0)
            {
                // Nothing DTLS authenticated: a forged or replayed record, a duplicate, or a handshake retransmission.
                continue;
            }

            var arrivalUs = _transport.LastArrivalUs;
            if (_records.Exceeds(arrivalUs))
            {
                _logger.LogInformation("Round channel session {Remote} sent more than {Limit} records in a second", Remote, _records.Limit);
                Close(ChannelCloseReasons.Flooded);
                return;
            }

            _sink.OnDatagram(this, buffer.AsSpan(0, length).ToArray(), arrivalUs);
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
/// How many arrivals fall within a sliding second, against a limit: the arrival times of the last <see cref="Limit"/>
/// counted, oldest next. Not thread-safe: each counter has one thread.
/// </summary>
internal sealed class ArrivalRate
{
    private const long WindowUs = 1_000_000;

    private readonly long[] _arrivals;
    private int _next;
    private bool _full;

    public ArrivalRate(int limit)
    {
        _arrivals = new long[limit];
    }

    public int Limit => _arrivals.Length;

    /// <summary>
    /// True when an arrival at <paramref name="arrivalUs"/> would make more than <see cref="Limit"/> within one second; it
    /// isn't counted then. Otherwise it's counted and this is false.
    /// </summary>
    public bool Exceeds(long arrivalUs)
    {
        if (_full && arrivalUs - _arrivals[_next] < WindowUs)
        {
            return true;
        }

        _arrivals[_next] = arrivalUs;
        _next = (_next + 1) % _arrivals.Length;
        _full |= _next == 0;
        return false;
    }
}

/// <summary>
/// One peer's side of the listener's shared socket, as a BouncyCastle <see cref="DatagramTransport"/>: the listener
/// queues the peer's datagrams, and sends go to the peer's endpoint only. During the handshake the datagrams pass through
/// a <see cref="HandshakeReorderBuffer"/>, seeded with the cookie-verified ClientHello. DTLS calls <see cref="Close"/>
/// when it ends the session; the session calls <see cref="Abort"/> when it ends.
/// </summary>
internal sealed class PeerDatagramTransport : DatagramTransport
{
    // Datagrams waiting for the session thread; beyond this they're dropped, as a full socket buffer would drop them.
    private const int QueueLimit = 256;

    private readonly Socket _socket;
    private readonly IPEndPoint _remote;
    private readonly object _queueGate = new(); // Monitor.Wait needs an object, not a Lock.
    private readonly Queue<(byte[] Datagram, long ArrivalUs)> _queue = new();
    private HandshakeReorderBuffer? _reorder = new();
    private volatile bool _closed;
    private volatile bool _aborted;

    public PeerDatagramTransport(Socket socket, IPEndPoint remote, ReadOnlySpan<byte> verifiedHello)
    {
        _socket = socket;
        _remote = remote;
        _reorder.Seed(verifiedHello);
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
    /// never waits, and application data is no longer reordered here (the delivery layer does that). Whatever the
    /// handshake left in the reorder buffer goes first, in order.
    /// </summary>
    public void StopBlocking()
    {
        lock (_queueGate)
        {
            if (_reorder is null)
            {
                return;
            }

            var newer = _queue.ToArray();
            _queue.Clear();
            while (_reorder.TryTake(long.MaxValue, out var datagram, out var arrivalUs))
            {
                _queue.Enqueue((datagram, arrivalUs));
            }

            foreach (var arrived in newer)
            {
                _queue.Enqueue(arrived);
            }

            _reorder = null;
        }
    }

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
            if (_aborted)
            {
                throw new IOException("The round channel session has ended.");
            }

            if (_reorder is not null)
            {
                if (!TryTakeInOrderLocked(_reorder, waitMillis, out next))
                {
                    return -1;
                }
            }
            else if (!_queue.TryDequeue(out next))
            {
                return -1;
            }
        }

        LastArrivalUs = next.ArrivalUs;
        var count = Math.Min(buffer.Length, next.Datagram.Length);
        next.Datagram.AsSpan(0, count).CopyTo(buffer);
        return count;
    }

    /// <summary>
    /// During the handshake: the next datagram in record order, waiting within <paramref name="waitMillis"/> for one to
    /// arrive or for a held one's hold to end, whichever comes first.
    /// </summary>
    private bool TryTakeInOrderLocked(HandshakeReorderBuffer reorder, int waitMillis, out (byte[] Datagram, long ArrivalUs) next)
    {
        // A waitMillis of 0 means wait forever, as BouncyCastle's DatagramReceiver defines it. Once DTLS has closed the
        // transport nothing more is delivered, but the wait still runs out: returning at once would make DTLS spin.
        var deadline = waitMillis > 0 ? Environment.TickCount64 + waitMillis : long.MaxValue;
        while (true)
        {
            if (_aborted || (_closed && waitMillis <= 0))
            {
                throw new IOException("The round channel session has ended.");
            }

            while (_queue.TryDequeue(out var arrived))
            {
                reorder.Add(arrived.Datagram, arrived.ArrivalUs);
            }

            var nowUs = ServerClock.NowUs;
            if (!_closed && reorder.TryTake(nowUs, out var datagram, out var arrivalUs))
            {
                next = (datagram, arrivalUs);
                return true;
            }

            var remainingMs = deadline - Environment.TickCount64;
            if (remainingMs <= 0)
            {
                next = default;
                return false;
            }

            var dueUs = reorder.NextDueUs;
            var dueMs = dueUs == long.MaxValue ? long.MaxValue : (dueUs - nowUs + 999) / 1000;
            Monitor.Wait(_queueGate, (int)Math.Clamp(Math.Min(remainingMs, dueMs), 1, int.MaxValue));
        }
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
