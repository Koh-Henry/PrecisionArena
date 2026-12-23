using System;
using System.Diagnostics;
using System.Linq;
using System.Net.WebSockets;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

/// <summary>The leaderboard messages (spec "Leaderboard messages"): pages, and refusals that never close the connection.</summary>
public class LeaderboardTests
{
    private const ulong Player = 76561198000000001;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CloseSettle = TimeSpan.FromMilliseconds(500);

    [Fact]
    public async Task Top_pages_return_entries_in_board_order()
    {
        await using var server = await TestServer.StartAsync();

        // Stored in another order than the board's (7 and 60 share no factor), with equal scores split by misses.
        for (int i = 0; i < 60; i++)
        {
            int place = i * 7 % 60;
            Seed(server, Id(place), Score(place), Misses(place));
        }

        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Id(41));

        int requestId = 0;
        foreach (var (offset, count) in new[] { (0, 25), (25, 25), (50, 10) })
        {
            var page = await RequestAsync(client, Top(++requestId, offset));

            Assert.Equal((requestId, (string?)null), (page.RequestId, page.Refused));
            Assert.Equal(
                Enumerable.Range(offset, count).Select(p => (p + 1, Id(p), Score(p), Misses(p))),
                page.Entries.Select(e => (e.Rank, e.SteamId, e.Score, e.Misses)));
            Assert.Equal((42, Id(41)), (page.YourEntry?.Rank, page.YourEntry?.SteamId));
        }

