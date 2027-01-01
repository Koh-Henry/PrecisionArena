using System;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public sealed class RulesetTests
{
    [Fact]
    public void Arena_constants_match_spec()
    {
        Assert.Equal(256, ArenaConstants.SubunitsPerUnit);
        Assert.Equal(1920, ArenaConstants.Width);
        Assert.Equal(1080, ArenaConstants.Height);
        Assert.Equal(96, ArenaConstants.HudHeight);
        Assert.Equal(16, ArenaConstants.Padding);
    }

    [Fact]
    public void Playable_area_in_subunits_matches_spec()
    {
        Assert.Equal(491520, ArenaConstants.Width * ArenaConstants.SubunitsPerUnit);
        Assert.Equal(24576, ArenaConstants.HudHeight * ArenaConstants.SubunitsPerUnit);
        Assert.Equal(276480, ArenaConstants.Height * ArenaConstants.SubunitsPerUnit);
    }

    [Fact]
    public void Target_mode_values_are_pinned()
    {
        Assert.Equal(0, (int)TargetMode.Static);
        Assert.Equal(1, (int)TargetMode.Moving);
    }

    [Fact]
    public void Static_preset_matches_spec()
    {
        Assert.Equal(new Ruleset(1, TargetMode.Static, 120, 7200, 32, 120, 0), Ruleset.StaticClickV1);
    }

    [Fact]
    public void Moving_preset_matches_spec()
    {
        Assert.Equal(new Ruleset(1, TargetMode.Moving, 120, 7200, 32, 120, 240), Ruleset.MovingClickV1);
    }

    [Fact]
    public void Version_constants_are_one_except_the_newest_replay_schema()
    {
        Assert.Equal(1, SimulationVersions.RulesetVersion);
        Assert.Equal(1, SimulationVersions.SimulationVersion);
        Assert.Equal(1, SimulationVersions.GeneratorVersion);
        Assert.Equal(1, SimulationVersions.ArithmeticVersion);
        Assert.Equal(2, SimulationVersions.ReplaySchemaVersion);
    }

    [Theory]
    [InlineData(TargetMode.Static, 1)]
    [InlineData(TargetMode.Moving, 1)]
    [InlineData(TargetMode.MovingAny, 2)]
    [InlineData(TargetMode.Chaos, 2)]
    public void Replay_schema_depends_on_the_mode(TargetMode mode, int expected) =>
        Assert.Equal(expected, SimulationVersions.ReplaySchemaFor(mode));
}

public sealed class RulesetValidatorTests
{
    private static readonly Ruleset S = Ruleset.StaticClickV1;
    private static readonly Ruleset M = Ruleset.MovingClickV1;

    private static void AssertFlags(Ruleset r, string field)
    {
        Assert.Contains(RulesetValidator.Validate(r), m => m.StartsWith(field, StringComparison.Ordinal));
    }

