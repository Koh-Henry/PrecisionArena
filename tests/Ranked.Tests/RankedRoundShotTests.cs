using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public class RankedRoundShotTests
{
    private static ChaosState ReferenceState(int id, int roundTick, int steps)
    {
        var motion = new ChaosMotion(RoundHarness.Expected(id, roundTick), Ruleset.ChaosClickV1);
        for (int i = 0; i < steps; i++)
        {
            motion.Step();
        }

        return motion.State;
    }

    private static LogicalPoint ReferenceCentre(int id, int roundTick, int steps)
    {
        var motion = new ChaosMotion(RoundHarness.Expected(id, roundTick), Ruleset.ChaosClickV1);
        for (int i = 0; i < steps; i++)
        {
            motion.Step();
        }

        return motion.Center;
    }

    private static RankedShotClaim CornerMiss(int sequence, int targetTick) =>
        new(42, sequence, 0, targetTick, 0, ArenaConstants.HudHeight * ArenaConstants.SubunitsPerUnit);

    private static ShotDecidedEvent Decided(IReadOnlyList<RankedEvent> events) => events.OfType<ShotDecidedEvent>().Single();

    private static RankedEnvelope EnvelopeAfterAbort(RoundHarness h)
    {
        h.Round.Abort(RankedAbortReason.Restart, h.NowUs);
        return h.Round.Record.Envelope;
    }

    [Fact]
    public void A_hit_scores_and_spawns_the_next_target_on_the_following_round_tick()
    {
        var h = RoundHarness.Running();
        var events = h.ShotAt(0, t: 100, age: 6);
        Assert.Equal(new ShotDecidedEvent(0, ShotStatus.Hit, null, 0, 1, 0), events[0]);
        Assert.Equal(new TargetSpawnedEvent(1, 101, 0, new ChaosMotion(RoundHarness.Expected(1, 101), Ruleset.ChaosClickV1).State), events[1]);
    }

    [Theory]
    [InlineData("wrongRound"), InlineData("sequenceNotIncreasing"), InlineData("stale"), InlineData("future"), InlineData("late")]
    public void Rejections_name_the_first_failing_check(string reason)
    {
        var h = RoundHarness.Running();
        if (reason == "sequenceNotIncreasing") h.ShotAt(0, 90, 6, dx: 40);   // a miss that uses sequence 0
        var decided = reason switch
        {
            "wrongRound" => h.ShotAt(0, 100, 6, roundId: 7),
            "sequenceNotIncreasing" => h.ShotAt(0, 100, 6, sequence: 0),
            "stale" => h.ShotAt(1, 100, 6),
            "future" => h.ShotAt(0, 100, 0),
            _ => h.ShotAt(0, 100, 61),
        };
        var d = Assert.IsType<ShotDecidedEvent>(decided.Last());
        Assert.Equal((ShotStatus.Rejected, reason), (d.Status, d.Reason));
        h.Round.Abort(RankedAbortReason.Restart, h.NowUs);
        Assert.Equal((false, reason), (h.Round.Record.Envelope.Shots[^1].Passed, h.Round.Record.Envelope.Shots[^1].Reason));
        Assert.Equal(h.Round.Record.Envelope.Shots.Count(s => s.Passed), h.Round.Record.Replay.Shots.Count);
    }

    [Fact]
    public void Checks_run_in_the_binding_order()
    {
        // Every check but late fails at first (future and late exclude each other); each fix uncovers the next reason.
        var f = new ShotFacts(
            RoundMatches: false, Sequence: 0, LastSequence: 0, TargetId: 1, ActiveTargetId: 0, TargetTick: 2, StartTick: 3,
            ServerClock: 2, RoundTickBase: 7198, MaxAgeTicks: 60, DurationTicks: 7200);
        var steps = new List<(ShotFacts Facts, string? Reason)>
        {
            (f, "wrongRound"),
            (f = f with { RoundMatches = true }, "sequenceNotIncreasing"),
            (f = f with { Sequence = 1 }, "stale"),
            (f = f with { TargetId = 0 }, "notShown"),
            (f = f with { StartTick = 2 }, "future"),
            (f = f with { ServerClock = 63 }, "late"),
            (f = f with { ServerClock = 62 }, "afterEnd"),
            (f = f with { RoundTickBase = 7197 }, null),
        };
        Assert.All(steps, s => Assert.Equal(s.Reason, ShotChecks.FirstFailure(s.Facts)));
    }

    [Fact]
    public void The_sequence_is_consumed_only_by_shots_checked_for_this_round()
    {
        var h = new RoundHarness();
        h.Round.Shot(RoundHarness.StartUs + 1_000_000, new RankedShotClaim(42, 5, 0, 0, 0, 0));   // countdown: notRunning
        h.AdvanceToClock(0, 0);
        Assert.Equal("wrongRound", Decided(h.ShotAt(0, 90, 6, roundId: 7, sequence: 9)).Reason);
        // Neither 5 nor 9 was consumed, so 3 reaches the target check; the stale shot consumes it.
        Assert.Equal("stale", Decided(h.ShotAt(1, 90, 6, sequence: 3)).Reason);
        Assert.Equal("sequenceNotIncreasing", Decided(h.ShotAt(0, 95, 6, sequence: 3)).Reason);
        Assert.Equal(ShotStatus.Hit, Decided(h.ShotAt(0, 100, 6, sequence: 4)).Status);
    }

    [Fact]
    public void A_shot_returns_the_feed_events_up_to_its_arrival_first()
    {
        var h = RoundHarness.Running();
        long arrival = h.SpawnUs(0) + RankedTicks.ToMicroseconds(106);
        var feed = RoundHarness.Running().Round.Advance(arrival);
        Assert.NotEmpty(feed);

        var events = h.Round.Shot(arrival, new RankedShotClaim(42, 0, 0, 100, 0, ArenaConstants.HudHeight * ArenaConstants.SubunitsPerUnit));
        Assert.Equal(feed, events.Take(feed.Count));
        Assert.Equal(new ShotDecidedEvent(0, ShotStatus.Miss, null, 0, 0, 1), Assert.Single(events.Skip(feed.Count)));
    }

    [Theory]
    [InlineData(106, 112, 0)]
    [InlineData(106, 120, 0, 115)]
    [InlineData(160, 160, 52)]
    [InlineData(160, 161, 52)]
    public void Age_uses_the_receipt_clock_but_the_next_target_starts_at_handover(int received, int handled, int charge, int? scheduler = null)
    {
        var h = RoundHarness.Running();
        long arrival = h.TimeAtClock(0, received);
        long later = h.TimeAtClock(0, handled);
        h.Round.Advance(h.TimeAtClock(0, scheduler ?? handled));

        LogicalPoint centre = ReferenceCentre(0, 0, 100);
        var events = h.Round.Shot(arrival, new RankedShotClaim(42, 0, 0, 100, centre.X, centre.Y), later);
        Assert.Equal(ShotStatus.Hit, Decided(events).Status);

        h.Round.Abort(RankedAbortReason.Restart, later);
        var envelope = h.Round.Record.Envelope;
        var shot = envelope.Shots[^1];
        Assert.Equal((arrival - RoundHarness.StartUs, received, received - 100, charge),
            (shot.ArrivalUs, shot.ServerClock, shot.Age, shot.Charge));
        Assert.Equal(later - RoundHarness.StartUs, shot.HandledUs ?? shot.ArrivalUs);
        Assert.Equal(new RankedTargetRecord(1, 101, charge, later - RoundHarness.StartUs), envelope.Targets[1]);
        var round = RankedRecordSerializer.Deserialize(RankedRecordSerializer.Serialize(h.Round.Record));
        Assert.Empty(RankedAudit.Verify(round).Mismatches);
    }

    [Fact]
    public void Times_before_the_start_act_at_the_start()
    {
        var h = new RoundHarness();
        h.Round.Shot(RoundHarness.StartUs - 500_000, CornerMiss(0, 0));
        h.Round.Abort(RankedAbortReason.Restart, RoundHarness.StartUs - 400_000);
        var envelope = h.Round.Record.Envelope;
        Assert.Equal((0L, 0L), (envelope.Shots[0].ArrivalUs, envelope.End.AtUs));
    }

    [Fact]
    public void A_shot_whose_own_advance_ends_the_round_follows_the_round_end_and_is_not_recorded()
    {
        var h = RoundHarness.Running();
        var twin = RoundHarness.Running();
        long missUs = h.SpawnUs(0) + RankedTicks.ToMicroseconds(106);
        h.Round.Shot(missUs, CornerMiss(0, 100));
        twin.Round.Shot(missUs, CornerMiss(0, 100));

        // Clock 7300 is past the deadline 7200 + 8, so the shot's own advance completes the round first.
        long arrival = h.SpawnUs(0) + RankedTicks.ToMicroseconds(7300);
        var feed = twin.Round.Advance(arrival);
        Assert.IsType<RoundEndedEvent>(feed[^1]);

        var events = h.Round.Shot(arrival, CornerMiss(1, 7290));
        Assert.Equal(feed.Append(new ShotDecidedEvent(1, ShotStatus.Rejected, "notRunning", 0, 0, 1)), events);
        Assert.Single(h.Round.Record.Envelope.Shots);
    }

    [Fact]
    public void The_next_target_clock_starts_when_the_hit_arrived()
    {
        var h = RoundHarness.Running();
        h.ShotAt(0, 100, 6);
        Assert.Equal(new ShotDecidedEvent(1, ShotStatus.Hit, null, 1, 2, 0), Decided(h.ShotAt(1, 50, 6)));
        var shot = EnvelopeAfterAbort(h).Shots[^1];
        Assert.Equal((56, 6, 151), (shot.ServerClock, shot.Age, shot.RoundTick));
    }

    [Fact]
    public void A_miss_keeps_the_target()
    {
        var h = RoundHarness.Running();
        var events = h.ShotAt(0, 100, 6, dx: 40);
        Assert.Equal(new ShotDecidedEvent(0, ShotStatus.Miss, null, 0, 0, 1), Assert.Single(events));
        Assert.Equal(RankedPhase.Running, h.Round.Phase);
    }

    [Theory]
    [InlineData(1), InlineData(8), InlineData(9), InlineData(60)]
    public void Ages_from_1_to_60_are_judged(int age)
    {
        var h = RoundHarness.Running();
        Assert.Equal(ShotStatus.Hit, Decided(h.ShotAt(0, 100, age)).Status);
    }

    [Fact]
    public void A_shot_during_the_countdown_is_rejected_notRunning_and_recorded()
    {
        var h = new RoundHarness();
        var claim = new RankedShotClaim(42, 0, 0, 0, 960 * 256, 540 * 256);
        var events = h.Round.Shot(RoundHarness.StartUs + 1_000_000, claim);
        Assert.Equal(new RankedEvent[] { new ShotDecidedEvent(0, ShotStatus.Rejected, "notRunning", 0, 0, 0) }, events);
        Assert.Equal(RankedPhase.Countdown, h.Round.Phase);

        h.Round.Abort(RankedAbortReason.Restart, RoundHarness.StartUs + 2_000_000);
        Assert.Equal(
            new RankedShotRecord(0, 42, 0, 0, 960 * 256, 540 * 256, 1_000_000, null, null, null, 8, false, "notRunning", null, 0),
            Assert.Single(h.Round.Record.Envelope.Shots));
        Assert.Empty(h.Round.Record.Replay.Shots);
    }

    [Fact]
    public void A_shot_after_the_round_ended_is_rejected_and_not_recorded()
    {
        var h = RoundHarness.Running();
        h.ShotAt(0, 100, 6, dx: 40);
        h.AdvanceToClock(0, 7300);
        var record = h.Round.Record;

        var events = h.ShotAt(0, 7290, 20);
        Assert.Equal(new RankedEvent[] { new ShotDecidedEvent(1, ShotStatus.Rejected, "notRunning", 0, 0, 1) }, events);
        Assert.Same(record, h.Round.Record);
        Assert.Single(h.Round.Record.Envelope.Shots);
    }

    [Fact]
    public void A_hit_older_than_the_window_charges_the_excess_to_the_next_target()
    {
        var h = RoundHarness.Running();
        var events = h.ShotAt(0, 100, age: 12);
        Assert.Equal(new TargetSpawnedEvent(1, 101, 4, ReferenceState(1, 101, 4)), events[1]);

        // The feed goes on from the start tick: the changes it sends are the reference ones after tick 4.
        var reference = new ChaosMotion(RoundHarness.Expected(1, 101), Ruleset.ChaosClickV1);
        var expected = new List<RankedEvent>();
        for (int clock = 1; clock <= 300; clock++)
        {
            int before = reference.Changes;
            reference.Step();
            if (clock > 4 && reference.Changes > before)
            {
                expected.Add(new TargetChangedEvent(1, clock, reference.State));
            }
        }

        Assert.NotEmpty(expected);
        Assert.Equal(expected, h.AdvanceToClock(1, 300));

        var envelope = EnvelopeAfterAbort(h);
        Assert.Equal((12, 8, 4), (envelope.Shots[^1].Age, envelope.Shots[^1].Window, envelope.Shots[^1].Charge));
        Assert.Equal(new RankedTargetRecord(1, 101, 4, h.SpawnUs(1) - RoundHarness.StartUs), envelope.Targets[1]);
    }

    [Fact]
    public void A_miss_older_than_the_window_is_not_charged()
    {
        var h = RoundHarness.Running();
        Assert.Equal(ShotStatus.Miss, Decided(h.ShotAt(0, 100, age: 12, dx: 40)).Status);
        var shot = EnvelopeAfterAbort(h).Shots[^1];
        Assert.Equal((12, 8, 0), (shot.Age, shot.Window, shot.Charge));
    }

    [Fact]
    public void A_shot_before_the_start_tick_is_rejected_notShown()
    {
        var h = RoundHarness.Running();
        h.ShotAt(0, 100, age: 12);
        Assert.Equal("notShown", Decided(h.ShotAt(1, 3, 6)).Reason);
        var shot = EnvelopeAfterAbort(h).Shots[^1];
        Assert.Equal((9, 6, (int?)null, (int?)null, 0), (shot.ServerClock, shot.Age, shot.Window, shot.RoundTick, shot.Charge));
    }

    [Fact]
    public void The_window_follows_pings_noted_during_the_round()
    {
        var h = RoundHarness.Running();
        h.Round.NotePing(new PingSample(h.NowUs, h.NowUs + 100_000));   // 12 ticks, so W = min(12 + 4, 18) = 16
        var events = h.ShotAt(0, 100, 15);
        Assert.Equal(ShotStatus.Hit, Decided(events).Status);
        Assert.Equal(0, Assert.IsType<TargetSpawnedEvent>(events[^1]).StartTick);
        var shot = EnvelopeAfterAbort(h).Shots[^1];
        Assert.Equal((16, 0, 9), (shot.Window, shot.Charge, shot.PingCount));
    }

    [Fact]
    public void A_late_hit_during_the_end_wait_continues_the_round()
    {
        var h = RoundHarness.Running();
        h.AdvanceToClock(0, 7203);
        Assert.Equal(RankedPhase.Ending, h.Round.Phase);

        var events = h.ShotAt(0, 7195, 8);
        Assert.Equal(new TargetSpawnedEvent(1, 7196, 0, ReferenceState(1, 7196, 0)), events[^1]);
        Assert.Equal(RankedPhase.Running, h.Round.Phase);

        // Target 1 ends at clock 7200 - 7196 = 4, and the end wait is 8.
        Assert.DoesNotContain(h.AdvanceToClock(1, 11), e => e is RoundEndedEvent);
        var ended = Assert.IsType<RoundEndedEvent>(h.AdvanceToClock(1, 12)[^1]);
        Assert.Equal((RoundState.Completed, 1, 100), (ended.Result.Terminal, ended.Result.Hits, ended.Result.Score));
    }

    [Fact]
    public void A_hit_on_round_tick_7199_completes_the_round_at_once()
    {
        var h = RoundHarness.Running();
        var events = h.ShotAt(0, 7199, 6);
        Assert.Equal(2, events.Count);
        Assert.Equal(new ShotDecidedEvent(0, ShotStatus.Hit, null, 0, 1, 0), events[0]);
        var ended = Assert.IsType<RoundEndedEvent>(events[1]);
        Assert.Equal((RoundState.Completed, 1, (string?)null), (ended.Result.Terminal, ended.Result.Hits, ended.AbortReason));
        Assert.Equal(RankedPhase.Completed, h.Round.Phase);
        Assert.Single(h.Round.Record.Envelope.Targets);
        Assert.Equal(7199, h.Round.Record.Envelope.Shots[^1].RoundTick);
    }

    [Fact]
    public void A_wire_legal_target_tick_can_still_map_to_round_tick_7200()
    {
        var h = RoundHarness.Running();
        h.ShotAt(0, 100, 6);
        h.AdvanceToClock(1, 7105);
        Assert.Equal(RankedPhase.Ending, h.Round.Phase);
        var d = Decided(h.ShotAt(1, 7099, 6));
        Assert.Equal((ShotStatus.Rejected, "afterEnd"), (d.Status, d.Reason));
    }

    [Fact]
    public void Same_tick_twice_is_rejected_by_the_simulation()
    {
        var h = RoundHarness.Running();
        h.ShotAt(0, 100, 6, dx: 40);
        Assert.Equal(new ShotDecidedEvent(1, ShotStatus.Rejected, "tickAlreadyUsed", 0, 0, 1), Decided(h.ShotAt(0, 100, 6)));
        h.Round.Abort(RankedAbortReason.Restart, h.NowUs);
        var record = h.Round.Record;
        Assert.Equal((true, (string?)null), (record.Envelope.Shots[^1].Passed, record.Envelope.Shots[^1].Reason));
        Assert.Equal((ShotStatus.Rejected, (RejectReason?)RejectReason.TickAlreadyUsed), (record.Replay.Shots[^1].Status, record.Replay.Shots[^1].Reason));
    }

    [Fact]
    public void A_target_charged_past_the_end_ends_the_round_after_the_wait()
    {
        var h = RoundHarness.Running();
        h.Round.NotePing(new PingSample(h.NowUs, h.NowUs + 150_000));   // 18 ticks: W = 18, end wait 22

        // It arrives at clock 7218, before the deadline 7200 + 22.
        var events = h.ShotAt(0, 7197, age: 21);
        Assert.Equal(ShotStatus.Hit, Decided(events).Status);
        Assert.Equal(new TargetSpawnedEvent(1, 7198, 3, ReferenceState(1, 7198, 3)), events[^1]);

        // B = 7198, so target 1 ends at clock 2, already behind its start tick 3; the wait runs to 2 + 22.
        Assert.DoesNotContain(h.AdvanceToClock(1, 23), e => e is RoundEndedEvent);
        var ended = Assert.IsType<RoundEndedEvent>(h.AdvanceToClock(1, 24)[^1]);
        Assert.Equal((RoundState.Completed, 1), (ended.Result.Terminal, ended.Result.Hits));
        var shot = h.Round.Record.Envelope.Shots[^1];
        Assert.Equal((7218, 21, 18, 3), (shot.ServerClock, shot.Age, shot.Window, shot.Charge));
    }
}
