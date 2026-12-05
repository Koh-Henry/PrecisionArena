using System;
using PrecisionArena.Ranked;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public class TimingTests
{
    [Fact] public void V1_has_the_spec_values() => Assert.Equal(new TimingRules(1, 2, 2, 18, 60, 250, 8), TimingRules.V1);

    [Theory, InlineData(0, 4), InlineData(10, 14), InlineData(14, 18), InlineData(15, 18), InlineData(40, 18)]
    public void Window_adds_margin_and_jitter_and_stops_at_the_cap(int rtt, int w) => Assert.Equal(w, TimingRules.V1.Window(rtt));

    [Theory, InlineData(10, 14), InlineData(40, 44), InlineData(56, 60), InlineData(100, 60)]
    public void EndWait_stops_at_max_age(int rtt, int wait) => Assert.Equal(wait, TimingRules.V1.EndWait(rtt));

    [Theory, InlineData(0L, 0), InlineData(8_333L, 0), InlineData(8_334L, 1), InlineData(1_000_000L, 120), InlineData(-1L, -1)]
    public void FromMicroseconds_floors(long us, int ticks) => Assert.Equal(ticks, RankedTicks.FromMicroseconds(us));

    [Theory, InlineData(1, 8_334L), InlineData(2, 16_667L), InlineData(120, 1_000_000L)]
    public void ToMicroseconds_is_the_first_microsecond_of_a_tick(int ticks, long us)
    {
        Assert.Equal(us, RankedTicks.ToMicroseconds(ticks));
        Assert.Equal(ticks, RankedTicks.FromMicroseconds(us));
        Assert.Equal(ticks - 1, RankedTicks.FromMicroseconds(us - 1));
    }

    [Fact]
    public void Estimate_is_the_largest_of_the_last_eight_rounded_up_to_ticks()
    {
        var e = new RttEstimator(8);
        e.Add(new(0, 100_000));                                         // 12 ticks
        for (int i = 1; i <= 7; i++) e.Add(new(i * 1_000_000L, i * 1_000_000L + 10_000));
        Assert.Equal(12, e.EstimateTicks);
        e.Add(new(8_000_000, 8_010_000));                               // the 100 ms sample falls out
        Assert.Equal(2, e.EstimateTicks);                               // 10 ms is 1.2 ticks
        Assert.Equal(10_000, e.EstimateUs);
        Assert.Equal(8, e.Recent.Count);
    }

    [Theory, InlineData(8_333L, 1), InlineData(8_334L, 2), InlineData(0L, 0)]
    public void One_sample_rounds_up(long rttUs, int ticks) { var e = new RttEstimator(8); e.Add(new(0, rttUs)); Assert.Equal(ticks, e.EstimateTicks); }

    [Fact] public void No_samples_estimate_zero() { var e = new RttEstimator(8); Assert.Equal(0, e.EstimateTicks); Assert.Equal(0, e.EstimateUs); }
    [Fact] public void A_sample_received_before_it_was_sent_is_refused() => Assert.Throws<ArgumentException>(() => new RttEstimator(8).Add(new(10, 9)));
    [Fact] public void RttMath_reads_only_the_first_count_samples() =>
        Assert.Equal(2, RttMath.EstimateTicks(new PingSample[] { new(0, 10_000), new(0, 100_000) }, 1, 8));
}
