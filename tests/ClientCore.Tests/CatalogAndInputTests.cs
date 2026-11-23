using System;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class TickMathTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, -1)]
    [InlineData(8_333, 0)]
    [InlineData(8_334, 1)]
    [InlineData(-3_000_000, -360)]
    [InlineData(-2_999_999, -360)]
    [InlineData(60_000_000, 7_200)]
    public void ToTick_floors_at_120_Hz(long elapsedUs, long expected) =>
        Assert.Equal(expected, TickMath.ToTick(elapsedUs, 120));

    [Fact]
    public void FloorDiv_rounds_toward_negative_infinity() =>
        Assert.Equal((-4L, -3L, 3L), (TickMath.FloorDiv(-7, 2), TickMath.FloorDiv(-6, 2), TickMath.FloorDiv(7, 2)));

    [Fact]
    public void FloorDiv_rejects_a_non_positive_divisor() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => TickMath.FloorDiv(1, 0));

    [Fact]
    public void ToTick_throws_instead_of_overflowing() =>
        Assert.Throws<OverflowException>(() => TickMath.ToTick(long.MaxValue / 2, 120));
}

public class RulesetCatalogTests
{
    [Theory]
    [InlineData(PracticeMode.Static, "static_click_v1")]
    [InlineData(PracticeMode.Moving, "moving_click_v1")]
    [InlineData(PracticeMode.MovingAny, "moving_any_click_v1")]
    [InlineData(PracticeMode.Chaos, "chaos_click_v1")]
    public void Default_settings_use_the_preset(PracticeMode mode, string id)
    {
        SessionStartRequest request = PracticeRequests.For(mode);

        Assert.Equal(id, request.RulesetId);
        Assert.Null(request.CustomRules);
        Assert.True(RulesetCatalog.TryResolve(request, out Ruleset? rules, out _));
        Assert.Equal(RulesetCatalog.PresetFor(mode), rules);
    }

    [Fact]
    public void Preset_ids_and_rules_cover_all_four_modes()
    {
        Assert.Equal(Ruleset.MovingAnyClickV1, RulesetCatalog.PresetFor(PracticeMode.MovingAny));
        Assert.Equal(Ruleset.ChaosClickV1, RulesetCatalog.PresetFor(PracticeMode.Chaos));
        Assert.Equal("moving_any_click_v1", RulesetCatalog.MovingAnyClickV1Id);
        Assert.Equal("chaos_click_v1", RulesetCatalog.ChaosClickV1Id);
        Assert.All(PracticeModes.All, m => Assert.Equal(120, RulesetCatalog.TickRateFor(m)));
    }

    [Fact]
    public void Chaos_requests_ignore_lifetime_and_custom_radius_keeps_the_round_length()
    {
        Assert.Equal("chaos_click_v1", PracticeRequests.For(PracticeMode.Chaos).RulesetId);
        Assert.Equal("chaos_click_v1", PracticeRequests.For(PracticeMode.Chaos, 32, 300).RulesetId);

        SessionStartRequest custom = PracticeRequests.For(PracticeMode.Chaos, 40, 300);

        Assert.Equal("custom_practice", custom.RulesetId);
        Assert.Equal((40, 7200), (custom.CustomRules!.TargetRadius, custom.CustomRules.LifetimeTicks));
        Assert.True(RulesetCatalog.TryResolve(custom, out Ruleset? rules, out _));
        Assert.Equal(Ruleset.ChaosClickV1 with { TargetRadius = 40 }, rules);
    }

