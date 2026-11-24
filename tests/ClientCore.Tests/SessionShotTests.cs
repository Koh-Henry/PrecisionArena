using System.Linq;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class SessionShotTests
{
    private const int MissX = 25_600;
    private const int MissY = 128_000;

    [Fact]
    public void A_centre_click_is_a_hit_on_the_next_pump_not_synchronously()
    {
        var d = new Driver();
        d.StartRunning();
        VisibleTargetDto target = d.ActiveTarget;
        d.Click(5, target.Cx, target.Cy);
        Assert.Empty(d.Log.Shots);

        d.PumpAt(Driver.TimestampFor(10));

        ShotOutcomeDto outcome = Assert.Single(d.Log.Shots);
        Assert.Equal(("hit", 5, (int?)0, 1, 0), (outcome.Status, outcome.AcceptedTick, outcome.TargetId, outcome.Hits, outcome.Misses));
        Assert.Equal((1, 10), (d.Log.LastSnapshot.Hits, d.Log.LastSnapshot.Tick));
        Assert.Equal(1, d.ActiveTarget.Id);
    }

    [Theory]
    [InlineData(PracticeMode.MovingAny)]
    [InlineData(PracticeMode.Chaos)]
    public void Snapshots_present_the_simulations_two_dimensional_centre(PracticeMode mode)
    {
        var d = new Driver();
        d.StartRunning(mode);
        var centres = new System.Collections.Generic.List<(int Cx, int Cy)>();
        for (int tick = 1; tick <= 60; tick++)
        {
            d.RunTo(tick, 1);
            centres.Add((d.ActiveTarget.Cx, d.ActiveTarget.Cy));
        }

        Assert.True(centres.Select(c => c.Cy).Distinct().Count() > 1);

        // A click on the presented centre is a hit only if it equals the simulation's centre at that tick.
        var probe = new Driver();
        probe.StartRunning(mode);
        probe.RunTo(30, 1);
        VisibleTargetDto target = probe.ActiveTarget;
        probe.Click(30, target.Cx, target.Cy);
        probe.PumpAt(Driver.TimestampFor(31));
        Assert.Equal("hit", probe.Log.Shots.Single().Status);
    }

    [Fact]
    public void Outcomes_come_before_the_snapshot_of_the_same_pump()
    {
        var d = new Driver();
        d.StartRunning();
        d.Log.Clear();
        d.Click(2, MissX, MissY);
        d.PumpAt(Driver.TimestampFor(4));

        Assert.Equal(new[] { "shot", "state" }, d.Log.All.Select(e => e.Kind));
        Assert.Equal("miss", d.Log.Shots.Single().Status);
    }

    [Fact]
    public void Same_tick_duplicates_and_reused_sequences_are_rejected_by_the_simulation()
    {
        var d = new Driver();
        d.StartRunning();
        d.Click(4, MissX, MissY);
        d.Click(4, MissX, MissY);
        ShotRequest reused = d.Shots.Next(Driver.TimestampFor(6), MissX, MissY, 0) with { Sequence = 0 };
        d.Session.SubmitShot(reused);
        d.PumpAt(Driver.TimestampFor(8));

        Assert.Equal(new string?[] { null, "tickAlreadyUsed", "sequenceNotIncreasing" }, d.Log.Shots.Select(o => o.Reason));
    }

    [Fact]
    public void Adapter_rejections_each_carry_their_reason()
    {
        var d = new Driver();
        d.Start();
        d.Session.SubmitShot(d.Shots.Next(1, MissX, MissY, 0) with { RoundId = 100 });
        d.PumpAt(Driver.Epoch);
        d.Shots.Reset(100);
        d.Session.SubmitShot(d.Shots.Next(Driver.Epoch, -1, MissY, 0));
        d.Session.SubmitShot(d.Shots.Next(Driver.Epoch, MissX, MissY, 0) with { RoundId = 999 });
        d.Session.SubmitShot(d.Shots.Next(Driver.Epoch - 1, MissX, MissY, 0));
        d.Session.SubmitShot(d.Shots.Next(Driver.TimestampFor(50), MissX, MissY, 0));
        d.PumpAt(Driver.TimestampFor(10));

        Assert.Equal(
            new string?[] { "notRunning", "invalidPayload", "wrongRound", "beforeStart", "futureTimestamp" },
            d.Log.Shots.Select(o => o.Reason));
        Assert.Equal(999L, d.Log.Shots.ElementAt(2).RoundId);
    }

    [Fact]
    public void A_shot_stamped_after_the_deadline_is_rejected_when_the_round_ends()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(7_190);
        d.Click(7_205, MissX, MissY);
        d.PumpAt(Driver.TimestampFor(7_205));

        Assert.Equal("roundNotActive", Assert.Single(d.Log.Shots).Reason);
        Assert.Equal("completed", Assert.Single(d.Log.Results).Terminal);
    }

    [Fact]
    public void Queue_overflow_aborts_and_every_submit_still_gets_one_outcome()
    {
        var d = new Driver(SessionLimits.Default with { ShotQueueCapacity = 2 });
        d.StartRunning();
        for (int i = 0; i < 3; i++)
        {
            d.Click(1, MissX, MissY);
        }

        d.PumpAt(Driver.TimestampFor(2));

        Assert.Equal(new string?[] { "queueOverflow", "roundNotActive", "roundNotActive" }, d.Log.Shots.Select(o => o.Reason));
        Assert.Equal("queueOverflow", Assert.Single(d.Log.Results).AbortReason);
        Assert.True(d.Session.LastRound!.SelfCheck.Passed);
    }

    [Fact]
    public void A_retroactive_shot_is_recorded_and_the_self_check_flags_it()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(20);
        d.Click(10, MissX, MissY);
        d.PumpAt(Driver.TimestampFor(22));
        d.Session.Stop(StopReason.Menu);

        Assert.Equal("retroactive", Assert.Single(d.Log.Shots).Reason);
        Assert.False(d.Session.LastRound!.SelfCheck.Passed);
    }
}
