using System;
using PrecisionArena.Simulation;
using Xunit;
using static PrecisionArena.Simulation.Tests.TestSupport;

namespace PrecisionArena.Simulation.Tests;

public class TimingAndOrderingTests
{
    [Fact]
    public void Invalid_ruleset_throws_ArgumentException_naming_the_field()
    {
        Ruleset bad = Ruleset.StaticClickV1 with { TargetRadius = 0 };

        var ex = Assert.Throws<ArgumentException>(() => new RoundSimulation(bad, new FixedTargetSource(CenterX, CenterY)));

        Assert.Contains("TargetRadius", ex.Message);
    }

    [Fact]
    public void New_round_is_running_at_tick_0_with_target_0_spawned()
    {
        RoundSimulation sim = NewStatic(out FixedTargetSource source);

        Assert.Equal(RoundState.Running, sim.State);
        Assert.Equal(0, sim.CurrentTick);
        Assert.Single(sim.TargetEvents);
        Assert.Equal(new TargetSpawn(0, 0, CenterX, CenterY, 1), sim.ActiveTarget);
        Assert.Equal((0, 0), Assert.Single(source.Calls));
    }

    [Fact]
    public void Result_throws_while_running()
    {
        Assert.Throws<InvalidOperationException>(() => NewStatic().Result);
    }

    [Fact]
    public void Idle_round_spawns_every_121_ticks_and_completes_at_duration()
    {
        RoundSimulation sim = NewStatic();

        sim.AdvanceTo(7200);

        Assert.Equal(RoundState.Completed, sim.State);
        Assert.Equal(7200, sim.CurrentTick);
        Assert.Equal(60, sim.TargetEvents.Count);
        for (int i = 0; i < sim.TargetEvents.Count; i++)
        {
            Assert.Equal(i * 121, sim.TargetEvents[i].SpawnTick);
            Assert.Equal(i, sim.TargetEvents[i].Id);
        }

        Assert.Equal(59, sim.Result.Expired);
        Assert.Equal(7200, sim.Result.TerminalTick);
    }

    [Fact]
    public void AdvanceTo_backwards_throws_and_same_tick_is_a_no_op()
    {
        RoundSimulation sim = NewStatic();
        sim.AdvanceTo(50);

        sim.AdvanceTo(50);

        Assert.Equal(50, sim.CurrentTick);
        Assert.Throws<ArgumentOutOfRangeException>(() => sim.AdvanceTo(49));
    }

    [Fact]
    public void Shot_at_tick_7199_scores()
    {
        RoundSimulation sim = NewStatic();

        ShotDecision d = sim.Submit(HitShot(0, 7199));

        Assert.Equal(ShotStatus.Hit, d.Status);
        Assert.Equal(RoundState.Running, sim.State);
        sim.AdvanceTo(7200);
        Assert.Equal(1, sim.Result.Hits);
    }

    [Fact]
    public void Shot_at_tick_7200_is_rejected_completes_the_round_and_is_not_recorded()
    {
        RoundSimulation sim = NewStatic();

        ShotDecision d = sim.Submit(HitShot(0, 7200));

        Assert.Equal(ShotStatus.Rejected, d.Status);
        Assert.Equal(RejectReason.RoundNotActive, d.Reason);
        Assert.Equal(RoundState.Completed, sim.State);
        Assert.Empty(sim.Decisions);
        Assert.Equal(0, sim.Result.Rejected);
        Assert.Equal(7200, sim.Result.TerminalTick);
    }

    [Fact]
    public void Shot_far_beyond_the_duration_completes_the_round()
    {
        RoundSimulation sim = NewStatic();

        ShotDecision d = sim.Submit(HitShot(0, int.MaxValue));

        Assert.Equal(RejectReason.RoundNotActive, d.Reason);
        Assert.Equal(RoundState.Completed, sim.State);
        Assert.Empty(sim.Decisions);
    }

    [Fact]
    public void Target_is_still_hittable_on_the_last_tick_of_its_lifetime()
    {
        RoundSimulation sim = NewStatic();

        ShotDecision d = sim.Submit(HitShot(0, 119));

        Assert.Equal(ShotStatus.Hit, d.Status);
        Assert.Equal(0, d.TargetId);
    }

    [Fact]
    public void Exact_expiry_tick_has_no_target_and_replacement_spawns_one_tick_later()
    {
        RoundSimulation sim = NewStatic(out FixedTargetSource source);

        ShotDecision atExpiry = sim.Submit(HitShot(0, 120));
        ShotDecision afterGap = sim.Submit(HitShot(1, 121));

        Assert.Equal(ShotStatus.Miss, atExpiry.Status);
        Assert.Null(atExpiry.TargetId);
        Assert.Equal(ShotStatus.Hit, afterGap.Status);
        Assert.Equal(1, afterGap.TargetId);
        Assert.Contains((1, 121), source.Calls);
        Assert.Equal(1, sim.TargetEvents[1].Id);
        Assert.Equal(121, sim.TargetEvents[1].SpawnTick);
    }

