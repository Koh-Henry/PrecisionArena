using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public sealed class DtoShapeTests
{
    [Fact]
    public void Practice_payloads_are_sealed_records_with_init_only_properties_and_no_seed()
    {
        CheckRecord(Samples.Start(), start => start with { });
        CheckRecord(Samples.Rules(), rules => rules with { });
        CheckRecord(Samples.Shot(), shot => shot with { });
        CheckRecord(Samples.Outcome(), outcome => outcome with { });
        CheckRecord(Samples.Snapshot(), snapshot => snapshot with { });
        CheckRecord(Assert.Single(Samples.Snapshot().Targets), target => target with { });
        CheckRecord(Samples.Result(), result => result with { });
        CheckRecord(Samples.Error(), error => error with { });
    }

    private static void CheckRecord<T>(T value, Func<T, T> copy) where T : class, IEquatable<T>
    {
        Assert.True(typeof(T).IsSealed, typeof(T).Name);
        Assert.Equal(value, copy(value));
        Assert.Empty(typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance));
        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            Assert.DoesNotContain("seed", property.Name, StringComparison.OrdinalIgnoreCase);
            Assert.NotNull(property.SetMethod);
            Assert.Contains(typeof(IsExternalInit), property.SetMethod.ReturnParameter.GetRequiredCustomModifiers());
        }
    }

    [Fact]
    public void Shot_request_equality_includes_the_click_position()
    {
        var a = Samples.Shot();
        Assert.NotEqual(a, a with { X = a.X + 1 });
        Assert.NotEqual(a, a with { Y = a.Y + 1 });
    }
}

public sealed class ShotRequestLimitsTests
{
    [Fact]
    public void Valid_shot_is_accepted() => Assert.Null(PayloadLimits.Validate(Samples.Shot()));

    [Theory]
    [InlineData("moving_any_click_v1")]
    [InlineData("chaos_click_v1")]
    public void New_mode_preset_ids_are_accepted(string id) =>
        Assert.Null(PayloadLimits.Validate(Samples.Start() with { RulesetId = id }));

    [Fact]
    public void Custom_request_with_chaos_mode_passes_structural_checks() =>
        Assert.Null(PayloadLimits.Validate(Samples.Custom() with { CustomRules = Samples.Rules() with { Mode = 3 } }));

    [Fact]
    public void Null_payload_is_rejected() =>
        Assert.Equal("null payload", PayloadLimits.Validate((ShotRequest?)null));

    [Fact]
    public void Negative_round_id_is_rejected() =>
        Assert.Equal("RoundId must be >= 0", PayloadLimits.Validate(Samples.Shot() with { RoundId = -1 }));

    [Fact]
    public void Negative_sequence_is_rejected() =>
        Assert.Equal("Sequence must be >= 0", PayloadLimits.Validate(Samples.Shot() with { Sequence = -1 }));

    [Fact]
    public void Negative_callback_timestamp_is_rejected() =>
        Assert.Equal("CallbackTimestampUs must be >= 0", PayloadLimits.Validate(Samples.Shot() with { CallbackTimestampUs = -1 }));

    [Fact]
    public void Negative_last_snapshot_id_is_rejected() =>
        Assert.Equal("LastSnapshotId must be >= 0", PayloadLimits.Validate(Samples.Shot() with { LastSnapshotId = -1 }));

    [Theory]
    [InlineData(-1)]
    [InlineData(491520)]
    public void X_outside_playable_area_is_rejected(int x) =>
        Assert.Equal("X out of range", PayloadLimits.Validate(Samples.Shot() with { X = x }));

    [Theory]
    [InlineData(0)]
    [InlineData(491519)]
    public void X_edges_inside_playable_area_are_accepted(int x) =>
        Assert.Null(PayloadLimits.Validate(Samples.Shot() with { X = x }));

    [Theory]
    [InlineData(24575)]
    [InlineData(276480)]
    public void Y_outside_playable_area_is_rejected(int y) =>
        Assert.Equal("Y out of range", PayloadLimits.Validate(Samples.Shot() with { Y = y }));