    [Fact]
    public void Custom_chaos_may_not_change_the_lifetime()
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.Chaos, 40, 300);
        request = request with { CustomRules = request.CustomRules! with { LifetimeTicks = 120 } };

        Assert.False(RulesetCatalog.TryResolve(request, out _, out SessionError? error));
        Assert.Equal("invalidRules", error.Code);
        Assert.Equal("custom chaos practice may change only targetRadius", error.Message);
    }

    [Fact]
    public void Custom_moving_any_may_change_the_lifetime()
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.MovingAny, 32, 300);

        Assert.True(RulesetCatalog.TryResolve(request, out Ruleset? rules, out _));
        Assert.Equal(Ruleset.MovingAnyClickV1 with { LifetimeTicks = 300 }, rules);
    }

    [Fact]
    public void Practice_mode_names_match_the_catalog()
    {
        Assert.Equal(new[] { PracticeMode.Static, PracticeMode.Moving, PracticeMode.MovingAny, PracticeMode.Chaos }, PracticeModes.All);
        Assert.Equal(new[] { "Static Click", "Moving Click (side to side)", "Moving: any direction", "Chaos" }, PracticeModes.All.Select(PracticeModes.MenuName));
        Assert.Equal(new[] { "Static", "Moving", "Moving: any direction", "Chaos" }, PracticeModes.All.Select(PracticeModes.ShortName));
        Assert.Equal(new[] { "static", "moving", "moving_any", "chaos" }, PracticeModes.All.Select(PracticeModes.HistoryName));
        foreach (PracticeMode mode in PracticeModes.All)
        {
            Assert.True(PracticeModes.TryParseHistoryName(PracticeModes.HistoryName(mode), out PracticeMode parsed));
            Assert.Equal(mode, parsed);
            Assert.Equal(mode, PracticeModes.FromTargetMode((TargetMode)(int)mode));
        }

        Assert.False(PracticeModes.TryParseHistoryName("zigzag", out _));
    }

    [Fact]
    public void Defaults_match_the_presets() =>
        Assert.Equal(
            (PracticeRequests.DefaultRadius, PracticeRequests.DefaultLifetimeTicks),
            (Ruleset.StaticClickV1.TargetRadius, Ruleset.StaticClickV1.LifetimeTicks));

    [Fact]
    public void Custom_radius_and_lifetime_resolve_to_a_distinct_ruleset()
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.Moving, 40, 180);

        Assert.Equal("custom_practice", request.RulesetId);
        Assert.True(RulesetCatalog.TryResolve(request, out Ruleset? rules, out _));
        Assert.Equal(Ruleset.MovingClickV1 with { TargetRadius = 40, LifetimeTicks = 180 }, rules);
        Assert.NotEqual(RulesetHash.Compute(Ruleset.MovingClickV1), RulesetHash.Compute(rules));
        Assert.Equal(40, RulesetCatalog.Describe(request)!.TargetRadius);
    }

    [Fact]
    public void Custom_practice_may_not_change_other_fields()
    {
        SessionStartRequest request = WithCustom(c => c with { TickRate = 60 });

        Assert.False(RulesetCatalog.TryResolve(request, out _, out SessionError? error));
        Assert.Equal("invalidRules", error.Code);
    }

    [Theory]
    [InlineData(32, 59)]
    [InlineData(32, 361)]
    public void Custom_lifetime_outside_half_to_three_seconds_is_invalid_rules(int radius, int lifetime)
    {
        Assert.False(RulesetCatalog.TryResolve(PracticeRequests.For(PracticeMode.Static, radius, lifetime), out _, out SessionError? error));
        Assert.Equal("invalidRules", error.Code);
    }

    [Fact]
    public void Structurally_invalid_custom_radius_is_invalid_request()
    {
        Assert.False(RulesetCatalog.TryResolve(PracticeRequests.For(PracticeMode.Static, 70, 120), out _, out SessionError? error));
        Assert.Equal("invalidRequest", error.Code);
        Assert.Null(RulesetCatalog.Describe(PracticeRequests.For(PracticeMode.Static, 70, 120)));
    }

    [Fact]
    public void Wrong_schema_or_input_category_is_invalid_request()
    {
        Assert.False(RulesetCatalog.TryResolve(PracticeRequests.For(PracticeMode.Static) with { SchemaVersion = 99 }, out _, out SessionError? schema));
        Assert.False(RulesetCatalog.TryResolve(PracticeRequests.For(PracticeMode.Static) with { InputCategory = "pen" }, out _, out SessionError? category));
        Assert.Equal(("invalidRequest", "invalidRequest"), (schema.Code, category.Code));
    }

    [Fact]
    public void Static_custom_rules_with_a_move_speed_are_invalid_rules()
    {
        SessionStartRequest request = WithCustom(c => c with { Mode = 0, MoveSpeed = 240 });

        Assert.False(RulesetCatalog.TryResolve(request, out _, out SessionError? error));
        Assert.Equal("invalidRules", error.Code);
    }

    private static SessionStartRequest WithCustom(Func<PublicRulesetDto, PublicRulesetDto> change)
    {
        SessionStartRequest request = PracticeRequests.For(PracticeMode.Moving, 40, 180);
        return request with { CustomRules = change(request.CustomRules!) };
    }
}

