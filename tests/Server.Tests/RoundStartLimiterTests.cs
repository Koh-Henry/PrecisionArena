using System;
using System.Linq;
using System.Threading.Tasks;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class RoundStartLimiterTests
{
    private const ulong Player = 76561198000000001;
    private const long IntervalUs = 3_000_000;

    private static RoundStartLimiter Drained(long nowUs)
    {
        var limiter = new RoundStartLimiter(10, 3000);
        for (int i = 0; i < 10; i++)
        {
            Assert.True(limiter.TryStart(Player, nowUs));
        }

        return limiter;
    }

    [Fact]
    public void Ten_starts_at_once_pass_and_the_11th_is_refused() => Assert.False(Drained(0).TryStart(Player, 0));

    [Fact]
    public void One_start_comes_back_every_interval()
    {
        var limiter = Drained(0);

        Assert.False(limiter.TryStart(Player, IntervalUs - 1000));
        Assert.True(limiter.TryStart(Player, IntervalUs));
        Assert.False(limiter.TryStart(Player, IntervalUs));
    }

    [Fact]
    public void Players_are_limited_apart()
    {
        var limiter = Drained(0);

        Assert.True(limiter.TryStart(Player + 1, 0));
        Assert.False(limiter.TryStart(Player, 0));
    }

    [Fact]
    public void A_clock_that_steps_back_never_gives_extra_starts()
    {
        const long Start = 100_000_000;
        var limiter = Drained(Start);

        Assert.False(limiter.TryStart(Player, 0));
        Assert.False(limiter.TryStart(Player, Start));
        Assert.True(limiter.TryStart(Player, Start + IntervalUs));
        Assert.False(limiter.TryStart(Player, Start + IntervalUs));
    }

    [Fact]
    public void A_clock_that_steps_back_counts_as_the_latest_time_seen()
    {
        const long Later = 100_000_000;
        var limiter = new RoundStartLimiter(10, 3000);
        Assert.True(limiter.TryStart(Player + 1, Later));

        for (int i = 0; i < 10; i++)
        {
            Assert.True(limiter.TryStart(Player, 0));
        }

        Assert.False(limiter.TryStart(Player, Later));
    }

    [Fact]
    public void A_long_idle_player_gets_the_burst_and_no_more()
    {
        var limiter = Drained(0);

        for (int i = 0; i < 10; i++)
        {
            Assert.True(limiter.TryStart(Player, 3_600_000_000));
        }

        Assert.False(limiter.TryStart(Player, 3_600_000_000));
    }

    [Fact]
    public void Part_of_an_interval_is_kept_towards_the_next_start()
    {
        var limiter = Drained(0);

        Assert.True(limiter.TryStart(Player, IntervalUs));
        Assert.False(limiter.TryStart(Player, IntervalUs * 3 / 2));
        Assert.True(limiter.TryStart(Player, IntervalUs * 2));
    }

    [Fact]
    public void Full_buckets_are_dropped()
    {
        var limiter = new RoundStartLimiter(10, 3000);
        for (ulong id = 0; id < 10_000; id++)
        {
            limiter.TryStart(Player + id, 0);
        }

        Assert.Equal(10_000, limiter.Tracked);

        limiter.TryStart(Player, 3_600_000_000);

        Assert.InRange(limiter.Tracked, 0, 1);
    }

    [Fact]
    public void Starts_from_many_threads_share_one_allowance()
    {
        var limiter = new RoundStartLimiter(10, 3000);
        var passed = new bool[1000];

        Parallel.For(0, passed.Length, i => passed[i] = limiter.TryStart(Player, 0));

        Assert.Equal(10, passed.Count(p => p));
    }

    [Theory]
    [InlineData(0, 3000)]
    [InlineData(10, 0)]
    public void A_value_below_one_is_refused(int burst, int intervalMs) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new RoundStartLimiter(burst, intervalMs));
}
