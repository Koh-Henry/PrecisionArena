using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>
/// A UDP relay between one game and a server's round channel, on 127.0.0.1. Each datagram goes through the direction's
/// shaper, which returns what to forward now: nothing to drop or hold it, several to release held ones. Each direction
/// runs on its own thread, so a shaper's state needs no lock. The server sees the relay's server side as the game's
/// endpoint, so <see cref="SendToServer"/> sends from the game's endpoint, as an on-path or spoofing sender would.
/// </summary>
public sealed class UdpRelay : IDisposable
{
    // SIO_UDP_CONNRESET: stops Windows failing the next receive when an ICMP port-unreachable comes back for a send.
    private const int SioUdpConnReset = unchecked((int)0x9800000C);

    private readonly Socket _gameSide = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly Socket _serverSide = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly Func<byte[], IEnumerable<byte[]>> _fromGame;
    private readonly Func<byte[], IEnumerable<byte[]>> _fromServer;
    private readonly Thread _up;
    private readonly Thread _down;
    private volatile EndPoint? _game;
    private volatile bool _stopping;

    /// <summary>A relay that forwards everything both ways.</summary>
    public UdpRelay(int serverPort)
        : this(serverPort, datagram => [datagram], datagram => [datagram])
    {
    }

    public UdpRelay(int serverPort, Func<byte[], IEnumerable<byte[]>> fromGame, Func<byte[], IEnumerable<byte[]>> fromServer)
    {
        ArgumentNullException.ThrowIfNull(fromGame);
        ArgumentNullException.ThrowIfNull(fromServer);
        _fromGame = fromGame;
        _fromServer = fromServer;
        foreach (var socket in new[] { _gameSide, _serverSide })
        {
            if (OperatingSystem.IsWindows())
            {
                socket.IOControl(SioUdpConnReset, new byte[4], null);
            }

            socket.ReceiveBufferSize = 4 << 20;
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        }

        _serverSide.Connect(new IPEndPoint(IPAddress.Loopback, serverPort));
        _up = new Thread(() => Pump(_gameSide, Up)) { IsBackground = true, Name = "Relay up" };
        _down = new Thread(() => Pump(_serverSide, Down)) { IsBackground = true, Name = "Relay down" };
        _up.Start();
        _down.Start();
    }

    /// <summary>The port the game connects to.</summary>
    public int Port => ((IPEndPoint)_gameSide.LocalEndPoint!).Port;

    /// <summary>Sends <paramref name="datagram"/> to the server as is, from the endpoint the server knows as the game's.</summary>
    public void SendToServer(ReadOnlySpan<byte> datagram) => _serverSide.Send(datagram);

    public void Dispose()
    {
        _stopping = true;
        _up.Join();
        _down.Join();
        _gameSide.Dispose();
        _serverSide.Dispose();
    }

    private void Pump(Socket from, Action<byte[], EndPoint> forward)
    {
        var buffer = new byte[ushort.MaxValue];
        while (!_stopping)
        {
            try
            {
                if (!from.Poll(100_000, SelectMode.SelectRead))
                {
                    continue;
                }

                EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
                var length = from.ReceiveFrom(buffer, ref sender);
                forward(buffer.AsSpan(0, length).ToArray(), sender);
            }
            catch (SocketException)
            {
                // A reset for a link that has gone, or a send that failed: the relay is as lossy as UDP.
            }
        }
    }

    private void Up(byte[] datagram, EndPoint sender)
    {
        _game = sender;
        foreach (var forwarded in _fromGame(datagram))
        {
            _serverSide.Send(forwarded);
        }
    }

    private void Down(byte[] datagram, EndPoint sender)
    {
        if (_game is not { } game)
        {
            return;
        }

        foreach (var forwarded in _fromServer(datagram))
        {
            _gameSide.SendTo(forwarded, game);
        }
    }
}