    [Theory]
    [InlineData(24576)]
    [InlineData(276479)]
    public void Y_edges_inside_playable_area_are_accepted(int y) =>
        Assert.Null(PayloadLimits.Validate(Samples.Shot() with { Y = y }));

    [Fact]
    public void First_failing_rule_wins() =>
        Assert.Equal("Sequence must be >= 0", PayloadLimits.Validate(Samples.Shot() with { Sequence = -1, X = -1 }));
}

public sealed class SessionStartLimitsTests
{
    [Fact]
    public void A_version_one_preset_request_is_accepted() =>
        Assert.Null(PayloadLimits.Validate(Samples.Start() with { SchemaVersion = 1 }));

    [Fact]
    public void Valid_custom_request_is_accepted() => Assert.Null(PayloadLimits.Validate(Samples.Custom()));

    [Fact]
    public void Moving_preset_id_is_accepted() =>
        Assert.Null(PayloadLimits.Validate(Samples.Start() with { RulesetId = "moving_click_v1" }));

    [Fact]
    public void Null_payload_is_rejected() =>
        Assert.Equal("null payload", PayloadLimits.Validate((SessionStartRequest?)null));

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Wrong_schema_version_is_rejected(int v) =>
        Assert.Equal("SchemaVersion unsupported", PayloadLimits.Validate(Samples.Start() with { SchemaVersion = v }));

    [Theory]
    [InlineData("")]
    [InlineData("ranked_v1")]
    [InlineData("STATIC_CLICK_V1")]
    public void Unknown_ruleset_id_is_rejected(string id) =>
        Assert.Equal("RulesetId unknown", PayloadLimits.Validate(Samples.Start() with { RulesetId = id }));

    [Fact]
    public void Null_ruleset_id_is_rejected() =>
        Assert.Equal("RulesetId unknown", PayloadLimits.Validate(Samples.Start() with { RulesetId = null! }));

