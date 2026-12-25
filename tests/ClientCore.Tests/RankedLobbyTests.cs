using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;
using Xunit;
using static PrecisionArena.ClientCore.Tests.ScriptedRankedEnvironment;

namespace PrecisionArena.ClientCore.Tests;

public sealed class RankedLobbyTests
{
    private static readonly BestEntryDto LoginBest = new() { Score = 800, Misses = 4, Rank = 1175 };

    [Fact]
    public async Task Last_selection_wins_without_mixed_rows()
    {
        int personas = 0;
        int lookups = 0;
        var late = new TaskCompletionSource<string?>();
        var environment = new ScriptedRankedEnvironment
        {
            Friends = _ =>
            {
                lookups++;
                return Task.FromResult<ulong[]>([42]);
            },
            Name = (id, _) => id == Player && ++personas == 1 ? late.Task : Task.FromResult<string?>(" \nPilot\t "),
        };
        await using var app = new RankedCoordinator(environment, new FakeClock(), "none");
        var server = await environment.OpenLobbyAsync(app, LoginBest);
        var top = await QueryAsync(server);
        var lobby = app.Lobby;
        Assert.Equal("top", lobby.Kind);
        Assert.Equal(Player, lobby.SteamId);
        Assert.Equal(LoginBest, lobby.Best);
        Assert.True(lobby.Loading);
        Assert.False(lobby.CanPlay);
        Assert.Null(lobby.PingMs);
        Assert.Equal("Player · 0001", lobby.Name(Player));
        Assert.Equal(0, lookups);

        app.Select("friends");
        app.Refresh();
        app.Select("top");
        app.Select("friends");
        app.Pump();
        Assert.Equal("friends", lobby.Kind);
        Assert.Contains("Friends", lobby.Status);
        Assert.True(lobby.Loading);
        Assert.False(lobby.CanPlay);
        server.Deliver(Page(top, [Row(1, 1)]));
        app.Pump();
        var friends = await QueryAsync(server);
        late.SetResult("stale");
        server.Deliver(new PingMessage { PingId = 8, RttMs = 31 });
        Assert.IsType<PongMessage>(await server.NextSentAsync());
        app.Pump();

        Assert.Equal(["top", "friends"], server.Sent.OfType<LeaderboardMessage>().Select(m => m.Kind));
        Assert.Equal(1, lookups);
        Assert.Equal(31, lobby.PingMs);
        Assert.Equal("Pilot", lobby.Name(Player));
        Assert.Equal("Player · 0001", lobby.Name(1));
        Assert.Equal(LoginBest, lobby.Best);
        Assert.Empty(lobby.Entries);
        Assert.False(lobby.CanPlay);

        server.Deliver(Page(friends, [Row(42, 505)], Row(Player, 1001)));
        app.Pump();
        Assert.Equal(505, Assert.Single(lobby.Entries).Rank);
        Assert.Equal(1001, lobby.Best!.Rank);
        Assert.True(lobby.CanPlay);
        Assert.False(lobby.Loading);
    }

