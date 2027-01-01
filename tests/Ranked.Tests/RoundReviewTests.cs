using System;
using System.Linq;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public sealed class RoundReviewTests
{
    private static readonly ReviewLimits Defaults = new();

    [Fact]
    public void A_varied_round_has_no_flags()
    {
        var record = ReviewRounds.Varied();
        Assert.Empty(RankedAudit.Verify(record).Mismatches);

        var report = RoundReview.Measure(record, Defaults);

        Assert.Equal(60, report.Hits);
        Assert.Equal(0, report.FastHits);
        Assert.InRange(report.TimingSpreadPercent!.Value, 15, 30);
        Assert.InRange(report.CenterOffsetPercent!.Value, 30, 45);
        Assert.Empty(report.Flags);
    }

    [Fact]
    public void Each_flag_is_raised_by_its_own_rule()
    {
        Assert.Equal(["fastHits"], Flags(ReviewRounds.Play(3, _ => 8, ReviewRounds.VariedOffset)));
        Assert.Equal(["evenTiming"], Flags(ReviewRounds.Play(20, _ => 60, ReviewRounds.VariedOffset)));
        Assert.Equal(["centeredHits"], Flags(ReviewRounds.Play(20, ReviewRounds.VariedTick, _ => 0)));
    }

    [Theory]
    [InlineData(2, 11, false)]
    [InlineData(3, 11, true)]
    [InlineData(3, 12, false)]
    public void Fast_hits_need_three_under_100_ms(int hits, int tick, bool flagged) =>
        Assert.Equal(flagged, Flags(ReviewRounds.Play(hits, _ => tick, ReviewRounds.VariedOffset)).Contains("fastHits"));

    [Fact]
    public void Timing_and_aim_need_ten_hits()
    {
        Assert.Empty(Flags(ReviewRounds.Play(9, _ => 60, _ => 0)));
        Assert.Equal(["evenTiming", "centeredHits"], Flags(ReviewRounds.Play(10, _ => 60, _ => 0)));
    }

    [Theory]
    [InlineData(3, 9.375, true)]
    [InlineData(4, 12.5, false)]
    public void Center_offset_is_a_share_of_the_radius(int units, double percent, bool flagged)
    {
        var report = RoundReview.Measure(ReviewRounds.Play(10, ReviewRounds.VariedTick, _ => units), Defaults);

        Assert.Equal(percent, report.CenterOffsetPercent!.Value, precision: 6);
        Assert.Equal(flagged, report.Flags.Contains("centeredHits"));
    }

    [Fact]
    public void Ticks_before_a_late_target_was_shown_do_not_count()
    {
        // Age 12 is 4 ticks over the window, so every target after the first starts at tick 4.
        var record = ReviewRounds.Play(4, _ => 14, ReviewRounds.VariedOffset, age: 12);
        Assert.Equal([0, 4, 4, 4, 4], record.Envelope.Targets.Select(t => t.StartTick));
        Assert.Equal(14, record.Replay.Result.MedianAcquisitionTicks);

        Assert.Equal(3, RoundReview.Measure(record, Defaults).FastHits);
        Assert.Equal(21.875, RoundReview.Measure(record, Defaults).CenterOffsetPercent!.Value, precision: 6);
    }

    [Fact]
    public void A_round_without_hits_has_no_measurements()
    {
        var report = RoundReview.Measure(RankedScenarios.AbortedInCountdown(), Defaults);

        Assert.Equal(0, report.Hits);
        Assert.Null(report.TimingSpreadPercent);
        Assert.Null(report.CenterOffsetPercent);
        Assert.Empty(report.Flags);
    }

    [Fact]
    public void One_hit_and_hits_at_zero_ticks_have_no_spread()
    {
        Assert.Equal(0, RoundReview.Measure(ReviewRounds.Play(1, _ => 60, _ => 12), Defaults).TimingSpreadPercent);

        var instant = RoundReview.Measure(ReviewRounds.Play(10, _ => 0, ReviewRounds.VariedOffset), Defaults);
        Assert.Equal(0, instant.TimingSpreadPercent);
        Assert.Equal(["fastHits", "evenTiming"], instant.Flags);
    }

    [Fact]
    public void Timing_spread_is_the_population_standard_deviation()
    {
        var two = ReviewRounds.Play(2, k => 40 + (40 * k), ReviewRounds.VariedOffset);
        Assert.Equal(100.0 / 3, RoundReview.Measure(two, Defaults).TimingSpreadPercent!.Value, precision: 6);
    }

    [Fact]
    public void Each_limit_changes_the_outcome()
    {
        var fast = ReviewRounds.Play(3, _ => 8, ReviewRounds.VariedOffset);
        Assert.Empty(Flags(fast, Defaults with { FastHitMs = 50 }));
        Assert.Empty(Flags(fast, Defaults with { MinFastHits = 4 }));

        var even = ReviewRounds.Play(20, _ => 60, _ => 0);
        Assert.Empty(Flags(even, Defaults with { MinHits = 21 }));
        Assert.Equal(["centeredHits"], Flags(even, Defaults with { MaxTimingSpreadPercent = 0 }));
        Assert.Equal(["evenTiming"], Flags(even, Defaults with { MaxCenterOffsetPercent = 0 }));

        var varied = ReviewRounds.Varied();
        Assert.Equal(["evenTiming"], Flags(varied, Defaults with { MaxTimingSpreadPercent = 50 }));
        Assert.Equal(["centeredHits"], Flags(varied, Defaults with { MaxCenterOffsetPercent = 50 }));
    }

    [Fact]
    public void Limits_out_of_range_are_invalid()
    {
        Assert.True(Defaults.IsValid());
        ReviewLimits[] invalid =
        [
            Defaults with { FastHitMs = 0 }, Defaults with { FastHitMs = 60_001 },
            Defaults with { MinFastHits = 0 }, Defaults with { MinHits = 0 },
            Defaults with { MaxTimingSpreadPercent = -1 }, Defaults with { MaxTimingSpreadPercent = double.NaN },
            Defaults with { MaxCenterOffsetPercent = 101 },
        ];
        Assert.All(invalid, limits => Assert.False(limits.IsValid()));
    }

    private static string[] Flags(RankedRoundRecord record, ReviewLimits? limits = null) =>
        RoundReview.Measure(record, limits ?? Defaults).Flags.ToArray();
}
