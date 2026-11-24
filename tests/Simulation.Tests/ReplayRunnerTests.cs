using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;
using static PrecisionArena.Simulation.Tests.TestSupport;

namespace PrecisionArena.Simulation.Tests;

public class ReplayRunnerTests
{
    private static string Describe(ReplayReport report) => string.Join(" | ", report.Mismatches);

    [Fact]
    public void Recorded_seeded_replay_passes_with_zero_mismatches()
    {
        ReplayReport report = ReplayRunner.Run(SampleRecord());

        Assert.True(report.Passed, Describe(report));
        Assert.Empty(report.Mismatches);
    }

    [Fact]
    public void Recorded_aborted_replay_passes()
    {
        ReplayReport report = ReplayRunner.Run(AbortedRecord());

        Assert.True(report.Passed, Describe(report));
    }

    [Fact]
    public void Recorded_event_based_replay_passes_using_the_recorded_targets()
    {
        ReplayReport report = ReplayRunner.Run(SampleRecord(null));

        Assert.True(report.Passed, Describe(report));
    }

    [Theory]
    [InlineData("replaySchemaVersion")]
    [InlineData("rulesetVersion")]
    [InlineData("simulationVersion")]
    [InlineData("generatorVersion")]
    [InlineData("arithmeticVersion")]
    public void Unsupported_version_throws_naming_the_field_found_and_supported_values(string field)
    {
        ReplayRecord r = SampleRecord();
        ReplayRecord bad = field switch
        {
            "replaySchemaVersion" => r with { ReplaySchemaVersion = 99 },
            "rulesetVersion" => r with { RulesetVersion = 99 },
            "simulationVersion" => r with { SimulationVersion = 99 },
            "generatorVersion" => r with { GeneratorVersion = 99 },
            _ => r with { ArithmeticVersion = 99 },
        };

        var ex = Assert.Throws<UnsupportedReplayException>(() => ReplayRunner.Run(bad));

        string supported = field == "replaySchemaVersion" ? "1-2" : "1";
        Assert.Equal($"{field}: found 99, supported {supported}", ex.Message);
    }

    [Fact]
    public void Schema_3_is_unsupported_and_names_the_supported_range()
    {
        var ex = Assert.Throws<UnsupportedReplayException>(() => ReplayRunner.Run(SampleRecord() with { ReplaySchemaVersion = 3 }));

        Assert.Equal("replaySchemaVersion: found 3, supported 1-2", ex.Message);
    }

    [Fact]
    public void Event_based_chaos_replay_keeps_the_motion_seed_when_rebuilding_spawns()
    {
        ReplayRecord r = NewModeRecord(Ruleset.ChaosClickV1) with { Seed = null };

        Assert.True(ReplayRunner.Run(r).Passed);
    }

    [Fact]
    public void A_tampered_motion_seed_is_reported_as_a_mismatch()
    {
        ReplayRecord r = NewModeRecord(Ruleset.ChaosClickV1);
        ReplayTarget t = r.Targets[0] with { MotionSeed = r.Targets[0].MotionSeed + 1 };

        ReplayReport report = ReplayRunner.Run(r with { Targets = new[] { t }.Concat(r.Targets.Skip(1)).ToList() });

        Assert.Contains(report.Mismatches, m => m.StartsWith("targets[0].motionSeed:"));
    }

    [Fact]
    public void Structurally_invalid_replay_throws_InvalidReplayException()
    {
        ReplayRecord bad = SampleRecord() with { Terminal = new ReplayTerminal(RoundState.Running, null, 0) };

        Assert.Throws<InvalidReplayException>(() => ReplayRunner.Run(bad));
    }

    [Fact]
    public void Version_check_runs_before_structural_validation()
    {
        ReplayRecord bad = SampleRecord() with
        {
            ReplaySchemaVersion = 99,
            Terminal = new ReplayTerminal(RoundState.Running, null, 0),
        };

        Assert.Throws<UnsupportedReplayException>(() => ReplayRunner.Run(bad));
    }

    [Fact]
    public void Ruleset_hash_mismatch_is_reported_and_the_run_continues()
    {
        ReplayRecord r = SampleRecord() with { RulesetHash = "00" };

        ReplayReport report = ReplayRunner.Run(r);

        string only = Assert.Single(report.Mismatches);
        Assert.StartsWith("rulesetHash: does not match the ruleset (expected ec6769ea", only);
    }

    [Fact]
    public void Ruleset_hash_mismatch_message_does_not_echo_the_recorded_value()
    {
        ReplayRecord r = SampleRecord() with { RulesetHash = "\n" + new string('x', 10_000) };

        string only = Assert.Single(ReplayRunner.Run(r).Mismatches);

        Assert.True(only.Length < 200);
        Assert.DoesNotContain("\n", only);
    }

    [Fact]
    public void Shot_status_difference_names_the_path_expected_and_actual()
    {
        ReplayRecord r = SampleRecord();
        ReplayShot hit = r.Shots[0] with { Status = ShotStatus.Miss, TargetId = null };
        ReplayRecord tampered = r with { Shots = new[] { hit }.Concat(r.Shots.Skip(1)).ToList() };

        ReplayReport report = ReplayRunner.Run(tampered);

        Assert.Contains("shots[0].status: expected miss, got hit", report.Mismatches);
        Assert.Contains("shots[0].targetId: expected null, got 0", report.Mismatches);
        Assert.False(report.Passed);
    }

    [Fact]
    public void Dropping_a_recorded_shot_changes_the_replayed_result()
    {
        ReplayRecord r = SampleRecord();

        ReplayReport report = ReplayRunner.Run(r with { Shots = r.Shots.Take(3).ToList() });

        Assert.Contains("result.rejected: expected 2, got 1", report.Mismatches);
    }