    [Fact]
    public async Task Friends_are_a_bounded_global_filter()
    {
        ulong[] sortedOthers = Enumerable.Range(1, 273).Select(n => (ulong)n).ToArray();
        var environment = new ScriptedRankedEnvironment
        {
            Friends = _ => Task.FromResult<ulong[]>([Player, 23, .. sortedOthers.Reverse(), Player, 9]),
        };
        await using var app = new RankedCoordinator(environment, new FakeClock(), "none");
        var server = await environment.OpenLobbyAsync(app);
        var top = await QueryAsync(server);
        server.Deliver(Page(top, []));
        app.Pump();
        app.Select("friends");
        app.Pump();
        var first = await QueryAsync(server);
        var last = await QueryAsync(server);
        Assert.Equal(("friends", 0, false), (first.Kind, first.Part, first.Last));
        Assert.Equal((first.RequestId, 1, true), (last.RequestId, last.Part, last.Last));
        Assert.Equal(sortedOthers.Take(250), first.FriendIds.Concat(last.FriendIds));
        var rows = Enumerable.Range(1, 250).Select(i => Row((ulong)i, 1000 + i)).ToArray();
        var own = Row(Player, 2500);
        var lobby = app.Lobby;
        for (int page = 0; page < 12; page++)
        {
            server.Deliver(Page(first, rows[(page * 20)..((page + 1) * 20)], own, page, false));
            app.Pump();
            Assert.Empty(lobby.Entries);
            Assert.Null(lobby.Best);
            Assert.False(lobby.CanPlay);
        }
        server.Deliver(Page(first, rows[240..], own, 12));
        app.Pump();
        Assert.Equal("Showing 250 of 273 friends", lobby.FriendNote);
        Assert.Equal(1001, lobby.Entries[0].Rank);
        Assert.Equal(rows, lobby.Entries);
        Assert.Equal(2500, lobby.Best!.Rank);
        Assert.True(lobby.CanPlay);
    }

    [Fact]
    public async Task Only_a_complete_snapshot_replaces_the_summary_and_rows_and_there_is_no_polling()
    {
        var clock = new FakeClock();
        var environment = new ScriptedRankedEnvironment();
        await using var app = new RankedCoordinator(environment, clock, "none");
        var server = await environment.OpenLobbyAsync(app, LoginBest);
        var top = await QueryAsync(server);
        var lobby = app.Lobby;
        var own = Row(Player, 1001);
        var rows = Enumerable.Range(1, 100).Select(i => Row((ulong)i, i)).ToArray();
        for (int i = 0; i < 4; i++)
        {
            server.Deliver(Page(top, rows[(20 * i)..(20 * (i + 1))], own, i, false));
        }
        app.Pump();
        Assert.Empty(lobby.Entries);
        Assert.Equal(LoginBest, lobby.Best);

        clock.NowMicroseconds = 5_000_000;
        server.Deliver(Page(top, rows[80..], own, 4));
        app.Pump();
        Assert.Equal(rows, lobby.Entries);
        Assert.Equal(new BestEntryDto { Score = 1100, Misses = 3, Rank = 1001 }, lobby.Best);
        Assert.True(lobby.CanPlay);
        clock.NowMicroseconds = 90_000_000;
        app.Pump();
        server.Deliver(new PingMessage { PingId = 10, RttMs = 0 });
        Assert.IsType<PongMessage>(await server.NextSentAsync());
        app.Pump();
        Assert.Equal(0, lobby.PingMs);

        app.Refresh();
        Assert.False(lobby.CanPlay);
        app.Pump();
        var refresh = await QueryAsync(server);
        Assert.True(refresh.RequestId > top.RequestId);
        var promoted = Row(Player, 1);
        server.Deliver(Page(refresh, [promoted], promoted));
        app.Pump();
        Assert.Equal(promoted, Assert.Single(lobby.Entries));
        Assert.Equal(1, lobby.Best!.Rank);
        app.Refresh();
        app.Pump();
        server.Deliver(Page(await QueryAsync(server), []));
        app.Pump();
        Assert.Empty(lobby.Entries);
        Assert.Null(lobby.Best);
        Assert.Equal("No ranked rounds yet", lobby.Status);
        Assert.True(lobby.CanPlay);
    }

