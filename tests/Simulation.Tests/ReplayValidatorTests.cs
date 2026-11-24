using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PrecisionArena.Simulation;
using Xunit;
using static PrecisionArena.Simulation.Tests.TestSupport;

namespace PrecisionArena.Simulation.Tests;

public class ReplayValidatorTests
{
    private static readonly ReplayRecord Valid = SampleRecord();

    private static ReplayTarget Target(int id = 0, int spawnTick = 0, int cx = 100_000, int cy = 100_000, int dir = 1) =>
        new(id, spawnTick, cx, cy, dir);

    private static InvalidReplayException Invalid(ReplayRecord r) =>
        Assert.Throws<InvalidReplayException>(() => ReplayValidator.Validate(r));

    private static ReplayRecord WithTarget(ReplayTarget t) => Valid with { Targets = new[] { t } };

    private static readonly ReplayRecord ChaosValid = NewModeRecord(Ruleset.ChaosClickV1);
    private static readonly ReplayRecord MovingAnyValid = NewModeRecord(Ruleset.MovingAnyClickV1);

    [Fact]
    public void Recorded_new_mode_replays_are_valid()
    {
        ReplayValidator.Validate(ChaosValid);
        ReplayValidator.Validate(MovingAnyValid);
    }

    [Fact]
    public void Schema_1_with_a_chaos_or_moving_any_ruleset_is_rejected()
    {
        Assert.StartsWith("replaySchemaVersion:", Invalid(ChaosValid with { ReplaySchemaVersion = 1 }).Message);
        Assert.StartsWith("replaySchemaVersion:", Invalid(MovingAnyValid with { ReplaySchemaVersion = 1 }).Message);
    }

    [Fact]
    public void Schema_2_with_a_static_ruleset_is_rejected()
    {
        Assert.StartsWith("replaySchemaVersion:", Invalid(Valid with { ReplaySchemaVersion = 2 }).Message);
    }

    [Fact]
    public void MovingAny_dir_must_be_a_heading()
    {
        ReplayTarget t = MovingAnyValid.Targets[0] with { Dir = 256 };

        Assert.Equal(
            "targets[0].dir: 256 is not a heading in [0, 256)",
            Invalid(MovingAnyValid with { Targets = new[] { t } }).Message);
    }

    [Fact]
    public void Chaos_dir_must_be_zero()
    {
        ReplayTarget t = ChaosValid.Targets[0] with { Dir = 1 };

        Assert.Equal("targets[0].dir: must be 0 for chaos", Invalid(ChaosValid with { Targets = new[] { t } }).Message);
    }

