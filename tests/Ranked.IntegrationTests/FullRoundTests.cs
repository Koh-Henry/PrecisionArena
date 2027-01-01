using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

// Inside the namespace: PrecisionArena.RankedBot (the namespace) would otherwise hide the RankedBot class from a file-level using.
using PrecisionArena.RankedBot;

public class FullRoundTests
{
    private const ulong Player = 76561198000000001;
    private const ulong OtherPlayer = 76561198000000002;

    [Fact(Timeout = 150_000)]
    public async Task Committed_best_survives_restart()
    {
        Assert.Equal(3, RankedProtocol.Version);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "ranked.sqlite");
            var (savedRank, savedScore, otherScore) = await PlayAndStopAsync(path);

            var reopened = new RankedDatabase(path);
            using var lease = reopened.AcquireMaintenance();
            reopened.Initialize();
            await using var server = await TestServer.StartAsync(roundStore: new RankedStore(reopened));
            var (own, other) = await CheckStandingsAsync(server, Player, OtherPlayer);
            Assert.Equal(savedRank, own.Rank);
            Assert.Equal(savedScore, own.Score);
            Assert.Equal(otherScore, other.Score);
            Assert.Equal((other, own), await CheckStandingsAsync(server, OtherPlayer, Player));

            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(0, AdminCommand.Run(["stats"], path, output, error));
            Assert.Contains("completed=2 aborted=1", output.ToString());
            Assert.Contains("replays=3 eligible=2", output.ToString());
            int verifyAllExit = AdminCommand.Run(["verify", "all"], path, output, error);
            Assert.Equal(0, verifyAllExit);
            Assert.Contains("checked=3 failed=0", output.ToString());
            Assert.Empty(error.ToString());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<(LeaderboardEntryDto Own, LeaderboardEntryDto Other)> CheckStandingsAsync(
        TestServer server, ulong caller, ulong friend)
    {
        var clock = new StopwatchClock();
        using var connection = new RankedConnection(new WebSocketRankedTransport(clock));
        var welcome = await connection.SignInAsync(server.Endpoint, new FakeSteamIdentity(caller), "restart", "none", default);
        var board = new LeaderboardClient(connection);
        var top = await ReadAsync(board, friends: null);
        var friends = await ReadAsync(board, [friend]);

        Assert.Equal(2, top.Entries.Length);
        var own = Assert.Single(top.Entries, entry => entry.SteamId == caller);
        var other = Assert.Single(top.Entries, entry => entry.SteamId == friend);
        Assert.Equal(own, top.YourEntry);
        Assert.Equal(own, friends.YourEntry);
        Assert.Equal(other, Assert.Single(friends.Entries));
        Assert.Equal(own.Rank, welcome.Best!.Rank);
        Assert.Equal(own.Score, welcome.Best.Score);
        return (own, other);
    }

    private static async Task<BoardReply> ReadAsync(LeaderboardClient board, ulong[]? friends)
    {
        board.Begin(friends);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        BoardReply? reply;
        while ((reply = board.Pump()) is null)
        {
            await Task.Delay(10, timeout.Token);
        }

        Assert.False(reply.Busy);
        return reply;
    }

    private static async Task<(int Rank, int Score, int OtherScore)> PlayAndStopAsync(string path)
    {
        var database = new RankedDatabase(path);
        using var lease = database.AcquireMaintenance();
        database.Initialize();
        await using var server = await TestServer.StartAsync(roundStore: new RankedStore(database));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(125));
        var reports = await Task.WhenAll(
            new RankedBot(server.Endpoint, new FakeSteamIdentity(Player), new BotOptions(Seed: 1)).PlayRoundAsync(timeout.Token),
            new RankedBot(server.Endpoint, new FakeSteamIdentity(OtherPlayer), new BotOptions(Seed: 2, UseChannel: false)).PlayRoundAsync(timeout.Token));
        Assert.Equal((RankedTransports.Channel, RankedTransports.Wss), (reports[0].Transport, reports[1].Transport));
        Assert.All(reports, report => Assert.Equal("completed", report.Result.Terminal));