    [Fact]
    public async Task An_unavailable_list_is_distinct_from_an_empty_filter_with_a_real_reply()
    {
        int lookups = 0;
        var environment = new ScriptedRankedEnvironment
        {
            Friends = _ => ++lookups == 1
                ? Task.FromException<ulong[]>(new InvalidOperationException("private Steam detail"))
                : Task.FromResult<ulong[]>([]),
        };
        await using var app = new RankedCoordinator(environment, new FakeClock(), "none");
        var server = await environment.OpenLobbyAsync(app);
        var top = await QueryAsync(server);
        server.Deliver(Page(top, [Row(1, 1)]));
        app.Pump();
        app.Select("friends");
        app.Pump();
        Assert.Equal("Steam friends unavailable", app.Lobby.Status);
        Assert.Empty(app.Lobby.Entries);
        Assert.True(app.Lobby.CanPlay);
        app.Select("top");
        app.Pump();
        var again = await QueryAsync(server);
        Assert.Equal("top", again.Kind);
        server.Deliver(Page(again, []));
        app.Pump();
        app.Select("friends");
        app.Pump();
        var friends = await QueryAsync(server);
        Assert.Equal("friends", friends.Kind);
        Assert.Empty(friends.FriendIds);
        server.Deliver(Page(friends, [], Row(Player, 8)));
        app.Pump();
        Assert.Equal("No friends have ranked yet", app.Lobby.Status);
        Assert.Equal(8, app.Lobby.Best!.Rank);
        Assert.True(app.Lobby.CanPlay);
    }

    [Fact]
    public async Task Busy_retains_only_the_matching_tabs_last_complete_snapshot()
    {
        var environment = new ScriptedRankedEnvironment();
        await using var app = new RankedCoordinator(environment, new FakeClock(), "none");
        var server = await environment.OpenLobbyAsync(app);
        var top = await QueryAsync(server);
        var own = Row(Player, 1);
        server.Deliver(Page(top, [own], own));
        app.Pump();

        app.Select("friends");
        app.Pump();
        var friends = await QueryAsync(server);
        server.Deliver(new LeaderboardBusyMessage { RequestId = top.RequestId });
        app.Pump();
        Assert.True(app.Lobby.Loading);
        server.Deliver(new LeaderboardBusyMessage { RequestId = friends.RequestId });
        app.Pump();
        Assert.Empty(app.Lobby.Entries);
        Assert.Equal("Leaderboard busy. Try Refresh.", app.Lobby.Status);
        Assert.True(app.Lobby.CanPlay);

        app.Refresh();
        app.Pump();
        server.Deliver(Page(await QueryAsync(server), []));
        app.Pump();
        Assert.Null(app.Lobby.Best);
        app.Select("top");
        app.Pump();
        server.Deliver(new LeaderboardBusyMessage { RequestId = (await QueryAsync(server)).RequestId });
        app.Pump();
        Assert.Equal(own, Assert.Single(app.Lobby.Entries));
        Assert.Equal(1, app.Lobby.Best!.Rank);
        Assert.Equal("Leaderboard busy. Try Refresh.", app.Lobby.Status);
        Assert.True(app.Lobby.CanPlay);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("malformed")]
    [InlineData("replaced")]
    public async Task A_failed_board_closes_once_and_cannot_restart_the_trailing_selection(string reason)
    {
        var clock = new FakeClock { NowMicroseconds = 1000 };
        var environment = new ScriptedRankedEnvironment();
        await using var app = new RankedCoordinator(environment, clock, "none");
        var server = await environment.OpenLobbyAsync(app);
        var top = await QueryAsync(server);
        var lobby = app.Lobby;
        clock.NowMicroseconds += 4_999_999;
        app.Select("friends");
        var rows = Enumerable.Range(1, 20).Select(n => Row((ulong)n, n)).ToArray();
        server.Deliver(Page(top, rows, last: false));
        app.Pump();
        Assert.Equal(RankedView.Lobby, app.View);
        Assert.True(lobby.Loading);
        Assert.Empty(lobby.Entries);

        if (reason == "malformed")
            server.Deliver(Page(top, [Row(21, 21)], page: 2));
        else
            clock.NowMicroseconds++;
        if (reason == "replaced")
            server.Deliver(new ServerErrorMessage { Code = "replaced", Message = "private server detail" });
        app.Pump();
        Assert.Equal(RankedView.Problem, app.View);
        Assert.True(app.Notice!.Retry);
        Assert.DoesNotContain("private", app.Notice.Detail);
        if (reason == "replaced") Assert.Equal("Signed in elsewhere.", app.Notice.Title);
        Assert.False(lobby.CanPlay);
        app.Refresh();
        app.Pump();
        await app.DisposeAsync();
        Assert.Equal(1, environment.TransportDisposals);
        Assert.Single(server.Sent.OfType<LeaderboardMessage>());
        Assert.Equal(["start", "cancel", "shutdown"], environment.Lifecycle);
    }