    [Fact]
    public void Chaos_target_needs_a_motion_seed()
    {
        ReplayTarget t = ChaosValid.Targets[0] with { MotionSeed = null };

        Assert.Equal(
            "targets[0].motionSeed: required for chaos",
            Invalid(ChaosValid with { Targets = new[] { t } }).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Non_chaos_target_must_not_carry_a_motion_seed(bool movingAny)
    {
        ReplayRecord r = movingAny ? MovingAnyValid : Valid;
        ReplayTarget t = r.Targets[0] with { MotionSeed = 5UL };

        Assert.Equal(
            "targets[0].motionSeed: only chaos targets have one",
            Invalid(r with { Targets = new[] { t } }).Message);
    }

    [Fact]
    public void Recorded_replays_are_valid()
    {
        ReplayValidator.Validate(Valid);
        ReplayValidator.Validate(AbortedRecord());
        ReplayValidator.Validate(SampleRecord(null));
    }

    // System.Text.Json's RespectNullableAnnotations does not check collection elements, so a null entry
    // deserializes fine and must be rejected here (first, before anything dereferences it).
    private static ReplayRecord DeserializeWithNullEntry(string array)
    {
        JsonNode node = JsonNode.Parse(ReplaySerializer.Serialize(Valid))!;
        node[array] = new JsonArray { (JsonNode?)null };
        return ReplaySerializer.Deserialize(node.ToJsonString());
    }

    [Fact]
    public void Null_target_entry_is_rejected_by_the_validator_and_the_runner()
    {
        ReplayRecord r = DeserializeWithNullEntry("targets");

        Assert.StartsWith("targets[0]: null entry", Invalid(r).Message);
        Assert.Throws<InvalidReplayException>(() => ReplayRunner.Run(r));
    }

    [Fact]
    public void Null_shot_entry_is_rejected_by_the_validator_and_the_runner()
    {
        ReplayRecord r = DeserializeWithNullEntry("shots");

        Assert.StartsWith("shots[0]: null entry", Invalid(r).Message);
        Assert.Throws<InvalidReplayException>(() => ReplayRunner.Run(r));
    }

    [Fact]
    public void Invalid_ruleset_is_rejected()
    {
        var ex = Invalid(Valid with { Ruleset = Valid.Ruleset with { TargetRadius = 0 } });

        Assert.StartsWith("ruleset:", ex.Message);
        Assert.Contains("TargetRadius", ex.Message);
    }

    [Fact]
    public void Too_many_targets_is_rejected_and_the_limit_itself_is_allowed()
    {
        Ruleset rules = Ruleset.StaticClickV1 with { DurationTicks = 10, LifetimeTicks = 5 };
        ReplayTerminal done = new(RoundState.Completed, null, 10);
        ReplayRecord Make(int count) => Valid with
        {
            Ruleset = rules,
            Targets = Enumerable.Range(0, count).Select(i => Target(id: i)).ToList(),
            Shots = new List<ReplayShot>(),
            Terminal = done,
        };

        ReplayValidator.Validate(Make(11));
        Assert.StartsWith("targets.count:", Invalid(Make(12)).Message);
    }

    [Fact]
    public void Target_ids_must_run_from_zero_in_order()
    {
        Assert.StartsWith("targets[0].id:", Invalid(WithTarget(Target(id: 1))).Message);
        Assert.StartsWith("targets[1].id:", Invalid(Valid with { Targets = new[] { Target(0), Target(2) } }).Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(7200)]
    [InlineData(int.MaxValue)]
    public void Target_spawn_tick_must_be_inside_the_round(int spawnTick)
    {
        Assert.StartsWith("targets[0].spawnTick:", Invalid(WithTarget(Target(spawnTick: spawnTick))).Message);
    }

    [Theory]
    [InlineData(12_287, 100_000, "targets[0].cx:")]
    [InlineData(479_233, 100_000, "targets[0].cx:")]
    [InlineData(100_000, 36_863, "targets[0].cy:")]
    [InlineData(100_000, 264_193, "targets[0].cy:")]
    public void Target_centre_outside_the_bounds_is_rejected(int cx, int cy, string path)
    {
        Assert.StartsWith(path, Invalid(WithTarget(Target(cx: cx, cy: cy))).Message);
    }

    [Theory]
    [InlineData(12_288, 36_864)]
    [InlineData(479_232, 264_192)]
    public void Target_centre_on_the_bounds_is_accepted(int cx, int cy)
    {
        ReplayValidator.Validate(WithTarget(Target(cx: cx, cy: cy)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-2)]
    public void Target_dir_must_be_minus_one_or_plus_one(int dir)
    {
        Assert.StartsWith("targets[0].dir:", Invalid(WithTarget(Target(dir: dir))).Message);
    }

    [Fact]
    public void Too_many_shots_is_rejected_and_the_limit_itself_is_allowed()
    {
        Ruleset rules = Ruleset.StaticClickV1 with { DurationTicks = 1, LifetimeTicks = 1 };
        ReplayRecord Make(int count) => Valid with
        {
            Ruleset = rules,
            Targets = new[] { Target() },
            Shots = Enumerable.Range(0, count).Select(i => new ReplayShot(i, 0, 0, 0, ShotStatus.Miss, null, null)).ToList(),
            Terminal = new ReplayTerminal(RoundState.Completed, null, 1),
        };

        ReplayValidator.Validate(Make(1025));
        Assert.StartsWith("shots.count:", Invalid(Make(1026)).Message);
    }

    [Fact]
    public void Negative_shot_tick_is_rejected()
    {
        ReplayShot bad = new(0, -1, 0, 0, ShotStatus.Miss, null, null);

        Assert.StartsWith("shots[0].tick:", Invalid(Valid with { Shots = new[] { bad } }).Message);
    }

    [Fact]
    public void Undefined_shot_status_is_rejected()
    {
        ReplayShot bad = new(0, 5, 0, 0, (ShotStatus)99, null, null);

        Assert.StartsWith("shots[0].status:", Invalid(Valid with { Shots = new[] { bad } }).Message);
    }

    [Fact]
    public void Undefined_shot_reject_reason_is_rejected()
    {
        ReplayShot bad = new(0, 5, 0, 0, ShotStatus.Rejected, (RejectReason)99, null);

        Assert.StartsWith("shots[0].reason:", Invalid(Valid with { Shots = new[] { bad } }).Message);
    }

    [Fact]
    public void Undefined_terminal_state_is_rejected()
    {
        Assert.StartsWith("terminal.state:", Invalid(Valid with { Terminal = new ReplayTerminal((RoundState)99, null, 7200) }).Message);
    }

    [Fact]
    public void Undefined_terminal_abort_reason_is_rejected()
    {
        var terminal = new ReplayTerminal(RoundState.Aborted, (AbortReason)99, 100);

        Assert.StartsWith("terminal.abortReason:", Invalid(Valid with { Terminal = terminal }).Message);
    }

    [Fact]
    public void Shot_coordinates_may_be_any_int()
    {
        ReplayShot extreme = new(0, 5, int.MinValue, int.MaxValue, ShotStatus.Rejected, RejectReason.OutOfBounds, null);

        ReplayValidator.Validate(Valid with { Shots = new[] { extreme } });
    }

    public static IEnumerable<object[]> BadTerminals()
    {
        yield return new object[] { new ReplayTerminal(RoundState.Completed, AbortReason.Restart, 7200), "terminal.abortReason:" };
        yield return new object[] { new ReplayTerminal(RoundState.Completed, null, 7199), "terminal.tick:" };
        yield return new object[] { new ReplayTerminal(RoundState.Completed, null, 7201), "terminal.tick:" };
        yield return new object[] { new ReplayTerminal(RoundState.Aborted, null, 100), "terminal.abortReason:" };
        yield return new object[] { new ReplayTerminal(RoundState.Aborted, AbortReason.Menu, 7200), "terminal.tick:" };
        yield return new object[] { new ReplayTerminal(RoundState.Aborted, AbortReason.Menu, -1), "terminal.tick:" };
        yield return new object[] { new ReplayTerminal(RoundState.Running, null, 0), "terminal.state:" };
    }

    [Theory]
    [MemberData(nameof(BadTerminals))]
    public void Invalid_terminal_combinations_are_rejected(ReplayTerminal terminal, string path)
    {
        Assert.StartsWith(path, Invalid(Valid with { Terminal = terminal }).Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7199)]
    public void Aborted_terminal_at_the_edges_is_accepted(int tick)
    {
        ReplayValidator.Validate(Valid with { Terminal = new ReplayTerminal(RoundState.Aborted, AbortReason.FocusLoss, tick) });
    }

    [Fact]
    public void Event_based_replay_needs_at_least_one_target()
    {
        var ex = Invalid(Valid with { Seed = null, Targets = new List<ReplayTarget>() });

        Assert.StartsWith("targets:", ex.Message);
        ReplayValidator.Validate(Valid with { Seed = null, Targets = new[] { Target() } });
    }

    [Fact]
    public void Seeded_replay_may_have_no_recorded_targets()
    {
        ReplayValidator.Validate(Valid with { Targets = new List<ReplayTarget>() });
    }
}
