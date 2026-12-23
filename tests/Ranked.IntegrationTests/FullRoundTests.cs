using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

// Inside the namespace: PrecisionArena.RankedBot (the namespace) would otherwise hide the RankedBot class from a file-level using.
using PrecisionArena.RankedBot;

public class FullRoundTests
{
    [Fact(Timeout = 150_000)]
    public async Task Two_bots_play_full_ranked_rounds_at_once_and_get_official_results()
    {
        await using var server = await TestServer.StartAsync();
        var reports = await Task.WhenAll(
            new RankedBot(server.Endpoint, new FakeSteamIdentity(76561198000000001), new BotOptions(Seed: 1)).PlayRoundAsync(default),
            new RankedBot(server.Endpoint, new FakeSteamIdentity(76561198000000002), new BotOptions(Seed: 2)).PlayRoundAsync(default));
        foreach (var r in reports)
        {
            Assert.Equal(("Ranked", "completed"), (r.Result.Origin, r.Result.Terminal));
            Assert.Equal(100 * r.Result.Hits, r.Result.Score);
            Assert.True(r.Result.Hits >= 60, $"hits {r.Result.Hits}");
            Assert.Equal(r.ShotsFired, r.ShotsHit);          // loopback: every shot at the shown target is accepted
            Assert.Empty(r.Rejections);
            Assert.Equal(RankedTransports.Channel, r.Transport);
            Assert.Equal(0, r.Display.LateChanges);
        }

        Assert.Equal(2, server.Store.Snapshot().Count);
        Assert.All(server.Store.Snapshot(), x => Assert.Equal(RankedTransports.Channel, x.Envelope.Transport));
        Assert.Empty(StoredRounds.AuditFailures(server.Store, 2));
        Assert.Equal(reports.Select(r => r.Result.Score).Order(), server.Store.Snapshot().Select(x => x.Replay.Result.Score).Order());

        await server.StopAsync();
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(AdminCli.Done, AdminCli.Run(["verify", "--all"], server.DatabasePath, output, error));
        Assert.EndsWith("2 ok, 0 failed, 0 from an older board", output.ToString().TrimEnd(), StringComparison.Ordinal);
    }
}