    [Fact]
    public async Task A_stalled_friends_lookup_cannot_hold_Play_or_publish_after_a_retry()
    {
        var clock = new FakeClock();
        int lookups = 0;
        var delayed = new TaskCompletionSource<ulong[]>();
        CancellationToken first = default;
        var environment = new ScriptedRankedEnvironment
        {
            Friends = token =>
            {
                if (++lookups > 1) return Task.FromResult<ulong[]>([9]);
                first = token;
                return delayed.Task;
            },
        };
        await using var app = new RankedCoordinator(environment, clock, "none");
        var server = await environment.OpenLobbyAsync(app);
        server.Deliver(Page(await QueryAsync(server), []));
        app.Pump();
        app.Select("friends");
        app.Pump();
        clock.NowMicroseconds = 4_999_999;
        app.Pump();
        Assert.True(app.Lobby.Loading);
        Assert.False(app.Lobby.CanPlay);
        clock.NowMicroseconds++;
        app.Pump();
        Assert.Equal(RankedView.Lobby, app.View);
        Assert.Equal("Steam friends unavailable", app.Lobby.Status);
        Assert.True(first.IsCancellationRequested);
        Assert.True(app.Lobby.CanPlay);

        app.Refresh();
        app.Pump();
        var retry = await QueryAsync(server);
        Assert.Equal([9UL], retry.FriendIds);
        delayed.SetResult([12]);
        server.Deliver(Page(retry, [Row(9, 77)]));
        app.Pump();
        Assert.Equal(9UL, Assert.Single(app.Lobby.Entries).SteamId);
        Assert.True(app.Lobby.CanPlay);
    }

    [Fact]
    public async Task Repeat_refreshes_drain_the_superseded_query_before_starting_one_new_deadline()
    {
        var clock = new FakeClock();
        var environment = new ScriptedRankedEnvironment();
        await using var app = new RankedCoordinator(environment, clock, "none");
        var server = await environment.OpenLobbyAsync(app, LoginBest);
        var original = await QueryAsync(server);
        clock.NowMicroseconds = 4_999_999;
        for (int i = 0; i < 3; i++)
        {
            app.Refresh();
            app.Pump();
        }
        var old = Row(Player, 1);
        server.Deliver(Page(original, [old], old));
        app.Pump();
        var refresh = await QueryAsync(server);
        Assert.Equal("top", refresh.Kind);
        Assert.True(app.Lobby.Loading);
        Assert.Equal(LoginBest, app.Lobby.Best);
        Assert.Empty(app.Lobby.Entries);
        server.Deliver(new LeaderboardBusyMessage { RequestId = original.RequestId });
        clock.NowMicroseconds += 4_999_999;
        app.Pump();
        Assert.Equal(RankedView.Lobby, app.View);
        Assert.False(app.Lobby.CanPlay);
        server.Deliver(Page(refresh, [Row(77, 1)]));
        app.Pump();
        Assert.Equal(77UL, Assert.Single(app.Lobby.Entries).SteamId);
        Assert.True(app.Lobby.CanPlay);
        server.Deliver(new PingMessage { PingId = 3, RttMs = 10 });
        Assert.IsType<PongMessage>(await server.NextSentAsync());
    }

