using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public class LeaderboardTests
{
    private const ulong Player = ulong.MaxValue - 100;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_preemptive_block_refuses_a_verified_session()
    {
        using var file = new Standings();
        file.Admin("block", Player);
        await using var server = await TestServer.StartAsync(roundStore: file.Store);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SendAsync(Hello());
        await AssertClosedAsync(client, RankedErrorCodes.Blocked);
        await server.StopAsync();
        Assert.Equal([Player], server.Verifier.Ended);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failed_lookups_close_without_storage_details(bool duringSignIn)
    {
        using var logs = new CapturingLoggerProvider();
        await using var server = await TestServer.StartAsync(roundStore: new UnavailableStore(duringSignIn), logs: logs);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        if (duringSignIn)
        {
            await client.SendAsync(Hello());
        }
        else
        {
            await client.SignInAsync(Player);
            await client.SendAsync(Top(1));
        }

        var failure = await AssertClosedAsync(client, RankedErrorCodes.InternalError);
        await server.StopAsync();
        Assert.Equal([Player], server.Verifier.Ended);
        Assert.Equal("internal error", failure.Message);
        Assert.DoesNotContain(logs.Lines, line => line.Contains("private storage details", StringComparison.Ordinal));
    }

    [Fact(Timeout = 120_000)]
    public async Task A_block_hides_the_current_result_and_refuses_the_next_start_after_the_round_is_saved()
    {
        using var file = new Standings();
        file.Seed([Player]);
        await using var server = await TestServer.StartAsync(roundStore: file.Store);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        var welcome = await client.SignInAsync(Player);
        Assert.Equal(new BestEntryDto { Rank = 1, Score = 1100, Misses = 3 }, welcome.Best);
        // A completion would normally report the existing best's global rank, even for a worse score.
        await client.SendAsync(new StartRoundMessage());
        long id = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
        file.Admin("block", Player);

        await using var refused = await RawRankedClient.ConnectAsync(server.Port);
        await refused.SendAsync(Hello());
        await AssertClosedAsync(refused, RankedErrorCodes.Blocked);

        RankedServerMessage message;
        do
        {
            message = await client.ReceiveAsync<RankedServerMessage>(Timeout);
        } while (message is TargetSpawnedMessage or TargetChangedMessage);

        var ended = Assert.IsType<RoundEndedMessage>(message);
        Assert.Equal((id, RankedTerminals.Completed), (ended.RoundId, ended.Terminal));
        Assert.False(ended.NewBest);
        Assert.Null(ended.Rank);
        file.Admin("verify", (ulong)id);
        await client.SendAsync(Top(1));
        var hidden = await client.ReceiveAsync<LeaderboardPageMessage>(Timeout);
        Assert.Empty(hidden.Entries);
        Assert.Null(hidden.YourEntry);

        await client.SendAsync(new StartRoundMessage());
        await AssertClosedAsync(client, RankedErrorCodes.Blocked);
        file.Admin("unblock", Player);
        await using var returning = await RawRankedClient.ConnectAsync(server.Port);
        await returning.SignInAsync(Player);
        await returning.SendAsync(Top(1));
        var visible = await returning.ReceiveAsync<LeaderboardPageMessage>(Timeout);
        Assert.Equal(Player, Assert.Single(visible.Entries).SteamId);
        Assert.Equal(visible.Entries[0], visible.YourEntry);
    }

    [Theory]
    [InlineData(1_048_575L, false)]
    [InlineData(1_048_576L, true)]
    [InlineData(8_388_608L, true)]
    public async Task Low_disk_reserve_applies_to_the_first_start_and_still_allows_board_reads(long freeBytes, bool canStart)
    {
        bool checkedAtStartup = false;
        using var file = new Standings(() =>
        {
            checkedAtStartup = true;
            return freeBytes;
        });
        await using var server = await TestServer.StartAsync(roundStore: file.Store, configure: o =>
        {
            o.MinFreeDiskMb = 1;
            o.StoreWatchIntervalMs = int.MaxValue; // Only the startup reading can affect this round.
        });
        Assert.True(checkedAtStartup);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        if (canStart)
        {
            await client.SendAsync(new StartRoundMessage());
            long id = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
            await client.SendAsync(new StopRoundMessage { RoundId = id, Reason = RankedStopReasons.Menu });
            Assert.Equal(id, (await client.ReceiveAsync<RoundEndedMessage>(Timeout)).RoundId);
        }
        else
        {
            await AssertBusyStartAsync(client);
            Assert.Equal(0, server.RunningRounds);
        }

        await client.SendAsync(Top(1));
        var page = Assert.Single(await PagesAsync(client, 1, RankedLeaderboardKinds.Top));
        Assert.Empty(page.Entries);
        Assert.Null(page.YourEntry);
    }

    [Fact]
    public async Task Full_queries_stay_on_WSS_after_bind()
    {
        using var file = new Standings();
        ulong[] beforeChangeIds = Enumerable.Range(0, 250).Select(n => ulong.MaxValue - (ulong)n).ToArray();
        file.Seed(beforeChangeIds);
        var store = new GatedRoundStore(file.Store);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var wss = await RawRankedClient.ConnectAsync(server.Port);
        var welcome = await wss.SignInAsync(Player);
        Assert.Equal(new BestEntryDto { Rank = 101, Score = 1100, Misses = 3 }, welcome.Best);
        var own = new LeaderboardEntryDto
        {
            SteamId = Player, Rank = 101, Score = 1100, Misses = 3, AchievedUtc = "2026-01-02T03:04:05.678Z",
        };
        var offer = await wss.OfferAsync(Timeout);
        await using var channel = await RawChannelClient.ConnectAsync("127.0.0.1", offer.Port, server.Pin);
        channel.AutoPong = false;
        await channel.SendAsync(new BindMessage { Token = offer.Token });
        await channel.ReceiveAsync<BoundMessage>(Timeout);
        // A channel ping proves the server has received the acknowledgement of bound.
        var ping = await channel.ReceiveAsync<PingMessage>(Timeout);
        channel.AutoPong = true;
        await channel.SendAsync(new PongMessage { PingId = ping.PingId });

        await wss.SendAsync(Top(1));
        var topPages = await PagesAsync(wss, 1, RankedLeaderboardKinds.Top);
        Assert.Equal(5, topPages.Count);
        Assert.Equal(beforeChangeIds[..100], topPages.SelectMany(p => p.Entries).Select(e => e.SteamId));
        Assert.All(topPages, p => Assert.Equal(own, p.YourEntry));

        await wss.SendAsync(First(2) with { FriendIds = beforeChangeIds[..125] });
        await wss.SendAsync(Last(2) with { FriendIds = beforeChangeIds[125..] });
        var friendPages = await PagesAsync(wss, 2, RankedLeaderboardKinds.Friends, () => file.Admin("block", beforeChangeIds[^1]));
        Assert.Equal(13, friendPages.Count);
        Assert.Equal(250, friendPages.Sum(p => p.Entries.Length));
        Assert.All(friendPages, p => Assert.Equal(own, p.YourEntry));
        var pageIds = friendPages.SelectMany(p => p.Entries).Select(e => e.SteamId);
        Assert.Equal(beforeChangeIds, pageIds);

        // Only the refreshed snapshot sees the block. Repeated IDs span parts, and none names the caller.
        ulong other = beforeChangeIds[200];
        await wss.SendAsync(First(3) with { FriendIds = Enumerable.Repeat(other, 125).ToArray() });
        await wss.SendAsync(Last(3) with { FriendIds = [other, beforeChangeIds[^1]] });
        var refreshed = Assert.Single(await PagesAsync(wss, 3, RankedLeaderboardKinds.Friends));
        Assert.Equal(own, refreshed.YourEntry);
        Assert.Equal(own with { SteamId = other, Rank = 201 }, Assert.Single(refreshed.Entries));

        await wss.SendAsync(Top(int.MaxValue) with { Kind = RankedLeaderboardKinds.Friends });
        var empty = Assert.Single(await PagesAsync(wss, int.MaxValue, RankedLeaderboardKinds.Friends));
        Assert.Empty(empty.Entries);
        Assert.Equal(own, empty.YourEntry);
        Assert.Equal(4, store.Reads);
    }

    private static async Task<List<LeaderboardPageMessage>> PagesAsync(
        RawRankedClient wss, int id, string kind, Action? afterFirst = null)
    {
        var pages = new List<LeaderboardPageMessage>();
        while (true)
        {
            var page = await wss.ReceiveAsync<LeaderboardPageMessage>(Timeout);
            Assert.Equal((id, kind, RankedBoard.CurrentId, pages.Count), (page.RequestId, page.Kind, page.BoardId, page.Page));
            pages.Add(page);
            if (page.Page == 0)
            {
                afterFirst?.Invoke();
            }

            if (page.Last)
            {
                return pages;
            }

            Assert.Equal(20, page.Entries.Length);
        }
    }

    [Fact]
    public async Task Two_board_reads_leave_other_players_free_to_play_and_release_capacity()
    {
        var first = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.ReadBoard);
        var second = new GatedRoundStore(first, GatedOperation.ReadBoard);
        await using var server = await TestServer.StartAsync(roundStore: second);
        await using var a = await RawRankedClient.ConnectAsync(server.Port);
        await using var b = await RawRankedClient.ConnectAsync(server.Port);
        await using var c = await RawRankedClient.ConnectAsync(server.Port);
        await a.SignInAsync(Player);
        await b.SignInAsync(Player + 1);
        await c.SignInAsync(Player + 2);
        try
        {
            await a.SendAsync(Top(1));
            await second.Entered.WaitAsync(Timeout);
            await b.SendAsync(Top(1));
            await first.Entered.WaitAsync(Timeout);
            await c.SendAsync(Top(1));
            var reply = await c.ReceiveAsync<RankedServerMessage>(Timeout);
            Assert.Equal(1, Assert.IsType<LeaderboardBusyMessage>(reply).RequestId);
            Assert.Equal(2, second.Reads);
            await c.SendAsync(new StartRoundMessage());
            long id = (await c.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
            await c.SendAsync(new StopRoundMessage { RoundId = id, Reason = RankedStopReasons.Restart });
            await c.ReceiveAsync<RoundEndedMessage>(Timeout);
        }
        finally
        {
            first.Release();
            second.Release();
        }

        await a.ReceiveAsync<LeaderboardPageMessage>(Timeout);
        await b.ReceiveAsync<LeaderboardPageMessage>(Timeout);
        await c.SendAsync(Top(2));
        Assert.Equal(2, (await c.ReceiveAsync<LeaderboardPageMessage>(Timeout)).RequestId);
    }

    [Fact]
    public async Task Refused_part_zero_stays_refused()
    {
        var store = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.ReadBoard);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        try
        {
            await client.SendAsync(Top(1));
            await store.Entered.WaitAsync(Timeout);
            await AssertBusyStartAsync(client);
            await client.SendAsync(First(2));
            // This response proves the server consumed the preceding WSS frame before the read returns.
            await AssertBusyStartAsync(client);
            client.AutoPong = false;
            var ping = await client.ReceiveAsync<PingMessage>(Timeout);
            client.AutoPong = true;
            await client.SendAsync(new PongMessage { PingId = ping.PingId });
        }
        finally
        {
            store.Release();
        }

        var page = await client.ReceiveAsync<LeaderboardPageMessage>(Timeout);
        Assert.Equal(1, page.RequestId);
        Assert.Empty(page.Entries);
        Assert.Null(page.YourEntry);
        Assert.True(page.Last);
        await AssertBusyStartAsync(client);
        await client.SendAsync(Last(2));
        Assert.Equal(2, (await client.ReceiveAsync<LeaderboardBusyMessage>(Timeout)).RequestId);
        // A second busy would arrive before the start.
        await client.SendAsync(new StartRoundMessage());
        await client.ReceiveAsync<RoundStartingMessage>(Timeout);
        Assert.Equal(1, store.Reads);
    }

    [Fact]
    public async Task A_refused_assembly_still_requires_a_matching_continuation()
    {
        var store = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.ReadBoard);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        try
        {
            await client.SendAsync(Top(1));
            await store.Entered.WaitAsync(Timeout);
            await client.SendAsync(First(2));
            await client.SendAsync(Last(3));
            await AssertClosedAsync(client, RankedErrorCodes.ProtocolViolation);
            Assert.Equal(1, store.Reads);
        }
        finally
        {
            store.Release();
        }
    }

    [Fact]
    public async Task Saving_refuses_both_single_and_split_queries_even_if_the_save_finishes_between_parts()
    {
        var store = new GatedRoundStore(new InMemoryRoundStore());
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(new StartRoundMessage());
        long id = (await client.ReceiveAsync<RoundStartingMessage>(Timeout)).RoundId;
        try
        {
            await client.SendAsync(new StopRoundMessage { RoundId = id, Reason = RankedStopReasons.Menu });
            await store.Entered.WaitAsync(Timeout);
            await client.SendAsync(Top(1));
            Assert.Equal(1, (await client.ReceiveAsync<LeaderboardBusyMessage>(Timeout)).RequestId);
            await client.SendAsync(First(2));
            await AssertBusyStartAsync(client);
        }
        finally
        {
            store.Release();
        }

        Assert.Equal(id, (await client.ReceiveAsync<RoundEndedMessage>(Timeout)).RoundId);
        await client.SendAsync(Last(2));
        Assert.Equal(2, (await client.ReceiveAsync<LeaderboardBusyMessage>(Timeout)).RequestId);
        await client.SendAsync(Top(3));
        Assert.Equal(3, (await client.ReceiveAsync<LeaderboardPageMessage>(Timeout)).RequestId);
        Assert.Equal(1, store.Reads);
    }

    [Theory]
    [InlineData("unsigned")]
    [InlineData("supplied-caller")]
    [InlineData("playing")]
    [InlineData("continuation-first")]
    [InlineData("interleaved")]
    [InlineData("new-id")]
    [InlineData("repeated-part")]
    [InlineData("empty-final")]
    [InlineData("too-many-before-deduplication")]
    [InlineData("repeated-id")]
    [InlineData("decreasing-id")]
    public async Task Invalid_queries_close_before_reading(string invalid)
    {
        var store = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.ReadBoard);
        store.Release();
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        if (invalid != "unsigned")
        {
            await client.SignInAsync(Player);
        }

        int expectedReads = 0;
        switch (invalid)
        {
            case "unsigned":
                await client.SendAsync(Top(1));
                break;
            case "supplied-caller":
                await client.SendRawAsync("""
                    {"type":"leaderboard","requestId":1,"kind":"top","part":0,"last":true,"friendIds":[],"steamId":42}
                    """);
                break;
            case "playing":
                await client.SendAsync(new StartRoundMessage());
                await client.ReceiveAsync<RoundStartingMessage>(Timeout);
                await client.SendAsync(Top(1));
                Assert.Equal("protocolViolation", (await client.ReceiveAsync<RoundEndedMessage>(Timeout)).AbortReason);
                break;
            case "continuation-first":
                await client.SendAsync(Last(1));
                break;
            case "repeated-id" or "decreasing-id":
                await client.SendAsync(Top(2));
                await client.ReceiveAsync<LeaderboardPageMessage>(Timeout);
                expectedReads = 1;
                await client.SendAsync(Top(invalid == "repeated-id" ? 2 : 1));
                break;
            default:
                await client.SendAsync(First(1));
                await client.SendAsync(invalid switch
                {
                    "interleaved" => Top(2),
                    "new-id" => Last(2),
                    "repeated-part" => First(1),
                    "empty-final" => Last(1) with { FriendIds = [] },
                    _ => Last(1) with { FriendIds = Enumerable.Repeat(Player, 126).ToArray() },
                });
                break;
        }

        await AssertClosedAsync(client, RankedErrorCodes.ProtocolViolation);
        Assert.Equal(expectedReads, store.Reads);
    }

    [Fact]
    public async Task Parts_share_the_connection_message_limit()
    {
        await using var server = await TestServer.StartAsync(configure: o => o.MaxMessagesPerSecond = 1);
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        await client.SendAsync(First(1));
        await client.SendAsync(Last(1));
        await AssertClosedAsync(client, RankedErrorCodes.RateLimited);
    }

    [Fact]
    public async Task An_incomplete_query_expires_in_five_seconds_while_pings_continue()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        var timer = Stopwatch.StartNew();
        await client.SendAsync(First(1));
        var failure = await client.ReceiveAsync<ServerErrorMessage>(TimeSpan.FromSeconds(8));
        Assert.Equal(RankedErrorCodes.ProtocolViolation, failure.Code);
        Assert.InRange(timer.Elapsed, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(8));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
    }

    [Fact]
    public async Task Replacement_during_a_read_discards_both_its_reply_and_the_partial_request()
    {
        var store = new GatedRoundStore(new InMemoryRoundStore(), GatedOperation.ReadBoard);
        await using var server = await TestServer.StartAsync(roundStore: store);
        await using var old = await RawRankedClient.ConnectAsync(server.Port);
        await old.SignInAsync(Player);
        await using var replacement = await RawRankedClient.ConnectAsync(server.Port);
        try
        {
            await old.SendAsync(Top(1));
            await store.Entered.WaitAsync(Timeout);
            await old.SendAsync(First(2));
            await AssertBusyStartAsync(old);
            await replacement.SignInAsync(Player);
            await AssertClosedAsync(old, RankedErrorCodes.Replaced);
            await replacement.SendAsync(First(1));
            await AssertBusyStartAsync(replacement);
        }
        finally
        {
            store.Release();
        }

        await replacement.SendAsync(Last(1));
        var response = await replacement.ReceiveAsync<LeaderboardPageMessage>(Timeout);
        Assert.Equal((1, RankedLeaderboardKinds.Friends), (response.RequestId, response.Kind));
        Assert.Equal(2, store.Reads);
    }

    private static async Task AssertBusyStartAsync(RawRankedClient client)
    {
        await client.SendAsync(new StartRoundMessage());
        Assert.Equal(RankedErrorCodes.Busy, (await client.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
    }

    private static async Task<ServerErrorMessage> AssertClosedAsync(RawRankedClient client, string code)
    {
        var error = await client.ReceiveAsync<ServerErrorMessage>(Timeout);
        Assert.Equal(code, error.Code);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, await client.WaitForCloseAsync(Timeout));
        return error;
    }

    private static HelloMessage Hello() => new()
    {
        ProtocolVersion = RankedProtocol.Version, BuildId = "integration-test", ProtectionStatus = "none",
        SteamId = Player, Ticket = Convert.ToHexStringLower(FakeIdentityVerifier.TicketFor(Player)),
    };

    private static LeaderboardMessage Top(int id) => new()
    {
        RequestId = id, Kind = RankedLeaderboardKinds.Top, Part = 0, Last = true, FriendIds = [],
    };

    private static LeaderboardMessage First(int id) => new()
    {
        RequestId = id, Kind = RankedLeaderboardKinds.Friends, Part = 0, Last = false,
        FriendIds = Enumerable.Repeat(Player, RankedProtocol.MaxFriendIdsPerPart).ToArray(),
    };

    private static LeaderboardMessage Last(int id) => new()
    {
        RequestId = id, Kind = RankedLeaderboardKinds.Friends, Part = 1, Last = true, FriendIds = [Player],
    };

    private sealed class Standings : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
        private string DatabasePath => Path.Combine(_directory.FullName, "ranked.db");
        public RankedStore Store { get; }

        public Standings(Func<long>? availableFreeBytes = null)
        {
            var database = new RankedDatabase(DatabasePath);
            database.Initialize();
            Store = availableFreeBytes is null
                ? new RankedStore(database)
                : new RankedStore(database) { AvailableFreeBytes = availableFreeBytes };
        }

        public void Seed(ulong[] ids) =>
            StoredRounds.SeedTiedScores(Store, ids, new DateTimeOffset(2026, 1, 2, 3, 4, 5, 678, TimeSpan.Zero));

        public void Admin(string command, ulong id) => Assert.Equal(0,
            AdminCommand.Run([command, id.ToString(CultureInfo.InvariantCulture)], DatabasePath, TextWriter.Null, TextWriter.Null));

        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class UnavailableStore(bool duringSignIn) : IRoundStore
    {
        public Admission? CheckIn(ulong steamId, DateTimeOffset now, Func<bool> canAdmit) =>
            duringSignIn ? throw new IOException("private storage details") : canAdmit() ? new(false, null) : null;
        public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds) => throw new IOException("private storage details");
        public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc) => throw new NotSupportedException();
        public void Probe() { }
    }
}
