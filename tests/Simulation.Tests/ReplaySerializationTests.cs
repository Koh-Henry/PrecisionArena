using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrecisionArena.Simulation;
using Xunit;
using static PrecisionArena.Simulation.Tests.TestSupport;

namespace PrecisionArena.Simulation.Tests;

public class ReplaySerializationTests
{
    private static string SampleJson(ulong? seed = 7) => ReplaySerializer.Serialize(SampleRecord(seed));

    private static string Mutate(string json, Action<JsonObject> edit)
    {
        JsonObject node = JsonNode.Parse(json)!.AsObject();
        edit(node);
        return node.ToJsonString();
    }

    [Fact]
    public void Recorder_captures_targets_decisions_terminal_and_result()
    {
        ReplayRecord r = SampleRecord();

        Assert.Equal(1, r.ReplaySchemaVersion);
        Assert.Equal(RulesetHash.Compute(Ruleset.StaticClickV1), r.RulesetHash);
        Assert.Equal(7UL, r.Seed);
        Assert.Equal(61, r.Targets.Count);
        Assert.Equal(new[] { ShotStatus.Hit, ShotStatus.Miss, ShotStatus.Rejected, ShotStatus.Rejected }, r.Shots.Select(s => s.Status));
        Assert.Equal(RoundState.Completed, r.Terminal.State);
        Assert.Equal(7200, r.Terminal.Tick);
        Assert.Equal(1, r.Result.Hits);
        Assert.Equal(1, r.Result.Misses);
        Assert.Equal(2, r.Result.Rejected);
        Assert.Equal(5000, r.Result.AccuracyBasisPoints);
    }

    [Fact]
    public void Static_and_moving_replays_keep_schema_1_and_no_motionSeed()
    {
        foreach (Ruleset rules in new[] { Ruleset.StaticClickV1, Ruleset.MovingClickV1 })
        {
            var sim = new RoundSimulation(rules, new PracticeTargetSource(1, rules));
            sim.AdvanceTo(rules.DurationTicks);
            string json = ReplaySerializer.Serialize(ReplayRecorder.From(sim, rules, 1));

            Assert.Contains("\"replaySchemaVersion\": 1", json);
            Assert.DoesNotContain("motionSeed", json);
        }
    }

    [Fact]
    public void Chaos_replay_round_trips_with_motionSeed_as_a_string()
    {
        ReplayRecord r = NewModeRecord(Ruleset.ChaosClickV1);

        string json = ReplaySerializer.Serialize(r);
        ReplayRecord back = ReplaySerializer.Deserialize(json);

        Assert.Contains("\"replaySchemaVersion\": 2", json);
        Assert.Contains("\"motionSeed\": \"", json);
        Assert.Equal(r.Targets.Count, back.Targets.Count);
        for (int i = 0; i < r.Targets.Count; i++)
        {
            Assert.Equal(r.Targets[i], back.Targets[i]);
            Assert.NotNull(back.Targets[i].MotionSeed);
        }

        Assert.Equal(json, ReplaySerializer.Serialize(back));
        Assert.Equal(1, back.Result.Hits);
        Assert.True(ReplayRunner.Run(back).Passed);
    }

    [Fact]
    public void MovingAny_replay_round_trips_and_runs()
    {
        ReplayRecord r = NewModeRecord(Ruleset.MovingAnyClickV1);

        string json = ReplaySerializer.Serialize(r);
        ReplayRecord back = ReplaySerializer.Deserialize(json);

        Assert.Contains("\"replaySchemaVersion\": 2", json);
        Assert.DoesNotContain("motionSeed", json);
        Assert.Equal(1, back.Result.Hits);
        Assert.True(ReplayRunner.Run(back).Passed);
    }

    [Fact]
    public void Recorder_rejects_a_running_round()
    {
        Ruleset rules = Ruleset.StaticClickV1;
        var sim = new RoundSimulation(rules, new PracticeTargetSource(1, rules));

        Assert.Throws<InvalidOperationException>(() => ReplayRecorder.From(sim, rules, 1));
    }

    [Fact]
    public void Round_trip_preserves_every_field()
    {
        string json = SampleJson();

        ReplayRecord back = ReplaySerializer.Deserialize(json);

        Assert.Equal(json, ReplaySerializer.Serialize(back));
        Assert.Equal(7UL, back.Seed);
        Assert.Equal(Ruleset.StaticClickV1, back.Ruleset);
        Assert.Equal(RejectReason.SequenceNotIncreasing, back.Shots[2].Reason);
        Assert.Equal(0, back.Shots[0].TargetId);
    }

    [Fact]
    public void Output_uses_camel_case_names_and_enum_strings_with_LF_only()
    {
        string json = ReplaySerializer.Serialize(AbortedRecord());

        Assert.Contains("\"replaySchemaVersion\": 1", json);
        Assert.Contains("\"mode\": \"static\"", json);
        Assert.Contains("\"status\": \"hit\"", json);
        Assert.Contains("\"state\": \"aborted\"", json);
        Assert.Contains("\"abortReason\": \"restart\"", json);
        Assert.DoesNotContain("\r", json);
    }

    [Fact]
    public void Utf8_and_string_overloads_agree()
    {
        string json = SampleJson();

        ReplayRecord fromString = ReplaySerializer.Deserialize(json);
        ReplayRecord fromBytes = ReplaySerializer.Deserialize(Encoding.UTF8.GetBytes(json));

        Assert.Equal(ReplaySerializer.Serialize(fromString), ReplaySerializer.Serialize(fromBytes));
    }

