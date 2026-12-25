using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public class LimitsTests
{
    private const ulong Player = 76561198000000001;
    private const ulong OtherPlayer = 76561198000000002;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_fifth_connection_from_one_address_is_refused_with_busy()
    {
        // None of the four sends a hello: connections still signing in count.
        await using var server = await TestServer.StartAsync(configure: o => o.HelloTimeoutMs = 60_000);
        var clients = new List<RawRankedClient>();
        try
        {
            for (int i = 0; i < 4; i++)
            {
                clients.Add(await RawRankedClient.ConnectAsync(server.Port));
            }

            await using var fifth = await RawRankedClient.ConnectAsync(server.Port);
            var error = await fifth.ReceiveAsync<ServerErrorMessage>(Timeout);
            Assert.Equal((RankedErrorCodes.Busy, "the server is full"), (error.Code, error.Message));
            Assert.Equal(WebSocketCloseStatus.PolicyViolation, await fifth.WaitForCloseAsync(Timeout));

            // The four were let in.
            Assert.Equal(Player, (await clients[0].SignInAsync(Player)).SteamId);
        }
        finally
        {
            foreach (var client in clients)
            {
                await client.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_closed_connection_frees_its_place_for_another()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.HelloTimeoutMs = 60_000);
        var clients = new List<RawRankedClient>();
        try
        {
            for (int i = 0; i < 4; i++)
            {
                clients.Add(await RawRankedClient.ConnectAsync(server.Port));
            }

            await using (var refused = await RawRankedClient.ConnectAsync(server.Port))
            {
                Assert.Equal(RankedErrorCodes.Busy, (await refused.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
            }

            await clients[0].DisposeAsync();

            clients.Add(await SignInOnceAdmittedAsync(server, Player));
        }
        finally
        {
            foreach (var client in clients)
            {
                await client.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_connection_over_the_total_cap_is_refused_with_busy()
    {
        // The third comes from another address: from one address the two caps cannot be told apart, because the lower
        // one always bites first.
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.MaxConnections = 2;
            o.MaxConnectionsPerAddress = 8;
            o.HelloTimeoutMs = 60_000;
        });
        var clients = new List<RawRankedClient>();
        try
        {
            clients.Add(await RawRankedClient.ConnectAsync(server.Port));
            clients.Add(await RawRankedClient.ConnectAsync(server.Port));

            await using (var third = await RawRankedClient.ConnectAsync(server.Port, IPAddress.Parse("127.0.0.2")))
            {
                var error = await third.ReceiveAsync<ServerErrorMessage>(Timeout);
                Assert.Equal((RankedErrorCodes.Busy, "the server is full"), (error.Code, error.Message));
                Assert.Equal(WebSocketCloseStatus.PolicyViolation, await third.WaitForCloseAsync(Timeout));
            }

            // The first two are still open, and one place frees up when one of them closes.
            Assert.Equal(Player, (await clients[0].SignInAsync(Player)).SteamId);
            await clients[1].DisposeAsync();
            clients.Add(await SignInOnceAdmittedAsync(server, OtherPlayer));
        }
        finally
        {
            foreach (var client in clients)
            {
                await client.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_second_sign_in_replaces_the_first_and_aborts_its_round_as_replaced()
    {
        await using var server = await TestServer.StartAsync();
        await using var first = await RawRankedClient.ConnectAsync(server.Port);
        await first.SignInAsync(Player);
        await first.SendAsync(new StartRoundMessage());
        await first.ReceiveAsync<RoundStartingMessage>(Timeout);

        await using var second = await RawRankedClient.ConnectAsync(server.Port);
        Assert.Equal(Player, (await second.SignInAsync(Player)).SteamId);

        var (ended, error) = await ReadUntilErrorAsync(first);
        Assert.Equal("replaced", ended?.AbortReason);
        Assert.Equal((RankedErrorCodes.Replaced, "signed in elsewhere"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await first.WaitForCloseAsync(Timeout));
        Assert.Equal("replaced", server.Store.Snapshot().Single().Envelope.End.AbortReason);

        // The new connection plays.
        await second.SendAsync(new StartRoundMessage());
        await second.ReceiveAsync<RoundStartingMessage>(Timeout);
    }

    [Fact]
    public async Task Steam_withdrawing_the_replacing_sign_in_still_closes_it_with_authFailed()
    {
        await using var server = await TestServer.StartAsync();
        await using var first = await RawRankedClient.ConnectAsync(server.Port);
        await first.SignInAsync(Player);
        await using var second = await RawRankedClient.ConnectAsync(server.Port);
        await second.SignInAsync(Player);
        Assert.Equal(RankedErrorCodes.Replaced, (await first.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);

        // The displaced connection's session ends first; that must not end the new one's withdrawal.
        await WaitForEndedAsync(server, Player);
        server.Verifier.Withdraw(Player, "AuthTicketCanceled");

        Assert.Equal(RankedErrorCodes.AuthFailed, (await second.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
    }

    [Fact]
    public async Task A_refused_second_sign_in_leaves_the_first_playing()
    {
        await using var server = await TestServer.StartAsync();
        await using var first = await RawRankedClient.ConnectAsync(server.Port);
        await first.SignInAsync(Player);
        await first.SendAsync(new StartRoundMessage());
        var starting = await first.ReceiveAsync<RoundStartingMessage>(Timeout);

        await using var second = await RawRankedClient.ConnectAsync(server.Port);
        await second.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(OtherPlayer)));
        Assert.Equal(RankedErrorCodes.AuthFailed, (await second.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);

        first.AutoPong = false;
        var ping = await ReadUntilPingAsync(first, TimeSpan.FromSeconds(1));
        await first.SendAsync(new PongMessage { PingId = ping.PingId });
        first.AutoPong = true;
        Assert.Empty(server.Store.Snapshot());

        // Its round is still the live one: stopping it ends it as the game asked.
        await first.SendAsync(new StopRoundMessage { RoundId = starting.RoundId, Reason = RankedStopReasons.Restart });
        var ended = await ReadUntilAsync<RoundEndedMessage>(first);
        Assert.Equal(RankedStopReasons.Restart, ended.AbortReason);
        Assert.Equal(RankedStopReasons.Restart, server.Store.Snapshot().Single().Envelope.End.AbortReason);
    }

    [Fact]
    public async Task A_blocked_player_is_refused_with_blocked_and_its_session_ended()
    {
        await using var server = await TestServer.StartAsync(blockList: new FixedBlockList(Player));
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello(Player, FakeIdentityVerifier.TicketFor(Player)));

        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal((RankedErrorCodes.Blocked, "this player is blocked"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
        await WaitForEndedAsync(server, Player);
        Assert.Equal([Player], server.Verifier.Ended);
    }

    [Fact]
    public async Task A_start_over_the_round_cap_gets_busy_and_the_connection_stays()
    {
        await using var server = await TestServer.StartAsync(configure: o =>
        {
            o.MaxRounds = 1;
            o.RoundStartBurst = 1;
            o.RoundStartIntervalMs = 60_000;
        });
        await using var a = await RawRankedClient.ConnectAsync(server.Port);
        await a.SignInAsync(Player);
        await a.SendAsync(new StartRoundMessage());
        var starting = await a.ReceiveAsync<RoundStartingMessage>(Timeout);

        await using var b = await RawRankedClient.ConnectAsync(server.Port);
        await b.SignInAsync(OtherPlayer);
        await b.SendAsync(new StartRoundMessage());
        var error = await b.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal((RankedErrorCodes.Busy, "the server is full"), (error.Code, error.Message));

        // Still connected: its pings keep coming.
        b.AutoPong = false;
        await ReadUntilPingAsync(b, TimeSpan.FromSeconds(2));
        b.AutoPong = true;

        await a.SendAsync(new StopRoundMessage { RoundId = starting.RoundId, Reason = RankedStopReasons.Restart });
        await ReadUntilAsync<RoundEndedMessage>(a);

        // The slot is released as the server handles the stop; retry until it's free.
        var watch = Stopwatch.StartNew();
        while (true)
        {
            await b.SendAsync(new StartRoundMessage());
            if (await ReadUntilStartingOrBusyAsync(b) is not null)
            {
                break;
            }

            Assert.True(watch.Elapsed < Timeout, "the freed round place was never given to b");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task A_message_flood_closes_with_rateLimited()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);

        // A stop for a round that isn't running is ignored, but counts.
        for (int i = 0; i < 41; i++)
        {
            await client.SendAsync(new StopRoundMessage { RoundId = 1, Reason = RankedStopReasons.Restart });
        }

        var error = await ReadErrorAsync(client);
        Assert.Equal((RankedErrorCodes.RateLimited, "more than 40 messages a second"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
    }

    [Fact]
    public async Task A_shot_flood_closes_with_rateLimited_and_aborts_the_round_as_protocolViolation()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new StartRoundMessage());
        var starting = await client.ReceiveAsync<RoundStartingMessage>(Timeout);

        for (int i = 0; i < 21; i++)
        {
            await client.SendAsync(Shot(starting.RoundId, i));
        }

        var error = await ReadErrorAsync(client);
        Assert.Equal((RankedErrorCodes.RateLimited, "more than 20 shots a second"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
        await WaitForStoredRoundAsync(server);
        Assert.Equal("protocolViolation", server.Store.Snapshot().Single().Envelope.End.AbortReason);
    }

    [Fact]
    public async Task The_shot_after_the_per_round_cap_closes_with_rateLimited()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.MaxShotsPerRound = 3);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new StartRoundMessage());
        var starting = await client.ReceiveAsync<RoundStartingMessage>(Timeout);

        for (int i = 0; i < 4; i++)
        {
            await client.SendAsync(Shot(starting.RoundId, i));
        }

        var error = await ReadErrorAsync(client);
        Assert.Equal((RankedErrorCodes.RateLimited, "more than 3 shots in one round"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
        await WaitForStoredRoundAsync(server);
        Assert.Equal("protocolViolation", server.Store.Snapshot().Single().Envelope.End.AbortReason);
    }

    private static ShotMessage Shot(long roundId, int sequence) =>
        new() { RoundId = roundId, Sequence = sequence, TargetId = 1, TargetTick = 30, X = 100_000, Y = 100_000 };

    /// <summary>Reads to the closing error, past shot decisions and round messages.</summary>
    private static async Task<ServerErrorMessage> ReadErrorAsync(RawRankedClient client) => (await ReadUntilErrorAsync(client)).Error;

    /// <summary>The first roundStarting (returned) or busy error (null) next in line, past anything else.</summary>
    private static async Task<RoundStartingMessage?> ReadUntilStartingOrBusyAsync(RawRankedClient client)
    {
        while (true)
        {
            switch (await client.ReceiveAsync<RankedServerMessage>(Timeout))
            {
                case RoundStartingMessage starting:
                    return starting;
                case ServerErrorMessage { Code: RankedErrorCodes.Busy }:
                    return null;
            }
        }
    }

    private static async Task WaitForStoredRoundAsync(TestServer server)
    {
        var watch = Stopwatch.StartNew();
        while (server.Store.Snapshot().Count == 0 && watch.Elapsed < Timeout)
        {
            await Task.Delay(10);
        }

        Assert.NotEmpty(server.Store.Snapshot());
    }

    /// <summary>Connects and signs in, again and again while the server answers busy, until a place comes free.</summary>
    private static async Task<RawRankedClient> SignInOnceAdmittedAsync(TestServer server, ulong steamId)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var client = await RawRankedClient.ConnectAsync(server.Port);
            try
            {
                await client.SendAsync(Hello(steamId, FakeIdentityVerifier.TicketFor(steamId)));
            }
            catch (Exception e) when (e is WebSocketException or InvalidOperationException or ObjectDisposedException)
            {
                // A refused connection may already be closed; its error is still waiting to be read.
            }

            var first = await client.ReceiveAsync<RankedServerMessage>(Timeout);
            if (first is WelcomeMessage)
            {
                return client;
            }

            await client.DisposeAsync();
            Assert.Equal(RankedErrorCodes.Busy, Assert.IsType<ServerErrorMessage>(first).Code);
            Assert.True(watch.Elapsed < Timeout, $"no place came free within {Timeout}");
            await Task.Delay(20);
        }
    }

    /// <summary>Reads past round messages to the error that closes the connection, keeping the last roundEnded seen.</summary>
    private static async Task<(RoundEndedMessage? Ended, ServerErrorMessage Error)> ReadUntilErrorAsync(RawRankedClient client)
    {
        RoundEndedMessage? ended = null;
        while (true)
        {
            switch (await client.ReceiveAsync<RankedServerMessage>(Timeout))
            {
                case ServerErrorMessage error:
                    return (ended, error);
                case RoundEndedMessage roundEnded:
                    ended = roundEnded;
                    break;
            }
        }
    }

    /// <summary>The next ping within <paramref name="within"/>, past round messages; an error or a round's end fails.</summary>
    private static async Task<PingMessage> ReadUntilPingAsync(RawRankedClient client, TimeSpan within)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            TimeSpan remaining = within - watch.Elapsed;
            Assert.True(remaining > TimeSpan.Zero, $"no ping within {within}");
            var message = await client.ReceiveAsync<RankedServerMessage>(remaining);
            switch (message)
            {
                case PingMessage ping:
                    return ping;
                case ServerErrorMessage or RoundEndedMessage:
                    Assert.Fail($"expected the round to carry on, but received {message}");
                    break;
            }
        }
    }

    private static async Task<T> ReadUntilAsync<T>(RawRankedClient client) where T : RankedServerMessage
    {
        while (true)
        {
            if (await client.ReceiveAsync<RankedServerMessage>(Timeout) is T message)
            {
                return message;
            }
        }
    }

    private static async Task WaitForEndedAsync(TestServer server, ulong steamId)
    {
        var watch = Stopwatch.StartNew();
        while (!server.Verifier.Ended.Contains(steamId) && watch.Elapsed < Timeout)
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

    private sealed class FixedBlockList(params ulong[] blocked) : IBlockList
    {
        public bool IsBlocked(ulong steamId) => blocked.Contains(steamId);
    }
}
