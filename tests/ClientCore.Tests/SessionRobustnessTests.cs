using System;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class SessionRobustnessTests
{
    [Fact]
    public void A_throwing_subscriber_neither_escapes_Pump_nor_starves_later_subscribers()
    {
        var clock = new FakeClock();
        var session = new LocalPracticeSession(clock, new SequenceEntropy());
        int calls = 0;
        session.StateChanged += _ =>
        {
            calls++;
            throw new InvalidOperationException("view bug");
        };
        var log = new EventLog(session);

        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        for (int tick = 0; tick <= 7_200; tick += 30)
        {
            clock.NowMicroseconds = Driver.TimestampFor(tick);
            session.Pump();
        }

        SessionResultDto result = Assert.Single(log.Results);
        Assert.Equal("completed", result.Terminal);
        Assert.Equal(calls, log.Snapshots.Count());
        Assert.Equal(calls, session.HandlerFaults);
        Assert.Equal(calls, log.Errors.Count());
        Assert.All(log.Errors, e => Assert.Equal((SessionErrorCodes.InternalError, "An event handler threw InvalidOperationException."), (e.Code, e.Message)));
        Assert.True(session.LastRound!.SelfCheck.Passed);
    }

    [Fact]
    public void A_throwing_completed_subscriber_does_not_hide_the_result_from_the_next_one()
    {
        var clock = new FakeClock();
        var session = new LocalPracticeSession(clock, new SequenceEntropy());
        session.Completed += _ => throw new InvalidOperationException("recorder bug");
        var log = new EventLog(session);

        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        clock.NowMicroseconds = Driver.TimestampFor(0);
        session.Pump();
        session.Stop(StopReason.Menu);

        Assert.Equal("menu", Assert.Single(log.Results).AbortReason);
        Assert.Equal(SessionErrorCodes.InternalError, Assert.Single(log.Errors).Code);
        Assert.Equal(1, session.HandlerFaults);
    }

    [Fact]
    public void A_throwing_failed_subscriber_is_counted_but_not_reported_again()
    {
        var session = new LocalPracticeSession(new FakeClock(), new SequenceEntropy());
        session.Failed += _ => throw new InvalidOperationException("error view bug");
        var log = new EventLog(session);

        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();

        Assert.Equal(SessionErrorCodes.Busy, Assert.Single(log.Errors).Code);
        Assert.Equal(1, session.HandlerFaults);
    }

    [Fact]
    public void Disposing_inside_a_handler_stops_the_remaining_subscribers()
    {
        var session = new LocalPracticeSession(new FakeClock(), new SequenceEntropy());
        session.StateChanged += _ => session.Dispose();
        var log = new EventLog(session);

        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();

        Assert.Empty(log.All);
        Assert.Equal(0, session.HandlerFaults);
    }

    [Fact]
    public void The_self_check_reports_a_rejected_replay_instead_of_throwing()
    {
        var d = new Driver();
        d.StartRunning();
        d.Session.Stop(StopReason.Menu);
        ReplayRecord replay = d.Session.LastRound!.Replay;

        ReplayReport passed = ReplaySelfCheck.Run(replay);
        ReplayReport unsupported = ReplaySelfCheck.Run(replay with { ReplaySchemaVersion = 99 });
        ReplayReport invalid = ReplaySelfCheck.Run(replay with { Terminal = replay.Terminal with { Tick = -1 } });

        Assert.True(passed.Passed);
        Assert.False(unsupported.Passed);
        Assert.Contains("UnsupportedReplayException", Assert.Single(unsupported.Mismatches), StringComparison.Ordinal);
        Assert.False(invalid.Passed);
        Assert.StartsWith("self-check: the replay was rejected", Assert.Single(invalid.Mismatches), StringComparison.Ordinal);
    }
}