        // Capture the standing once both scores count. An abort must survive too, without replacing the best.
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        var saved = (await client.SignInAsync(Player)).Best!;
        Assert.Equal(reports[0].Result.Score, saved.Score);
        await client.SendAsync(new StartRoundMessage());
        var start = await client.ReceiveAsync<RoundStartingMessage>(TimeSpan.FromSeconds(5));
        await client.SendAsync(new StopRoundMessage { RoundId = start.RoundId, Reason = RankedStopReasons.Restart });
        var abort = await client.ReceiveAsync<RoundEndedMessage>(TimeSpan.FromSeconds(5));
        Assert.Equal((start.RoundId, "aborted", "restart"), (abort.RoundId, abort.Terminal, abort.AbortReason));
        Assert.False(abort.NewBest);
        Assert.Null(abort.Rank);
        return (saved.Rank, saved.Score, reports[1].Result.Score);
    }

    [Fact(Timeout = 150_000)]
    public async Task Withdrawal_leaves_the_other_round_playable()
    {
        await using var server = await TestServer.StartAsync();
        await using var client = await RawRankedClient.ConnectAsync(server.Port);
        await client.SignInAsync(Player);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(125));
        var bot = new RankedBot(server.Endpoint, new FakeSteamIdentity(OtherPlayer), new BotOptions(Seed: 2));
        var playing = bot.PlayRoundAsync(timeout.Token);

        var deadline = TimeSpan.FromSeconds(5);
        await client.SendAsync(new StartRoundMessage());
        var start = await client.ReceiveAsync<RoundStartingMessage>(deadline);
        await client.ReceiveAsync<TargetSpawnedMessage>(deadline);
        using var overlap = new CancellationTokenSource(deadline);
        while (server.RunningRounds != 2)
        {
            await Task.Delay(10, overlap.Token);
        }

        server.Verifier.Withdraw(Player, "NoLicenseOrExpired");
        RankedServerMessage message;
        do
        {
            message = await client.ReceiveAsync<RankedServerMessage>(deadline);
        } while (message is TargetSpawnedMessage or TargetChangedMessage);

        var ended = Assert.IsType<RoundEndedMessage>(message);
        var survivor = await playing;
        Assert.Equal((start.RoundId, "aborted", "steamInvalid"), (ended.RoundId, ended.Terminal, ended.AbortReason));
        Assert.Null(ended.Rank);
        Assert.False(ended.NewBest);
        Assert.Equal(RankedTransports.Channel, survivor.Transport);
        Assert.Equal("completed", survivor.Result.Terminal);
        Assert.NotEqual(ended.RoundId, survivor.Result.RoundId);

        var records = server.Store.Snapshot();
        Assert.Equal(2, records.Count);
        Assert.Equal(Player, Assert.Single(records, r => r.Envelope.RoundId == ended.RoundId).Envelope.SteamId);
        Assert.Equal(OtherPlayer, Assert.Single(records, r => r.Envelope.RoundId == survivor.Result.RoundId).Envelope.SteamId);
        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }

    [Fact(Timeout = 150_000)]
    public async Task Two_bots_play_full_ranked_rounds_at_once_and_get_official_results()
    {
        await using var server = await TestServer.StartAsync();
        var reports = await Task.WhenAll(
            new RankedBot(server.Endpoint, new FakeSteamIdentity(Player), new BotOptions(Seed: 1)).PlayRoundAsync(default),
            new RankedBot(server.Endpoint, new FakeSteamIdentity(OtherPlayer), new BotOptions(Seed: 2)).PlayRoundAsync(default));
        var records = server.Store.Snapshot();
        Assert.Equal(2, records.Count);
        Assert.NotEqual(reports[0].Result.RoundId, reports[1].Result.RoundId);
        foreach (var (player, r) in new[] { (Player, reports[0]), (OtherPlayer, reports[1]) })
        {
            Assert.Equal(("Ranked", "completed"), (r.Result.Origin, r.Result.Terminal));
            Assert.Equal(100 * r.Result.Hits, r.Result.Score);
            Assert.True(r.Result.Hits >= 60, $"hits {r.Result.Hits}");
            Assert.Equal(r.ShotsFired, r.ShotsHit);          // loopback: every shot at the shown target is accepted
            Assert.Empty(r.Rejections);
            Assert.Equal(RankedTransports.Channel, r.Transport);
            Assert.Equal(0, r.Display.LateChanges);

            var record = Assert.Single(records, saved => saved.Envelope.SteamId == player);
            var result = r.Result;
            Assert.Equal(result.RoundId, record.Envelope.RoundId);
            Assert.Equal(r.Transport, record.Envelope.Transport);
            Assert.Equal(RoundState.Completed, record.Envelope.End.Terminal);
            Assert.Equal(RoundState.Completed, record.Replay.Terminal.State);
            Assert.Equal(new ReplayResult(result.Hits, result.Misses, result.Expired, result.Rejected, result.Score,
                result.AccuracyBasisPoints, result.MedianAcquisitionTicks, result.MeanAcquisitionTicksX1000), record.Replay.Result);
        }

        Assert.Empty(StoredRounds.AuditFailures(server.Store));
    }
}
