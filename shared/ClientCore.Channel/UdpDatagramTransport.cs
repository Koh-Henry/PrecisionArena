using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Org.BouncyCastle.Tls;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore.Channel;

/// <summary>
/// A connected UDP socket as a BouncyCastle <see cref="DatagramTransport"/>, stamping each datagram's arrival from the
/// session clock. During the handshake the datagrams pass through a <see cref="HandshakeReorderBuffer"/>. DTLS calls
/// <see cref="Close"/> when it ends the session; the link calls <see cref="Abort"/> to stop it.
/// </summary>
internal sealed class UdpDatagramTransport : DatagramTransport
{
    // Waits are polled in slices, so an abort from another thread is seen promptly even if the socket's poll isn't woken.
    private const int PollSliceMs = 100;

    // SIO_UDP_CONNRESET: stops Windows failing the next receive when an ICMP port-unreachable comes back for a send.
    private const int SioUdpConnReset = unchecked((int)0x9800000C);

    private readonly Socket _socket;
    private readonly ISessionClock _clock;
    private readonly Queue<(byte[] Datagram, long ArrivalUs)> _leftovers = new();
    private HandshakeReorderBuffer? _reorder = new();
    private int _closed;
    private volatile bool _aborted;

    private UdpDatagramTransport(Socket socket, ISessionClock clock)
    {
        _socket = socket;
        _clock = clock;
        LocalEndPoint = (IPEndPoint)socket.LocalEndPoint!;
    }

    public IPEndPoint LocalEndPoint { get; }

    /// <summary>The session clock's time when the datagram last handed to DTLS arrived. Read it on the receiving thread.</summary>
    public long LastArrivalUs { get; private set; }

    /// <summary>True once DTLS or the link closed the socket.</summary>
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    public static UdpDatagramTransport Connect(IPEndPoint remote, ISessionClock clock)
    {
        var socket = new Socket(remote.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                socket.IOControl(SioUdpConnReset, new byte[4], null);
            }

            socket.Connect(remote);
            return new UdpDatagramTransport(socket, clock);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public int GetReceiveLimit() => ChannelLimits.UdpPayloadLimit;

    public int GetSendLimit() => ChannelLimits.UdpPayloadLimit;

    public int Receive(byte[] buf, int off, int len, int waitMillis) => Receive(buf.AsSpan(off, len), waitMillis);

    /// <summary>
    /// After the handshake DTLS only runs under the link's lock, so from then on a receive takes what has arrived and
    /// never waits, and application data is no longer reordered here (the delivery layer does that). Whatever the
    /// handshake left in the reorder buffer goes first, in order. Call it once the handshake thread has finished.
    /// </summary>
    public void StopBlocking()
    {
        if (_reorder is null)
        {
            return;
        }

        while (_reorder.TryTake(long.MaxValue, out var datagram, out var arrivalUs))
        {
            _leftovers.Enqueue((datagram, arrivalUs));
        }

        _reorder = null;
    }

    /// <summary>Waits, outside any lock, until a datagram is ready to read. False on timeout or once closed.</summary>
    public bool WaitForDatagram(int waitMillis)
    {
        if (_leftovers.Count > 0)
        {
            return true;
        }

        if (IsClosed)
        {
            return false;
        }

        try
        {
            return _socket.Poll(waitMillis * 1000, SelectMode.SelectRead);
        }
        catch (Exception e) when ((e is SocketException or ObjectDisposedException) && IsClosed)
        {
            return false;
        }
    }

    public int Receive(Span<byte> buffer, int waitMillis)
    {
        if (_aborted)
        {
            throw new IOException("The channel link is closed.");
        }

        if (_reorder is not null)
        {
            return ReceiveInOrder(_reorder, buffer, waitMillis);
        }

        if (_leftovers.TryDequeue(out var leftover))
        {
            return Deliver(leftover.Datagram, leftover.ArrivalUs, buffer);
        }

        if (IsClosed)
        {
            return -1;
        }

        var length = PollOnce(buffer, 0, out var arrivalUs);
        if (length >= 0)
        {
            LastArrivalUs = arrivalUs;
        }

        return length;
    }

    /// <summary>
    /// During the handshake: reads the socket into the reorder buffer and hands DTLS the next datagram in record order,
    /// waiting within <paramref name="waitMillis"/> for one to arrive or for a held one's hold to end.
    /// </summary>
    private int ReceiveInOrder(HandshakeReorderBuffer reorder, Span<byte> buffer, int waitMillis)
    {
        // A waitMillis of 0 means wait forever, as BouncyCastle's DatagramReceiver defines it.
        var deadline = waitMillis > 0 ? Environment.TickCount64 + waitMillis : long.MaxValue;
        var scratch = new byte[ChannelLimits.UdpPayloadLimit];
        while (true)
        {
            if (_aborted || (IsClosed && waitMillis <= 0))
            {
                throw new IOException("The channel link is closed.");
            }

            var nowUs = _clock.NowMicroseconds;
            if (!IsClosed && reorder.TryTake(nowUs, out var datagram, out var arrivalUs))
            {
                return Deliver(datagram, arrivalUs, buffer);
            }

            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                return -1;
            }

            var dueUs = reorder.NextDueUs;
            var dueMs = dueUs == long.MaxValue ? long.MaxValue : (dueUs - nowUs + 999) / 1000;
            var slice = (int)Math.Clamp(Math.Min(remaining, dueMs), 1, PollSliceMs);
            if (IsClosed)
            {
                // DTLS closed us. Nothing more arrives, but the wait still runs out, because DTLS keeps calling until it
                // does and a closed transport returning at once would make it spin.
                Thread.Sleep(slice);
                continue;
            }

            var length = PollOnce(scratch, slice, out var arrived);
            if (length >= 0)
            {
                reorder.Add(scratch.AsSpan(0, length).ToArray(), arrived);
            }
        }
    }