public class InputTests
{
    [Theory]
    [InlineData(0.0, 96.0, 0, 24_576)]
    [InlineData(1919.99, 1079.99, 491_517, 276_477)]
    [InlineData(960.25, 540.5, 245_824, 138_368)]
    [InlineData(10.001, 200.0019, 2_560, 51_200)]
    public void Points_inside_the_arena_round_to_the_nearest_subunit(double lx, double ly, int x, int y)
    {
        Assert.True(ArenaQuantizer.TryQuantize(lx, ly, out int qx, out int qy));
        Assert.Equal((x, y), (qx, qy));
    }

    [Theory]
    [InlineData(-0.001, 500.0)]
    [InlineData(1920.0, 500.0)]
    [InlineData(1919.999, 500.0)]
    [InlineData(500.0, 95.999)]
    [InlineData(500.0, 1079.999)]
    [InlineData(500.0, 1080.0)]
    [InlineData(double.NaN, 500.0)]
    [InlineData(500.0, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, 500.0)]
    [InlineData(1e300, 500.0)]
    public void Points_outside_the_arena_or_rounding_onto_its_far_edge_are_rejected(double lx, double ly) =>
        Assert.False(ArenaQuantizer.TryQuantize(lx, ly, out _, out _));

    [Fact]
    public void Shot_sequences_restart_at_zero_for_each_round()
    {
        var factory = new ShotRequestFactory();
        factory.Reset(7);
        ShotRequest first = factory.Next(10, 1, 24_576, 3);
        ShotRequest second = factory.Next(20, 2, 24_576, 4);
        factory.Reset(8);
        ShotRequest third = factory.Next(30, 3, 24_576, 5);

        Assert.Equal((7L, 0, 10L, 3L), (first.RoundId, first.Sequence, first.CallbackTimestampUs, first.LastSnapshotId));
        Assert.Equal(1, second.Sequence);
        Assert.Equal((8L, 0), (third.RoundId, third.Sequence));
    }

    [Fact]
    public void Hud_stats_follow_the_simulation_formulas()
    {
        PublicRulesetDto rules = RulesetCatalog.ToDto(Ruleset.StaticClickV1);
        SessionSnapshot running = Snapshot(SessionStates.Running, 600, hits: 2, misses: 1);
        SessionSnapshot countdown = Snapshot(SessionStates.Countdown, -121, hits: 0, misses: 0);

        Assert.Equal(new HudStats(200, 6_666, null, 6_600, 6_600 / 7_200.0), HudStats.From(running, rules));
        Assert.Equal(new HudStats(0, 0, 2, 7_200, 1.0), HudStats.From(countdown, rules));
        Assert.Equal(1, HudStats.From(Snapshot(SessionStates.Countdown, -1, 0, 0), rules).CountdownSeconds);
        Assert.Equal(3, HudStats.From(Snapshot(SessionStates.Countdown, -360, 0, 0), rules).CountdownSeconds);
    }

    [Fact]
    public void Display_formats_are_invariant()
    {
        Assert.Equal("66.66%", DisplayFormat.Accuracy(6_666));
        Assert.Equal("0.00%", DisplayFormat.Accuracy(0));
        Assert.Equal("55.00", DisplayFormat.Seconds(6_600, 120));
        Assert.Equal("25 ms", DisplayFormat.Milliseconds(3, 120));
        Assert.Equal("—", DisplayFormat.Milliseconds(null, 120));
        Assert.Equal("54 ms", DisplayFormat.MeanMilliseconds(6_500, 120));
        Assert.Equal("—", DisplayFormat.MeanMilliseconds(null, 120));
    }

    [Theory]
    [InlineData(null, null, "completed")]
    [InlineData("restart", null, "restarted")]
    [InlineData("menu", null, "left for the menu")]
    [InlineData("focusLoss", null, "focus lost")]
    [InlineData("timingDiscontinuity", null, "the game stalled for more than 250 ms")]
    [InlineData("queueOverflow", null, "too many clicks were queued")]
    [InlineData("failure", null, "an internal error")]
    [InlineData("failure", "displayChanged", "the window changed size")]
    public void Abort_reasons_have_player_facing_text(string? reason, string? detail, string text) =>
        Assert.Equal(text, DisplayFormat.AbortReason(reason, detail));

    private static SessionSnapshot Snapshot(string state, int tick, int hits, int misses) => new()
    {
        RoundId = 1,
        State = state,
        Tick = tick,
        SnapshotId = 1,
        RulesHash = string.Empty,
        Targets = Array.Empty<VisibleTargetDto>(),
        Hits = hits,
        Misses = misses,
        Expired = 0,
    };
}