    [Fact]
    public void Seed_is_written_as_a_decimal_string()
    {
        Assert.Contains("\"seed\": \"7\"", SampleJson(7));
        Assert.Contains("\"seed\": \"18446744073709551615\"", SampleJson(ulong.MaxValue));
        Assert.Contains("\"seed\": null", SampleJson(null));
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(1UL)]
    [InlineData(ulong.MaxValue)]
    public void Seed_round_trips(ulong seed)
    {
        Assert.Equal(seed, ReplaySerializer.Deserialize(SampleJson(seed)).Seed);
    }

    [Fact]
    public void Null_seed_round_trips_as_an_event_based_replay()
    {
        Assert.Null(ReplaySerializer.Deserialize(SampleJson(null)).Seed);
    }

    [Theory]
    [InlineData("7")]
    [InlineData("\"+7\"")]
    [InlineData("\"-1\"")]
    [InlineData("\" 7\"")]
    [InlineData("\"7 \"")]
    [InlineData("\"7e0\"")]
    [InlineData("\"0x7\"")]
    [InlineData("\"\"")]
    [InlineData("\"18446744073709551616\"")]
    public void Malformed_seed_is_rejected(string rawJson)
    {
        string json = Mutate(SampleJson(), o => o["seed"] = JsonNode.Parse(rawJson));

        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(json));
    }

    [Theory]
    [InlineData("replaySchemaVersion")]
    [InlineData("rulesetHash")]
    [InlineData("ruleset")]
    [InlineData("seed")]
    [InlineData("targets")]
    [InlineData("shots")]
    [InlineData("terminal")]
    [InlineData("result")]
    public void Missing_top_level_field_is_rejected(string field)
    {
        string json = Mutate(SampleJson(), o => o.Remove(field));

        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(json));
    }

    [Fact]
    public void Duplicate_properties_are_rejected()
    {
        string json = SampleJson();
        Assert.Contains("\"ruleset\": {", json);

        string topLevel = "{\"seed\":\"1\"," + json[1..];
        string nested = json.Replace("\"ruleset\": {", "\"ruleset\": {\"tickRate\":1,");

        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(topLevel));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(nested));
    }

    [Fact]
    public void Missing_nested_fields_are_rejected()
    {
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["ruleset"]!.AsObject().Remove("tickRate"))));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["shots"]![0]!.AsObject().Remove("targetId"))));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["targets"]![0]!.AsObject().Remove("dir"))));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["result"]!.AsObject().Remove("medianAcquisitionTicks"))));
    }

    [Fact]
    public void Explicit_null_on_a_non_nullable_field_is_rejected()
    {
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["rulesetHash"] = null)));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["ruleset"] = null)));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["targets"] = null)));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["ruleset"]!["tickRate"] = null)));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["terminal"]!["state"] = null)));
    }

    [Fact]
    public void Explicit_null_on_a_nullable_field_is_accepted()
    {
        ReplayRecord r = ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["result"]!["medianAcquisitionTicks"] = null));

        Assert.Null(r.Result.MedianAcquisitionTicks);
    }

    [Fact]
    public void Numeric_and_undefined_enum_values_are_rejected()
    {
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["terminal"]!["state"] = 1)));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["shots"]![0]!["status"] = 0)));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["ruleset"]!["mode"] = 0)));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["shots"]![2]!["reason"] = 99)));
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(
            Mutate(SampleJson(), o => o["shots"]![0]!["status"] = "bogus")));
    }

    [Fact]
    public void Unmapped_member_is_rejected()
    {
        string json = Mutate(SampleJson(), o => o["extra"] = 1);

        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(json));
    }

    [Fact]
    public void Numbers_written_as_strings_are_rejected()
    {
        string json = Mutate(SampleJson(), o => o["ruleset"]!["tickRate"] = "120");

        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(json));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{} trailing")]
    public void Malformed_json_is_rejected(string json)
    {
        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(json));
    }

    [Fact]
    public void Input_over_4_MiB_is_rejected_before_parsing()
    {
        byte[] tooBig = Enumerable.Repeat((byte)' ', ReplaySerializer.MaxBytes + 1).ToArray();

        var ex = Assert.Throws<InvalidReplayException>(() => ReplaySerializer.Deserialize(tooBig));

        Assert.Contains("4194304", ex.Message);
    }

    [Fact]
    public void Input_of_exactly_4_MiB_passes_the_size_check_and_fails_in_the_parser()
    {
        byte[] atLimit = Enumerable.Repeat((byte)' ', ReplaySerializer.MaxBytes).ToArray();

        Assert.ThrowsAny<JsonException>(() => ReplaySerializer.Deserialize(atLimit));
    }

    [Fact]
    public void String_overload_counts_utf8_bytes_not_characters()
    {
        string multiByte = new('€', 1_500_000); // 1.5M chars, 4.5M UTF-8 bytes

        Assert.Throws<InvalidReplayException>(() => ReplaySerializer.Deserialize(multiByte));
        Assert.Throws<InvalidReplayException>(() => ReplaySerializer.Deserialize(new string(' ', ReplaySerializer.MaxBytes + 1)));
    }
}