    private int Deliver(byte[] datagram, long arrivalUs, Span<byte> buffer)
    {
        LastArrivalUs = arrivalUs;
        var count = Math.Min(buffer.Length, datagram.Length);
        datagram.AsSpan(0, count).CopyTo(buffer);
        return count;
    }

    /// <summary>
    /// One poll of up to <paramref name="pollMs"/>, then one read: the length and its arrival time, or -1 if nothing
    /// arrived or it was lost.
    /// </summary>
    private int PollOnce(Span<byte> buffer, int pollMs, out long arrivalUs)
    {
        arrivalUs = 0;
        try
        {
            if (!_socket.Poll(pollMs * 1000, SelectMode.SelectRead))
            {
                return -1;
            }

            var length = _socket.Receive(buffer);
            arrivalUs = _clock.NowMicroseconds;
            return length;
        }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused or SocketError.MessageSize)
        {
            // An ICMP port-unreachable for an earlier send (a reset on Windows, refused on Linux), or an oversized
            // datagram: either way, a lost datagram.
            return -1;
        }
        catch (Exception e) when ((e is SocketException or ObjectDisposedException) && IsClosed)
        {
            // Closed under the poll; the caller's next look decides.
            return -1;
        }
    }

    public void Send(byte[] buf, int off, int len) => Send(buf.AsSpan(off, len));

    public void Send(ReadOnlySpan<byte> buffer)
    {
        if (IsClosed)
        {
            return;
        }

        try
        {
            _socket.Send(buffer);
        }
        catch (SocketException)
        {
            // UDP: a failed send is a lost datagram.
        }
        catch (ObjectDisposedException)
        {
            // Closed meanwhile.
        }
    }

    /// <summary>DTLS ending the session, after its close_notify or a failure. Receiving then waits out its timeout and returns −1.</summary>
    public void Close() => Shut();

    /// <summary>The link stopping the transport: a pending or later receive throws, so a handshake or receive loop ends at once.</summary>
    public void Abort()
    {
        _aborted = true;
        Shut();
    }

    private void Shut()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            _socket.Dispose();
        }
    }
}
