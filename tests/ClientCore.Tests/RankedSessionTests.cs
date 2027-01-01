using System;
using System.Linq;
using PrecisionArena.Protocol;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class RankedSessionTests
{
    // Far from every reference centre, so a click there never hits.
    private const int FarX = 480_000;
    private const int FarY = 260_000;

    [Fact]
    public void A_spawned_target_appears_after_the_render_margin()
    {
        var d = RankedSessionDriver.InRound();
        d.Deliver(d.Spawned(targetId: 0, roundTick: 0, startTick: 0), atUs: 1_000_000);
        d.PumpAt(1_016_666);
        Assert.Empty(d.LastSnapshot.Targets);
        d.PumpAt(1_016_667);
        Assert.Equal(d.ReferenceCentre(clock: 0), d.ShownCentre());
    }

    [Fact]
    public void A_late_change_jumps_to_the_right_state_and_is_counted()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        Assert.NotEqual(d.UnchangedCentre(45), d.ReferenceCentre(45));
        d.PumpAtClock(45);
        d.Deliver(d.ChangedAt(tick: 40), atUs: d.UsAtClock(45));
        d.PumpAtClock(45);
        Assert.Equal((1, 5), (d.Session.Stats.LateChanges, d.Session.Stats.LateChangeTicks));
        Assert.Equal(d.ReferenceCentre(clock: 45), d.ShownCentre());
    }

    [Fact]
    public void A_change_is_late_by_its_receipt_time_even_without_a_pump_in_between()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.Deliver(d.ChangedAt(tick: 40), atUs: d.UsAtClock(45));
        d.PumpAtClock(46);
        Assert.Equal((1, 5), (d.Session.Stats.LateChanges, d.Session.Stats.LateChangeTicks));
        Assert.Equal(d.ReferenceCentre(clock: 46), d.ShownCentre());
    }

    [Fact]
    public void A_change_that_arrives_far_ahead_of_its_tick_moves_the_target_clock_forward()
    {
        // The server sent the change at its clock 40, so the spawn reached the game 28 ticks later than this change did.
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(10);
        d.Deliver(d.ChangedAt(tick: 40), atUs: d.UsAtClock(10));
        d.PumpAtClock(10);
        Assert.Equal(38, d.LastSnapshot.Tick);
        Assert.Equal(d.ReferenceCentre(clock: 38), d.ShownCentre());
        Assert.Equal((1, 28), (d.Session.Stats.ClockJumps, d.Session.Stats.ClockJumpTicks));

        d.PumpAt(d.UsAtClock(10) + RankedSessionDriver.MarginUs);
        Assert.Equal(40, d.LastSnapshot.Tick);
        Assert.Equal(d.ReferenceCentre(clock: 40), d.ShownCentre());
        Assert.Equal(0, d.Session.Stats.LateChanges);
    }

    [Theory]
    [InlineData(36, 0, 0)]   // 4 ticks ahead is M + J: within the jitter allowance
    [InlineData(35, 1, 3)]
    public void The_target_clock_moves_only_when_a_change_is_more_than_the_jitter_allowance_ahead(int receiptClock, int jumps, int jumpTicks)
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.Deliver(d.ChangedAt(tick: 40), atUs: d.UsAtClock(receiptClock));
        d.PumpAtClock(receiptClock);
        Assert.Equal((jumps, jumpTicks), (d.Session.Stats.ClockJumps, d.Session.Stats.ClockJumpTicks));
        Assert.Equal(receiptClock + jumpTicks, d.LastSnapshot.Tick);
    }

    [Fact]
    public void A_click_before_the_clock_moved_is_sent_at_the_clock_it_was_fired_on()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(9);
        long receipt = d.UsAtClock(10);
        d.Deliver(d.ChangedAt(tick: 40), atUs: receipt);
        d.Shoot(receipt - 1, FarX, FarY);
        d.Shoot(receipt, FarX, FarY);
        d.PumpAt(receipt + 1_000);
        Assert.Equal(new[] { 9, 38 }, d.SentSoFar().OfType<ShotMessage>().Select(s => s.TargetTick));
    }

    [Fact]
    public void A_change_received_with_its_spawn_starts_the_target_at_that_change()
    {
        // Held up behind a lost packet, the spawn arrived together with a change the server sent at its clock 40.
        var d = RankedSessionDriver.InRound();
        d.Deliver(d.Spawned(targetId: 0, roundTick: 0, startTick: 0), RankedSessionDriver.SpawnUs);
        d.Deliver(d.ChangedAt(tick: 40), RankedSessionDriver.SpawnUs);
        d.PumpAt(RankedSessionDriver.SpawnUs);
        Assert.Empty(d.LastSnapshot.Targets);

        d.PumpAt(d.AnchorUs);
        Assert.Equal(40, d.LastSnapshot.Tick);
        Assert.Equal(d.ReferenceCentre(clock: 40), d.ShownCentre());
        Assert.Equal((1, 40), (d.Session.Stats.ClockJumps, d.Session.Stats.ClockJumpTicks));
    }

    [Theory]
    [InlineData("static_click_v1", 1)]
    [InlineData("chaos_click_v1", 2)]
    public void Start_requires_chaos_click_v1(string rulesetId, int schemaVersion)
    {
        var d = RankedSessionDriver.SignedIn();
        d.Session.Start(RankedSessionDriver.Request() with { RulesetId = rulesetId, SchemaVersion = schemaVersion });
        d.PumpAt(0);
        Assert.Equal(SessionErrorCodes.InvalidRequest, Assert.Single(d.Log.Errors).Code);
        Assert.Equal(SessionPhase.Idle, d.Session.Phase);
        Assert.Empty(d.SentSoFar());
    }

    [Fact]
    public void Start_without_a_signed_in_connection_fails_notSignedIn()
    {
        var d = RankedSessionDriver.NotSignedIn();
        d.Session.Start(RankedSessionDriver.Request());
        Assert.Empty(d.Log.All);
        d.PumpAt(0);
        Assert.Equal(SessionErrorCodes.NotSignedIn, Assert.Single(d.Log.Errors).Code);
        Assert.Equal(SessionPhase.Idle, d.Session.Phase);
    }

    [Fact]
    public void Start_sends_startRound()
    {
        var d = RankedSessionDriver.SignedIn();
        d.Session.Start(RankedSessionDriver.Request());
        Assert.Equal(SessionPhase.Preparing, d.Session.Phase);
        Assert.IsType<StartRoundMessage>(Assert.Single(d.SentSoFar()));
        d.PumpAt(0);
        Assert.Equal((SessionStates.Preparing, -1L), (d.LastSnapshot.State, d.Session.RoundId));

        d.Deliver(d.Starting(), atUs: 5_000);
        d.PumpAt(5_000);
        Assert.Equal((SessionPhase.Countdown, RankedSessionDriver.RoundId), (d.Session.Phase, d.Session.RoundId));
        Assert.Equal((SessionStates.Countdown, RankedSessionDriver.RulesHash), (d.LastSnapshot.State, d.LastSnapshot.RulesHash));
    }

    [Fact]
    public void Countdown_uses_receipt_and_never_arms_input()
    {
        var d = RankedSessionDriver.InRound();
        using var connection = d.Connection;
        var session = d.Session;
        var values = new[] { 0, 999, 1000, 2999, 3000 }.Select(elapsedMs =>
        {
            d.PumpAt(RankedSessionDriver.StartingUs + elapsedMs * 1_000L);
            return session.CountdownSeconds;
        }).ToArray();
        Assert.Equal(new int?[] { 3, 3, 2, 1, null }, values);
        Assert.Equal(SessionPhase.Countdown, session.Phase);
        d.Shoot(d.Clock.NowMicroseconds, FarX, FarY);
        session.Pump();
        Assert.Equal(ShotReasons.NotRunning, Assert.Single(d.Log.Shots).Reason);
        Assert.Empty(d.SentSoFar().OfType<ShotMessage>());
        d.WithShownTarget(0);
        Assert.Equal(SessionPhase.Running, session.Phase);
        Assert.Null(session.CountdownSeconds);
    }

    [Fact]
    public void A_delayed_pump_shows_only_the_remaining_server_countdown()
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        d.Session.Start(RankedSessionDriver.Request());
        Assert.Null(d.Session.CountdownSeconds);
        d.Transport.Deliver(d.Starting() with { CountdownMs = 1250 }, receiptUs: 100_000);
        d.PumpAt(350_000);
        Assert.Equal(1, d.Session.CountdownSeconds);
        d.PumpAt(1_349_999);
        Assert.Equal(1, d.Session.CountdownSeconds);
        d.PumpAt(1_350_000);
        Assert.Null(d.Session.CountdownSeconds);
    }

    [Fact]
    public void A_second_start_during_a_round_fails_busy()
    {
        var d = RankedSessionDriver.InRound();
        d.Session.Start(RankedSessionDriver.Request());
        d.PumpAt(20_000);
        Assert.Equal(SessionErrorCodes.Busy, Assert.Single(d.Log.Errors).Code);
        Assert.Equal(SessionPhase.Countdown, d.Session.Phase);
        Assert.Single(d.SentSoFar().OfType<StartRoundMessage>());
    }

    [Fact]
    public void The_displayed_target_follows_the_shared_chaos_motion()
    {
        var d = RankedSessionDriver.InRound(firstChangeTick: 60).WithShownTarget(0);
        Assert.True(d.ReferenceBounces(50) > 0);
        d.PumpAtClock(50);
        Assert.Equal(d.ReferenceCentre(clock: 50), d.ShownCentre());
        Assert.Equal((SessionStates.Running, 50), (d.LastSnapshot.State, d.LastSnapshot.Tick));
        Assert.Equal(32 * 256, d.LastSnapshot.Targets[0].Radius);
    }

    [Fact]
    public void A_change_on_time_is_applied_at_its_tick()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        Assert.NotEqual(d.UnchangedCentre(40), d.ReferenceCentre(40));
        // M + J = 4 ticks ahead: the earliest a change can arrive without showing that the target clock started late.
        d.Deliver(d.ChangedAt(tick: 40), atUs: d.UsAtClock(36));
        d.PumpAtClock(39);
        Assert.Equal(d.ReferenceCentre(clock: 39), d.ShownCentre());
        d.PumpAtClock(40);
        Assert.Equal(d.ReferenceCentre(clock: 40), d.ShownCentre());
        d.PumpAtClock(55);
        Assert.Equal(d.ReferenceCentre(clock: 55), d.ShownCentre());
        Assert.Equal((0, 0), (d.Session.Stats.LateChanges, d.Session.Stats.LateChangeTicks));
    }

    [Fact]
    public void A_change_for_another_target_is_ignored()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(45);
        d.Deliver(d.ChangedAt(tick: 40, targetId: 3), atUs: d.UsAtClock(45));
        d.PumpAtClock(46);
        Assert.Equal(d.UnchangedCentre(46), d.ShownCentre());
        Assert.Equal(0, d.Session.Stats.LateChanges);
    }

    [Fact]
    public void A_shot_names_the_shown_target_and_its_clock()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(100);
        int sequence = d.Shoot(d.AnchorUs + RankedSessionDriver.ToMicroseconds(100), FarX, FarY);
        d.PumpAtClock(101);
        var shot = Assert.Single(d.SentSoFar().OfType<ShotMessage>());
        Assert.Equal((RankedSessionDriver.RoundId, sequence, 0, 100, FarX, FarY), (shot.RoundId, shot.Sequence, shot.TargetId, shot.TargetTick, shot.X, shot.Y));
        Assert.Empty(d.Log.Shots);
        Assert.Single(d.LastSnapshot.Targets);
    }

    [Fact]
    public void Clicks_with_no_target_shown_are_not_sent()
    {
        var d = RankedSessionDriver.InRound();
        d.Deliver(d.Spawned(targetId: 0, roundTick: 0, startTick: 0), atUs: 1_000_000);
        d.Shoot(1_010_000, FarX, FarY);
        d.PumpAt(1_020_000);
        var outcome = Assert.Single(d.Log.Shots);
        Assert.Equal(("rejected", ShotReasons.NoTarget, (int?)null), (outcome.Status, outcome.Reason, outcome.TargetId));
        Assert.Empty(d.SentSoFar().OfType<ShotMessage>());
        Assert.Equal(1, d.Session.Stats.DroppedShots);
    }

    [Fact]
    public void Queued_shots_are_checked_in_order()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(10);
        long now = d.Clock.NowMicroseconds;
        d.Shoot(now, x: -1, y: FarY);
        d.Shoot(now, FarX, FarY, roundId: RankedSessionDriver.RoundId + 1);
        d.Shoot(now + 1_000_000, FarX, FarY);
        d.PumpAtClock(11);
        Assert.Equal(
            new[] { ShotReasons.InvalidPayload, ShotReasons.WrongRound, ShotReasons.FutureTimestamp },
            d.Log.Shots.Select(o => o.Reason));
        Assert.Empty(d.SentSoFar().OfType<ShotMessage>());
        Assert.Equal(0, d.Session.Stats.DroppedShots);
    }

    [Fact]
    public void A_shot_at_or_after_the_end_is_not_running()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(5, roundTick: 7150);
        d.PumpAtClock(49);
        d.Shoot(d.UsAtClock(50), FarX, FarY);
        d.PumpAtClock(51);
        Assert.Equal(ShotReasons.NotRunning, Assert.Single(d.Log.Shots).Reason);
        Assert.Empty(d.SentSoFar().OfType<ShotMessage>());
    }

    [Fact]
    public void A_provisional_hit_hides_the_target_until_the_next_spawn()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(90);
        int earlierMiss = d.Shoot(d.Clock.NowMicroseconds, FarX, FarY);
        d.PumpAtClock(100);
        int sequence = d.ShootAtShownCentre();
        d.PumpAtClock(100);
        Assert.Empty(d.LastSnapshot.Targets);

        // The earlier shot's miss says nothing about the provisional hit, and clicks meanwhile aren't sent.
        d.Shoot(d.UsAtClock(105), FarX, FarY);
        d.Deliver(RankedSessionDriver.Decided(earlierMiss, RankedShotStatuses.Miss, hits: 0, misses: 1), d.UsAtClock(108));
        d.PumpAtClock(110);
        Assert.Empty(d.LastSnapshot.Targets);
        Assert.Equal(new[] { (string?)null, ShotReasons.NoTarget }, d.Log.Shots.Select(o => o.Reason));
        Assert.Equal(new[] { earlierMiss, sequence }, d.SentSoFar().OfType<ShotMessage>().Select(s => s.Sequence));

        long receipt = d.UsAtClock(112);
        d.Deliver(RankedSessionDriver.Decided(sequence, RankedShotStatuses.Hit, hits: 1, misses: 0), receipt);
        d.Deliver(d.Spawned(targetId: 1, roundTick: 101, startTick: 0), receipt);
        d.PumpAt(receipt + 1_000);
        Assert.Empty(d.LastSnapshot.Targets);
        d.PumpAt(receipt + RankedSessionDriver.MarginUs);
        Assert.Equal(1, Assert.Single(d.LastSnapshot.Targets).Id);
        Assert.Equal(d.ReferenceCentre(clock: 0), d.ShownCentre());
        Assert.Equal(0, d.Session.Stats.ProvisionalMismatches);
    }

    [Fact]
    public void A_server_miss_after_a_provisional_hit_shows_the_target_again()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(100);
        int sequence = d.ShootAtShownCentre();
        d.PumpAtClock(100);
        Assert.Empty(d.LastSnapshot.Targets);

        d.Deliver(RankedSessionDriver.Decided(sequence, RankedShotStatuses.Miss, hits: 0, misses: 1), d.UsAtClock(110));
        d.PumpAtClock(112);
        Assert.Equal(0, Assert.Single(d.LastSnapshot.Targets).Id);
        Assert.Equal((112, 0, 1), (d.LastSnapshot.Tick, d.LastSnapshot.Hits, d.LastSnapshot.Misses));
        Assert.Equal(1, d.Session.Stats.ProvisionalMismatches);
        var outcome = Assert.Single(d.Log.Shots);
        Assert.Equal((sequence, "miss", 100, (int?)0, 0, 1), (outcome.Sequence, outcome.Status, outcome.AcceptedTick, outcome.TargetId, outcome.Hits, outcome.Misses));
    }

    [Fact]
    public void A_click_while_the_target_was_hidden_is_not_sent_though_the_server_shows_it_again_first()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(100);
        int hit = d.ShootAtShownCentre();
        d.PumpAtClock(100);
        Assert.Empty(d.LastSnapshot.Targets);

        // Both clicks are processed in the pump that also drains the overturning miss, received at clock 108.
        d.Shoot(d.UsAtClock(105), FarX, FarY);
        int afterShownAgain = d.Shoot(d.UsAtClock(109), FarX, FarY);
        d.Deliver(RankedSessionDriver.Decided(hit, RankedShotStatuses.Miss, hits: 0, misses: 1), d.UsAtClock(108));
        d.PumpAtClock(110);
        Assert.Equal(new[] { (string?)null, ShotReasons.NoTarget }, d.Log.Shots.Select(o => o.Reason));
        Assert.Equal(new[] { hit, afterShownAgain }, d.SentSoFar().OfType<ShotMessage>().Select(s => s.Sequence));
        Assert.Equal(1, d.Session.Stats.DroppedShots);
        Assert.Single(d.LastSnapshot.Targets);
    }

    [Fact]
    public void A_server_hit_the_game_missed_hides_the_target()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(100);
        int sequence = d.Shoot(d.Clock.NowMicroseconds, FarX, FarY);
        d.PumpAtClock(100);
        Assert.Single(d.LastSnapshot.Targets);

        d.Deliver(RankedSessionDriver.Decided(sequence, RankedShotStatuses.Hit, hits: 1, misses: 0), d.UsAtClock(110));
        d.PumpAtClock(112);
        Assert.Empty(d.LastSnapshot.Targets);
        Assert.Equal((1, 0), (d.LastSnapshot.Hits, d.LastSnapshot.Misses));
        Assert.Equal(1, d.Session.Stats.ProvisionalMismatches);
    }

    [Fact]
    public void Round_time_holds_during_the_gap()
    {
        var d = RankedSessionDriver.InRound(firstChangeTick: 200).WithShownTarget(0);
        (int x, int y) = d.ReferenceCentre(100);
        int sequence = d.Shoot(d.UsAtClock(100), x, y);
        d.PumpAtClock(100);
        Assert.Empty(d.LastSnapshot.Targets);
        Assert.Equal(100, d.LastSnapshot.Tick);
        d.PumpAtClock(130);
        Assert.Equal(100, d.LastSnapshot.Tick);

        long receipt = d.UsAtClock(130);
        d.Deliver(RankedSessionDriver.Decided(sequence, RankedShotStatuses.Hit, hits: 1, misses: 0), receipt);
        d.Deliver(d.Spawned(targetId: 1, roundTick: 101, startTick: 0), receipt);
        d.PumpAt(receipt + 1_000);
        Assert.Equal(100, d.LastSnapshot.Tick);
        d.PumpAtClock(0);
        Assert.Equal(101, d.LastSnapshot.Tick);
        d.PumpAtClock(5);
        Assert.Equal(106, d.LastSnapshot.Tick);
    }

    [Fact]
    public void A_charged_target_starts_at_its_start_tick()
    {
        var d = RankedSessionDriver.InRound();
        d.Deliver(d.Spawned(targetId: 0, roundTick: 0, startTick: 4), atUs: 1_000_000);
        d.PumpAt(1_016_667);
        Assert.Equal(4, d.LastSnapshot.Tick);
        Assert.Equal(d.ReferenceCentre(clock: 4), d.ShownCentre());
        Assert.Equal(4, d.Session.Stats.ChargedTicks);
        d.PumpAtClock(14);
        Assert.Equal(14, d.LastSnapshot.Tick);
        Assert.Equal(d.ReferenceCentre(clock: 14), d.ShownCentre());
    }

    [Fact]
    public void Reaching_the_end_locally_waits_for_the_official_result()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(5, roundTick: 7150);
        d.PumpAtClock(49);
        Assert.Equal((SessionPhase.Running, 7199), (d.Session.Phase, d.LastSnapshot.Tick));
        d.PumpAtClock(50);
        Assert.Equal(SessionPhase.Finalizing, d.Session.Phase);
        Assert.Equal((SessionStates.Finalizing, 7200), (d.LastSnapshot.State, d.LastSnapshot.Tick));
        Assert.Empty(d.LastSnapshot.Targets);

        long receipt = d.UsAtClock(55);
        d.Deliver(d.Spawned(targetId: 6, roundTick: 7190, startTick: 0), receipt);
        d.PumpAt(receipt);
        Assert.Equal(SessionPhase.Running, d.Session.Phase);
        d.PumpAt(receipt + RankedSessionDriver.MarginUs);
        Assert.Equal((6, 7190), (Assert.Single(d.LastSnapshot.Targets).Id, d.LastSnapshot.Tick));
    }

    [Theory]
    [InlineData(RankedTerminals.Completed, null, SessionPhase.Completed)]
    [InlineData(RankedTerminals.Aborted, "protocolViolation", SessionPhase.Aborted)]
    public void RoundEnded_completes_with_only_server_values(string terminal, string? abortReason, SessionPhase phase)
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.Deliver(RankedSessionDriver.Ended(terminal, abortReason), atUs: d.UsAtClock(10));
        d.PumpAtClock(11);
        var result = Assert.Single(d.Log.Results);
        Assert.Equal(
            new SessionResultDto
            {
                RoundId = RankedSessionDriver.RoundId,
                Origin = "Ranked",
                Terminal = terminal,
                AbortReason = abortReason,
                RulesHash = RankedSessionDriver.RulesHash,
                RulesetVersion = 1,
                SimulationVersion = 1,
                ProtocolVersion = RankedProtocol.Version,
                Hits = 43,
                Misses = 7,
                Expired = 1,
                Rejected = 2,
                Score = 4300,
                AccuracyBasisPoints = 8600,
                MedianAcquisitionTicks = 51,
                MeanAcquisitionTicksX1000 = 52_345,
            },
            result);
        Assert.Null(PayloadLimits.Validate(result));
        Assert.Equal(phase, d.Session.Phase);
        Assert.Equal((SessionMapper.Name(phase), 43, 7, 0), (d.LastSnapshot.State, d.LastSnapshot.Hits, d.LastSnapshot.Misses, d.LastSnapshot.Expired));
        Assert.Empty(d.LastSnapshot.Targets);
    }

    [Fact]
    public void Metadata_is_visible_inside_Completed_and_reset_on_start()
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        var session = d.Session;
        RankedSettlement? observedInCallback = null;
        session.Completed += _ => observedInCallback = session.Settlement;
        session.Start(RankedSessionDriver.Request());
        d.Transport.Deliver(d.Starting() with { RoundId = 0 });
        var end = RankedSessionDriver.Ended() with { RoundId = 0, Rank = 3 };
        d.Transport.Deliver(end);
        d.Transport.Deliver(end with { Rank = 4 });
        session.Pump();

        Assert.Equal(new RankedSettlement(0, true, 3), observedInCallback);
        Assert.Equal(observedInCallback, session.Settlement);
        Assert.Single(d.Log.Results);

        session.Start(RankedSessionDriver.Request());
        Assert.Null(session.Settlement);
        d.Transport.Deliver(d.Starting());
        d.Transport.Deliver(end);
        session.Pump();
        Assert.Null(session.Settlement);
        Assert.Single(d.Log.Results);

        d.Transport.Deliver(RankedSessionDriver.Ended() with { NewBest = false, Rank = null });
        session.Pump();
        Assert.Equal(new RankedSettlement(RankedSessionDriver.RoundId, false, null), observedInCallback);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void A_restart_from_a_terminal_handler_preserves_metadata_for_every_observer(bool awaitStop, bool restartFromSnapshot)
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        using var session = awaitStop ? GameSession(d, out _) : d.Session;
        RankedSettlement? snapshotMetadata = null;
        RankedSettlement? firstMetadata = null;
        RankedSettlement? secondMetadata = null;
        session.StateChanged += snapshot =>
        {
            if (restartFromSnapshot && snapshot.State == SessionStates.Completed)
            {
                session.Start(RankedSessionDriver.Request());
            }
        };
        session.StateChanged += snapshot =>
        {
            if (snapshot.State == SessionStates.Completed)
            {
                snapshotMetadata = session.Settlement;
            }
        };
        session.Completed += _ =>
        {
            firstMetadata = session.Settlement;
            if (!restartFromSnapshot)
            {
                session.Start(RankedSessionDriver.Request());
            }
        };
        session.Completed += _ => secondMetadata = session.Settlement;

        session.Start(RankedSessionDriver.Request());
        d.Transport.Deliver(d.Starting() with { RoundId = 0 });
        d.Transport.Deliver(RankedSessionDriver.Ended() with { RoundId = 0, Rank = 3 });
        session.Pump();

        var expected = new RankedSettlement(0, true, 3);
        Assert.Equal(expected, firstMetadata);
        Assert.Equal(expected, secondMetadata);
        Assert.Equal(expected, snapshotMetadata);
        Assert.Equal(SessionPhase.Preparing, session.Phase);
        Assert.Null(session.Settlement);
        Assert.Equal(2, d.SentSoFar().OfType<StartRoundMessage>().Count());
    }

    [Fact]
    public void A_terminal_snapshot_queued_by_a_nested_pump_retains_its_own_metadata()
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        using var session = GameSession(d, out var log);
        RankedSettlement? observed = null;
        session.StateChanged += snapshot =>
        {
            if (snapshot.State == SessionStates.Preparing)
            {
                d.Transport.Deliver(d.Starting());
                d.Transport.Deliver(RankedSessionDriver.Ended());
                session.Pump();
                session.Start(RankedSessionDriver.Request());
            }
            else if (snapshot.State == SessionStates.Completed)
            {
                observed = session.Settlement;
            }
        };

        session.Start(RankedSessionDriver.Request());
        session.Pump();
        Assert.Equal(new RankedSettlement(RankedSessionDriver.RoundId, true, 12), observed);
        Assert.Single(log.Results);
        Assert.Null(session.Settlement);
    }

    [Fact]
    public void Messages_for_a_round_after_its_end_are_ignored()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.Log.Clear();
        long receipt = d.UsAtClock(10);
        d.Deliver(RankedSessionDriver.Ended(), receipt);
        d.Deliver(RankedSessionDriver.Decided(9, RankedShotStatuses.Rejected, hits: 50, misses: 50, reason: "notRunning"), receipt);
        d.Deliver(d.Spawned(targetId: 1, roundTick: 20, startTick: 0), receipt);
        d.Deliver(new ServerErrorMessage { Code = RankedErrorCodes.ServerShutdown, Message = "bye" }, receipt);
        d.PumpAt(receipt + 100_000);
        Assert.Equal(new[] { "state", "completed" }, d.Log.All.Select(e => e.Kind));
        Assert.Equal((SessionPhase.Completed, 43, 7), (d.Session.Phase, d.LastSnapshot.Hits, d.LastSnapshot.Misses));
    }

    [Fact]
    public void Events_raise_the_snapshot_first_then_the_rest_in_order()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.PumpAtClock(10);
        int sequence = d.Shoot(d.Clock.NowMicroseconds, FarX, FarY);
        d.PumpAtClock(10);
        d.Log.Clear();
        d.Shoot(d.Clock.NowMicroseconds, FarX, FarY);
        d.Deliver(RankedSessionDriver.Decided(sequence, RankedShotStatuses.Miss, hits: 0, misses: 1), d.UsAtClock(12));
        d.Deliver(RankedSessionDriver.Ended(), d.UsAtClock(12));
        d.PumpAtClock(12);
        Assert.Equal(new[] { "state", "shot", "completed", "shot" }, d.Log.All.Select(e => e.Kind));
        Assert.Equal(new[] { "miss", "rejected" }, d.Log.Shots.Select(o => o.Status));
    }

    [Fact]
    public void Stop_before_start_waits_for_matching_end()
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        using var session = GameSession(d, out var log);
        session.Start(RankedSessionDriver.Request());
        session.Stop(StopReason.Restart);
        session.Stop(StopReason.Menu);
        Assert.True(session.StopPending);
        Assert.Empty(d.SentSoFar().OfType<StopRoundMessage>());

        var starting = d.Starting() with { RoundId = 0 };
        d.Transport.Deliver(starting);
        d.Transport.Deliver(starting);
        d.Transport.Deliver(RankedSessionDriver.Ended());
        session.Pump();
        Assert.True(session.StopPending);
        Assert.Null(session.Settlement);
        Assert.Empty(log.Results);
        session.Stop(StopReason.FocusLoss);
        var stop = Assert.Single(d.SentSoFar().OfType<StopRoundMessage>());
        Assert.Equal(0L, stop.RoundId);
        Assert.Equal(RankedStopReasons.Restart, stop.Reason);

        d.Transport.Deliver(RankedSessionDriver.Ended() with { RoundId = 0 });
        session.Pump();
        Assert.Equal(RankedTerminals.Completed, Assert.Single(log.Results).Terminal);
        Assert.Equal(new RankedSettlement(0, true, 12), session.Settlement);
        Assert.False(session.StopPending);
        Assert.Empty(log.Errors);
    }

    [Fact]
    public void A_game_stop_blocks_shots_and_another_start_until_the_server_aborts()
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        using var session = GameSession(d, out var log);
        session.Start(RankedSessionDriver.Request());
        d.Transport.Deliver(d.Starting());
        d.Deliver(d.Spawned(0, 0, 0), RankedSessionDriver.SpawnUs);
        d.Clock.NowMicroseconds = d.AnchorUs;
        session.Pump();
        Assert.Single(log.LastSnapshot.Targets);

        session.Stop(StopReason.DisplayChange);
        session.Stop(StopReason.Restart);
        session.Start(RankedSessionDriver.Request());
        d.Deliver(d.Spawned(1, 1, 0), d.AnchorUs);
        d.Clock.NowMicroseconds = d.AnchorUs;
        var shots = new ShotRequestFactory();
        shots.Reset(session.RoundId);
        session.SubmitShot(shots.Next(d.AnchorUs, FarX, FarY, log.LastSnapshot.SnapshotId));
        session.Pump();

        var sent = d.SentSoFar();
        var stop = Assert.Single(sent.OfType<StopRoundMessage>());
        Assert.Equal((RankedSessionDriver.RoundId, RankedStopReasons.DisplayChange), (stop.RoundId, stop.Reason));
        Assert.Single(sent.OfType<StartRoundMessage>());
        Assert.Equal(SessionErrorCodes.Busy, Assert.Single(log.Errors).Code);
        Assert.Empty(sent.OfType<ShotMessage>());
        Assert.Equal(ShotReasons.NotRunning, Assert.Single(log.Shots).Reason);
        Assert.Empty(log.LastSnapshot.Targets);
        Assert.True(session.StopPending);

        d.Transport.Deliver(RankedSessionDriver.Ended(RankedTerminals.Aborted, stop.Reason) with { NewBest = false, Rank = null });
        session.Pump();
        Assert.Equal(RankedTerminals.Aborted, Assert.Single(log.Results).Terminal);
        Assert.Equal(new RankedSettlement(stop.RoundId, false, null), session.Settlement);
        Assert.False(session.StopPending);
        session.Start(RankedSessionDriver.Request());
        Assert.Equal(SessionPhase.Preparing, session.Phase);
    }

    [Theory]
    [InlineData(StopReason.Restart, "restart")]
    [InlineData(StopReason.Menu, "menu")]
    [InlineData(StopReason.FocusLoss, "focusLoss")]
    [InlineData(StopReason.DisplayChange, "displayChange")]
    public void Stop_posts_stopRound_and_aborts_locally(StopReason reason, string name)
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.Log.Clear();
        d.Session.Stop(reason);
        var snapshot = Assert.Single(d.Log.Snapshots);
        Assert.Equal(SessionStates.Aborted, snapshot.State);
        Assert.Empty(snapshot.Targets);
        Assert.Equal(SessionPhase.Aborted, d.Session.Phase);
        var stop = Assert.Single(d.SentSoFar().OfType<StopRoundMessage>());
        Assert.Equal((RankedSessionDriver.RoundId, name), (stop.RoundId, stop.Reason));

        d.Deliver(RankedSessionDriver.Ended(RankedTerminals.Aborted, name), d.UsAtClock(10));
        d.PumpAtClock(10);
        Assert.Empty(d.Log.Results);
        Assert.Null(d.Session.Settlement);
        Assert.False(d.Session.StopPending);
        Assert.Equal(SessionPhase.Aborted, d.Session.Phase);
    }

    [Fact]
    public void A_round_with_another_rules_hash_is_aborted_and_stopped()
    {
        var d = RankedSessionDriver.SignedIn();
        d.Session.Start(RankedSessionDriver.Request());
        d.PumpAt(0);

        d.Deliver(d.Starting() with { RulesHash = "not-the-chaos-click-v1-hash" }, atUs: 5_000);
        d.PumpAt(5_000);

        Assert.Equal(SessionErrorCodes.RulesMismatch, Assert.Single(d.Log.Errors).Code);
        Assert.Equal(SessionPhase.Aborted, d.Session.Phase);
        var stop = Assert.Single(d.SentSoFar().OfType<StopRoundMessage>());
        Assert.Equal((RankedSessionDriver.RoundId, "restart"), (stop.RoundId, stop.Reason));
    }

    [Fact]
    public void Stop_while_preparing_stops_the_round_once_the_server_names_it()
    {
        var d = RankedSessionDriver.SignedIn();
        d.Session.Start(RankedSessionDriver.Request());
        d.PumpAt(0);
        d.Session.Stop(StopReason.Menu);
        Assert.Equal(SessionPhase.Aborted, d.Session.Phase);
        d.Session.Start(RankedSessionDriver.Request());
        d.PumpAt(1_000);
        Assert.Equal(SessionErrorCodes.Busy, Assert.Single(d.Log.Errors).Code);

        d.Deliver(d.Starting(), atUs: 5_000);
        d.PumpAt(5_000);
        Assert.Equal(SessionPhase.Aborted, d.Session.Phase);
        var stop = Assert.Single(d.SentSoFar().OfType<StopRoundMessage>());
        Assert.Equal((RankedSessionDriver.RoundId, "menu"), (stop.RoundId, stop.Reason));
        Assert.Single(d.SentSoFar().OfType<StartRoundMessage>());

        d.Session.Start(RankedSessionDriver.Request());
        Assert.Equal(SessionPhase.Preparing, d.Session.Phase);
    }

    [Fact]
    public void A_bot_stop_before_the_id_suppresses_a_completion_racing_the_stop()
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        d.Session.Start(RankedSessionDriver.Request());
        d.Session.Stop(StopReason.Menu);
        d.Transport.Deliver(d.Starting() with { RoundId = 0 });
        d.Transport.Deliver(RankedSessionDriver.Ended() with { RoundId = 0 });
        d.Session.Pump();
        Assert.Equal(0L, Assert.Single(d.SentSoFar().OfType<StopRoundMessage>()).RoundId);
        Assert.Equal(SessionPhase.Aborted, d.Session.Phase);
        Assert.False(d.Session.StopPending);
        Assert.Null(d.Session.Settlement);
        Assert.Empty(d.Log.Results);
    }

    [Theory]
    [InlineData(RankedTerminals.Completed, null)]
    [InlineData(RankedTerminals.Aborted, "serverShutdown")]
    public void A_matching_end_wins_over_a_queued_close_during_a_game_stop(string terminal, string? abortReason)
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        using var session = GameSession(d, out var log);
        session.Start(RankedSessionDriver.Request());
        d.Transport.Deliver(d.Starting());
        session.Pump();
        session.Stop(StopReason.Restart);
        d.Transport.Deliver(new ServerErrorMessage { Code = RankedErrorCodes.ServerShutdown, Message = "stopping" });
        d.Transport.Deliver(RankedSessionDriver.Ended(terminal, abortReason) with { NewBest = false, Rank = null });
        d.Transport.Close("closed");
        session.Pump();
        session.Pump();

        Assert.Equal(terminal, Assert.Single(log.Results).Terminal);
        Assert.Empty(log.Errors);
        Assert.False(session.StopPending);
        Assert.Equal(new RankedSettlement(RankedSessionDriver.RoundId, false, null), session.Settlement);
        Assert.Equal(RankedErrorCodes.ServerShutdown, session.ClosingCode);
    }

    [Fact]
    public void A_refused_start_clears_the_game_stop_without_closing_the_connection()
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        using var session = GameSession(d, out var log);
        session.Start(RankedSessionDriver.Request());
        session.Stop(StopReason.Menu);
        d.Transport.Deliver(new ServerErrorMessage { Code = RankedErrorCodes.Busy, Message = "busy" });
        session.Pump();

        Assert.Equal(RankedErrorCodes.Busy, Assert.Single(log.Errors).Code);
        Assert.False(session.StopPending);
        Assert.Null(session.Settlement);
        Assert.Null(session.ClosingCode);
        Assert.Empty(log.Results);
        session.Start(RankedSessionDriver.Request());
        d.Transport.Deliver(d.Starting());
        session.Pump();
        Assert.Equal(SessionPhase.Countdown, session.Phase);
        Assert.Empty(d.SentSoFar().OfType<StopRoundMessage>());
    }

    [Theory]
    [InlineData(RankedErrorCodes.SaveFailed)]
    [InlineData(RankedErrorCodes.SaveUnconfirmed)]
    [InlineData(RankedErrorCodes.AuthFailed)]
    [InlineData(null)]
    public void Game_close_without_a_matching_end_reports_one_safe_failure(string? code)
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        using var session = GameSession(d, out var log);
        session.Start(RankedSessionDriver.Request());
        d.Transport.Deliver(d.Starting());
        session.Pump();
        session.Stop(StopReason.FocusLoss);
        if (code is not null)
        {
            d.Transport.Deliver(new ServerErrorMessage { Code = code, Message = "private diagnostic" });
        }

        d.Transport.Deliver(RankedSessionDriver.Ended() with { RoundId = 0 });
        d.Transport.Close("private diagnostic");
        session.Pump();
        session.Pump();
        var failure = Assert.Single(log.Errors);
        Assert.Equal(code ?? SessionErrorCodes.ConnectionLost, failure.Code);
        Assert.Equal(failure.Code, session.ClosingCode);
        Assert.DoesNotContain("private diagnostic", failure.Message, StringComparison.Ordinal);
        Assert.False(session.StopPending);
        Assert.Null(session.Settlement);
        Assert.Empty(log.Results);
    }

    [Fact]
    public void Game_remembers_a_closing_reason_even_in_the_lobby()
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        using var session = GameSession(d, out var log);
        d.Transport.Deliver(new ServerErrorMessage { Code = RankedErrorCodes.Replaced, Message = "private diagnostic" });
        session.Pump();
        Assert.Equal(RankedErrorCodes.Replaced, session.ClosingCode);
        Assert.Equal(SessionPhase.Idle, session.Phase);
        Assert.Empty(log.Errors);

        session.Start(RankedSessionDriver.Request());
        session.Pump();
        Assert.Empty(d.SentSoFar().OfType<StartRoundMessage>());
        d.Transport.Close("closed");
        session.Pump();
        Assert.Equal(RankedErrorCodes.Replaced, session.ClosingCode);
    }

    [Fact]
    public void A_failed_game_pump_cannot_leave_a_stop_pending_after_abort()
    {
        var d = RankedSessionDriver.SignedIn();
        using var connection = d.Connection;
        var clock = new ThrowingClock();
        using var session = GameSession(d, out var log, clock);
        session.Start(RankedSessionDriver.Request());
        d.Transport.Deliver(d.Starting());
        session.Pump();
        session.Stop(StopReason.Menu);
        clock.Throw = true;
        session.Pump();

        Assert.Equal(SessionErrorCodes.InternalError, Assert.Single(log.Errors).Code);
        Assert.Equal(SessionPhase.Aborted, session.Phase);
        Assert.False(session.StopPending);
        Assert.Null(session.Settlement);
    }

    [Fact]
    public void A_server_error_during_a_round_fails_it()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.Deliver(new ServerErrorMessage { Code = RankedErrorCodes.RateLimited, Message = "slow down" }, d.UsAtClock(10));
        d.PumpAtClock(10);
        var error = Assert.Single(d.Log.Errors);
        Assert.Equal((RankedErrorCodes.RateLimited, "slow down"), (error.Code, error.Message));
        Assert.Equal((SessionPhase.Aborted, SessionStates.Aborted), (d.Session.Phase, d.LastSnapshot.State));
    }

    [Fact]
    public void An_outbound_value_that_fails_validation_aborts_the_round_as_an_internal_error()
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        d.Log.Clear();
        d.Deliver(RankedSessionDriver.Decided(1, RankedShotStatuses.Rejected, hits: 0, misses: 0, reason: new string('x', 65)), d.UsAtClock(10));
        d.PumpAtClock(10);
        Assert.Equal(new[] { "state", "failed" }, d.Log.All.Select(e => e.Kind));
        Assert.Equal(SessionErrorCodes.InternalError, Assert.Single(d.Log.Errors).Code);
        Assert.Equal((SessionPhase.Aborted, SessionStates.Aborted), (d.Session.Phase, d.LastSnapshot.State));
    }

    [Theory]
    [InlineData(RankedTransportFailure.None, SessionErrorCodes.ConnectionLost)]
    [InlineData(RankedTransportFailure.PinMismatch, RankedSignInException.PinMismatch)]
    public void A_dropped_connection_reports_the_typed_failure_independently_of_the_diagnostic(
        RankedTransportFailure failure, string expected)
    {
        var d = RankedSessionDriver.InRound().WithShownTarget(0);
        using var connection = d.Connection;
        using var session = d.Session;
        d.Transport.Close("socket closed during pin check", failure);
        d.PumpAtClock(10);
        var error = Assert.Single(d.Log.Errors);
        Assert.Equal(expected, error.Code);
        Assert.Equal(expected, session.ClosingCode);
        Assert.Contains("socket closed", error.Message, StringComparison.Ordinal);
        Assert.Equal(SessionPhase.Aborted, d.Session.Phase);
        d.PumpAtClock(20);
        Assert.Single(d.Log.Errors);
    }

    [Fact]
    public void SubmitShot_raises_nothing_until_Pump()
    {
        var d = RankedSessionDriver.InRound();
        d.Log.Clear();
        d.Shoot(RankedSessionDriver.StartingUs, FarX, FarY);
        Assert.Empty(d.Log.All);
        d.PumpAt(RankedSessionDriver.StartingUs + 1);
        Assert.Equal(ShotReasons.NotRunning, Assert.Single(d.Log.Shots).Reason);
    }

    [Fact]
    public void A_throwing_handler_is_contained_and_reported()
    {
        var d = RankedSessionDriver.InRound();
        int calls = 0;
        d.Session.StateChanged += _ => throw new InvalidOperationException("view bug");
        d.Session.StateChanged += _ => calls++;
        d.Deliver(d.Spawned(targetId: 0, roundTick: 0, startTick: 0), atUs: 1_000_000);
        d.PumpAt(1_000_000);
        Assert.Equal(1, calls);
        var error = Assert.Single(d.Log.Errors);
        Assert.Equal(SessionErrorCodes.InternalError, error.Code);
        Assert.Contains(nameof(InvalidOperationException), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_disposed_session_does_nothing()
    {
        var d = RankedSessionDriver.InRound();
        d.Session.Dispose();
        d.Deliver(d.Spawned(targetId: 0, roundTick: 0, startTick: 0), atUs: 1_000_000);
        d.Shoot(1_050_000, FarX, FarY);
        d.PumpAt(1_100_000);
        d.Session.Stop(StopReason.Menu);
        d.Session.Start(RankedSessionDriver.Request());
        Assert.Equal(SessionPhase.Countdown, d.Session.Phase);
        Assert.Single(d.SentSoFar().OfType<StartRoundMessage>());
        Assert.Empty(d.SentSoFar().OfType<StopRoundMessage>());
    }

    [Fact]
    public void A_channel_offer_reaching_the_session_is_ignored()
    {
        var d = RankedSessionDriver.SignedIn();
        d.Session.Start(RankedSessionDriver.Request());
        d.PumpAt(0);
        var phase = d.Session.Phase;
        var stats = d.Session.Stats;
        var logged = d.Log.All.Count;

        d.Deliver(new ChannelOfferMessage { Port = 40000, Token = new string('a', 64) }, atUs: 1_000);
        d.PumpAt(1_000);

        Assert.Equal(phase, d.Session.Phase);
        Assert.Equal(stats, d.Session.Stats);
        Assert.Empty(d.Log.Errors);
        Assert.Equal(logged, d.Log.All.Count);
    }

    private static RankedSessionClient GameSession(RankedSessionDriver d, out EventLog log, ISessionClock? clock = null)
    {
        // Reuse the signed-in transport but replace the driver's default bot session as the only reader.
        d.Session.Dispose();
        var session = new RankedSessionClient(d.Connection, clock ?? d.Clock, awaitStop: true);
        log = new EventLog(session);
        return session;
    }
}
