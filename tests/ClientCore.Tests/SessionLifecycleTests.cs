using System;
using System.IO;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class SessionLifecycleTests
{
    [Fact]
    public void Start_enters_countdown_with_negative_ticks_and_no_targets()
    {
        var d = new Driver();
        d.Start();

        SessionSnapshot s = d.Log.LastSnapshot;
        Assert.Equal((SessionStates.Countdown, -360, 100L), (s.State, s.Tick, s.RoundId));
        Assert.Equal(RulesetHash.Compute(Ruleset.StaticClickV1), s.RulesHash);
        Assert.Empty(s.Targets);

        d.PumpAt(1_500_000);
        Assert.Equal(-180, d.Log.LastSnapshot.Tick);
        d.PumpAt(Driver.Epoch - 1);
        Assert.Equal((SessionStates.Countdown, -1), (d.Log.LastSnapshot.State, d.Log.LastSnapshot.Tick));
    }

    [Fact]
    public void Running_begins_exactly_at_the_epoch_with_target_zero()
    {
        var d = new Driver();
        d.Start();
        d.PumpAt(Driver.Epoch);

        SessionSnapshot s = d.Log.LastSnapshot;
        Assert.Equal((SessionStates.Running, 0), (s.State, s.Tick));
        VisibleTargetDto target = Assert.Single(s.Targets);
        Assert.Equal((0, 424_745, 134_962, 32 * 256), (target.Id, target.Cx, target.Cy, target.Radius));
    }

    [Fact]
    public void A_second_start_while_a_round_is_active_is_busy()
    {
        var d = new Driver();
        d.StartRunning();
        d.Session.Start(PracticeRequests.For(PracticeMode.Moving));
        d.PumpAt(Driver.TimestampFor(5));

        Assert.Equal("busy", Assert.Single(d.Log.Errors).Code);
        Assert.Equal((100L, SessionPhase.Running), (d.Session.RoundId, d.Session.Phase));
    }

    [Fact]
    public void A_second_start_before_the_first_is_prepared_is_busy()
    {
        var d = new Driver();
        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.Session.Start(PracticeRequests.For(PracticeMode.Moving));
        d.Session.Pump();

        Assert.Equal("busy", Assert.Single(d.Log.Errors).Code);
        Assert.Equal(SessionPhase.Countdown, d.Session.Phase);
        Assert.Equal(RulesetHash.Compute(Ruleset.StaticClickV1), d.Log.LastSnapshot.RulesHash);
    }

    [Theory]
    [InlineData("schema", "invalidRequest")]
    [InlineData("custom", "invalidRules")]
    public void An_invalid_start_creates_no_round(string kind, string code)
    {
        var d = new Driver();
        SessionStartRequest request = kind == "schema"
            ? PracticeRequests.For(PracticeMode.Static) with { SchemaVersion = 2 }
            : PracticeRequests.For(PracticeMode.Static, 32, 30);
        d.Session.Start(request);
        d.Session.Pump();

        Assert.Equal(code, Assert.Single(d.Log.Errors).Code);
        Assert.Equal((SessionPhase.Idle, LocalPracticeSession.NoRound), (d.Session.Phase, d.Session.RoundId));
        Assert.DoesNotContain(d.Log.Snapshots, s => s.State == SessionStates.Countdown);
    }

    [Fact]
    public void A_completed_round_raises_one_result_and_a_replay_equal_to_the_golden_fixture()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(7_200);
        d.PumpAt(Driver.TimestampFor(7_300));

        SessionResultDto result = Assert.Single(d.Log.Results);
        Assert.Equal(("completed", (string?)null, "LocalPractice", 59), (result.Terminal, result.AbortReason, result.Origin, result.Expired));
        Assert.Equal((SessionStates.Completed, 7_200), (d.Log.LastSnapshot.State, d.Log.LastSnapshot.Tick));
        CompletedRound round = d.Session.LastRound!;
        Assert.True(round.SelfCheck.Passed);
        Assert.Equal(("static_click_v1", "mouse"), (round.RulesetId, round.InputCategory));
        Assert.Equal(Canonical("static_zero_shots"), ReplaySerializer.Serialize(round.Replay));
    }

    [Fact]
    public void The_hand_computed_moving_round_reproduces_through_the_adapter()
    {
        var d = new Driver();
        d.StartRunning(PracticeMode.Moving);
        d.Click(10, 419_625, 134_962);
        d.Click(14, 464_100, 61_039);
        d.Click(20, 0, 24_576);
        d.PumpAt(Driver.TimestampFor(20));
        d.RunTo(7_200);

        Assert.Equal(new[] { "hit", "hit", "miss" }, d.Log.Shots.Select(o => o.Status));
        Assert.Equal(new int?[] { 0, 1, null }, d.Log.Shots.Select(o => o.TargetId));
        SessionResultDto result = Assert.Single(d.Log.Results);
        Assert.Equal((200, 6_666, 3, 6_500L), (result.Score, result.AccuracyBasisPoints, result.MedianAcquisitionTicks!.Value, result.MeanAcquisitionTicksX1000!.Value));
        Assert.Equal(Canonical("moving_three_shots"), ReplaySerializer.Serialize(d.Session.LastRound!.Replay));
    }

    [Fact]
    public void Retry_from_a_completed_handler_starts_a_new_round()
    {
        var d = new Driver();
        d.Session.Completed += _ => d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.StartRunning();
        d.RunTo(7_200);
        d.Session.Pump();

        Assert.Equal((SessionPhase.Countdown, 101L), (d.Session.Phase, d.Session.RoundId));
        Assert.Null(d.Session.LastRound);
    }

    [Fact]
    public void Snapshot_ids_increase_across_rounds_and_repeating_a_timestamp_publishes_no_change()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(50);
        d.Session.Stop(StopReason.Restart);
        d.Session.Start(PracticeRequests.For(PracticeMode.Static));
        d.PumpAt(Driver.TimestampFor(60));
        int before = d.Log.Snapshots.Count();
        d.PumpAt(Driver.TimestampFor(60));
        Assert.Equal(before, d.Log.Snapshots.Count());

        long[] ids = d.Log.Snapshots.Select(s => s.SnapshotId).ToArray();
        Assert.Equal(Enumerable.Range(1, ids.Length).Select(i => (long)i), ids);
        Assert.Equal(101L, d.Log.LastSnapshot.RoundId);
    }

    [Fact]
    public void Moving_snapshots_draw_the_closed_form_centre()
    {
        var d = new Driver();
        d.StartRunning(PracticeMode.Moving);
        d.RunTo(600, stepTicks: 7);
        d.Session.Stop(StopReason.Menu);

        ReplayRecord replay = d.Session.LastRound!.Replay;
        foreach (SessionSnapshot s in d.Log.Snapshots.Where(s => s.State == SessionStates.Running && s.Targets.Count == 1))
        {
            VisibleTargetDto t = s.Targets[0];
            ReplayTarget spawn = replay.Targets[t.Id];
            int expected = TargetMotion.CenterX(new TargetSpawn(spawn.Id, spawn.SpawnTick, spawn.Cx, spawn.Cy, spawn.Dir), Ruleset.MovingClickV1, s.Tick);
            Assert.Equal(expected, t.Cx);
        }
    }

    [Fact]
    public void Derived_expired_count_matches_the_final_result()
    {
        var d = new Driver();
        d.StartRunning();
        d.RunTo(7_190);
        int running = d.Log.LastSnapshot.Expired;
        d.RunTo(7_200);

        Assert.Equal(Assert.Single(d.Log.Results).Expired, running);
    }

    [Fact]
    public void Every_outbound_dto_passes_payload_limits_and_hud_stats_match_the_result()
    {
        var d = new Driver();
        d.StartRunning();
        VisibleTargetDto target = d.ActiveTarget;
        d.Click(3, target.Cx, target.Cy);
        d.Click(3, target.Cx, target.Cy);
        d.Click(9, 25_600, 128_000);
        d.PumpAt(Driver.TimestampFor(9));
        d.RunTo(7_190);
        SessionSnapshot lastRunning = d.Log.LastSnapshot;
        d.RunTo(7_200);

        foreach ((string kind, object payload) in d.Log.All)
        {
            string? problem = payload switch
            {
                SessionSnapshot s => PayloadLimits.Validate(s),
                ShotOutcomeDto o => PayloadLimits.Validate(o),
                SessionResultDto r => PayloadLimits.Validate(r),
                SessionError e => PayloadLimits.Validate(e),
                _ => $"unexpected {kind}",
            };
            Assert.Null(problem);
        }

        SessionResultDto result = Assert.Single(d.Log.Results);
        HudStats hud = HudStats.From(lastRunning, RulesetCatalog.ToDto(Ruleset.StaticClickV1));
        Assert.Equal((result.Score, result.AccuracyBasisPoints), (hud.Score, hud.AccuracyBasisPoints));
        Assert.Equal((1, 1, 1), (result.Hits, result.Misses, result.Rejected));
    }

    private static string Canonical(string fixture)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "golden_rounds", fixture + ".json");
        return ReplaySerializer.Serialize(ReplaySerializer.Deserialize(File.ReadAllBytes(path)));
    }
}