    [Fact]
    public void Presets_are_valid()
    {
        Assert.Empty(RulesetValidator.Validate(S));
        Assert.Empty(RulesetValidator.Validate(M));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-1)]
    public void Rejects_unsupported_ruleset_version(int v) => AssertFlags(S with { RulesetVersion = v }, "RulesetVersion");

    [Fact]
    public void Rejects_undefined_mode() => AssertFlags(S with { Mode = (TargetMode)5 }, "Mode");

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public void Rejects_tick_rate_out_of_range(int v) => AssertFlags(S with { TickRate = v }, "TickRate");

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    public void Accepts_tick_rate_bounds(int v) => Assert.Empty(RulesetValidator.Validate(S with { TickRate = v }));

    [Theory]
    [InlineData(0)]
    [InlineData(3_600_001)]
    public void Rejects_duration_out_of_range(int v) => AssertFlags(S with { DurationTicks = v, LifetimeTicks = 1 }, "DurationTicks");

    [Fact]
    public void Accepts_duration_bounds()
    {
        Assert.Empty(RulesetValidator.Validate(S with { DurationTicks = 1, LifetimeTicks = 1 }));
        Assert.Empty(RulesetValidator.Validate(S with { DurationTicks = 3_600_000 }));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(65)]
    public void Rejects_radius_out_of_range(int v) => AssertFlags(S with { TargetRadius = v }, "TargetRadius");

    [Theory]
    [InlineData(16)]
    [InlineData(64)]
    public void Accepts_radius_bounds(int v) => Assert.Empty(RulesetValidator.Validate(S with { TargetRadius = v }));

    [Fact]
    public void Rejects_lifetime_below_one() => AssertFlags(S with { LifetimeTicks = 0 }, "LifetimeTicks");

    [Fact]
    public void Rejects_lifetime_above_duration() =>
        AssertFlags(S with { DurationTicks = 100, LifetimeTicks = 101 }, "LifetimeTicks");

    [Fact]
    public void Accepts_lifetime_equal_to_duration() =>
        Assert.Empty(RulesetValidator.Validate(S with { DurationTicks = 100, LifetimeTicks = 100 }));

    [Fact]
    public void Static_mode_requires_zero_move_speed()
    {
        var errors = RulesetValidator.Validate(S with { MoveSpeed = 1 });
        Assert.Equal(["MoveSpeed must be 0 for Static mode"], errors);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4097)]
    public void Moving_mode_rejects_move_speed_out_of_range(int v) =>
        AssertFlags(M with { MoveSpeed = v }, "MoveSpeed must be in [1, 4096]");

    [Fact]
    public void Moving_mode_rejects_non_divisible_move_speed()
    {
        var errors = RulesetValidator.Validate(M with { MoveSpeed = 241 });
        Assert.Equal(["MoveSpeed*256 must be divisible by TickRate"], errors);
    }

    [Fact]
    public void Moving_mode_accepts_bounds_when_divisible()
    {
        Assert.Empty(RulesetValidator.Validate(M with { MoveSpeed = 1, TickRate = 128 }));
        Assert.Empty(RulesetValidator.Validate(M with { MoveSpeed = 4096, TickRate = 256 }));
    }

    [Theory]
    [InlineData(0, 240)]
    [InlineData(0, int.MinValue)]
    [InlineData(int.MinValue, int.MaxValue)]
    [InlineData(int.MaxValue, int.MinValue)]
    public void Invalid_tick_rate_skips_divisibility_and_never_throws(int tickRate, int speed)
    {
        var errors = RulesetValidator.Validate(M with { TickRate = tickRate, MoveSpeed = speed });
        Assert.Contains("TickRate must be in [1, 1000]", errors);
        Assert.DoesNotContain(errors, m => m.Contains("divisible", StringComparison.Ordinal));
    }

    [Fact]
    public void Null_ruleset_returns_single_null_message_without_throwing()
    {
        var errors = RulesetValidator.Validate(null);
        var message = Assert.Single(errors);
        Assert.Contains("null", message, StringComparison.Ordinal);
    }

    public static TheoryData<Ruleset, string> ExtremeRulesets()
    {
        var data = new TheoryData<Ruleset, string>();
        foreach (Ruleset preset in new[] { S, M })
        {
            foreach (int v in new[] { int.MinValue, int.MaxValue, 0, -1 })
            {
                data.Add(preset with { RulesetVersion = v }, "RulesetVersion must be 1");
                data.Add(preset with { TickRate = v }, "TickRate must be in [1, 1000]");
                data.Add(preset with { DurationTicks = v }, "DurationTicks must be in [1, 3600000]");
                data.Add(preset with { TargetRadius = v }, "TargetRadius must be in [16, 64]");
                data.Add(preset with { LifetimeTicks = v }, "LifetimeTicks must be in [1, DurationTicks]");
                if (preset.Mode == TargetMode.Moving)
                    data.Add(preset with { MoveSpeed = v }, "MoveSpeed must be in [1, 4096] for Moving mode");
                else if (v != 0)
                    data.Add(preset with { MoveSpeed = v }, "MoveSpeed must be 0 for Static mode");
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ExtremeRulesets))]
    public void Extreme_int_values_are_reported_without_throwing(Ruleset r, string diagnostic) =>
        Assert.Contains(diagnostic, RulesetValidator.Validate(r));

    [Fact]
    public void Reports_one_message_per_violation_naming_each_field()
    {
        var errors = RulesetValidator.Validate(new Ruleset(2, (TargetMode)5, 0, 0, 10, 0, -1));
        Assert.Equal(6, errors.Count);
        foreach (var field in new[] { "RulesetVersion", "Mode", "TickRate", "DurationTicks", "TargetRadius", "LifetimeTicks" })
        {
            Assert.Contains(errors, m => m.StartsWith(field, StringComparison.Ordinal));
        }
    }
}

public sealed class RulesetHashTests
{
    // Pinned on 2026-11-16, computed independently with:
    //   printf 'rulesetVersion=1\nmode=0\ntickRate=120\ndurationTicks=7200\ntargetRadius=32\nlifetimeTicks=120\nmoveSpeed=0\n' | shasum -a 256
    private const string StaticClickV1Hash = "ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c";

    //   printf 'rulesetVersion=1\nmode=1\ntickRate=120\ndurationTicks=7200\ntargetRadius=32\nlifetimeTicks=120\nmoveSpeed=240\n' | shasum -a 256
    private const string MovingClickV1Hash = "5f92777218e8c00094c8843123846d74515832f804d9c8c73a2fbf4405a6abc3";

    [Fact]
    public void Static_preset_hash_is_pinned() =>
        Assert.Equal(StaticClickV1Hash, RulesetHash.Compute(Ruleset.StaticClickV1));

    [Fact]
    public void Moving_preset_hash_is_pinned() =>
        Assert.Equal(MovingClickV1Hash, RulesetHash.Compute(Ruleset.MovingClickV1));

    [Fact]
    public void Hash_is_sha256_of_the_canonical_form()
    {
        const string canonical =
            "rulesetVersion=1\nmode=0\ntickRate=120\ndurationTicks=7200\ntargetRadius=32\nlifetimeTicks=120\nmoveSpeed=0\n";
        var expected = Convert.ToHexStringLower(SHA256.HashData(new UTF8Encoding(false).GetBytes(canonical)));
        Assert.Equal(expected, RulesetHash.Compute(Ruleset.StaticClickV1));
    }

    [Fact]
    public void Hash_is_64_lowercase_hex_characters()
    {
        var hash = RulesetHash.Compute(Ruleset.MovingClickV1);
        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }

    [Fact]
    public void Every_field_changes_the_hash()
    {
        var baseline = RulesetHash.Compute(Ruleset.MovingClickV1);
        var variants = new[]
        {
            Ruleset.MovingClickV1 with { RulesetVersion = 2 },
            Ruleset.MovingClickV1 with { Mode = TargetMode.Static },
            Ruleset.MovingClickV1 with { TickRate = 60 },
            Ruleset.MovingClickV1 with { DurationTicks = 3600 },
            Ruleset.MovingClickV1 with { TargetRadius = 33 },
            Ruleset.MovingClickV1 with { LifetimeTicks = 121 },
            Ruleset.MovingClickV1 with { MoveSpeed = 241 },
        };
        foreach (var variant in variants)
            Assert.NotEqual(baseline, RulesetHash.Compute(variant));
    }
}