        static ulong Id(int place) => Player + 100 + (ulong)place;
        static int Score(int place) => 6000 - (100 * (place / 2));
        static int Misses(int place) => place % 2;
    }

    [Fact]
    public async Task An_empty_board_gives_an_empty_page()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);

        var page = await RequestAsync(client, Top(7));

        Assert.Equal(7, page.RequestId);
        Assert.Empty(page.Entries);
        Assert.Null(page.YourEntry);
        Assert.Null(page.Refused);
    }

    [Fact]
    public async Task Friends_returns_only_the_requested_players_with_global_ranks()
    {
        await using var server = await TestServer.StartAsync();
        for (int i = 0; i < 10; i++)
        {
            Seed(server, Id(i), 1000 - (10 * i));
        }

        server.Store.Block(Id(2));
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Id(5));
        ulong unknown = Player + 900;

        var page = await RequestAsync(client, new LeaderboardMessage
        {
            RequestId = 1,
            Kind = RankedLeaderboardKinds.Friends,
            Offset = 0,
            FriendIds = [Id(7), Id(2), unknown, Id(3)],
        });

        // Ranks are the whole board's, without the blocked player above them.
        Assert.Null(page.Refused);
        Assert.Equal([(3, Id(3)), (7, Id(7))], page.Entries.Select(e => (e.Rank, e.SteamId)));
        Assert.Equal((5, Id(5)), (page.YourEntry?.Rank, page.YourEntry?.SteamId));

        static ulong Id(int i) => Player + 100 + (ulong)i;
    }

    [Fact]
    public async Task A_request_during_a_round_is_refused_and_the_round_continues()
    {
        await using var server = await TestServer.StartAsync();
        Seed(server, Player, 500);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new StartRoundMessage());
        var starting = await client.ReceiveAsync<RoundStartingMessage>(Timeout);

        AssertRefused(await RequestAsync(client, Top(1)), 1, RankedBoardRefusals.Busy);

        var target = await client.ReceiveAsync<TargetSpawnedMessage>(Timeout);
        Assert.Equal(starting.RoundId, target.RoundId);
    }

    [Fact]
    public async Task Too_many_requests_are_refused_without_closing()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);

        // One after another, so none is refused for the one before it still being read.
        var watch = Stopwatch.StartNew();
        for (int i = 1; i <= 15; i++)
        {
            Assert.Null((await RequestAsync(client, Top(i))).Refused);
        }

        var last = await RequestAsync(client, Top(16));
        Assert.True(watch.Elapsed < OneSecond, $"16 requests took {watch.Elapsed}");
        AssertRefused(last, 16, RankedBoardRefusals.RateLimited);

        client.AutoPong = false;
        var ping = await client.ReceiveAsync<PingMessage>(Timeout);
        await client.SendAsync(new PongMessage { PingId = ping.PingId });
        await client.ReceiveAsync<PingMessage>(Timeout);
    }

    [Fact]
    public async Task A_second_request_in_flight_is_refused()
    {
        await using var server = await TestServer.StartAsync();
        Seed(server, Player, 500);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        server.Store.ReadsMayRun.Reset();
        try
        {
            await client.SendAsync(Top(1));

            // The first is held in the store, so the only answer there can be is the second's refusal.
            AssertRefused(await RequestAsync(client, Top(2)), 2, RankedBoardRefusals.Busy);
        }
        finally
        {
            server.Store.ReadsMayRun.Set();
        }

        var first = await client.ReceiveAsync<LeaderboardPageMessage>(Timeout);
        Assert.Equal((1, (string?)null), (first.RequestId, first.Refused));
        Assert.Equal(Player, Assert.Single(first.Entries).SteamId);
    }

    [Fact]
    public async Task A_request_beyond_the_server_wide_read_places_is_refused()
    {
        await using var server = await TestServer.StartAsync();
        await using var first = await RawRankedClient.ConnectAsync(server.Port);
        await first.SignInAsync(Player);
        await using var second = await RawRankedClient.ConnectAsync(server.Port);
        await second.SignInAsync(Player + 1);
        await using var extra = await RawRankedClient.ConnectAsync(server.Port);
        await extra.SignInAsync(Player + 2);
        server.Store.ReadsMayRun.Reset();
        try
        {
            foreach (var holder in new[] { first, second })
            {
                await holder.SendAsync(Top(1));
                Assert.True(await server.Store.ReadStarted.WaitAsync(Timeout), "the read never started");
            }

            AssertRefused(await RequestAsync(extra, Top(2)), 2, RankedBoardRefusals.Busy);
        }
        finally
        {
            server.Store.ReadsMayRun.Set();
        }

        Assert.Null((await first.ReceiveAsync<LeaderboardPageMessage>(Timeout)).Refused);
        Assert.Null((await second.ReceiveAsync<LeaderboardPageMessage>(Timeout)).Refused);

        // More failures than places: a failed read gives its place back too.
        server.Store.FailReads = true;
        for (int id = 3; id <= 5; id++)
        {
            AssertRefused(await RequestAsync(extra, Top(id)), id, RankedBoardRefusals.Unavailable);
        }

        server.Store.FailReads = false;
        Assert.Null((await RequestAsync(extra, Top(6))).Refused);
    }

    [Fact]
    public async Task A_board_read_in_flight_keeps_a_closed_connections_place()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.MaxConnections = 1);
        server.Store.ReadsMayRun.Reset();
        await using (var client = await RawRankedClient.ConnectAsync(server.Port))
        {
            await client.SignInAsync(Player);
            await client.SendAsync(Top(1));
            Assert.True(await server.Store.ReadStarted.WaitAsync(Timeout), "the read never started");
        }

        // Long enough for the server to end a connection that didn't wait for its read.
        await Task.Delay(CloseSettle);
        await using (var refused = await RawRankedClient.ConnectAsync(server.Port))
        {
            var error = await refused.ReceiveAsync<ServerErrorMessage>(Timeout);
            Assert.Equal((RankedErrorCodes.Busy, "the server is full"), (error.Code, error.Message));
        }

        Assert.DoesNotContain(Player, server.Verifier.Ended);
        server.Store.ReadsMayRun.Set();

        // The place is given back just after the connection has ended, which nothing tells a client.
        var watch = Stopwatch.StartNew();
        while (true)
        {
            await using var next = await RawRankedClient.ConnectAsync(server.Port);
            try
            {
                await next.SignInAsync(Player);
                return;
            }
            catch (Exception e) when (e is InvalidOperationException or WebSocketException)
            {
                Assert.True(watch.Elapsed < Timeout, "the place was never freed");
                await Task.Delay(50);
            }
        }
    }

    [Fact]
    public async Task Stopping_the_server_waits_for_a_board_read_in_flight()
    {
        await using var server = await TestServer.StartAsync();
        server.Store.ReadsMayRun.Reset();
        Task stopping;
        await using (var client = await RawRankedClient.ConnectAsync(server.Port))
        {
            await client.SignInAsync(Player);
            await client.SendAsync(Top(1));
            Assert.True(await server.Store.ReadStarted.WaitAsync(Timeout), "the read never started");
            stopping = server.StopAsync();
            Assert.Equal(RankedErrorCodes.ServerShutdown, (await client.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
        }

        await Task.Delay(CloseSettle);
        Assert.False(stopping.IsCompleted, "the server stopped with a board read in flight");
        Assert.DoesNotContain(Player, server.Verifier.Ended);

        server.Store.ReadsMayRun.Set();
        await stopping.WaitAsync(Timeout);
        Assert.Contains(Player, server.Verifier.Ended);
    }

    [Fact]
    public async Task A_failing_query_answers_unavailable()
    {
        await using var server = await TestServer.StartAsync();
        Seed(server, Player, 500);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        server.Store.FailReads = true;

        AssertRefused(await RequestAsync(client, Top(1)), 1, RankedBoardRefusals.Unavailable);

        server.Store.FailReads = false;
        var page = await RequestAsync(client, Top(2));
        Assert.Null(page.Refused);
        Assert.Equal(Player, Assert.Single(page.Entries).SteamId);
    }

    [Fact]
    public async Task A_leaderboard_on_the_channel_is_a_protocol_violation()
    {
        await using var server = await TestServer.StartAsync();
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        await using var channel = await SwitchToChannelAsync(server, wss);

        await channel.SendAsync(Top(1));

        var error = await wss.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal((RankedErrorCodes.ProtocolViolation, "leaderboard is only valid on WSS"), (error.Code, error.Message));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await wss.WaitForCloseAsync(Timeout));
    }

    [Fact]
    public async Task A_board_is_read_over_WSS_after_the_switch()
    {
        await using var server = await TestServer.StartAsync();
        Seed(server, Player, 500);
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        await using var channel = await SwitchToChannelAsync(server, wss);

        var page = await RequestAsync(wss, Top(1));

        Assert.Null(page.Refused);
        Assert.Equal(Player, Assert.Single(page.Entries).SteamId);

        // Only pings on the channel: a page there would fail this.
        channel.AutoPong = false;
        var ping = await channel.ReceiveAsync<PingMessage>(OneSecond);
        await channel.SendAsync(new PongMessage { PingId = ping.PingId });
        await channel.ReceiveAsync<PingMessage>(OneSecond);
    }

    private static LeaderboardMessage Top(int requestId, int offset = 0) =>
        new() { RequestId = requestId, Kind = RankedLeaderboardKinds.Top, Offset = offset, FriendIds = [] };

    private static async Task<LeaderboardPageMessage> RequestAsync(RawRankedClient client, LeaderboardMessage request)
    {
        await client.SendAsync(request);
        return await client.ReceiveAsync<LeaderboardPageMessage>(Timeout);
    }

    private static void AssertRefused(LeaderboardPageMessage page, int requestId, string refusal)
    {
        Assert.Equal((requestId, refusal), (page.RequestId, page.Refused));
        Assert.Empty(page.Entries);
        Assert.Null(page.YourEntry);
    }

    private static void Seed(TestServer server, ulong steamId, int score, int misses = 0)
    {
        long playerId = server.Store.SignIn(steamId).PlayerId;
        server.Store.Save(playerId, StoreRecords.Completed(steamId, score, misses));
    }

    /// <summary>
    /// Signs in, binds and waits for a ping on the channel, the sign of the switch. After it WSS stops answering pings, so
    /// that any ping there shows.
    /// </summary>
    private static async Task<RawChannelClient> SwitchToChannelAsync(TestServer server, RawRankedClient wss)
    {
        await wss.SignInAsync(Player);
        var offer = await wss.OfferAsync(Timeout);
        var channel = await RawChannelClient.ConnectAsync("127.0.0.1", offer.Port, server.Pin);
        try
        {
            channel.AutoPong = false;
            await channel.SendAsync(new BindMessage { Token = offer.Token });
            await channel.ReceiveAsync<BoundMessage>(Timeout);
            var ping = await channel.ReceiveAsync<PingMessage>(OneSecond);
            await channel.SendAsync(new PongMessage { PingId = ping.PingId });
            wss.AutoPong = false;
            channel.AutoPong = true;
            return channel;
        }
        catch
        {
            await channel.DisposeAsync();
            throw;
        }
    }
}

