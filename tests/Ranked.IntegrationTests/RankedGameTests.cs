using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.RankedBot;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public sealed class RankedGameTests : IDisposable
{
    private const ulong Player = 76561198000000001;
    private const ulong Friend = Player + 1;
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private string DatabasePath => Path.Combine(_directory.FullName, "ranked.sqlite");

    [Fact(Timeout = 150_000)]
    public async Task Game_waits_for_durable_end_then_refreshes()
    {
        await WithHostAsync(GatedOperation.Save, async (server, store) =>
        {
            var environment = new LoopbackRankedEnvironment(server, Player);
            await using var app = new RankedCoordinator(environment, new StopwatchClock(), () => "check_unavailable");
            long roundId = await PlayWithoutInputAsync(app, environment);

            await PumpUntilAsync(app, () => store.Entered.IsCompleted && app.Round.Waiting, timeoutSeconds: 120);
            Assert.Null(app.Official);
            Assert.True(app.Round.Waiting);
            Assert.False(app.Round.CanShoot);
            VerifyRecords(completed: 0, aborted: 0);
            store.Release();

            await PumpUntilAsync(app, () => app.View != RankedView.Round);
            Assert.Equal(RankedView.Official, app.View);
            Assert.True(app.Official!.Settlement.NewBest);
            Assert.Equal(1, app.Official.Settlement.Rank);
            Assert.Equal(0, app.Official.Result.Score);
            Assert.Equal(roundId, app.Official.Result.RoundId);
            Assert.Equal(roundId, app.Official.Settlement.RoundId);
            Assert.Equal(RankedTerminals.Completed, app.Official.Result.Terminal);

            Assert.False(app.RequiresReconnect);
            app.ShowBoard();
            await CheckTopAsync(app);
            Assert.Equal(2, store.Reads);
            Assert.Equal(1, store.Submissions);
        });

        // A new host and a new connection. Hold Top so the login summary must come from welcome.
        await WithHostAsync(GatedOperation.ReadBoard, async (server, store) =>
        {
            await using var app = new RankedCoordinator(new LoopbackRankedEnvironment(server, Player), new StopwatchClock(), "none");
            app.Open();
            await PumpUntilAsync(app, () => app.View == RankedView.Lobby && store.Entered.IsCompleted);
            Assert.True(app.Lobby.Loading);
            Assert.Equal(new BestEntryDto { Rank = 1, Score = 0, Misses = 0 }, app.Lobby.Best);
            store.Release();
            await CheckTopAsync(app);
        });
        VerifyRecords(completed: 1, aborted: 0);
        using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DatabasePath};Mode=ReadOnly;Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT protection_status FROM rounds";
        Assert.Equal("check_unavailable", command.ExecuteScalar());
    }

    [Fact(Timeout = 150_000)]
    public async Task Unconfirmed_disconnect_never_submits_again()
    {
        await WithHostAsync(null, async (server, store) =>
        {
            var environment = new LoopbackRankedEnvironment(server, Player, holdTerminal: true);
            await using var app = new RankedCoordinator(environment, new StopwatchClock(), "none");
            long roundId = await PlayWithoutInputAsync(app, environment);

            await PumpUntilAsync(app, () => environment.HeldTerminal is not null && app.Round.Waiting, timeoutSeconds: 120);
            Assert.Equal(roundId, environment.HeldTerminal!.RoundId);
            Assert.Equal(RankedTerminals.Completed, environment.HeldTerminal.Terminal);
            Assert.Null(app.Official);
            Assert.True(app.Round.Waiting);
            environment.Disconnect();
            Assert.True(app.RequiresReconnect);

            await PumpUntilAsync(app, () => app.View != RankedView.Round);
            Assert.Equal(RankedView.Problem, app.View);
            Assert.Equal(1, store.Submissions);
            Assert.Null(app.Official);
            Assert.Equal("Result unconfirmed", app.Notice!.Title);

            app.Open();
            await CheckTopAsync(app);
            Assert.Equal(2, store.CheckIns);
            Assert.Equal(1, store.Submissions);
        });
        VerifyRecords(completed: 1, aborted: 0);
    }

    [Fact(Timeout = 30_000)]
    public async Task Wss_abort_returns_to_the_lobby_without_an_official_result()
    {
        await WithHostAsync(null, async (server, store) =>
        {
            var environment = new LoopbackRankedEnvironment(server, Player, useChannel: false);
            await using var app = new RankedCoordinator(environment, new StopwatchClock(), "none");
            app.Open();
            await PumpUntilAsync(app, () => app.View == RankedView.Lobby && app.Lobby.CanPlay);
            Assert.True(app.Play());
            await PumpUntilAsync(app, () => app.Round.Phase == SessionPhase.Countdown);
            app.Interrupt(StopReason.FocusLoss);
            await PumpUntilAsync(app, () => app.View != RankedView.Round);
            Assert.Equal(RankedView.Lobby, app.View);
            Assert.Contains("lost focus", app.Notice!.Title);
            Assert.Null(app.Official);
            await PumpUntilAsync(app, () => app.Lobby.CanPlay);
            Assert.Empty(app.Lobby.Entries);
            Assert.Null(app.Lobby.Best);
            Assert.Equal(1, store.Submissions);
        });
        VerifyRecords(completed: 0, aborted: 1);
    }

    [Fact(Timeout = 30_000)]
    public async Task Channel_bound_friends_excludes_self_but_preserves_the_callers_global_best()
    {
        var database = new RankedDatabase(DatabasePath);
        using var lease = database.AcquireMaintenance();
        database.Initialize();
        var store = new RankedStore(database);
        var round = RankedRecordSerializer.Deserialize(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "ranked_rounds", "completed_with_charges.json")));
        var now = DateTimeOffset.UtcNow;
        // A tie makes the friend's global rank observable even when only that row is shown.
        foreach (var (id, roundId) in new[] { (Player, 1L), (Friend, 2L) })
        {
            var envelope = round.Envelope with
            {
                SteamId = id,
                RoundId = roundId,
                Shots = round.Envelope.Shots.Select(shot => shot with { ClaimedRoundId = roundId }).ToArray(),
            };
            store.CheckIn(id, now);
            store.Save(round with { Envelope = envelope }, now);
        }

        await using var server = await TestServer.StartAsync(roundStore: store);
        var environment = new LoopbackRankedEnvironment(server, Player, friends: [Player, Friend]);
        await using var app = new RankedCoordinator(environment, new StopwatchClock(), "none");
        app.Open();
        await PumpUntilAsync(app, () => app.View == RankedView.Lobby && app.Lobby.CanPlay && environment.Bound);
        Assert.Equal(2, app.Lobby.Entries.Length);
        app.Select(RankedLeaderboardKinds.Friends);
        await PumpUntilAsync(app, () => app.Lobby.CanPlay);
        Assert.True(environment.Bound);
        Assert.Equal(RankedLeaderboardKinds.Friends, app.Lobby.Kind);
        var friend = Assert.Single(app.Lobby.Entries);
        Assert.Equal((Friend, 2), (friend.SteamId, friend.Rank));
        Assert.Equal("Friend", app.Lobby.Name(Friend));
        Assert.Equal(new BestEntryDto { Rank = 1, Score = 1100, Misses = 3 }, app.Lobby.Best);
        VerifyRecords(completed: 2, aborted: 0);
    }

    private static async Task<long> PlayWithoutInputAsync(RankedCoordinator app, LoopbackRankedEnvironment environment)
    {
        app.Open();
        await PumpUntilAsync(app, () => app.View == RankedView.Lobby && app.Lobby.CanPlay && environment.Bound);
        Assert.Empty(app.Lobby.Entries);
        Assert.Null(app.Lobby.Best);
        Assert.True(app.Play());
        await PumpUntilAsync(app, () => app.Round.Phase != SessionPhase.Preparing);
        Assert.Equal(SessionPhase.Countdown, app.Round.Phase);
        Assert.True(app.Round.CountdownSeconds > 0);
        Assert.False(app.Round.CanShoot);
        await PumpUntilAsync(app, () => app.Round.CanShoot);
        return app.Round.Presented!.RoundId;
    }

    private static async Task CheckTopAsync(RankedCoordinator app)
    {
        await PumpUntilAsync(app, () => app.View == RankedView.Lobby && app.Lobby.CanPlay);
        Assert.Null(app.Official);
        Assert.Equal(RankedLeaderboardKinds.Top, app.Lobby.Kind);
        Assert.Equal(new BestEntryDto { Rank = 1, Score = 0, Misses = 0 }, app.Lobby.Best);
        var row = Assert.Single(app.Lobby.Entries);
        Assert.Equal((Player, 1, 0, 0), (row.SteamId, row.Rank, row.Score, row.Misses));
    }

    private static async Task PumpUntilAsync(RankedCoordinator app, Func<bool> reached, int timeoutSeconds = 15)
    {
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        while (true)
        {
            app.Pump();
            if (reached()) return;
            Assert.Null(app.Official);
            Assert.True(app.View != RankedView.Problem, app.Notice?.Title);
            await Task.Delay(10, watchdog.Token);
        }
    }

    private async Task WithHostAsync(GatedOperation? hold, Func<TestServer, GatedRoundStore, Task> run)
    {
        var database = new RankedDatabase(DatabasePath);
        using var lease = database.AcquireMaintenance();
        database.Initialize();
        var store = new GatedRoundStore(new RankedStore(database), hold ?? GatedOperation.Save);
        if (hold is null) store.Release();
        await using var server = await TestServer.StartAsync(roundStore: store);
        try
        {
            await run(server, store);
        }
        finally
        {
            store.Release();
        }
    }

    private void VerifyRecords(int completed, int aborted)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, AdminCommand.Run(["stats"], DatabasePath, output, error));
        Assert.Contains($"completed={completed} aborted={aborted}", output.ToString());
        Assert.Contains($"replays={completed + aborted} eligible={completed}", output.ToString());
        Assert.Equal(0, AdminCommand.Run(["verify", "all"], DatabasePath, output, error));
        Assert.Contains($"checked={completed + aborted} failed=0", output.ToString());
        Assert.Empty(error.ToString());
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
