using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using PrecisionArena.ClientCore;
using PrecisionArena.ClientCore.Channel;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public sealed class ChannelListenerTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private const long ArrivalToleranceUs = 50_000;

    private readonly X509Certificate2 _certificate = TestCertificates.CreateServer();
    private readonly RecordingChannelSink _sink = new();
    private readonly StopwatchClock _clock = new();
    private readonly List<ChannelLink> _links = [];
    private readonly ChannelListener _listener;

    public ChannelListenerTests()
    {
        _listener = new ChannelListener(
            new ChannelListenerOptions(IPAddress.Loopback, 0),
            ChannelCredentials.FromCertificate(_certificate),
            _sink,
            NullLogger.Instance);
        _listener.Start();
    }

    public void Dispose()
    {
        foreach (var link in _links)
        {
            link.Dispose();
        }

        _listener.Dispose();
        _certificate.Dispose();
    }

    private string Pin => CertificatePin.Compute(_certificate);

    private async Task<ChannelLink> ConnectAsync()
    {
        using var cancellation = new CancellationTokenSource(Patience);
        var link = await ChannelLink.ConnectAsync("127.0.0.1", _listener.Port, Pin, _clock, cancellation.Token);
        _links.Add(link);
        return link;
    }

    /// <summary>A started link and what it has received.</summary>
    private sealed class Received
    {
        public ConcurrentQueue<(byte[] Datagram, long ArrivalUs)> Datagrams { get; } = new();

        public ConcurrentQueue<string> Closed { get; } = new();

        public void Start(ChannelLink link) => link.Start((datagram, arrivalUs) => Datagrams.Enqueue((datagram, arrivalUs)), Closed.Enqueue);
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    private static void AssertRecent(long arrivalUs, long nowUs) =>
        Assert.True(Math.Abs(nowUs - arrivalUs) <= ArrivalToleranceUs, $"Arrived at {arrivalUs} µs, checked at {nowUs} µs.");

    [Fact]
    public async Task A_link_reaches_an_established_session_and_datagrams_flow_both_ways()
    {
        var link = await ConnectAsync();
        var received = new Received();
        received.Start(link);

        await _sink.WaitForAsync(() => _sink.Established.Count == 1, Patience);
        var session = Assert.Single(_sink.Established);
        Assert.Equal(link.LocalEndPoint.Port, session.Remote.Port);

        var up = RandomBytes(50);
        link.Send(up);
        await _sink.WaitForAsync(() => _sink.Datagrams.Count == 1, Patience);
        var serverNowUs = ServerClock.NowUs;
        var (from, datagram, serverArrivalUs) = Assert.Single(_sink.Datagrams);
        Assert.Same(session, from);
        Assert.Equal(up, datagram);
        AssertRecent(serverArrivalUs, serverNowUs);

        var down = RandomBytes(50);
        session.Send(down);
        await _sink.WaitForAsync(() => !received.Datagrams.IsEmpty, Patience);
        var gameNowUs = _clock.NowMicroseconds;
        var (back, gameArrivalUs) = Assert.Single(received.Datagrams);
        Assert.Equal(down, back);
        AssertRecent(gameArrivalUs, gameNowUs);
    }

    /// <summary>The first datagram <see cref="ChannelDtlsClient.Connect"/> sends: a ClientHello without a cookie.</summary>
    private async Task<byte[]> CaptureClientHelloAsync()
    {
        var (client, server) = DatagramPipe.Create();
        var connecting = Task.Run(() => ChannelDtlsClient.Connect(client, Pin));

        var buffer = new byte[2048];
        var length = server.Receive(buffer, 0, buffer.Length, (int)Patience.TotalMilliseconds);
        Assert.True(length > 0, "The client sent no ClientHello.");

        // Closing its end fails the abandoned handshake, so its task ends with the test.
        client.Close();
        await Assert.ThrowsAnyAsync<Exception>(() => connecting.WaitAsync(Patience));
        return buffer.AsSpan(0, length).ToArray();
    }

    [Fact]
    public async Task A_hello_without_a_cookie_gets_one_small_reply_and_no_session()
    {
        var hello = await CaptureClientHelloAsync();
        using var raw = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        raw.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        raw.SendTo(hello, new IPEndPoint(IPAddress.Loopback, _listener.Port));

        var replies = new List<int>();
        var buffer = new byte[2048];
        var window = Stopwatch.StartNew();
        var second = TimeSpan.FromSeconds(1);
        for (var left = second; left > TimeSpan.Zero; left = second - window.Elapsed)
        {
            if (raw.Poll(left, SelectMode.SelectRead))
            {
                replies.Add(raw.Receive(buffer));
            }
        }

        var reply = Assert.Single(replies);
        Assert.True(reply < hello.Length, $"The {reply}-byte reply is not shorter than the {hello.Length}-byte ClientHello.");
        Assert.Equal(0, _listener.SessionCount);
        Assert.Empty(_sink.Established);
    }

    [Fact]
    public async Task A_fifth_link_from_one_address_is_ignored()
    {
        for (var i = 0; i < 4; i++)
        {
            await ConnectAsync();
        }

        await _sink.WaitForAsync(() => _sink.Established.Count == 4, Patience);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ChannelLink.ConnectAsync("127.0.0.1", _listener.Port, Pin, _clock, cancellation.Token));

        Assert.Equal(4, _listener.SessionCount);
        Assert.Equal(4, _sink.Established.Count);
    }

    [Fact]
    public async Task A_peer_over_the_datagram_rate_is_closed_as_flooded()
    {
        var link = await ConnectAsync();
        new Received().Start(link);
        await _sink.WaitForAsync(() => _sink.Established.Count == 1, Patience);

        var burst = Stopwatch.StartNew();
        for (var i = 0; i < 400; i++)
        {
            link.Send(BitConverter.GetBytes(i));
        }

        Assert.True(burst.Elapsed < TimeSpan.FromSeconds(1), $"Sending took {burst.Elapsed}.");
        await _sink.WaitForAsync(() => _sink.Closed.Count == 1, Patience);
        var (session, reason) = Assert.Single(_sink.Closed);
        Assert.Same(_sink.Established[0], session);
        Assert.Equal(ChannelCloseReasons.Flooded, reason);
        Assert.Equal(0, _listener.SessionCount);
    }

    [Fact]
    public async Task A_game_that_vanishes_does_not_stop_the_listener_for_others()
    {
        var a = await ConnectAsync();
        await _sink.WaitForAsync(() => _sink.Established.Count == 1, Patience);
        var sessionA = _sink.Established[0];
        var b = await ConnectAsync();
        var receivedB = new Received();
        receivedB.Start(b);
        await _sink.WaitForAsync(() => _sink.Established.Count == 2, Patience);
        var sessionB = _sink.Established.Single(s => s.Remote.Port == b.LocalEndPoint.Port);

        // Disposing sends no DTLS close, so A's session stays open and each send meets a closed port.
        a.Dispose();
        Assert.Empty(_sink.Closed);
        for (var i = 0; i < 20; i++)
        {
            sessionA.Send(BitConverter.GetBytes(i));
        }

        for (var i = 0; i < 10; i++)
        {
            b.Send(BitConverter.GetBytes(i));
            sessionB.Send(BitConverter.GetBytes(i));
        }

        await _sink.WaitForAsync(() => _sink.Datagrams.Count(d => d.Session == sessionB) == 10, Patience);
        await _sink.WaitForAsync(() => receivedB.Datagrams.Count == 10, Patience);
        Assert.Equal(
            Enumerable.Range(0, 10),
            _sink.Datagrams.Where(d => d.Session == sessionB).Select(d => BitConverter.ToInt32(d.Datagram)).Order());
        Assert.Equal(Enumerable.Range(0, 10), receivedB.Datagrams.Select(d => BitConverter.ToInt32(d.Datagram)).Order());
        Assert.Empty(receivedB.Closed);
    }

    [Fact]
    public async Task Datagrams_after_a_session_closed_get_no_state()
    {
        var link = await ConnectAsync();
        await _sink.WaitForAsync(() => _sink.Established.Count == 1, Patience);
        var session = _sink.Established[0];

        session.Close(ChannelCloseReasons.Closed);
        Assert.Equal(0, _listener.SessionCount);

        // The link isn't started yet, so it hasn't read the server's DTLS close and still sends real records.
        for (var i = 0; i < 20; i++)
        {
            link.Send(BitConverter.GetBytes(i));
        }

        await _sink.WaitForAsync(() => _sink.Closed.Count == 1, Patience);
        var received = new Received();
        received.Start(link);
        await _sink.WaitForAsync(() => !received.Closed.IsEmpty, Patience);
        await Task.Delay(300);

        Assert.Equal(0, _listener.SessionCount);
        Assert.Single(_sink.Established);
        Assert.Empty(_sink.Datagrams);
        Assert.Equal(ChannelCloseReasons.Closed, Assert.Single(_sink.Closed).Reason);
        Assert.Empty(received.Datagrams);
        Assert.Single(received.Closed);
    }

    [Fact]
    public async Task A_wrong_pin_fails_the_link_with_a_pin_mismatch()
    {
        using var other = TestCertificates.CreateServer();
        using var cancellation = new CancellationTokenSource(Patience);

        await Assert.ThrowsAsync<ChannelPinMismatchException>(
            () => ChannelLink.ConnectAsync("127.0.0.1", _listener.Port, CertificatePin.Compute(other), _clock, cancellation.Token));

        await _sink.WaitForAsync(() => _listener.SessionCount == 0, Patience);
        Assert.Empty(_sink.Established);
    }
}