/// <summary>A class of its own, so that the full round it plays runs beside the other tests.</summary>
public class PendingResultLeaderboardTests
{
    private const ulong Player = 76561198000000001;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RoundTimeout = TimeSpan.FromSeconds(90);

    [Fact(Timeout = 150_000)]
    public async Task A_request_while_a_result_is_pending_is_refused()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        server.Store.SavesMayRun.Reset();
        try
        {
            await client.SendAsync(new StartRoundMessage());
            await client.ReceiveAsync<RoundStartingMessage>(Timeout);

            // The save starting says the whole round has been played out and its result is now waiting.
            Assert.True(await server.Store.SaveStarted.WaitAsync(RoundTimeout), $"the round did not end within {RoundTimeout}");

            await client.SendAsync(Top(1));

            // The played-out round's targets are still unread ahead of the answer; its result must not be among them.
            RankedServerMessage answer;
            do
            {
                answer = await client.ReceiveAsync<RankedServerMessage>(Timeout);
            }
            while (answer is TargetSpawnedMessage or TargetChangedMessage);

            var refused = Assert.IsType<LeaderboardPageMessage>(answer);
            Assert.Equal((1, RankedBoardRefusals.Busy), (refused.RequestId, refused.Refused));
        }
        finally
        {
            server.Store.SavesMayRun.Set();
        }

        await client.ReceiveAsync<RoundEndedMessage>(Timeout);
        await client.SendAsync(Top(2));
        var page = await client.ReceiveAsync<LeaderboardPageMessage>(Timeout);
        Assert.Equal((2, (string?)null), (page.RequestId, page.Refused));
        Assert.Equal(Player, page.YourEntry?.SteamId);
    }

    private static LeaderboardMessage Top(int requestId) =>
        new() { RequestId = requestId, Kind = RankedLeaderboardKinds.Top, Offset = 0, FriendIds = [] };
}
