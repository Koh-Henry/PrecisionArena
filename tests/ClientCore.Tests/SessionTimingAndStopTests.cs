using System.Linq;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class SessionTimingTests
{
    [Fact]
    public void A_30_tick_lag_is_absorbed_and_31_aborts_with_timing_discontinuity()
    {
        var d = new Driver();
        d.StartRunning();
        d.PumpAt(Driver.TimestampFor(30));
        Assert.Equal((SessionPhase.Running, 30), (d.Session.Phase, d.Log.LastSnapshot.Tick));

        d.PumpAt(Driver.TimestampFor(61));

        SessionResultDto result = Assert.Single(d.Log.Results);
        Assert.Equal(("aborted", "timingDiscontinuity"), (result.Terminal, result.AbortReason));
        Assert.Equal(30, d.Log.LastSnapshot.Tick);
        Assert.True(d.Session.LastRound!.SelfCheck.Passed);
    }

    [Fact]
    public void A_stall_that_only_crosses_the_deadline_completes_the_round()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(7_190);
        d.PumpAt(Driver.TimestampFor(7_400));

        Assert.Equal("completed", Assert.Single(d.Log.Results).Terminal);
    }

    [Fact]
    public void A_countdown_stall_does_not_abort()
    {
        var d = new Driver();
        d.Start();
        d.PumpAt(2_900_000);
        d.PumpAt(Driver.TimestampFor(20));

        Assert.Equal((SessionStates.Running, 20), (d.Log.LastSnapshot.State, d.Log.LastSnapshot.Tick));
    }

    [Fact]
    public void The_catch_up_cap_leaves_later_shots_queued_until_their_tick_is_reached()
    {
        var d = new Driver(SessionLimits.Default with { MaxCatchUpTicksPerPump = 4, MaxBacklogMicroseconds = 1_000_000 });
        d.StartRunning();
        d.Click(10, 25_600, 128_000);
        long now = Driver.TimestampFor(20);

        d.PumpAt(now);
        d.PumpAt(now);
        Assert.Empty(d.Log.Shots);
        Assert.Equal(8, d.Log.LastSnapshot.Tick);

        d.PumpAt(now);
        Assert.Equal(10, Assert.Single(d.Log.Shots).AcceptedTick);
        Assert.Equal(12, d.Log.LastSnapshot.Tick);
    }
}

public class SessionStopTests
{
    [Fact]
    public void Stop_during_countdown_aborts_without_a_result()
    {
        var d = new Driver();
        d.Start();
        d.Session.Stop(StopReason.FocusLoss);

        Assert.Equal(SessionStates.Aborted, d.Log.LastSnapshot.State);
        Assert.Empty(d.Log.Results);
        Assert.Null(d.Session.LastRound);

        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.Session.Pump();
        Assert.Equal((SessionPhase.Countdown, 101L), (d.Session.Phase, d.Session.RoundId));
    }

    [Fact]
    public void Stop_drains_due_shots_before_aborting()
    {
        var d = new Driver();
        d.StartRunning();
        VisibleTargetDto target = d.ActiveTarget;
        d.Click(5, target.Cx, target.Cy);
        d.Clock.NowMicroseconds = Driver.TimestampFor(8);
        d.Session.Stop(StopReason.Restart);

        Assert.Equal("hit", Assert.Single(d.Log.Shots).Status);
        SessionResultDto result = Assert.Single(d.Log.Results);
        Assert.Equal(("aborted", "restart", 1), (result.Terminal, result.AbortReason, result.Hits));
        Assert.Equal(8, d.Session.LastRound!.Replay.Terminal.Tick);
        Assert.True(d.Session.LastRound.SelfCheck.Passed);
    }

    [Theory]
    [InlineData(StopReason.Menu, "menu")]
    [InlineData(StopReason.FocusLoss, "focusLoss")]
    [InlineData(StopReason.Restart, "restart")]
    public void Stop_reasons_map_to_abort_reasons(StopReason reason, string expected)
    {
        var d = new Driver();
        d.StartRunning();
        d.Session.Stop(reason);

        Assert.Equal(expected, Assert.Single(d.Log.Results).AbortReason);
        Assert.Empty(d.Log.Errors);
    }

