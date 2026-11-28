using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public class RankedRoundAbortTests
{
    [Theory]
    [InlineData(RankedAbortReason.Restart, AbortReason.Restart, "restart")]
    [InlineData(RankedAbortReason.Menu, AbortReason.Menu, "menu")]
    [InlineData(RankedAbortReason.FocusLoss, AbortReason.FocusLoss, "focusLoss")]
    [InlineData(RankedAbortReason.DisplayChange, AbortReason.Failure, "displayChange")]
    [InlineData(RankedAbortReason.ConnectionLost, AbortReason.Failure, "connectionLost")]
    [InlineData(RankedAbortReason.Replaced, AbortReason.Failure, "replaced")]
    [InlineData(RankedAbortReason.ProtocolViolation, AbortReason.Failure, "protocolViolation")]
    [InlineData(RankedAbortReason.ServerShutdown, AbortReason.Failure, "serverShutdown")]
    [InlineData(RankedAbortReason.SteamInvalid, AbortReason.Failure, "steamInvalid")]
    public void Abort_keeps_the_exact_reason_and_maps_it_for_the_simulation(RankedAbortReason r, AbortReason sim, string name)
    {
        var h = RoundHarness.Running();
        var ended = Assert.IsType<RoundEndedEvent>(Assert.Single(h.Round.Abort(r, h.NowUs)));
        Assert.Equal((RoundState.Aborted, sim, name), (ended.Result.Terminal, ended.Result.AbortReason!.Value, ended.AbortReason!));
        Assert.Equal(name, h.Round.Record.Envelope.End.AbortReason);
    }

    [Fact]
    public void Abort_during_the_countdown_stores_an_aborted_round_with_no_score()
    {
        var h = new RoundHarness();
        var ended = Assert.IsType<RoundEndedEvent>(Assert.Single(h.Round.Abort(RankedAbortReason.Restart, RoundHarness.StartUs + 1_000_000)));
        var record = h.Round.Record;
        Assert.Equal(new RankedEndRecord(RoundState.Aborted, "restart", 1_000_000), record.Envelope.End);
        Assert.Equal((0, 0), (ended.Result.Score, record.Replay.Result.Score));
        Assert.Empty(record.Envelope.Targets);
        Assert.Equal(RoundState.Aborted, record.Replay.Terminal.State);
        Assert.Equal(RankedPhase.Aborted, h.Round.Phase);
    }

    [Fact]
    public void Abort_does_not_advance_the_round()
    {
        var h = RoundHarness.Running();
        h.ShotAt(0, 100, 6, dx: 40);   // the simulation reaches round tick 100
        long abortUs = h.NowUs + 2_000_000;
        Assert.IsType<RoundEndedEvent>(Assert.Single(h.Round.Abort(RankedAbortReason.ConnectionLost, abortUs)));
        var record = h.Round.Record;
        Assert.Equal(100, record.Replay.Terminal.Tick);
        Assert.Equal(abortUs - RoundHarness.StartUs, record.Envelope.End.AtUs);
    }

    [Fact]
    public void An_abort_processed_after_a_later_advance_ends_at_that_later_time()
    {
        var h = RoundHarness.Running();
        long later = h.SpawnUs(0) + RankedTicks.ToMicroseconds(200);
        h.Round.Advance(later);
        h.Round.Abort(RankedAbortReason.ConnectionLost, later - 100_000);
        Assert.Equal(later - RoundHarness.StartUs, h.Round.Record.Envelope.End.AtUs);
    }

    [Fact]
    public void Abort_after_completion_changes_nothing()
    {
        var h = RoundHarness.Running();
        h.AdvanceToClock(0, 7300);
        var record = h.Round.Record;
        Assert.Empty(h.Round.Abort(RankedAbortReason.ConnectionLost, h.NowUs + 1_000));
        Assert.Same(record, h.Round.Record);
        Assert.Equal(RankedPhase.Completed, h.Round.Phase);
    }

    [Fact]
    public void A_second_abort_changes_nothing()
    {
        var h = RoundHarness.Running();
        h.Round.Abort(RankedAbortReason.Menu, h.NowUs);
        var record = h.Round.Record;
        Assert.Empty(h.Round.Abort(RankedAbortReason.ServerShutdown, h.NowUs + 1_000));
        Assert.Same(record, h.Round.Record);
        Assert.Equal("menu", h.Round.Record.Envelope.End.AbortReason);
    }

    public static TheoryData<string> Rounds => new() { "completed", "charged", "lateHit", "chargedPastEnd", "aborted", "abortedInCountdown" };

    [Theory, MemberData(nameof(Rounds))]
    public void Every_round_in_these_tests_replays_exactly(string name) =>
        Assert.Empty(ReplayRunner.Run(Play(name).Replay).Mismatches);

    private static RankedRoundRecord Play(string name)
    {
        var h = name == "abortedInCountdown" ? new RoundHarness() : RoundHarness.Running();
        switch (name)
        {
            case "completed":
                h.ShotAt(0, 100, 6);
                h.ShotAt(1, 50, 6, dx: 40);
                h.ShotAt(1, 60, 6);
                h.AdvanceToClock(2, 7300);
                break;
            case "charged":
                h.ShotAt(0, 100, age: 12);   // a hit charged 4
                h.ShotAt(1, 3, 6);           // notShown
                h.ShotAt(1, 40, 6, dx: 40);
                h.ShotAt(1, 40, 6);          // passed, but the simulation rejects the reused tick
                h.ShotAt(1, 41, 30);         // a hit charged 22
                h.AdvanceToClock(2, 7300);
                break;
            case "lateHit":
                h.AdvanceToClock(0, 7203);
                h.ShotAt(0, 7195, 8);
                h.AdvanceToClock(1, 12);
                break;
            case "chargedPastEnd":
                h.Round.NotePing(new PingSample(h.NowUs, h.NowUs + 150_000));
                h.ShotAt(0, 7197, age: 21);
                h.AdvanceToClock(1, 24);
                break;
            case "aborted":
                h.ShotAt(0, 100, 6);
                h.ShotAt(1, 50, 6, dx: 40);
                h.Round.Abort(RankedAbortReason.ConnectionLost, h.NowUs);
                break;
            default:
                h.Round.Abort(RankedAbortReason.Restart, RoundHarness.StartUs + 1_000_000);
                break;
        }

        return h.Round.Record;
    }
}
