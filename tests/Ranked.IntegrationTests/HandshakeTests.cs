using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

// Inside the namespace: PrecisionArena.RankedBot (the namespace) would otherwise hide the class from a file-level using.
using PrecisionArena.RankedBot;

public class HandshakeTests
{
    private const ulong Player = 76561198000000001;
    private const ulong OtherPlayer = 76561198000000002;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_valid_ticket_gets_a_welcome()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        var welcome = await client.SignInAsync(76561198000000001);
        Assert.Equal(76561198000000001UL, welcome.SteamId);
        Assert.Equal(RankedBoard.CurrentId, welcome.BoardId);
        Assert.Equal((1, 2, 2, 18, 60, 250, 8), (welcome.Timing.Version, welcome.Timing.RenderMarginTicks, welcome.Timing.JitterTicks,
            welcome.Timing.CapTicks, welcome.Timing.MaxAgeTicks, welcome.Timing.PingIntervalMs, welcome.Timing.PingWindow));
        Assert.Null(welcome.Best);
    }

    [Fact]
    public async Task Lookup_runs_after_verification_before_welcome()
    {
        var store = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.CheckIn);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var rejected = await RawRankedClient.ConnectAsync(server.Port);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        try
        {
            await rejected.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(OtherPlayer)));
            await AssertClosedWithError(rejected, RankedErrorCodes.AuthFailed);
            Assert.Equal(0, store.CheckIns);

            await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));
            await store.Entered.WaitAsync(Timeout);
            Assert.Equal(2, server.Verifier.Calls);

            // The scheduler and other sign-ins keep running. Withdrawal can also take this player's lock.
            await using var other = await RawRankedClient.ConnectAsync(server.Port);
            other.AutoPong = false;
            await other.SignInAsync(OtherPlayer);
            var ping = await other.ReceiveAsync<PingMessage>(Timeout);
            await other.SendAsync(new PongMessage { PingId = ping.PingId });
            await Task.Run(() => server.Verifier.Withdraw(Player, "AuthTicketCanceled")).WaitAsync(Timeout);
        }
        finally
        {
            store.Release();
        }

        var response = await client.ReceiveAsync<RankedServerMessage>(Timeout);
        Assert.Null(response as WelcomeMessage);
        Assert.Equal(RankedErrorCodes.AuthFailed, Assert.IsType<ServerErrorMessage>(response).Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
        await WaitForEndedAsync(server, Player);
        Assert.Equal(1, server.Verifier.Ended.Count(id => id == Player));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Abandoning_check_in_cannot_record_a_first_sign_in(bool withdraw)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var database = new RankedDatabase(Path.Combine(directory.FullName, "admission.sqlite"));
            database.Initialize();
            // Pause the real file transaction after lookup, before it decides whether to commit.
            var store = new GatedRoundStore(new RankedStore(database), GatedOperation.Admission);
            await using var server = await TestServer.StartAsync(roundStore: store);
            await using var client = await RawRankedClient.ConnectAsync(server.Port);
            try
            {
                await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));
                await store.Entered.WaitAsync(Timeout);
                if (withdraw)
                {
                    await Task.Run(() => server.Verifier.Withdraw(Player, "AuthTicketCanceled")).WaitAsync(Timeout);
                }
                else
                {
                    await client.DisposeAsync();
                }
            }
            finally
            {
                store.Release();
            }

            if (withdraw)
            {
                await AssertClosedWithError(client, RankedErrorCodes.AuthFailed);
            }

            await WaitForEndedAsync(server, Player);
            Assert.Equal([Player], server.Verifier.Ended);
            using var db = database.Open(readOnly: true);
            using var check = db.CreateCommand();
            check.CommandText = "SELECT first_seen_ms FROM players";
            Assert.Null(check.ExecuteScalar());
            long before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await using var next = await RawRankedClient.ConnectAsync(server.Port);
            await next.SignInAsync(Player);
            Assert.InRange(Assert.IsType<long>(check.ExecuteScalar()), before, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Older_check_in_cannot_replace_the_newer_verified_session()
    {
        var store = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.CheckIn);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var older = await RawRankedClient.ConnectAsync(server.Port);
        await using var newer = await RawRankedClient.ConnectAsync(server.Port);
        try
        {
            await older.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));
            await store.Entered.WaitAsync(Timeout);
            await newer.SignInAsync(Player);
        }
        finally
        {
            store.Release();
        }

        await AssertClosedWithError(older, RankedErrorCodes.AuthFailed);
        await WaitForEndedAsync(server, Player);
        Assert.Equal([Player], server.Verifier.Ended);
        await newer.SendAsync(new StartRoundMessage());
        await newer.ReceiveAsync<RoundStartingMessage>(Timeout);
        server.Verifier.Withdraw(Player, "AuthTicketCanceled");
        Assert.Equal("steamInvalid", (await newer.ReceiveAsync<RoundEndedMessage>(Timeout)).AbortReason);
        await AssertClosedWithError(newer, RankedErrorCodes.AuthFailed);
    }

    [Fact]
    public async Task Closing_during_check_in_discards_the_late_acceptance()
    {
        var store = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.CheckIn, holdCall: 2);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var incumbent = await RawRankedClient.ConnectAsync(server.Port);
        await incumbent.SignInAsync(Player);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        try
        {
            await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));
            await store.Entered.WaitAsync(Timeout);
            await client.DisposeAsync();
        }
        finally
        {
            store.Release();
        }

        await WaitForEndedAsync(server, Player);
        Assert.Equal([Player], server.Verifier.Ended);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ReceiveAsync<RankedServerMessage>(Timeout));
        await incumbent.SendAsync(new StartRoundMessage());
        await incumbent.ReceiveAsync<RoundStartingMessage>(Timeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task External_block_or_check_failure_never_reaches_check_in(bool fail)
    {
        var store = new GatedRoundStore(new InMemoryRoundStore());
        using var logs = new CapturingLoggerProvider();
        await using var server = await TestServer.StartAsync(blockList: new BlockList(fail), roundStore: store, logs: logs);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));
        await AssertClosedWithError(client, fail ? RankedErrorCodes.InternalError : RankedErrorCodes.Blocked);
        await WaitForEndedAsync(server, Player);
        Assert.Equal([Player], server.Verifier.Ended);
        Assert.Equal(0, store.CheckIns);
        Assert.DoesNotContain(logs.Lines, line => line.Contains("private block list", StringComparison.Ordinal));
    }

    private sealed class BlockList(bool fail) : IBlockList
    {
        public bool IsBlocked(ulong steamId) => fail ? throw new IOException("private block list") : steamId == Player;
    }

    [Fact]
    public async Task A_rejected_ticket_closes_with_authFailed()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(OtherPlayer)));

        await AssertClosedWithError(client, RankedErrorCodes.AuthFailed);
        Assert.Equal(1, server.Verifier.Calls);
    }

    [Fact]
    public async Task An_unavailable_login_service_closes_with_authFailed()
    {
        await using var server = await TestServer.StartAsync(new FakeIdentityVerifier { ForcedVerdict = IdentityVerdict.Unavailable });
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));

        await AssertClosedWithError(client, RankedErrorCodes.AuthFailed);
    }

    [Fact]
    public async Task A_login_service_that_never_answers_closes_with_authFailed()
    {
        await using var server = await TestServer.StartAsync(new FakeIdentityVerifier { Hang = true }, o => o.VerifyTimeoutMs = 300);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        var watch = Stopwatch.StartNew();
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));

        await AssertClosedWithError(client, RankedErrorCodes.AuthFailed);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"closed after {watch.Elapsed}");
    }

    [Fact]
    public async Task A_client_with_the_wrong_pin_is_refused_with_pinMismatch_before_sign_in()
    {
        await using var server = await TestServer.StartAsync();
        var endpoint = server.Endpoint with { CertificatePin = "00" };
        using var transport = new WebSocketRankedTransport(new StopwatchClock());
        using var connection = new RankedConnection(transport, new StopwatchClock());

        var failure = await Assert.ThrowsAsync<RankedSignInException>(() => connection.SignInAsync(endpoint, new FakeSteamIdentity(Player), "b1", "none", default));

        Assert.Equal(RankedSignInException.PinMismatch, failure.Code);
        Assert.Equal(0, server.Verifier.Calls);
    }

    [Fact]
    public async Task Old_wire_cannot_award_memory_only_results()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)) with { ProtocolVersion = 2 });

        await AssertClosedWithError(client, "versionMismatch");
        Assert.Equal(0, server.Verifier.Calls);
        Assert.Empty(server.Store.Snapshot());
    }

    [Fact]
    public async Task A_protocol_version_mismatch_closes_with_versionMismatch()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)) with { ProtocolVersion = RankedProtocol.Version + 1 });

        await AssertClosedWithError(client, RankedErrorCodes.VersionMismatch);
        Assert.Equal(0, server.Verifier.Calls);
    }

    [Fact]
    public async Task No_hello_in_time_closes_with_protocolViolation()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.HelloTimeoutMs = 300);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);

        await AssertClosedWithError(client, RankedErrorCodes.ProtocolViolation);
    }

    [Fact]
    public async Task A_message_before_hello_closes_with_protocolViolation()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(new PongMessage { PingId = 0 });

        await AssertClosedWithError(client, RankedErrorCodes.ProtocolViolation);
        Assert.Equal(0, server.Verifier.Calls);
    }

    [Fact]
    public async Task A_message_during_sign_in_closes_with_protocolViolation()
    {
        await using var server = await TestServer.StartAsync(new FakeIdentityVerifier { Hang = true });
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));
        await client.SendAsync(new PongMessage { PingId = 0 });

        await AssertClosedWithError(client, RankedErrorCodes.ProtocolViolation);
    }

    [Fact]
    public async Task A_second_hello_closes_with_protocolViolation()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));

        await AssertClosedWithError(client, RankedErrorCodes.ProtocolViolation);
    }

    [Theory]
    [InlineData("brace")]
    [InlineData("binary")]
    [InlineData("oversize")]
    public async Task Bad_frames_close_with_protocolViolation(string frame)
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        string hello = Encoding.UTF8.GetString(RankedCodec.Encode(Hello(Player, FakeIdentityVerifier.TicketFor(Player))));
        switch (frame)
        {
            case "brace":
                await client.SendRawAsync("{");
                break;
            case "binary":
                // A hello that would sign in as text is refused as binary.
                await client.SendBinaryAsync(Encoding.UTF8.GetBytes(hello));
                break;
            case "oversize":
                // The same hello padded to one byte over the limit.
                await client.SendRawAsync(hello.PadRight(RankedProtocol.MaxFrameBytes + 1));
                break;
        }

        await AssertClosedWithError(client, RankedErrorCodes.ProtocolViolation);
        Assert.Equal(0, server.Verifier.Calls);
    }

    [Fact]
    public async Task A_hello_of_exactly_the_frame_limit_signs_in()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        string hello = Encoding.UTF8.GetString(RankedCodec.Encode(Hello(Player, FakeIdentityVerifier.TicketFor(Player))));
        await client.SendRawAsync(hello.PadRight(RankedProtocol.MaxFrameBytes));

        Assert.Equal(Player, (await client.ReceiveAsync<WelcomeMessage>(Timeout)).SteamId);
    }

    [Fact]
    public async Task Pings_arrive_four_times_a_second()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        client.AutoPong = false;
        await client.SignInAsync(Player);
        long welcomeUs = client.LastReceiptUs;

        var ids = new List<long>();
        while (true)
        {
            long remainingUs = welcomeUs + 1_100_000 - ServerClock.NowUs;
            if (remainingUs <= 0)
            {
                break;
            }

            PingMessage ping;
            try
            {
                ping = await client.ReceiveAsync<PingMessage>(TimeSpan.FromMicroseconds(remainingUs));
            }
            catch (TimeoutException)
            {
                break;
            }

            if (client.LastReceiptUs - welcomeUs > 1_100_000)
            {
                break;
            }

            ids.Add(ping.PingId);
            await client.SendAsync(new PongMessage { PingId = ping.PingId });
        }

        Assert.InRange(ids.Count, 4, 5);
        Assert.Equal(Enumerable.Range(0, ids.Count).Select(i => (long)i), ids);
    }

    [Fact]
    public async Task Pongs_feed_the_rtt_estimate_the_pings_report()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        client.AutoPong = false;
        await client.SignInAsync(Player);

        var first = await client.ReceiveAsync<PingMessage>(Timeout);

        // The pong is held until 120 ms after the ping arrived, on the server's own clock: Task.Delay alone can end
        // a fraction of a millisecond early. The ping was sent before it arrived, so the RTT is at least 120 ms.
        long holdUntilUs = client.LastReceiptUs + 120_000;
        await Task.Delay(120);
        while (ServerClock.NowUs < holdUntilUs)
        {
            await Task.Delay(1);
        }

        await client.SendAsync(new PongMessage { PingId = first.PingId });
        var second = await client.ReceiveAsync<PingMessage>(Timeout);

        Assert.Equal(0, first.RttMs);
        Assert.InRange(second.RttMs, 120, 1000);
    }

    [Fact]
    public async Task A_client_that_stops_answering_pings_is_closed()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.PongTimeoutMs = 700);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        client.AutoPong = false;
        await client.SignInAsync(Player);

        await client.WaitForCloseAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task A_client_that_answers_pings_stays_connected()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.PongTimeoutMs = 700);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        client.AutoPong = false;
        await client.SignInAsync(Player);

        var watch = Stopwatch.StartNew();
        int answered = 0;
        while (watch.Elapsed < TimeSpan.FromSeconds(1.5))
        {
            var ping = await client.ReceiveAsync<PingMessage>(Timeout);
            await client.SendAsync(new PongMessage { PingId = ping.PingId });
            answered++;
        }

        Assert.True(answered >= 5, $"{answered} pings answered");
    }

    [Fact]
    public async Task A_client_that_stops_answering_keep_alive_pings_is_closed()
    {
        // The pong timeout is out of reach, so only the WebSocket keep-alive can close it.
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.KeepAliveIntervalMs = 200;
            o.KeepAliveTimeoutMs = 500;
            o.PongTimeoutMs = 60_000;
        });
        using var socket = new ClientWebSocket();
        socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        await socket.ConnectAsync(new Uri($"wss://127.0.0.1:{server.Port}{RankedProtocol.Path}"), default);

        // A ClientWebSocket answers ping frames only while it reads, and this one never reads.
        await socket.SendAsync(RankedCodec.Encode(Hello(Player, FakeIdentityVerifier.TicketFor(Player))), WebSocketMessageType.Text, true, default);

        var watch = Stopwatch.StartNew();
        while (!server.Verifier.Ended.Contains(Player) && watch.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(10);
        }

        Assert.Equal([Player], server.Verifier.Ended);
    }

    [Fact]
    public async Task A_pong_for_a_ping_never_sent_closes_with_protocolViolation()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new PongMessage { PingId = 99 });

        await AssertClosedWithError(client, RankedErrorCodes.ProtocolViolation);
    }

    [Fact]
    public async Task Pings_left_unanswered_for_ten_seconds_are_forgotten()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        client.AutoPong = false;
        await client.SignInAsync(Player);
        long welcomeUs = client.LastReceiptUs;

        // Answers every other ping, so the connection stays alive while ping 0 goes unanswered.
        long firstUnanswered = -1;
        while (client.LastReceiptUs - welcomeUs < 11_000_000)
        {
            var ping = await client.ReceiveAsync<PingMessage>(Timeout);
            if (ping.PingId % 2 == 1)
            {
                await client.SendAsync(new PongMessage { PingId = ping.PingId });
            }
            else if (firstUnanswered < 0)
            {
                firstUnanswered = ping.PingId;
            }
        }

        // From here pings are answered and skipped, so the next message the client can see is the server's error.
        client.AutoPong = true;
        Assert.Equal(0, firstUnanswered);
        await client.SendAsync(new PongMessage { PingId = firstUnanswered });

        await AssertClosedWithError(client, RankedErrorCodes.ProtocolViolation);
    }

    [Fact]
    public async Task A_pong_for_a_ping_already_answered_closes_with_protocolViolation()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        client.AutoPong = false;
        await client.SignInAsync(Player);
        var ping = await client.ReceiveAsync<PingMessage>(Timeout);
        client.AutoPong = true;   // the next ping is 250 ms away, so none is queued yet
        await client.SendAsync(new PongMessage { PingId = ping.PingId });
        await client.SendAsync(new PongMessage { PingId = ping.PingId });

        await AssertClosedWithError(client, RankedErrorCodes.ProtocolViolation);
    }

    [Fact]
    public async Task Closing_ends_the_login_session()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        Assert.Empty(server.Verifier.Ended);

        await client.DisposeAsync();

        var watch = Stopwatch.StartNew();
        while (!server.Verifier.Ended.Contains(Player) && watch.Elapsed < TimeSpan.FromSeconds(1))
        {
            await Task.Delay(10);
        }

        Assert.Equal([Player], server.Verifier.Ended);
    }

    [Fact]
    public async Task A_failed_sign_in_does_not_end_a_login_session()
    {
        await using var server = await TestServer.StartAsync();
        await using (var client = await RawRankedClient.ConnectAsync(server.Port))
        {
            await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(OtherPlayer)));
            await AssertClosedWithError(client, RankedErrorCodes.AuthFailed);
        }

        await Task.Delay(200);
        Assert.Empty(server.Verifier.Ended);
    }

    [Fact]
    public async Task Stopping_the_server_closes_with_serverShutdown()
    {
        var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);

        Task stopping = server.DisposeAsync().AsTask();
        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        var status = await client.WaitForCloseAsync(Timeout);
        await stopping;

        Assert.Equal(RankedErrorCodes.ServerShutdown, error.Code);
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, status);
    }

    [Fact]
    public async Task Only_the_ranked_path_takes_websockets()
    {
        await using var server = await TestServer.StartAsync();
        using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
        using var http = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{server.Port}") };

        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync(new Uri(RankedProtocol.Path, UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(new Uri("/ranked/v2", UriKind.Relative))).StatusCode);
    }

    [Theory]
    [InlineData("AuthTicketCanceled")]
    [InlineData("NoLicenseOrExpired")]
    public async Task A_withdrawn_sign_in_closes_with_authFailed_and_aborts_the_round_as_steamInvalid(string reason)
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new StartRoundMessage());
        await client.ReceiveAsync<RoundStartingMessage>(Timeout);

        server.Verifier.Withdraw(Player, reason);

        var ended = await client.ReceiveAsync<RoundEndedMessage>(Timeout);
        Assert.Equal("steamInvalid", ended.AbortReason);
        Assert.Equal(RankedErrorCodes.AuthFailed, (await client.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
        await WaitForEndedAsync(server, Player);
        Assert.Equal("steamInvalid", server.Store.Snapshot().Single().Envelope.End.AbortReason);
        Assert.Contains(Player, server.Verifier.Ended);
    }

    [Fact]
    public async Task An_accept_that_arrives_after_the_connection_closed_ends_its_session()
    {
        await using var server = await TestServer.StartAsync(new FakeIdentityVerifier { AcceptAfter = TimeSpan.FromMilliseconds(500) });
        var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));
        await client.DisposeAsync();

        await WaitForEndedAsync(server, Player);
        Assert.Contains(Player, server.Verifier.Ended);
    }

    [Fact]
    public async Task A_verification_that_times_out_ends_the_session_it_returns_late()
    {
        await using var server = await TestServer.StartAsync(new FakeIdentityVerifier { AcceptAfter = TimeSpan.FromMilliseconds(600) }, o => o.VerifyTimeoutMs = 200);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));

        Assert.Equal(RankedErrorCodes.AuthFailed, (await client.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
        await WaitForEndedAsync(server, Player);
        Assert.Contains(Player, server.Verifier.Ended);
    }

    [Fact]
    public async Task A_signed_in_connection_ends_its_session_once_when_it_closes()
    {
        await using var server = await TestServer.StartAsync();
        var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.DisposeAsync();

        await WaitForEndedAsync(server, Player);
        await Task.Delay(200);
        Assert.Equal(1, server.Verifier.Ended.Count(id => id == Player));
    }

    [Fact]
    public async Task A_withdrawal_before_the_accept_is_applied_fails_the_sign_in_with_authFailed()
    {
        await using var server = await TestServer.StartAsync(new FakeIdentityVerifier { AcceptAfter = TimeSpan.FromMilliseconds(500) });
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));
        var waiting = Stopwatch.StartNew();
        while (server.Verifier.Calls < 1 && waiting.Elapsed < Timeout)
        {
            await Task.Delay(5);
        }

        Assert.Equal(1, server.Verifier.Calls);
        server.Verifier.Withdraw(Player, "AuthTicketCanceled");

        // The first message is the error: a welcome would mean the connection reached Ready.
        Assert.Equal(RankedErrorCodes.AuthFailed, (await client.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
        await WaitForEndedAsync(server, Player);
        await Task.Delay(200);
        Assert.Equal(1, server.Verifier.Ended.Count(id => id == Player));
    }

    private static async Task WaitForEndedAsync(TestServer server, ulong steamId)
    {
        var watch = Stopwatch.StartNew();
        while (!server.Verifier.Ended.Contains(steamId) && watch.Elapsed < TimeSpan.FromSeconds(3))
        {
            await Task.Delay(10);
        }
    }

    private static HelloMessage Hello(ulong steamId, byte[] ticket) => new()
    {
        ProtocolVersion = RankedProtocol.Version,
        BuildId = "integration-test",
        ProtectionStatus = "none",
        SteamId = steamId,
        Ticket = Convert.ToHexStringLower(ticket),
    };

    private static async Task AssertClosedWithError(RawRankedClient client, string code)
    {
        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(code, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
    }
}