    [Fact]
    public void Result_field_difference_is_reported()
    {
        ReplayRecord r = SampleRecord();

        ReplayReport report = ReplayRunner.Run(r with { Result = r.Result with { Hits = 5, Score = 500 } });

        Assert.Contains("result.hits: expected 5, got 1", report.Mismatches);
        Assert.Contains("result.score: expected 500, got 100", report.Mismatches);
    }

    [Fact]
    public void Nullable_result_fields_are_compared()
    {
        ReplayRecord r = SampleRecord();

        ReplayReport report = ReplayRunner.Run(r with { Result = r.Result with { MedianAcquisitionTicks = null, MeanAcquisitionTicksX1000 = 1 } });

        Assert.Contains("result.medianAcquisitionTicks: expected null, got 10", report.Mismatches);
        Assert.Contains("result.meanAcquisitionTicksX1000: expected 1, got 10000", report.Mismatches);
    }

    [Fact]
    public void Target_field_and_count_differences_are_reported_for_a_seeded_replay()
    {
        ReplayRecord r = SampleRecord();
        var targets = r.Targets.ToList();
        targets[1] = targets[1] with { Cx = targets[1].Cx + 1 };
        targets.RemoveAt(targets.Count - 1);

        ReplayReport report = ReplayRunner.Run(r with { Targets = targets });

        Assert.Contains($"targets[1].cx: expected {targets[1].Cx}, got {targets[1].Cx - 1}", report.Mismatches);
        Assert.Contains($"targets.count: expected {r.Targets.Count - 1}, got {r.Targets.Count}", report.Mismatches);
    }

    [Fact]
    public void Spawn_tick_difference_is_reported_for_an_event_based_replay()
    {
        ReplayRecord r = SampleRecord(null);
        var targets = r.Targets.ToList();
        targets[2] = targets[2] with { SpawnTick = targets[2].SpawnTick + 5 };

        ReplayReport report = ReplayRunner.Run(r with { Targets = targets });

        Assert.Contains($"targets[2].spawnTick: expected {targets[2].SpawnTick}, got {targets[2].SpawnTick - 5}", report.Mismatches);
    }

    [Fact]
    public void Event_based_replay_that_runs_out_of_targets_is_a_mismatch_not_a_crash()
    {
        ReplayRecord r = SampleRecord(null);
        ReplayRecord starved = r with { Targets = r.Targets.Take(1).ToList() };

        ReplayReport report = ReplayRunner.Run(starved);

        Assert.Contains("targets: source exhausted at id 1", report.Mismatches);
        Assert.False(report.Passed);
    }

    [Fact]
    public void Shot_after_the_round_ended_reports_round_ended_early_and_stops()
    {
        ReplayRecord r = SampleRecord();
        var shots = new List<ReplayShot>
        {
            new(0, 7200, 0, 0, ShotStatus.Miss, null, null),
            new(1, 7300, 0, 0, ShotStatus.Miss, null, null),
            new(2, 7400, 0, 0, ShotStatus.Miss, null, null),
        };

        ReplayReport report = ReplayRunner.Run(r with { Shots = shots });

        Assert.Contains("shots[1]: round ended early", report.Mismatches);
        Assert.DoesNotContain(report.Mismatches, m => m.StartsWith("shots[2]", System.StringComparison.Ordinal) && m.Contains("early"));
        Assert.Contains("shots.count: expected 3, got 0", report.Mismatches);
    }

    [Fact]
    public void Terminal_difference_is_reported_when_an_abort_precedes_the_last_shot()
    {
        ReplayRecord r = AbortedRecord();
        ReplayRecord tampered = r with { Terminal = new ReplayTerminal(RoundState.Aborted, AbortReason.Restart, 5) };

        ReplayReport report = ReplayRunner.Run(tampered);

        Assert.Contains("terminal.tick: expected 5, got 10", report.Mismatches);
    }

    [Fact]
    public void Mismatches_are_reported_in_order_terminal_targets_shots_result()
    {
        ReplayRecord r = AbortedRecord();
        var targets = r.Targets.ToList();
        targets[0] = targets[0] with { Cx = targets[0].Cx + 1 };
        var shots = r.Shots.ToList();
        shots[0] = shots[0] with { Status = ShotStatus.Miss, TargetId = null };
        ReplayRecord tampered = r with
        {
            Terminal = new ReplayTerminal(RoundState.Aborted, AbortReason.Restart, 5),
            Targets = targets,
            Shots = shots,
            Result = r.Result with { Hits = r.Result.Hits + 1 },
        };

        IReadOnlyList<string> m = ReplayRunner.Run(tampered).Mismatches;
        int First(string prefix) => m.ToList().FindIndex(x => x.StartsWith(prefix, System.StringComparison.Ordinal));
        int terminal = First("terminal");
        int target = First("targets");
        int shot = First("shots");
        int result = First("result");

        Assert.True(terminal >= 0 && terminal < target && target < shot && shot < result, Describe(new ReplayReport(m.ToList())));
    }

    [Fact]
    public void Aborted_replay_recorded_as_completed_does_not_pass()
    {
        ReplayRecord r = AbortedRecord();
        ReplayRecord tampered = r with { Terminal = new ReplayTerminal(RoundState.Completed, null, 7200) };

        ReplayReport report = ReplayRunner.Run(tampered);

        Assert.False(report.Passed);
        Assert.Contains("result.expired: expected 4, got 59", report.Mismatches);
    }
}
