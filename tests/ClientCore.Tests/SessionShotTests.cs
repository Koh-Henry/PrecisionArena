using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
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
        Ruleset rules = RulesetCatalog.PresetFor(mode);
        var reference = new RoundSimulation(rules, new PracticeTargetSource(0, rules));
        int startY = d.ActiveTarget.Cy;
        for (int tick = 0; tick <= 60; tick++)
        {
            d.RunTo(tick, 1);
            reference.AdvanceTo(tick);
            VisibleTargetDto presented = d.ActiveTarget;
            Assert.Equal(reference.ActiveCenter, new LogicalPoint(presented.Cx, presented.Cy));
        }

        Assert.Contains(d.Log.Snapshots, snapshot => snapshot.Targets.Any(target => target.Cy != startY));
    }

    // Independent seed-zero centres from the two three-shot golden fixtures.
    [Theory]
    [InlineData(PracticeMode.MovingAny, 10, 429805, 135712)]
    [InlineData(PracticeMode.Chaos, 30, 442006, 118337)]
    public void The_presented_centre_matches_the_golden_shot(PracticeMode mode, int tick, int x, int y)
    {
        var probe = new Driver();
        probe.StartRunning(mode);
        probe.RunTo(tick, 1);
        VisibleTargetDto target = probe.ActiveTarget;
        Assert.Equal((x, y), (target.Cx, target.Cy));
        probe.Click(tick, target.Cx, target.Cy);
        probe.PumpAt(Driver.TimestampFor(tick + 1));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Queue_overflow_wins_on_pump_or_stop_and_every_submit_gets_one_outcome(bool stop)
    {
        var d = new Driver(SessionLimits.Default with { ShotQueueCapacity = 2 });
        d.StartRunning();
        d.Log.Clear();
        for (int i = 0; i < 3; i++)
        {
            d.Click(1, MissX, MissY);
        }

        d.Clock.NowMicroseconds = Driver.TimestampFor(2);
        if (stop)
        {
            d.Session.Stop(StopReason.DisplayChange);
        }
        else
        {
            d.Session.Pump();
        }

        Assert.Equal(new[] { "shot", "shot", "shot", "state", "completed" }, d.Log.All.Select(e => e.Kind));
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
