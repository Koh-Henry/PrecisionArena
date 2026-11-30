using System;
using System.Net.Sockets;
using Org.BouncyCastle.Tls;
using PrecisionArena.Protocol;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>
/// A BouncyCastle <see cref="DatagramTransport"/> over a connected UDP socket the test owns, so a test can choose the
/// game's local port and send raw bytes from the same endpoint. Closing it closes the socket.
/// </summary>
public sealed class SocketDatagramTransport : DatagramTransport
{
    private readonly Socket _socket;

    public SocketDatagramTransport(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        _socket = socket;
    }

    public int GetReceiveLimit() => ChannelLimits.UdpPayloadLimit;

    public int GetSendLimit() => ChannelLimits.UdpPayloadLimit;

    public int Receive(byte[] buf, int off, int len, int waitMillis) => Receive(buf.AsSpan(off, len), waitMillis);

    public int Receive(Span<byte> buffer, int waitMillis)
    {
        try
        {
            // 0 means wait forever, as it does for a BouncyCastle DatagramReceiver.
            return _socket.Poll(waitMillis <= 0 ? -1 : waitMillis * 1000, SelectMode.SelectRead) ? _socket.Receive(buffer) : -1;
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset)
        {
            return -1;
        }
    }

    public void Send(byte[] buf, int off, int len) => Send(buf.AsSpan(off, len));

    public void Send(ReadOnlySpan<byte> buffer) => _socket.Send(buffer);

    public void Close() => _socket.Dispose();
}