    [Theory]
    [InlineData(StopReason.Menu)]
    [InlineData(StopReason.FocusLoss)]
    [InlineData(StopReason.Restart)]
    [InlineData(StopReason.DisplayChange)]
    public void Every_stopped_round_replays_without_mismatches(StopReason reason)
    {
        var d = new Driver();
        d.StartRunning(PracticeMode.Moving);
        VisibleTargetDto target = d.ActiveTarget;
        d.Click(4, target.Cx, target.Cy);
        d.Click(9, 25_600, 128_000);
        d.RunTo(40);
        d.Session.Stop(reason);

        Assert.True(d.Session.LastRound!.SelfCheck.Passed, string.Join("; ", d.Session.LastRound.SelfCheck.Mismatches));
        Assert.Equal(40, d.Session.LastRound.Replay.Terminal.Tick);
    }

    [Fact]
    public void A_display_change_aborts_with_failure_and_reports_before_the_result()
    {
        var d = new Driver();
        d.StartRunning();
        d.Log.Clear();
        d.Session.Stop(StopReason.DisplayChange);

        Assert.Equal(new[] { "state", "failed", "completed" }, d.Log.All.Select(e => e.Kind));
        Assert.Equal("displayChanged", d.Log.Errors.Single().Code);
        Assert.Equal("failure", d.Log.Results.Single().AbortReason);
        Assert.Equal("displayChanged", d.Session.LastRound!.AbortDetail);
    }

    [Fact]
    public void Stop_is_a_no_op_when_idle_after_completion_or_twice()
    {
        var d = new Driver();
        d.Session.Stop(StopReason.Menu);
        Assert.Empty(d.Log.All);

        d.StartRunning();
        d.Session.Stop(StopReason.Menu);
        int events = d.Log.All.Count;
        d.Session.Stop(StopReason.Restart);

        Assert.Equal(events, d.Log.All.Count);
        Assert.Single(d.Log.Results);
    }

    [Fact]
    public void After_restart_an_old_round_shot_is_wrong_round_and_leaves_the_new_round_alone()
    {
        var d = new Driver();
        d.StartRunning();
        ShotRequest stale = d.Shots.Next(Driver.TimestampFor(1), 25_600, 128_000, 0);
        d.Session.Stop(StopReason.Restart);
        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.PumpAt(Driver.TimestampFor(1));
        d.Session.SubmitShot(stale);
        d.PumpAt(Driver.TimestampFor(2));

        ShotOutcomeDto outcome = Assert.Single(d.Log.Shots);
        Assert.Equal(("wrongRound", 100L), (outcome.Reason, outcome.RoundId));
        Assert.Equal((101L, SessionPhase.Countdown, 0), (d.Session.RoundId, d.Session.Phase, d.Log.LastSnapshot.Hits));
    }

    [Fact]
    public void Nothing_is_raised_after_dispose()
    {
        var d = new Driver();
        d.StartRunning();
        d.Click(1, 25_600, 128_000);
        d.Session.Dispose();
        d.Log.Clear();

        d.Session.Pump();
        d.Session.Stop(StopReason.Menu);
        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.Session.SubmitShot(d.Shots.Next(Driver.TimestampFor(2), 25_600, 128_000, 0));
        d.Session.Dispose();

        Assert.Empty(d.Log.All);
    }

    [Fact]
    public void A_handler_that_disposes_the_session_stops_later_events()
    {
        var d = new Driver();
        d.StartRunning();
        d.Session.StateChanged += _ => d.Session.Dispose();
        d.Log.Clear();
        d.Session.Stop(StopReason.Menu);

        Assert.Equal(new[] { "state" }, d.Log.All.Select(e => e.Kind));
    }

    [Fact]
    public void An_exception_while_running_aborts_with_failure_and_reports_internal_error()
    {
        var clock = new ThrowingClock();
        using var session = new LocalPracticeSession(clock, new SequenceEntropy());
        var log = new EventLog(session);
        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        clock.Value = Driver.Epoch;
        session.Pump();
        clock.Throw = true;
        session.Pump();

        Assert.Equal(("internalError", "InvalidOperationException"), (log.Errors.Single().Code, log.Errors.Single().Message));
        Assert.Equal("failure", log.Results.Single().AbortReason);
        Assert.Equal(SessionPhase.Aborted, session.Phase);
        Assert.True(session.LastRound!.SelfCheck.Passed);
    }

    [Fact]
    public void An_exception_during_countdown_aborts_without_a_result()
    {
        var clock = new ThrowingClock();
        using var session = new LocalPracticeSession(clock, new SequenceEntropy());
        var log = new EventLog(session);
        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        clock.Throw = true;
        session.Stop(StopReason.Menu);

        Assert.Equal("internalError", log.Errors.Single().Code);
        Assert.Empty(log.Results);
        Assert.Equal((SessionPhase.Aborted, SessionStates.Aborted), (session.Phase, log.LastSnapshot.State));
    }
}