    [Fact]
    public void Hit_leaves_no_target_at_that_tick_and_the_replacement_spawns_next_tick()
    {
        RoundSimulation sim = NewStatic(out FixedTargetSource source);

        sim.Submit(HitShot(0, 10));

        Assert.Null(sim.ActiveTarget);
        Assert.Single(sim.TargetEvents);
        sim.AdvanceTo(11);
        Assert.Equal(11, sim.ActiveTarget!.Value.SpawnTick);
        Assert.Equal(1, sim.ActiveTarget!.Value.Id);
        Assert.Contains((1, 11), source.Calls);
    }

    [Fact]
    public void Second_shot_on_the_same_tick_is_TickAlreadyUsed_after_a_hit()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(HitShot(0, 5));

        ShotDecision d = sim.Submit(HitShot(1, 5));

        Assert.Equal(ShotStatus.Rejected, d.Status);
        Assert.Equal(RejectReason.TickAlreadyUsed, d.Reason);
    }

    [Fact]
    public void Second_shot_on_the_same_tick_is_TickAlreadyUsed_after_a_miss()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(MissShot(0, 5));

        ShotDecision d = sim.Submit(HitShot(1, 5));

        Assert.Equal(RejectReason.TickAlreadyUsed, d.Reason);
    }

    [Fact]
    public void Rejected_shot_does_not_use_up_the_tick_slot()
    {
        RoundSimulation sim = NewStatic();

        ShotDecision outOfBounds = sim.Submit(new AcceptedShot(0, 5, -1, MissY));
        ShotDecision real = sim.Submit(HitShot(1, 5));

        Assert.Equal(RejectReason.OutOfBounds, outOfBounds.Reason);
        Assert.Equal(ShotStatus.Hit, real.Status);
    }

    [Fact]
    public void Sequence_0_is_accepted_first_and_minus_1_is_not()
    {
        RoundSimulation first = NewStatic();
        RoundSimulation second = NewStatic();

        Assert.Equal(ShotStatus.Hit, first.Submit(HitShot(0, 1)).Status);
        Assert.Equal(RejectReason.SequenceNotIncreasing, second.Submit(HitShot(-1, 1)).Reason);
    }

    [Fact]
    public void Repeated_or_lower_sequence_is_rejected()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(MissShot(3, 1));

        Assert.Equal(RejectReason.SequenceNotIncreasing, sim.Submit(MissShot(3, 2)).Reason);
        Assert.Equal(RejectReason.SequenceNotIncreasing, sim.Submit(MissShot(2, 3)).Reason);
        Assert.Equal(ShotStatus.Miss, sim.Submit(MissShot(4, 4)).Status);
    }

    [Fact]
    public void Sequence_rejected_for_OutOfBounds_cannot_be_reused()
    {
        RoundSimulation sim = NewStatic();

        Assert.Equal(RejectReason.OutOfBounds, sim.Submit(new AcceptedShot(0, 5, -1, MissY)).Reason);
        Assert.Equal(RejectReason.SequenceNotIncreasing, sim.Submit(HitShot(0, 6)).Reason);
        Assert.Equal(ShotStatus.Hit, sim.Submit(HitShot(1, 6)).Status);
    }

    [Fact]
    public void Sequence_rejected_for_Retroactive_cannot_be_reused()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(MissShot(0, 10));

        Assert.Equal(RejectReason.Retroactive, sim.Submit(MissShot(1, 5)).Reason);
        Assert.Equal(RejectReason.SequenceNotIncreasing, sim.Submit(MissShot(1, 11)).Reason);
        Assert.Equal(ShotStatus.Miss, sim.Submit(MissShot(2, 11)).Status);
    }

    [Fact]
    public void Sequence_rejected_for_TickAlreadyUsed_cannot_be_reused()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(MissShot(0, 10));

        Assert.Equal(RejectReason.TickAlreadyUsed, sim.Submit(MissShot(1, 10)).Reason);
        Assert.Equal(RejectReason.SequenceNotIncreasing, sim.Submit(MissShot(1, 11)).Reason);
    }

    [Fact]
    public void Non_increasing_sequence_does_not_lower_the_last_sequence()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(MissShot(5, 1));

        Assert.Equal(RejectReason.SequenceNotIncreasing, sim.Submit(MissShot(3, 2)).Reason);
        Assert.Equal(RejectReason.SequenceNotIncreasing, sim.Submit(MissShot(4, 3)).Reason);
        Assert.Equal(ShotStatus.Miss, sim.Submit(MissShot(6, 4)).Status);
    }

    [Fact]
    public void Shot_earlier_than_the_current_tick_is_Retroactive()
    {
        RoundSimulation sim = NewStatic();
        sim.AdvanceTo(50);

        ShotDecision d = sim.Submit(MissShot(0, 49));

        Assert.Equal(RejectReason.Retroactive, d.Reason);
        Assert.Equal(50, sim.CurrentTick);
    }

    [Fact]
    public void Rejections_made_while_running_are_recorded_and_counted()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(MissShot(0, 10));
        sim.Submit(MissShot(0, 11));
        sim.Submit(MissShot(1, 5));
        sim.Submit(MissShot(2, 10));
        sim.Submit(new AcceptedShot(3, 12, -1, MissY));
        sim.AdvanceTo(7200);

        Assert.Equal(5, sim.Decisions.Count);
        Assert.Equal(4, sim.Result.Rejected);
        Assert.Equal(1, sim.Result.Misses);
    }

    [Theory]
    [InlineData(0, 24_576, true)]
    [InlineData(491_519, 276_479, true)]
    [InlineData(-1, 30_000, false)]
    [InlineData(491_520, 30_000, false)]
    [InlineData(30_000, 24_575, false)]
    [InlineData(30_000, 276_480, false)]
    [InlineData(int.MinValue, int.MaxValue, false)]
    public void Playable_area_edges_are_exact(int x, int y, bool isPlayable)
    {
        RoundSimulation sim = NewStatic();

        ShotDecision d = sim.Submit(new AcceptedShot(0, 0, x, y));

        if (isPlayable)
        {
            Assert.Equal(ShotStatus.Miss, d.Status);
        }
        else
        {
            Assert.Equal(RejectReason.OutOfBounds, d.Reason);
        }
    }

    [Fact]
    public void Moving_target_is_hit_at_its_position_for_the_shot_tick()
    {
        var hitSim = new RoundSimulation(Ruleset.MovingClickV1, new FixedTargetSource(12_288, CenterY, 1));
        var staleSim = new RoundSimulation(Ruleset.MovingClickV1, new FixedTargetSource(12_288, CenterY, 1));

        ShotDecision atNow = hitSim.Submit(new AcceptedShot(0, 100, 63_488, CenterY));
        ShotDecision atSpawn = staleSim.Submit(new AcceptedShot(0, 100, 12_288, CenterY));

        Assert.Equal(ShotStatus.Hit, atNow.Status);
        Assert.Equal(ShotStatus.Miss, atSpawn.Status);
        Assert.Equal(63_488, hitSim.CenterXOf(hitSim.TargetEvents[0], 100));
    }

    [Fact]
    public void Submit_after_Abort_is_not_recorded_and_Result_is_unchanged()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(HitShot(0, 10));
        sim.Abort(AbortReason.Restart);
        RoundResult before = sim.Result;

        ShotDecision d = sim.Submit(HitShot(1, 11));

        Assert.Equal(RejectReason.RoundNotActive, d.Reason);
        Assert.Single(sim.Decisions);
        Assert.Equal(before, sim.Result);
        Assert.Equal(RoundState.Aborted, before.Terminal);
        Assert.Equal(AbortReason.Restart, before.AbortReason);
        Assert.Equal(10, before.TerminalTick);
        Assert.Equal(0, before.Rejected);
    }

    [Fact]
    public void Submit_after_completion_is_not_recorded_and_Result_is_unchanged()
    {
        RoundSimulation sim = NewStatic();
        sim.Submit(MissShot(0, 10));
        sim.AdvanceTo(7200);
        RoundResult before = sim.Result;

        ShotDecision d = sim.Submit(HitShot(1, 7300));

        Assert.Equal(RejectReason.RoundNotActive, d.Reason);
        Assert.Single(sim.Decisions);
        Assert.Equal(before, sim.Result);
    }

    [Fact]
    public void Abort_is_a_no_op_unless_running()
    {
        RoundSimulation aborted = NewStatic();
        aborted.AdvanceTo(30);
        aborted.Abort(AbortReason.Menu);
        aborted.Abort(AbortReason.Failure);
        aborted.AdvanceTo(500);

        RoundSimulation completed = NewStatic();
        completed.AdvanceTo(7200);
        completed.Abort(AbortReason.Restart);

        Assert.Equal(AbortReason.Menu, aborted.Result.AbortReason);
        Assert.Equal(30, aborted.Result.TerminalTick);
        Assert.Equal(30, aborted.CurrentTick);
        Assert.Equal(RoundState.Completed, completed.State);
        Assert.Null(completed.Result.AbortReason);
    }
}
