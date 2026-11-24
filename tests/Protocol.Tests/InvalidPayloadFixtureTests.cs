using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace PrecisionArena.Protocol.Tests;

public sealed class InvalidPayloadFixtureTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        MaxDepth = 16,
    };

    // File name -> the exact reason PayloadLimits must return.
    private static readonly (string File, string Reason)[] ValidatorRejections =
    [
        ("shot_negative_sequence.json", "Sequence must be >= 0"),
        ("shot_x_out_of_range.json", "X out of range"),
        ("shot_y_above_playable_area.json", "Y out of range"),
        ("start_bad_schema_version.json", "SchemaVersion unsupported"),
        ("start_unknown_ruleset.json", "RulesetId unknown"),
        ("start_control_char_input_category.json", "InputCategory must be 1-32 printable ASCII characters"),
        ("start_custom_rules_on_preset.json", "CustomRules must be null unless RulesetId is custom_practice"),
        ("start_custom_rules_missing.json", "CustomRules required for custom_practice"),
        ("start_custom_radius_too_big.json", "CustomRules.TargetRadius out of range"),
        ("start_custom_mode_out_of_range.json", "CustomRules.Mode must be 0 to 3"),
    ];

    // Rejected by the deserializer before validation can run.
    private static readonly string[] DeserializerRejections =
    [
        "shot_missing_last_snapshot_id.json",
        "shot_x_as_string.json",
        "shot_truncated.json",
        "start_null_input_category.json",
        "start_unknown_field_seed.json",
    ];

    public static IEnumerable<object[]> ValidatorCases() => ValidatorRejections.Select(c => new object[] { c.File, c.Reason });

    public static IEnumerable<object[]> DeserializerCases() => DeserializerRejections.Select(f => new object[] { f });

    private static string Read(string file) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "invalid_payloads", file));

    private static string? Validate(string file)
    {
        var json = Read(file);
        return file.StartsWith("shot_", StringComparison.Ordinal)
            ? PayloadLimits.Validate(JsonSerializer.Deserialize<ShotRequest>(json, Options))
            : PayloadLimits.Validate(JsonSerializer.Deserialize<SessionStartRequest>(json, Options));
    }

    [Theory]
    [MemberData(nameof(ValidatorCases))]
    public void Fixture_is_rejected_by_payload_limits(string file, string reason) =>
        Assert.Equal(reason, Validate(file));

    [Theory]
    [MemberData(nameof(DeserializerCases))]
    public void Fixture_is_rejected_by_the_deserializer(string file) =>
        Assert.Throws<JsonException>(() => Validate(file));

    [Fact]
    public void Every_fixture_file_has_a_test_case()
    {
        var onDisk = Directory
            .GetFiles(Path.Combine(AppContext.BaseDirectory, "fixtures", "invalid_payloads"), "*.json")
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        var covered = ValidatorRejections.Select(c => c.File).Concat(DeserializerRejections)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(covered, onDisk);
    }
}
