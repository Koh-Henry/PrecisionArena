using System.Linq;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class ServerStatsTests
{
    [Fact]
    public void A_snapshot_counts_since_the_last_and_resets()
    {
        var stats = new ServerStats();
        stats.SignInFailed();
        stats.SignInFailed();
        stats.ConnectionRefused();
        stats.RoundStarted();
        stats.RoundStarted();
        stats.RoundStarted();
        stats.RoundEnded(completed: true);
        stats.RoundEnded(completed: false);
        stats.SaveFailed();
        stats.SaveFailed();
        stats.LateRejection();
        stats.Rtt(20_000);

        var first = stats.TakeSnapshot(connections: 7);
        var second = stats.TakeSnapshot(connections: 5);

        Assert.Equal((7, 1, 2, 3, 1, 1, 1), (first.Connections, first.ConnectionsRefused, first.SignInFailures, first.RoundsStarted, first.RoundsCompleted, first.RoundsAborted, first.LateRejections));
        Assert.Equal(20.0, first.RttP50Ms);
        Assert.Equal(2, first.SaveFailures);
        Assert.Equal(new ServerStatsSnapshot(5, 0, 0, 0, 0, 0, 0, 0, null, null), second);
    }

    [Fact]
    public void Rtt_percentiles_use_nearest_rank()
    {
        var stats = new ServerStats();
        foreach (int ms in Enumerable.Range(1, 100).Reverse())
        {
            stats.Rtt(ms * 1000L);
        }

        var snapshot = stats.TakeSnapshot(0);

        Assert.Equal((50.0, 95.0), (snapshot.RttP50Ms, snapshot.RttP95Ms));
    }

    [Fact]
    public void Rtt_samples_past_the_cap_are_dropped()
    {
        var stats = new ServerStats();
        for (int i = 0; i < ServerStats.MaxRttSamples; i++)
        {
            stats.Rtt(1000);
        }

        for (int i = 0; i < 1000; i++)
        {
            stats.Rtt(1_000_000_000);
        }

        var snapshot = stats.TakeSnapshot(0);

        Assert.Equal((1.0, 1.0), (snapshot.RttP50Ms, snapshot.RttP95Ms));
    }

    [Fact]
    public void A_snapshot_with_no_samples_has_no_percentiles()
    {
        var snapshot = new ServerStats().TakeSnapshot(0);

        Assert.Null(snapshot.RttP50Ms);
        Assert.Null(snapshot.RttP95Ms);
    }

    [Fact]
    public async System.Threading.Tasks.Task A_snapshot_taken_while_events_arrive_loses_and_double_counts_none()
    {
        var stats = new ServerStats();
        const int Events = 20_000;
        var writers = Enumerable.Range(0, 4).Select(_ => System.Threading.Tasks.Task.Run(() =>
        {
            for (int i = 0; i < Events; i++)
            {
                stats.RoundStarted();
            }
        })).ToArray();
        int total = 0;
        while (!writers.All(w => w.IsCompleted))
        {
            total += stats.TakeSnapshot(0).RoundsStarted;
        }

        await System.Threading.Tasks.Task.WhenAll(writers);
        total += stats.TakeSnapshot(0).RoundsStarted;

        Assert.Equal(4 * Events, total);
    }
}
