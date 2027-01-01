using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Org.BouncyCastle.Tls;
using PrecisionArena.ClientCore;
using PrecisionArena.RankedBot;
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
    private readonly List<ChannelListener> _extraListeners = [];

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

        foreach (var extra in _extraListeners)
        {
            extra.Dispose();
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
        await Assert.ThrowsAsync<IOException>(() => connecting.WaitAsync(Patience));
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

    private ChannelListener StartListener(ChannelListenerOptions options, RecordingChannelSink sink)
    {
        var listener = new ChannelListener(options, ChannelCredentials.FromCertificate(_certificate), sink, NullLogger.Instance);
        _extraListeners.Add(listener);
        listener.Start();
        return listener;
    }

    [Fact]
    public async Task Oversized_datagrams_get_no_reply_and_no_state()
    {
        // A real ClientHello padded past the DTLS payload limit: the verifier would answer it if the length check let it by.
        var hello = await CaptureClientHelloAsync();
        var oversized = new byte[2000];
        hello.CopyTo(oversized, 0);
        using var raw = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        raw.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        raw.SendTo(oversized, new IPEndPoint(IPAddress.Loopback, _listener.Port));

        Assert.False(raw.Poll(TimeSpan.FromMilliseconds(300), SelectMode.SelectRead), "The oversized datagram got a reply.");
        Assert.Equal(0, _listener.SessionCount);
        Assert.Empty(_sink.Established);
    }

    [Fact]
    public async Task Hello_spam_from_many_ports_of_one_address_is_bounded()
    {
        const int Senders = 50;
        const int Limit = 10;
        var hello = await CaptureClientHelloAsync();
        var sockets = new List<Socket>();
        try
        {
            for (var i = 0; i < Senders; i++)
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                sockets.Add(socket);
            }

            // Sockets are bound first so the hellos go out back to back, well inside 200 ms. The limiter's window opens at
            // an address's first datagram, and this listener has seen none from 127.0.0.1 before, so all 50 land in one
            // window and exactly 10 are answered. Were a boundary to fall between them (a window opened earlier), up to
            // 2 x 10 would pass; the bound below would then be wrong, so this test must not send anything earlier.
            var target = new IPEndPoint(IPAddress.Loopback, _listener.Port);
            var burst = Stopwatch.StartNew();
            foreach (var socket in sockets)
            {
                socket.SendTo(hello, target);
            }

            Assert.True(burst.Elapsed < TimeSpan.FromMilliseconds(200), $"Sending took {burst.Elapsed}.");

            // Replies are read until 500 ms pass with none, bounded by the patience.
            var replies = 0;
            var buffer = new byte[2048];
            var overall = Stopwatch.StartNew();
            var quiet = Stopwatch.StartNew();
            while (quiet.Elapsed < TimeSpan.FromMilliseconds(500) && overall.Elapsed < Patience)
            {
                foreach (var socket in sockets)
                {
                    if (socket.Available > 0)
                    {
                        var length = socket.Receive(buffer);
                        Assert.True(length > 13 && buffer[13] == HandshakeType.hello_verify_request, "A reply was not a HelloVerifyRequest.");
                        replies++;
                        quiet.Restart();
                    }
                }

                Thread.Sleep(5);
            }

            Assert.InRange(replies, 1, Limit);
            Assert.Equal(0, _listener.SessionCount);
        }
        finally
        {
            foreach (var socket in sockets)
            {
                socket.Dispose();
            }
        }
    }

    [Fact]
    public async Task The_session_total_is_capped()
    {
        var sink = new RecordingChannelSink();
        var listener = StartListener(
            new ChannelListenerOptions(IPAddress.Loopback, 0, MaxSessions: 3, MaxSessionsPerAddress: 10, MaxUnverifiedPerAddressPerSecond: 100),
            sink);
        for (var i = 0; i < 3; i++)
        {
            using var cancellation = new CancellationTokenSource(Patience);
            _links.Add(await ChannelLink.ConnectAsync("127.0.0.1", listener.Port, Pin, _clock, cancellation.Token));
        }

        await sink.WaitForAsync(() => sink.Established.Count == 3, Patience);

        using var fourth = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ChannelLink.ConnectAsync("127.0.0.1", listener.Port, Pin, _clock, fourth.Token));

        Assert.Equal(3, listener.SessionCount);
        Assert.Equal(3, sink.Established.Count);
    }

    /// <summary>A game socket on a port the test picks (0 for any), connected to the listener.</summary>
    private Socket GameSocket(int localPort)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, localPort));
        socket.Connect(new IPEndPoint(IPAddress.Loopback, _listener.Port));
        return socket;
    }

    private Task<DtlsTransport> HandshakeFrom(Socket socket) =>
        Task.Run(() => ChannelDtlsClient.Connect(new SocketDatagramTransport(socket), Pin));

    private static byte[] ReceiveRecord(DtlsTransport transport)
    {
        var buffer = new byte[2048];
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < Patience)
        {
            var length = transport.Receive(buffer, 0, buffer.Length, 100);
            if (length >= 0)
            {
                return buffer.AsSpan(0, length).ToArray();
            }
        }

        throw new TimeoutException("No record arrived.");
    }

    /// <summary>One datagram each way on <paramref name="session"/>, whose game end is <paramref name="game"/>.</summary>
    private async Task AssertCarriesDataAsync(ChannelSession session, DtlsTransport game)
    {
        var before = _sink.Datagrams.Count;
        var up = RandomBytes(50);
        game.Send(up, 0, up.Length);
        await _sink.WaitForAsync(() => _sink.Datagrams.Count == before + 1, Patience);
        var (from, datagram, _) = _sink.Datagrams[before];
        Assert.Same(session, from);
        Assert.Equal(up, datagram);

        var down = RandomBytes(50);
        session.Send(down);
        Assert.Equal(down, ReceiveRecord(game));
    }

    [Fact]
    public async Task A_new_handshake_from_an_endpoint_with_an_open_session_replaces_it()
    {
        // The first game handshakes, then vanishes without a DTLS close, so its session stays open.
        int port;
        using (var first = GameSocket(0))
        {
            port = ((IPEndPoint)first.LocalEndPoint!).Port;
            await HandshakeFrom(first).WaitAsync(Patience);
            await _sink.WaitForAsync(() => _sink.Established.Count == 1, Patience);
        }

        var stale = _sink.Established[0];

        // A new game on the same address and port, as after a port reuse or a NAT keeping its mapping.
        using var second = GameSocket(port);
        var game = await HandshakeFrom(second).WaitAsync(TimeSpan.FromSeconds(2));

        await _sink.WaitForAsync(() => _sink.Established.Count == 2 && _sink.Closed.Count == 1, Patience);
        var (closed, reason) = Assert.Single(_sink.Closed);
        Assert.Same(stale, closed);
        Assert.Equal(ChannelCloseReasons.Replaced, reason);
        var fresh = _sink.Established[1];
        Assert.Equal(stale.Remote, fresh.Remote);
        Assert.Equal(1, _listener.SessionCount);
        await AssertCarriesDataAsync(fresh, game);
    }

    [Fact]
    public async Task A_hello_without_a_cookie_at_an_established_endpoint_leaves_its_session_open()
    {
        using var socket = GameSocket(0);
        var game = await HandshakeFrom(socket).WaitAsync(Patience);
        await _sink.WaitForAsync(() => _sink.Established.Count == 1, Patience);
        var session = _sink.Established[0];

        // A ClientHello from the session's own endpoint, sent raw past DTLS, as a spoofer would send it.
        socket.Send(await CaptureClientHelloAsync());

        // It is answered like any unverified hello: one HelloVerifyRequest, read here before DTLS sees it.
        var reply = new byte[2048];
        Assert.True(socket.Poll(TimeSpan.FromSeconds(1), SelectMode.SelectRead), "The hello got no reply.");
        var length = socket.Receive(reply);
        Assert.True(length > 13, $"The {length}-byte reply has no handshake header.");
        Assert.Equal(ContentType.handshake, reply[0]);
        Assert.Equal(HandshakeType.hello_verify_request, reply[13]);

        await Task.Delay(200);
        Assert.Empty(_sink.Closed);
        Assert.Single(_sink.Established);
        Assert.Equal(1, _listener.SessionCount);
        await AssertCarriesDataAsync(session, game);
    }

    /// <summary>The first record's content type and epoch, and its message type if it is an epoch-0 handshake record.</summary>
    private static (int Type, int Epoch, int Message) FirstRecord(byte[] datagram)
    {
        if (datagram.Length < 14)
        {
            return (-1, -1, -1);
        }

        var epoch = (datagram[3] << 8) | datagram[4];
        return (datagram[0], epoch, datagram[0] == ContentType.handshake && epoch == 0 ? datagram[13] : -1);
    }

    private static byte[] MarkedRecord(byte[] marker, int index)
    {
        var record = new byte[marker.Length + sizeof(int)];
        marker.CopyTo(record, 0);
        BitConverter.TryWriteBytes(record.AsSpan(marker.Length), index);
        return record;
    }

    private async Task<ChannelLink> ConnectWhileSendingAsync(Task<ChannelLink> connecting, Func<CancellationToken, Task> startSender)
    {
        using var stop = new CancellationTokenSource(Patience);
        var sender = startSender(stop.Token);
        try
        {
            var link = await connecting.WaitAsync(Patience);
            _links.Add(link);
            return link;
        }
        finally
        {
            stop.Cancel();
            await sender.WaitAsync(Patience);
        }
    }

    [Fact]
    public async Task A_failed_connect_stops_and_joins_the_retransmission_sender()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new IOException("connect failed");
        CancellationToken senderToken = default;
        var attempt = ConnectWhileSendingAsync(Task.FromException<ChannelLink>(failure), stop =>
        {
            senderToken = stop;
            return release.Task;
        });

        try
        {
            Assert.True(senderToken.IsCancellationRequested);
            Assert.False(attempt.IsCompleted);
        }
        finally
        {
            release.SetResult();
        }

        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => attempt));
    }

    [Fact]
    public async Task Records_sent_while_the_server_resends_its_final_flight_go_out_encrypted_and_arrive()
    {
        const int DroppedFinalFlights = 3;
        // Paced under the flood limit: game records count toward it, and Sleep(5) is 5 ms once the timer resolution is raised.
        const int Count = 100;
        const int PaceMs = 5;
        var marker = "¥ plaintext marker ¥"u8.ToArray();

        // The server's first final flights are dropped, so the game retransmits its own and the established server
        // resends from its receive thread. Until the game has finished, the server's application records are dropped
        // too, since the game can't read them yet. A server datagram carrying the marker in the clear is a leak.
        var finalFlights = 0;
        var leaks = 0;
        var passApplicationData = false;
        var lastFromServerMs = Environment.TickCount64;
        IEnumerable<byte[]> FromServer(byte[] datagram)
        {
            Volatile.Write(ref lastFromServerMs, Environment.TickCount64);
            if (datagram.AsSpan().IndexOf(marker) >= 0)
            {
                Interlocked.Increment(ref leaks);
                return [];
            }

            if (datagram[0] == ContentType.change_cipher_spec && Interlocked.Increment(ref finalFlights) <= DroppedFinalFlights)
            {
                return [];
            }

            return datagram[0] == ContentType.application_data && !Volatile.Read(ref passApplicationData) ? [] : [datagram];
        }

        using var relay = new UdpRelay(_listener.Port, datagram => [datagram], FromServer);
        using var cancellation = new CancellationTokenSource(Patience);
        var connecting = ChannelLink.ConnectAsync("127.0.0.1", relay.Port, Pin, _clock, cancellation.Token);

        // The server is established once it has sent its final flight. While the game keeps retransmitting because
        // that flight is dropped, the server's receive thread resends it, and another thread sends records throughout.
        await _sink.WaitForAsync(() => _sink.Established.Count == 1, Patience);
        var session = _sink.Established[0];
        var link = await ConnectWhileSendingAsync(connecting, stop => Task.Run(() =>
        {
            for (var i = 0; !stop.IsCancellationRequested; i++)
            {
                session.Send(MarkedRecord(marker, -1 - i));
            }
        }));

        Assert.True(Volatile.Read(ref finalFlights) > DroppedFinalFlights, $"The server sent its final flight {finalFlights} times.");
        Assert.Equal(0, Volatile.Read(ref leaks));

        // Under load the relay can still be working through what the server sent in that burst. Let it drain first, so
        // none of those records is forwarded once application data passes.
        await _sink.WaitForAsync(() => Environment.TickCount64 - Volatile.Read(ref lastFromServerMs) > 200, Patience);
        Volatile.Write(ref passApplicationData, true);
        var received = new Received();
        received.Start(link);
        var down = Task.Run(() =>
        {
            for (var i = 0; i < Count; i++)
            {
                session.Send(MarkedRecord(marker, i));
                Thread.Sleep(PaceMs);
            }
        });
        var up = Task.Run(() =>
        {
            for (var i = 0; i < Count; i++)
            {
                link.Send(MarkedRecord(marker, i));
                Thread.Sleep(PaceMs);
            }
        });
        await Task.WhenAll(down, up).WaitAsync(Patience);

        await _sink.WaitForAsync(() => _sink.Datagrams.Count >= Count, Patience);
        await _sink.WaitForAsync(() => received.Datagrams.Count >= Count, Patience);
        int Index(byte[] record) => BitConverter.ToInt32(record, marker.Length);
        Assert.Equal(Enumerable.Range(0, Count), _sink.Datagrams.Select(d => Index(d.Datagram)).Order());
        Assert.Equal(Enumerable.Range(0, Count), received.Datagrams.Select(d => Index(d.Datagram)).Order());
        Assert.Equal(0, Volatile.Read(ref leaks));
        Assert.Empty(_sink.Closed);
        Assert.Empty(received.Closed);
    }

    [Fact]
    public async Task A_handshake_whose_final_flights_arrive_reversed_finishes_without_a_resend()
    {
        // A first handshake warms the code up, so the measured one isn't paying for the JIT.
        (await ConnectAsync()).Dispose();
        await _sink.WaitForAsync(() => _sink.Established.Count == 1, Patience);

        // The game's ClientKeyExchange, ChangeCipherSpec and Finished arrive as Finished, ChangeCipherSpec and
        // ClientKeyExchange; the server's ChangeCipherSpec and Finished as Finished and ChangeCipherSpec. Only the first
        // copy of each flight is reversed, and every flight is counted, so a resend shows.
        var gameHellos = 0;
        var gameKeyExchanges = 0;
        var serverHellos = 0;
        var serverChangeCipherSpecs = 0;
        var gameReversed = false;
        var serverReversed = false;
        var gameFlight = new List<byte[]>();
        byte[]? serverChangeCipherSpec = null;

        IEnumerable<byte[]> FromGame(byte[] datagram)
        {
            var (type, epoch, message) = FirstRecord(datagram);
            if (message == HandshakeType.client_hello)
            {
                Interlocked.Increment(ref gameHellos);
            }

            if (message == HandshakeType.client_key_exchange)
            {
                Interlocked.Increment(ref gameKeyExchanges);
            }

            var finalFlight = message == HandshakeType.client_key_exchange
                || type == ContentType.change_cipher_spec
                || (type == ContentType.handshake && epoch == 1);
            if (!finalFlight || Volatile.Read(ref gameReversed))
            {
                return [datagram];
            }

            gameFlight.Add(datagram);
            if (gameFlight.Count < 3)
            {
                return [];
            }

            Volatile.Write(ref gameReversed, true);
            return [gameFlight[2], gameFlight[1], gameFlight[0]];
        }

        IEnumerable<byte[]> FromServer(byte[] datagram)
        {
            var (type, epoch, message) = FirstRecord(datagram);
            if (message == HandshakeType.server_hello)
            {
                Interlocked.Increment(ref serverHellos);
            }

            if (type == ContentType.change_cipher_spec)
            {
                Interlocked.Increment(ref serverChangeCipherSpecs);
            }

            if (Volatile.Read(ref serverReversed))
            {
                return [datagram];
            }

            if (type == ContentType.change_cipher_spec)
            {
                serverChangeCipherSpec = datagram;
                return [];
            }

            if (serverChangeCipherSpec is not null && type == ContentType.handshake && epoch == 1)
            {
                Volatile.Write(ref serverReversed, true);
                return [datagram, serverChangeCipherSpec];
            }

            return [datagram];
        }

        using var relay = new UdpRelay(_listener.Port, FromGame, FromServer);
        using var cancellation = new CancellationTokenSource(Patience);
        var clock = Stopwatch.StartNew();
        var link = await ChannelLink.ConnectAsync("127.0.0.1", relay.Port, Pin, _clock, cancellation.Token);
        var took = clock.Elapsed;
        _links.Add(link);

        // Long enough for a resend at the 250 ms timer to show.
        await Task.Delay(400);
        Assert.True(Volatile.Read(ref gameReversed), "The game's final flight wasn't reversed.");
        Assert.True(Volatile.Read(ref serverReversed), "The server's final flight wasn't reversed.");
        Assert.Equal(2, Volatile.Read(ref gameHellos));
        Assert.Equal(1, Volatile.Read(ref gameKeyExchanges));
        Assert.Equal(1, Volatile.Read(ref serverHellos));
        Assert.Equal(1, Volatile.Read(ref serverChangeCipherSpecs));
        Assert.True(took < TimeSpan.FromMilliseconds(250), $"The handshake took {took.TotalMilliseconds:F0} ms.");

        await _sink.WaitForAsync(() => _sink.Established.Count == 2, Patience);
        var session = _sink.Established[1];
        var received = new Received();
        received.Start(link);
        var up = RandomBytes(50);
        link.Send(up);
        await _sink.WaitForAsync(() => _sink.Datagrams.Any(d => d.Session == session), Patience);
        Assert.Equal(up, _sink.Datagrams.Single(d => d.Session == session).Datagram);
        var down = RandomBytes(50);
        session.Send(down);
        await _sink.WaitForAsync(() => !received.Datagrams.IsEmpty, Patience);
        Assert.Equal(down, Assert.Single(received.Datagrams).Datagram);
    }
}