    [Fact]
    public async Task A_late_name_for_the_same_player_cannot_cross_tabs_or_attempts()
    {
        var topName = new TaskCompletionSource<string?>();
        var friendName = new TaskCompletionSource<string?>();
        var replacement = new TaskCompletionSource<string?>();
        var requests = new[] { topName, friendName, replacement };
        var tokens = new CancellationToken[3];
        int next = 0;
        var environment = new ScriptedRankedEnvironment
        {
            Friends = _ => Task.FromResult<ulong[]>([77]),
            Name = (id, token) =>
            {
                if (id != 77) return Task.FromResult<string?>(null);
                tokens[next] = token;
                return requests[next++].Task;
            },
        };
        await using var app = new RankedCoordinator(environment, new FakeClock(), "none");
        var server = await environment.OpenLobbyAsync(app);
        server.Deliver(Page(await QueryAsync(server), [Row(77, 1)]));
        app.Pump();
        Assert.Equal("Player · 0077", app.Lobby.Name(77));
        app.Select("friends");
        Assert.True(tokens[0].IsCancellationRequested);
        app.Pump();
        server.Deliver(Page(await QueryAsync(server), [Row(77, 9)]));
        app.Pump();
        topName.SetResult("Old view");
        app.Pump();
        Assert.Equal("Player · 0077", app.Lobby.Name(77));
        Assert.True(app.Lobby.CanPlay);

        var retired = app.Lobby;
        app.Leave();
        Assert.True(tokens[1].IsCancellationRequested);
        Assert.False(retired.CanPlay);
        var reconnect = await environment.OpenLobbyAsync(app);
        reconnect.Deliver(Page(await QueryAsync(reconnect), [Row(77, 1)]));
        app.Pump();
        int changes = 0;
        app.Changed += () => changes++;
        friendName.SetResult("Old attempt");
        await Task.Run(() => replacement.SetResult(" [b]Active\nname[/b] "));
        Assert.Equal("Player · 0077", app.Lobby.Name(77));
        Assert.Equal(0, changes);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (changes == 0)
        {
            await Task.Delay(1, timeout.Token);
            app.Pump();
        }
        Assert.Equal("[b]Activename[/b]", app.Lobby.Name(77));
        Assert.Equal(1, changes);
        Assert.Equal("Player · 0077", retired.Name(77));
    }

    [Fact]
    public async Task Slow_name_lookups_are_bounded_and_do_not_delay_Play()
    {
        int started = 0;
        var waiting = new TaskCompletionSource<string?>();
        var environment = new ScriptedRankedEnvironment
        {
            Name = (id, _) =>
            {
                if (id == Player) return Task.FromException<string?>(new InvalidOperationException("private detail"));
                started++;
                return waiting.Task;
            },
        };
        await using var app = new RankedCoordinator(environment, new FakeClock(), "none");
        var server = await environment.OpenLobbyAsync(app);
        var rows = Enumerable.Range(1, 20).Select(n => Row((ulong)n, n)).ToArray();
        server.Deliver(Page(await QueryAsync(server), rows));
        for (int i = 0; i < 10; i++) app.Pump();
        Assert.InRange(started, 1, 8);
        Assert.True(app.Lobby.CanPlay);
        Assert.Equal("Player · 0001", app.Lobby.Name(Player));
        waiting.SetResult("Resolved");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (app.Lobby.Name(20) != "Resolved")
        {
            await Task.Delay(1, timeout.Token);
            app.Pump();
        }
        Assert.Equal(20, started);
    }

    private static async Task<LeaderboardMessage> QueryAsync(FakeRankedTransport server) =>
        Assert.IsType<LeaderboardMessage>(await server.NextSentAsync());

    private static LeaderboardEntryDto Row(ulong id, int rank) => new()
    {
        SteamId = id, Rank = rank, Score = 1100, Misses = 3, AchievedUtc = "2026-01-02T03:04:05.678Z",
    };

    private static LeaderboardPageMessage Page(LeaderboardMessage query, LeaderboardEntryDto[] entries,
        LeaderboardEntryDto? own = null, int page = 0, bool last = true) => new()
    {
        Kind = query.Kind, RequestId = query.RequestId, BoardId = Welcome.BoardId,
        Page = page, Last = last, Entries = entries, YourEntry = own,
    };
}
