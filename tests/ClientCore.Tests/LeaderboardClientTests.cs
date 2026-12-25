using System;
using System.IO;
using System.Linq;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class LeaderboardClientTests
{
    [Fact]
    public void Session_pump_cannot_steal_pages()
    {
        var driver = RankedSessionDriver.InRound();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin(Ids(250));
        var entries = Ids(250).Select(n => Row(n, (int)n * 2)).ToArray();
        var own = Row(connection.Welcome!.SteamId, 501);

        // Deliberately interleave both consumers' messages, including a ping before either pump runs.
        driver.Transport.Deliver(Page(id, entries[..20], own, 0, false, "friends"));
        driver.Transport.Deliver(new PingMessage { PingId = 9, RttMs = 27 });
        driver.Transport.Deliver(RankedSessionDriver.Ended());
        for (int i = 1; i < 12; i++)
            driver.Transport.Deliver(Page(id, entries[(i * 20)..((i + 1) * 20)], own, i, false, "friends"));

        Assert.Equal(27, connection.LastRttMs);
        driver.PumpAt(RankedSessionDriver.StartingUs + 1);
        Assert.Equal(SessionPhase.Completed, driver.Session.Phase);
        Assert.Null(board.Pump());
        Assert.True(board.Pending);
        driver.Transport.Deliver(Page(id, entries[240..], own, 12, true, "friends"));
        driver.Session.Pump();
        var reply = Assert.IsType<BoardReply>(board.Pump());
        Assert.Equal(250, reply.Entries.Length);
        Assert.Equal(entries, reply.Entries);
        Assert.Equal((id, "friends", false, own), (reply.RequestId, reply.Kind, reply.Busy, reply.YourEntry));
        Assert.False(board.Pending);
        Assert.Null(board.Pump());
    }

    [Theory]
    [InlineData(100)]
    [InlineData(101)]
    public void Top_returns_one_complete_snapshot_then_can_clear_it(int ownRank)
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin(null);
        var sent = Assert.IsType<LeaderboardMessage>(Assert.Single(driver.SentSoFar()));
        Assert.Equal((id, "top", 0, true), (sent.RequestId, sent.Kind, sent.Part, sent.Last));
        Assert.Empty(sent.FriendIds);

        var entries = Ids(100).Select(n => Row(n, (int)n)).ToArray();
        var own = Row(connection.Welcome!.SteamId, ownRank);
        if (ownRank == 100)
            entries[99] = own;
        for (int i = 0; i < 5; i++)
            driver.Transport.Deliver(Page(id, entries[(i * 20)..((i + 1) * 20)], own with { }, i, i == 4));
        var reply = Assert.IsType<BoardReply>(board.Pump());
        Assert.Equal(entries, reply.Entries);
        Assert.Equal(own, reply.YourEntry);
        Assert.False(board.Pending);

        int refresh = board.Begin(null);
        Assert.True(refresh > id);
        driver.Transport.Deliver(Page(refresh, []));
        var empty = Assert.IsType<BoardReply>(board.Pump());
        Assert.Equal((refresh, "top", false), (empty.RequestId, empty.Kind, empty.Busy));
        Assert.Empty(empty.Entries);
        Assert.Null(empty.YourEntry);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99)]
    public void Top_cannot_end_early_when_the_caller_ranks_outside_the_first_100(int count)
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin(null);
        var own = Row(connection.Welcome!.SteamId, 101);
        var entries = Ids(count).Select(n => Row(n, (int)n)).ToArray();
        int lastPage = count / 20;
        for (int i = 0; i < lastPage; i++)
            driver.Transport.Deliver(Page(id, entries[(i * 20)..((i + 1) * 20)], own, i, false));
        driver.Transport.Deliver(Page(id, entries[(lastPage * 20)..], own, lastPage));
        Assert.Throws<InvalidDataException>(() => board.Pump());
    }

    [Fact]
    public void Empty_friends_can_report_a_caller_outside_the_first_100()
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin([]);
        var own = Row(connection.Welcome!.SteamId, 101);
        driver.Transport.Deliver(Page(id, [], own, kind: "friends"));
        var reply = Assert.IsType<BoardReply>(board.Pump());
        Assert.Empty(reply.Entries);
        Assert.Equal(own, reply.YourEntry);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(125, 1)]
    [InlineData(126, 2)]
    [InlineData(250, 2)]
    public void Friends_posts_ordered_parts_from_a_snapshot_and_busy_allows_retry(int count, int parts)
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        ulong[] ids = Ids(count);
        int id = board.Begin(ids);
        Array.Fill(ids, 0UL);
        Assert.True(id > 0);
        Assert.Throws<InvalidOperationException>(() => board.Begin(null));
        var sent = driver.SentSoFar().Select(Assert.IsType<LeaderboardMessage>).ToArray();
        Assert.Equal(parts, sent.Length);
        for (int part = 0; part < parts; part++)
        {
            var message = sent[part];
            Assert.Equal((id, "friends", part, part == parts - 1), (message.RequestId, message.Kind, message.Part, message.Last));
            Assert.Equal(Ids(count).Skip(part * 125).Take(125), message.FriendIds);
        }

        driver.Transport.Deliver(new LeaderboardBusyMessage { RequestId = id });
        driver.Session.Pump();
        var busy = Assert.IsType<BoardReply>(board.Pump());
        Assert.Equal((id, "friends", true), (busy.RequestId, busy.Kind, busy.Busy));
        Assert.Empty(busy.Entries);
        Assert.Null(busy.YourEntry);
        Assert.False(board.Pending);
        Assert.True(board.Begin(null) > id);
    }

    [Fact]
    public void Begin_requires_one_signed_in_owner_and_rejects_bad_filters_before_sending_any_part()
    {
        using var unsigned = RankedSessionDriver.NotSignedIn().Connection;
        Assert.Throws<InvalidOperationException>(() => new LeaderboardClient(unsigned).Begin(null));
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        Assert.Throws<InvalidOperationException>(() => new LeaderboardClient(connection));
        Assert.ThrowsAny<ArgumentException>(() => board.Begin(Ids(251)));
        Assert.ThrowsAny<ArgumentException>(() => board.Begin([.. Ids(125), 0]));
        Assert.False(board.Pending);
        Assert.Empty(driver.SentSoFar());
        driver.Transport.Close("closed");
        Assert.Throws<InvalidOperationException>(() => board.Begin(null));
    }

    [Theory]
    [InlineData("future page")]
    [InlineData("future busy")]
    [InlineData("busy after partial")]
    [InlineData("wrong board")]
    [InlineData("wrong kind")]
    [InlineData("repeated page")]
    [InlineData("skipped page")]
    [InlineData("empty tail")]
    [InlineData("duplicate player")]
    [InlineData("decreasing rank")]
    [InlineData("repeated rank")]
    [InlineData("changed own")]
    [InlineData("lost own")]
    [InlineData("outside filter")]
    public void Ignore_obsolete_but_reject_inconsistent_current_reply(string error)
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int old = board.Begin(null);
        driver.Transport.Deliver(Page(old, []));
        Assert.NotNull(board.Pump());
        var filter = Ids(21);
        int id = board.Begin(filter);
        filter[20] = 22;
        driver.Transport.Deliver(Page(old, []));
        driver.Transport.Deliver(new LeaderboardBusyMessage { RequestId = old });
        Assert.Null(board.Pump());
        Assert.True(board.Pending);
        var own = Row(connection.Welcome!.SteamId, 1001);
        driver.Transport.Deliver(Page(id, Ids(20).Select(n => Row(n, (int)n + 10)).ToArray(), own, 0, false, "friends"));
        Assert.Null(board.Pump());

        var last = Page(id, [Row(21, 31)], own, 1, true, "friends");
        driver.Transport.Deliver(error switch
        {
            "future page" => last with { RequestId = id + 1 },
            "future busy" => new LeaderboardBusyMessage { RequestId = id + 1 },
            "busy after partial" => new LeaderboardBusyMessage { RequestId = id },
            "wrong board" => last with { BoardId = "other" },
            "wrong kind" => last with { Kind = "top" },
            "repeated page" => last with { Page = 0 },
            "skipped page" => last with { Page = 2 },
            "empty tail" => last with { Entries = [] },
            "duplicate player" => last with { Entries = [Row(1, 31)] },
            "decreasing rank" => last with { Entries = [Row(21, 29)] },
            "repeated rank" => last with { Entries = [Row(21, 30)] },
            "changed own" => last with { YourEntry = own with { Misses = 7 } },
            "lost own" => last with { YourEntry = null },
            "outside filter" => last with { Entries = [Row(22, 31)] },
            _ => throw new ArgumentOutOfRangeException(nameof(error)),
        });
        Assert.Throws<InvalidDataException>(() => board.Pump());
    }

    [Theory]
    [InlineData("rank gap")]
    [InlineData("wrong caller")]
    [InlineData("conflicting rank")]
    [InlineData("missing caller")]
    [InlineData("missing own")]
    [InlineData("inconsistent own")]
    [InlineData("short non-final")]
    public void Reject_inconsistent_top_rows(string error)
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin(null);
        var own = Row(connection.Welcome!.SteamId, 1);
        driver.Transport.Deliver(error switch
        {
            "rank gap" => Page(id, [Row(1, 1), Row(2, 3)]),
            "wrong caller" => Page(id, [Row(1, 1)], Row(1, 1)),
            "conflicting rank" => Page(id, [Row(1, 1)], own),
            "missing caller" => Page(id, [], own),
            "missing own" => Page(id, [own]),
            "inconsistent own" => Page(id, [own], own with { Score = 0 }),
            "short non-final" => Page(id, [own], own, last: false),
            _ => throw new ArgumentOutOfRangeException(nameof(error)),
        });
        Assert.Throws<InvalidDataException>(() => board.Pump());
    }

    [Fact]
    public void Top_cannot_promise_more_than_100_rows()
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin(null);
        for (int i = 0; i < 5; i++)
        {
            var entries = Enumerable.Range(1 + 20 * i, 20).Select(rank => Row((ulong)rank, rank)).ToArray();
            driver.Transport.Deliver(Page(id, entries, page: i, last: false));
        }
        Assert.Throws<InvalidDataException>(() => board.Pump());
    }

    [Fact]
    public void A_queued_future_reply_cannot_be_claimed_by_a_later_request()
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin(null);
        driver.Transport.Deliver(Page(id, []));
        Assert.NotNull(board.Pump());
        driver.Transport.Deliver(Page(id + 1, [Row(1, 1)]));
        Assert.Throws<InvalidDataException>(() => board.Begin(null));
        Assert.Single(driver.SentSoFar());
    }

    [Fact]
    public void An_invalid_page_cannot_publish_partial_rows_while_disconnecting()
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin(null);
        var entries = Ids(20).Select(n => Row(n, (int)n)).ToArray();
        entries[1] = entries[0];
        driver.Transport.Deliver(Page(id, entries, last: false));
        driver.Transport.Deliver(Page(id, [Row(2, 2)], page: 1));
        Assert.Throws<InvalidDataException>(() => board.Pump());
        Assert.Null(board.Pump());
    }

    [Fact]
    public void Friends_cannot_promise_more_rows_than_distinct_ids_in_the_filter()
    {
        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin([.. Ids(20), 1]);
        var entries = Ids(20).Select(n => Row(n, (int)n)).ToArray();
        driver.Transport.Deliver(Page(id, entries, last: false, kind: "friends"));
        Assert.Throws<InvalidDataException>(() => board.Pump());
    }

    [Fact]
    public void A_closed_attempt_cannot_complete_a_new_connections_request()
    {
        var previous = RankedSessionDriver.SignedIn();
        using var oldConnection = previous.Connection;
        var previousBoard = new LeaderboardClient(oldConnection);
        int oldId = previousBoard.Begin(null);
        previous.Transport.Deliver(Page(oldId, Ids(20).Select(n => Row(n, (int)n)).ToArray(), last: false));
        Assert.Null(previousBoard.Pump());
        previous.Transport.Close("lost");

        var driver = RankedSessionDriver.SignedIn();
        using var connection = driver.Connection;
        var board = new LeaderboardClient(connection);
        int id = board.Begin(null);
        previous.Transport.Deliver(Page(oldId, [Row(21, 21)], page: 1));
        Assert.Null(previousBoard.Pump());
        Assert.Null(board.Pump());
        driver.Transport.Deliver(Page(id, []));
        Assert.Empty(Assert.IsType<BoardReply>(board.Pump()).Entries);
    }

    private static ulong[] Ids(int count) => Enumerable.Range(1, count).Select(n => (ulong)n).ToArray();

    private static LeaderboardEntryDto Row(ulong id, int rank) => new()
    {
        SteamId = id, Rank = rank, Score = 1100, Misses = 3, AchievedUtc = "2026-01-02T03:04:05.678Z",
    };

    private static LeaderboardPageMessage Page(int id, LeaderboardEntryDto[] entries, LeaderboardEntryDto? own = null,
        int page = 0, bool last = true, string kind = "top") => new()
    {
        RequestId = id, BoardId = "b", Kind = kind, Page = page, Last = last, Entries = entries, YourEntry = own,
    };
}
