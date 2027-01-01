using PrecisionArena.Simulation;
using Xunit;
using static PrecisionArena.Simulation.Tests.TestSupport;

namespace PrecisionArena.Simulation.Tests;

public class ScoringTests
{
    [Fact]
    public void Zero_shots_gives_zero_basis_points_and_null_statistics()
    {
        RoundSimulation sim = NewStatic();
        sim.AdvanceTo(7200);

        RoundResult r = sim.Result;

        Assert.Equal(RoundState.Completed, r.Terminal);
        Assert.Null(r.AbortReason);
        Assert.Equal(0, r.Hits);
        Assert.Equal(0, r.Misses);
        Assert.Equal(59, r.Expired);
        Assert.Equal(0, r.Rejected);
        Assert.Equal(0, r.Score);
        Assert.Equal(0, r.AccuracyBasisPoints);
        Assert.Null(r.MedianAcquisitionTicks);
        Assert.Null(r.MeanAcquisitionTicksX1000);
    }

    [Fact]
    public void Two_hits_and_a_miss_use_the_lower_median_of_an_even_count()
    {
        // Same shot timing as the moving_three_shots golden fixture: hit @10 (acq 10), hit @14 (spawned @11, acq 3), miss @20.
        RoundSimulation sim = NewStatic();
        sim.Submit(HitShot(0, 10));
        sim.Submit(HitShot(1, 14));
        sim.Submit(MissShot(2, 20));
        sim.AdvanceTo(7200);

        RoundResult r = sim.Result;

        Assert.Equal(2, r.Hits);
        Assert.Equal(1, r.Misses);
        Assert.Equal(59, r.Expired);
        Assert.Equal(200, r.Score);
        Assert.Equal(6666, r.AccuracyBasisPoints);
        Assert.Equal(3, r.MedianAcquisitionTicks);
        Assert.Equal(6500L, r.MeanAcquisitionTicksX1000);
    }

    [Fact]
    public void Odd_count_median_is_the_middle_value_and_mean_is_floored()
    {
        // Acquisition ticks 1 (target 0 @1), 1 (target 1 spawned @2, hit @3), 2 (target 2 spawned @4, hit @6).
        RoundSimulation sim = NewStatic();
        sim.Submit(HitShot(0, 1));
        sim.Submit(HitShot(1, 3));
        sim.Submit(HitShot(2, 6));
        sim.AdvanceTo(7200);

        RoundResult r = sim.Result;

        Assert.Equal(3, r.Hits);
        Assert.Equal(10000, r.AccuracyBasisPoints);
        Assert.Equal(1, r.MedianAcquisitionTicks);
        Assert.Equal(1333L, r.MeanAcquisitionTicksX1000);
    }

    [Fact]
    public void Accuracy_is_floored()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(HitShot(0, 1));
        sim.Submit(MissShot(1, 2));
        sim.Submit(MissShot(2, 3));
        sim.AdvanceTo(7200);

        Assert.Equal(3333, sim.Result.AccuracyBasisPoints);
    }

    [Fact]
    public void A_last_tick_hit_can_have_a_scaled_mean_above_int_max()
    {
        Ruleset rules = Ruleset.StaticClickV1 with { DurationTicks = 3_600_000, LifetimeTicks = 3_600_000 };
        var sim = new RoundSimulation(rules, new FixedTargetSource(CenterX, CenterY));

        Assert.Equal(ShotStatus.Hit, sim.Submit(HitShot(0, 3_599_999)).Status);
        sim.AdvanceTo(3_600_000);

        Assert.Equal(1, sim.Result.Hits);
        Assert.Equal(3_599_999_000L, sim.Result.MeanAcquisitionTicksX1000);
    }

    [Fact]
    public void Maximum_duration_statistics_do_not_overflow()
    {
        Ruleset rules = Ruleset.StaticClickV1 with { DurationTicks = 3_600_000 };
        var sim = new RoundSimulation(rules, new FixedTargetSource(CenterX, CenterY));
        int sequence = 0;
        for (int tick = 0; tick < 3_600_000; tick += 2)
        {
            Assert.Equal(ShotStatus.Hit, sim.Submit(HitShot(sequence++, tick)).Status);
        }

        sim.AdvanceTo(3_600_000);
        RoundResult r = sim.Result;

        // Hits * 10000 = 18,000,000,000 would overflow an int; the result must still be exact.
        Assert.Equal(1_800_000, r.Hits);
        Assert.Equal(0, r.Misses);
        Assert.Equal(0, r.Expired);
        Assert.Equal(180_000_000, r.Score);
        Assert.Equal(10_000, r.AccuracyBasisPoints);
        Assert.Equal(1, r.MedianAcquisitionTicks);
        Assert.Equal(999L, r.MeanAcquisitionTicksX1000);
        Assert.Equal(3_600_000, r.TerminalTick);
    }
}