    [Theory]
    [InlineData("")]
    [InlineData("mou\tse")]
    [InlineData("mousé")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 33 characters
    public void Bad_input_category_is_rejected(string category) =>
        Assert.Equal(
            "InputCategory must be 1-32 printable ASCII characters",
            PayloadLimits.Validate(Samples.Start() with { InputCategory = category }));

    [Fact]
    public void Null_input_category_is_rejected() =>
        Assert.Equal(
            "InputCategory must be 1-32 printable ASCII characters",
            PayloadLimits.Validate(Samples.Start() with { InputCategory = null! }));

    [Theory]
    [InlineData("m")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 32 characters
    [InlineData("~ !")]
    public void Input_category_bounds_are_accepted(string category) =>
        Assert.Null(PayloadLimits.Validate(Samples.Start() with { InputCategory = category }));

    [Fact]
    public void Custom_rules_on_a_preset_are_rejected() =>
        Assert.Equal(
            "CustomRules must be null unless RulesetId is custom_practice",
            PayloadLimits.Validate(Samples.Start() with { CustomRules = Samples.Rules() }));

    [Fact]
    public void Custom_practice_without_rules_is_rejected() =>
        Assert.Equal(
            "CustomRules required for custom_practice",
            PayloadLimits.Validate(Samples.Start() with { RulesetId = "custom_practice" }));

    [Fact]
    public void Custom_rules_out_of_structural_range_are_rejected()
    {
        var cases = new (PublicRulesetDto Rules, string Reason)[]
        {
            (Samples.Rules() with { RulesetVersion = 2 }, "CustomRules.RulesetVersion must be 1"),
            (Samples.Rules() with { Mode = 4 }, "CustomRules.Mode must be 0 to 3"),
            (Samples.Rules() with { Mode = -1 }, "CustomRules.Mode must be 0 to 3"),
            (Samples.Rules() with { TickRate = 0 }, "CustomRules.TickRate out of range"),
            (Samples.Rules() with { TickRate = 1001 }, "CustomRules.TickRate out of range"),
            (Samples.Rules() with { TargetRadius = 15 }, "CustomRules.TargetRadius out of range"),
            (Samples.Rules() with { TargetRadius = 65 }, "CustomRules.TargetRadius out of range"),
            (Samples.Rules() with { LifetimeTicks = 0 }, "CustomRules.LifetimeTicks out of range"),
            (Samples.Rules() with { DurationTicks = 0 }, "CustomRules.DurationTicks out of range"),
            (Samples.Rules() with { DurationTicks = 3_600_001 }, "CustomRules.DurationTicks out of range"),
            (Samples.Rules() with { MoveSpeed = -1 }, "CustomRules.MoveSpeed out of range"),
            (Samples.Rules() with { MoveSpeed = 4097 }, "CustomRules.MoveSpeed out of range"),
        };

        foreach (var (rules, reason) in cases)
            Assert.Equal(reason, PayloadLimits.Validate(Samples.Custom() with { CustomRules = rules }));
    }

    [Fact]
    public void Custom_rules_bounds_are_accepted()
    {
        var edge = new PublicRulesetDto
        {
            RulesetVersion = 1,
            Mode = 1,
            TickRate = 1000,
            DurationTicks = 3_600_000,
            TargetRadius = 16,
            LifetimeTicks = 1,
            MoveSpeed = 4096,
        };
        Assert.Null(PayloadLimits.Validate(Samples.Custom() with { CustomRules = edge }));
    }

    [Fact]
    public void Semantic_ruleset_checks_are_left_to_the_simulation_validator() =>
        // Lifetime above duration and a non-divisible move speed pass the structural check on purpose.
        Assert.Null(PayloadLimits.Validate(
            Samples.Custom() with { CustomRules = Samples.Rules() with { Mode = 1, MoveSpeed = 241, DurationTicks = 10, LifetimeTicks = 50 } }));
}

public sealed class ResponseDtoLimitsTests
{
    private static readonly string Long64 = new('a', 64);
    private static readonly string Long65 = new('a', 65);

    [Fact]
    public void Valid_snapshot_is_accepted() => Assert.Null(PayloadLimits.Validate(Samples.Snapshot()));

    [Fact]
    public void Null_payloads_are_rejected()
    {
        Assert.Equal("null payload", PayloadLimits.Validate((SessionSnapshot?)null));
        Assert.Equal("null payload", PayloadLimits.Validate((ShotOutcomeDto?)null));
        Assert.Equal("null payload", PayloadLimits.Validate((SessionResultDto?)null));
        Assert.Equal("null payload", PayloadLimits.Validate((SessionError?)null));
    }

    [Fact]
    public void Snapshot_string_rules()
    {
        Assert.Null(PayloadLimits.Validate(Samples.Snapshot() with { State = Long64 }));
        Assert.Equal("State too long", PayloadLimits.Validate(Samples.Snapshot() with { State = Long65 }));
        Assert.Equal("State is null", PayloadLimits.Validate(Samples.Snapshot() with { State = null! }));
        Assert.Equal("RulesHash too long", PayloadLimits.Validate(Samples.Snapshot() with { RulesHash = Long65 }));
        Assert.Equal("RulesHash is null", PayloadLimits.Validate(Samples.Snapshot() with { RulesHash = null! }));
    }

    [Fact]
    public void Snapshot_target_rules()
    {
        var target = new VisibleTargetDto { Id = 0, Cx = 1, Cy = 1, Radius = 32 };
        Assert.Null(PayloadLimits.Validate(Samples.Snapshot() with { Targets = [target, target, target, target] }));
        Assert.Equal(
            "Targets exceeds MaxVisibleTargets",
            PayloadLimits.Validate(Samples.Snapshot() with { Targets = [target, target, target, target, target] }));
        Assert.Equal("Targets is null", PayloadLimits.Validate(Samples.Snapshot() with { Targets = null! }));
        Assert.Equal("Targets[1]: null", PayloadLimits.Validate(Samples.Snapshot() with { Targets = [target, null!] }));
    }

    [Fact]
    public void Snapshot_counts_must_not_be_negative()
    {
        Assert.Equal("Hits must be >= 0", PayloadLimits.Validate(Samples.Snapshot() with { Hits = -1 }));
        Assert.Equal("Misses must be >= 0", PayloadLimits.Validate(Samples.Snapshot() with { Misses = -1 }));
        Assert.Equal("Expired must be >= 0", PayloadLimits.Validate(Samples.Snapshot() with { Expired = -1 }));
    }

    [Fact]
    public void Outcome_rules()
    {
        Assert.Null(PayloadLimits.Validate(Samples.Outcome()));
        Assert.Null(PayloadLimits.Validate(Samples.Outcome() with { Reason = Long64 }));
        Assert.Equal("Status too long", PayloadLimits.Validate(Samples.Outcome() with { Status = Long65 }));
        Assert.Equal("Status is null", PayloadLimits.Validate(Samples.Outcome() with { Status = null! }));
        Assert.Equal("Reason too long", PayloadLimits.Validate(Samples.Outcome() with { Reason = Long65 }));
        Assert.Equal("Hits must be >= 0", PayloadLimits.Validate(Samples.Outcome() with { Hits = -1 }));
        Assert.Equal("Misses must be >= 0", PayloadLimits.Validate(Samples.Outcome() with { Misses = -1 }));
    }

    [Fact]
    public void Ranked_origin_is_accepted() =>
        Assert.Null(PayloadLimits.Validate(Samples.Result() with { Origin = PayloadLimits.RankedOrigin }));

    [Fact]
    public void Result_rules()
    {
        Assert.Null(PayloadLimits.Validate(Samples.Result()));
        Assert.Null(PayloadLimits.Validate(Samples.Result() with { AbortReason = "Restart" }));
        Assert.Equal("Origin must be LocalPractice or Ranked", PayloadLimits.Validate(Samples.Result() with { Origin = "Server" }));
        Assert.Equal("Origin is null", PayloadLimits.Validate(Samples.Result() with { Origin = null! }));
        Assert.Equal("Terminal too long", PayloadLimits.Validate(Samples.Result() with { Terminal = Long65 }));
        Assert.Equal("AbortReason too long", PayloadLimits.Validate(Samples.Result() with { AbortReason = Long65 }));
        Assert.Equal("RulesHash is null", PayloadLimits.Validate(Samples.Result() with { RulesHash = null! }));
        Assert.Equal("Hits must be >= 0", PayloadLimits.Validate(Samples.Result() with { Hits = -1 }));
        Assert.Equal("Misses must be >= 0", PayloadLimits.Validate(Samples.Result() with { Misses = -1 }));
        Assert.Equal("Expired must be >= 0", PayloadLimits.Validate(Samples.Result() with { Expired = -1 }));
        Assert.Equal("Rejected must be >= 0", PayloadLimits.Validate(Samples.Result() with { Rejected = -1 }));
    }

    [Fact]
    public void Error_rules()
    {
        Assert.Null(PayloadLimits.Validate(Samples.Error()));
        Assert.Null(PayloadLimits.Validate(Samples.Error() with { Message = new string('m', 256) }));
        Assert.Equal("Message too long", PayloadLimits.Validate(Samples.Error() with { Message = new string('m', 257) }));
        Assert.Equal("Message is null", PayloadLimits.Validate(Samples.Error() with { Message = null! }));
        Assert.Equal("Code too long", PayloadLimits.Validate(Samples.Error() with { Code = Long65 }));
        Assert.Equal("Code is null", PayloadLimits.Validate(Samples.Error() with { Code = null! }));
    }

    [Fact]
    public void Limit_constants_match_spec()
    {
        Assert.Equal(64, PayloadLimits.MaxStringLength);
        Assert.Equal(256, PayloadLimits.MaxMessageLength);
        Assert.Equal(4, PayloadLimits.MaxVisibleTargets);
        Assert.Equal(0, PayloadLimits.MinX);
        Assert.Equal(491520, PayloadLimits.MaxXExclusive);
        Assert.Equal(24576, PayloadLimits.MinY);
        Assert.Equal(276480, PayloadLimits.MaxYExclusive);
    }
}
