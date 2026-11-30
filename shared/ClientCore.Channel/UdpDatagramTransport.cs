using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Org.BouncyCastle.Tls;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore.Channel;

/// <summary>
/// A connected UDP socket as a BouncyCastle <see cref="DatagramTransport"/>, stamping each datagram's arrival from the
/// session clock. DTLS calls <see cref="Close"/> when it ends the session; the link calls <see cref="Abort"/> to stop it.
/// </summary>
internal sealed class UdpDatagramTransport : DatagramTransport
{
    // Waits are polled in slices, so an abort from another thread is seen promptly even if the socket's poll isn't woken.
    private const int PollSliceMs = 100;

    // SIO_UDP_CONNRESET: stops Windows failing the next receive when an ICMP port-unreachable comes back for a send.
    private const int SioUdpConnReset = unchecked((int)0x9800000C);

    private readonly Socket _socket;
    private readonly ISessionClock _clock;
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

    public int Receive(Span<byte> buffer, int waitMillis)
    {
        // A waitMillis of 0 means wait forever, as BouncyCastle's DatagramReceiver defines it.
        var deadline = waitMillis > 0 ? Environment.TickCount64 + waitMillis : long.MaxValue;
        while (true)
        {
            if (_aborted || (IsClosed && waitMillis <= 0))
            {
                throw new IOException("The channel link is closed.");
            }

            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                return -1;
            }

            var slice = (int)Math.Min(remaining, PollSliceMs);
            if (IsClosed)
            {
                // DTLS closed us on the server's close_notify. Nothing more arrives, but the wait still runs out,
                // because DTLS keeps calling until it does and a closed transport returning at once would make it spin.
                Thread.Sleep(slice);
                continue;
            }

            try
            {
                if (!_socket.Poll(slice * 1000, SelectMode.SelectRead))
                {
                    continue;
                }

                var length = _socket.Receive(buffer);
                LastArrivalUs = _clock.NowMicroseconds;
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
                // Closed under the poll; the next pass decides.
            }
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
