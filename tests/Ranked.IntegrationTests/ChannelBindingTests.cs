using System;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public class ChannelBindingTests
{
    private const ulong Player = 76561198000000001;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task The_offer_follows_welcome_and_names_the_channel_port()
    {
        await using var server = await TestServer.StartAsync();
        await using var wss = await RawRankedClient.ConnectAsync(server.Port, separateOffers: false);
        await Assert.ThrowsAsync<TimeoutException>(() => wss.ReceiveAsync<RankedServerMessage>(TimeSpan.FromMilliseconds(200)));

        await wss.SignInAsync(Player);
        var offer = await wss.ReceiveAsync<ChannelOfferMessage>(Timeout);

        Assert.NotEqual(0, server.ChannelPort);
        Assert.Equal(server.ChannelPort, offer.Port);
        Assert.Matches("^[0-9a-f]{64}$", offer.Token);
    }

    [Fact]
    public async Task A_bind_with_the_offered_token_is_answered_with_bound_on_the_channel()
    {
        await using var server = await TestServer.StartAsync();
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);
        await using var channel = await ConnectChannelAsync(server, offer);

        await channel.SendAsync(new BindMessage { Token = offer.Token });

        Assert.Equal(new BoundMessage(), await channel.ReceiveAsync<BoundMessage>(Timeout));
    }

    [Fact]
    public async Task Pings_move_to_the_channel_once_the_game_acknowledges_bound()
    {
        await using var server = await TestServer.StartAsync();
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);
        await using var channel = await ConnectChannelAsync(server, offer);
        channel.AutoPong = false;

        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);
        var ping = await channel.ReceiveAsync<PingMessage>(OneSecond);
        await channel.SendAsync(new PongMessage { PingId = ping.PingId });
        channel.AutoPong = true;

        // Every WSS ping was sent before the switch, at least a ping interval before this one, so none is still on its way.
        wss.AutoPong = false;
        await Assert.ThrowsAsync<TimeoutException>(() => wss.ReceiveAsync<PingMessage>(OneSecond));
    }

    [Fact]
    public async Task A_query_is_refused_over_WSS_while_reading_and_forbidden_on_the_bound_channel()
    {
        var store = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.ReadBoard);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);
        await using var channel = await ConnectChannelAsync(server, offer);
        channel.AutoPong = false;
        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);
        var top = new LeaderboardMessage
        {
            RequestId = 1, Kind = RankedLeaderboardKinds.Top, Part = 0, Last = true, FriendIds = [],
        };
        try
        {
            await wss.SendAsync(top);
            await store.Entered.WaitAsync(Timeout);
            var ping = await channel.ReceiveAsync<PingMessage>(Timeout);
            channel.AutoPong = true;
            await channel.SendAsync(new PongMessage { PingId = ping.PingId });
            await wss.SendAsync(top with { RequestId = 2 });
            Assert.Equal(2, (await wss.ReceiveAsync<LeaderboardBusyMessage>(Timeout)).RequestId);

            await channel.SendAsync(top with { RequestId = 3 });
            Assert.Equal(RankedErrorCodes.ProtocolViolation, (await wss.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
            Assert.Equal(WebSocketCloseStatus.PolicyViolation, await wss.WaitForCloseAsync(Timeout));
            Assert.Equal(1, store.Reads);
        }
        finally
        {
            store.Release();
        }
    }

    [Fact]
    public async Task A_game_that_never_acknowledges_bound_stays_on_wss()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ChannelSwitchWindowMs = 1000);
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);
        await using var channel = await ConnectChannelAsync(server, offer);
        channel.Acknowledge = false;

        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);

        wss.AutoPong = false;
        var watch = Stopwatch.StartNew();
        int pings = 0;
        while (watch.Elapsed < TimeSpan.FromSeconds(2))
        {
            var ping = await wss.ReceiveAsync<PingMessage>(OneSecond);
            await wss.SendAsync(new PongMessage { PingId = ping.PingId });
            pings++;
        }

        Assert.True(pings >= 6, $"{pings} pings on WSS in 2 s");
        Assert.Equal(RawChannelClient.ServerClosed, await channel.ReceiveCloseAsync(OneSecond));
        await AssertPingOnWssAsync(wss);
    }

    [Fact]
    public async Task A_wrong_or_reused_token_is_refused_and_wss_carries_on()
    {
        await using var server = await TestServer.StartAsync();
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);

        await using var wrong = await ConnectChannelAsync(server, offer);
        await wrong.SendAsync(new BindMessage { Token = new string('0', 64) });
        Assert.Equal(RawChannelClient.ServerClosed, await wrong.ReceiveCloseAsync(Timeout));
        await AssertPingOnWssAsync(wss);

        await using var first = await ConnectChannelAsync(server, offer);
        await first.SendAsync(new BindMessage { Token = offer.Token });
        await first.ReceiveAsync<BoundMessage>(Timeout);
        await using var reused = await ConnectChannelAsync(server, offer);
        await reused.SendAsync(new BindMessage { Token = offer.Token });
        Assert.Equal(RawChannelClient.ServerClosed, await reused.ReceiveCloseAsync(Timeout));

        // The first channel was bound and acknowledged, so its pings carry on there.
        first.AutoPong = false;
        var ping = await first.ReceiveAsync<PingMessage>(OneSecond);
        await first.SendAsync(new PongMessage { PingId = ping.PingId });
        first.AutoPong = true;
    }

    [Fact]
    public async Task Anything_but_bind_first_closes_the_session()
    {
        await using var server = await TestServer.StartAsync();
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);
        await using var channel = await ConnectChannelAsync(server, offer);

        await channel.SendAsync(new PongMessage { PingId = 0 });

        Assert.Equal(RawChannelClient.ServerClosed, await channel.ReceiveCloseAsync(Timeout));
        await AssertPingOnWssAsync(wss);
    }

    [Fact]
    public async Task A_session_that_never_binds_is_closed_after_the_switch_window()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ChannelSwitchWindowMs = 1000);
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);
        await using var channel = await ConnectChannelAsync(server, offer);
        channel.Silent = true;
        var watch = Stopwatch.StartNew();

        Assert.Equal(RawChannelClient.ServerClosed, await channel.ReceiveCloseAsync(TimeSpan.FromSeconds(2)));

        // The handshake finished just before the link returned, so the window has all but run its course from here.
        Assert.True(watch.Elapsed > TimeSpan.FromMilliseconds(700), $"closed after {watch.Elapsed}");
    }

    [Fact]
    public async Task A_bind_during_a_round_is_refused()
    {
        await using var server = await TestServer.StartAsync();
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);
        await wss.SendAsync(new StartRoundMessage());
        var starting = await wss.ReceiveAsync<RoundStartingMessage>(Timeout);
        await using var channel = await ConnectChannelAsync(server, offer);

        await channel.SendAsync(new BindMessage { Token = offer.Token });

        Assert.Equal(RawChannelClient.ServerClosed, await channel.ReceiveCloseAsync(Timeout));
        var spawned = await wss.ReceiveAsync<TargetSpawnedMessage>(Timeout);
        Assert.Equal(starting.RoundId, spawned.RoundId);
    }

    [Fact]
    public async Task Closing_the_wss_connection_closes_the_channel()
    {
        await using var server = await TestServer.StartAsync();
        var wss = await RawRankedClient.ConnectAsync(server.Port);
        await using var _ = wss;
        var offer = await SignInAsync(wss);
        await using var channel = await ConnectChannelAsync(server, offer);
        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);

        await wss.DisposeAsync();

        Assert.Equal(RawChannelClient.ServerClosed, await channel.ReceiveCloseAsync(OneSecond));
    }

    [Fact]
    public async Task Losing_a_switched_channel_loses_the_connection()
    {
        const int pongTimeoutMs = 1000;
        await using var server = await TestServer.StartAsync(configure: o => o.PongTimeoutMs = pongTimeoutMs);
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);
        var channel = await ConnectChannelAsync(server, offer);
        await using var _ = channel;
        channel.AutoPong = false;
        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);
        var ping = await channel.ReceiveAsync<PingMessage>(OneSecond);
        await channel.SendAsync(new PongMessage { PingId = ping.PingId });

        await channel.DisposeAsync();

        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await wss.WaitForCloseAsync(TimeSpan.FromMilliseconds(pongTimeoutMs + 1000)));
    }

    [Fact]
    public async Task Bind_over_wss_is_a_protocol_violation()
    {
        await using var server = await TestServer.StartAsync();
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var offer = await SignInAsync(wss);

        await wss.SendAsync(new BindMessage { Token = offer.Token });

        var error = await wss.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(RankedErrorCodes.ProtocolViolation, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await wss.WaitForCloseAsync(Timeout));
    }

    [Fact]
    public async Task With_the_channel_disabled_there_is_no_offer()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.ChannelEnabled = false);
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        await wss.SignInAsync(Player);

        await Assert.ThrowsAsync<TimeoutException>(() => wss.OfferAsync(OneSecond));
        Assert.Equal(0, server.ChannelPort);
    }

    private static async Task<ChannelOfferMessage> SignInAsync(RawRankedClient wss)
    {
        await wss.SignInAsync(Player);
        return await wss.OfferAsync(Timeout);
    }

    private static Task<RawChannelClient> ConnectChannelAsync(TestServer server, ChannelOfferMessage offer) =>
        RawChannelClient.ConnectAsync("127.0.0.1", offer.Port, server.Pin);

    /// <summary>Takes the next WSS ping and answers it: the connection is alive and pinging over WSS.</summary>
    private static async Task AssertPingOnWssAsync(RawRankedClient wss)
    {
        wss.AutoPong = false;
        var ping = await wss.ReceiveAsync<PingMessage>(OneSecond);
        await wss.SendAsync(new PongMessage { PingId = ping.PingId });
        wss.AutoPong = true;
    }
}
