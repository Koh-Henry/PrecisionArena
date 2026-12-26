using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public class RankedAuditTests
{
    public static TheoryData<string> Scenarios => new() { "completed", "sparseCompleted", "abortedInCountdown", "abortedMidRound", "withRejections" };

    private static RankedRoundRecord Completed => RankedScenarios.CompletedWithCharges();

    [Fact]
    public void The_advisory_claim_never_changes_targets_shots_charges_or_results()
    {
        var baseline = Completed;
        foreach (string claim in new[] { "none", "checking", "files_match", "files_changed", "check_unavailable", "future claim" })
        {
            var actual = RankedScenarios.Completed(40, 30, claim);
            Assert.Empty(RankedAudit.Verify(actual).Mismatches);
            var expected = baseline with
            {
                Envelope = baseline.Envelope with { Claims = baseline.Envelope.Claims with { ProtectionStatus = claim } },
            };
            Assert.Equal(RankedRecordSerializer.Serialize(expected), RankedRecordSerializer.Serialize(actual));
        }
    }

    [Theory, MemberData(nameof(Scenarios))]
    public void Every_scenario_verifies(string name) => Assert.Empty(RankedAudit.Verify(RankedScenarios.Get(name)).Mismatches);

    [Theory, MemberData(nameof(Scenarios))]
    public void Serializer_round_trips_every_scenario(string name)
    {
        string json = RankedRecordSerializer.Serialize(RankedScenarios.Get(name));
        Assert.Equal(json, RankedRecordSerializer.Serialize(RankedRecordSerializer.Deserialize(json)));
    }

    public static TheoryData<string> EdgeRounds => new() { "endsOnAHit", "lateHitInTheEndWait", "chargedPastTheEnd", "shotHandedOverAfterTheSpawn" };

    [Theory, MemberData(nameof(EdgeRounds))]
    public void Edge_rounds_verify(string name) => Assert.Empty(RankedAudit.Verify(EdgeRound(name)).Mismatches);

    private static RankedRoundRecord EdgeRound(string name)
    {
        var h = name == "shotHandedOverAfterTheSpawn" ? new RoundHarness() : RoundHarness.Running();
        switch (name)
        {
            case "endsOnAHit":
                // The hit on round tick 7199 completes the round, so no target follows it.
                h.ShotAt(0, 7199, 6);
                break;
            case "lateHitInTheEndWait":
                h.AdvanceToClock(0, 7203);
                h.ShotAt(0, 7195, 8);
                h.AdvanceToClock(1, 12);
                break;
            case "chargedPastTheEnd":
                h.Round.NotePing(new PingSample(h.NowUs, h.NowUs + 150_000));
                h.ShotAt(0, 7197, age: 21);
                h.AdvanceToClock(1, 24);
                break;
            default:
                // The shot arrived 10 ms after the countdown, but the scheduler's advance spawned target 0 at 50 ms
                // before the shot was handed over. The round judges it at the spawn, so it is not a countdown shot.
                long spawnUs = RoundHarness.StartUs + RankedRound.CountdownUs + 50_000;
                h.Round.Advance(spawnUs);
                h.Round.Shot(spawnUs - 40_000, new RankedShotClaim(h.Round.RoundId, 0, 0, 0, 0, ArenaConstants.HudHeight * ArenaConstants.SubunitsPerUnit));
                h.Round.Abort(RankedAbortReason.Restart, spawnUs);
                break;
        }

        return h.Round.Record;
    }

    [Fact]
    public void A_missing_round_key_stops_the_audit() =>
        Assert.Equal(new[] { "roundKey: missing" }, RankedAudit.Verify(Tamper.Envelope(RankedScenarios.CompletedWithCharges(), e => e with { RoundKey = "" })).Mismatches);

    [Fact]
    public void The_completed_scenario_has_charges_a_window_of_9_and_more_than_100_shots()
    {
        RankedRoundRecord r = Completed;
        Assert.Equal((RoundState.Completed, 175, 35, 176), (r.Envelope.End.Terminal, r.Replay.Result.Hits, r.Replay.Result.Misses, r.Envelope.Targets.Count));
        Assert.All(r.Envelope.Shots, s => Assert.Equal((true, (int?)9), (s.Passed, s.Window)));
        Assert.Equal(87, r.Envelope.Targets.Count(t => t.StartTick == 3));
        Assert.True(r.Replay.Shots.Count > RankedAudit.MaxMismatches);
    }

    [Fact]
    public void The_sparse_scenario_still_has_charges_misses_and_a_completed_end()
    {
        RankedRoundRecord r = RankedScenarios.SparseCompletedWithCharges();
        Assert.Equal((RoundState.Completed, 11, 3, 12), (r.Envelope.End.Terminal, r.Replay.Result.Hits, r.Replay.Result.Misses, r.Envelope.Targets.Count));
        Assert.Equal(5, r.Envelope.Targets.Count(t => t.StartTick == 3));
    }

    [Fact]
    public void A_changed_shot_is_caught() =>
        AssertCaught(Tamper.Replay(Completed, r => r with { Shots = Tamper.At(r.Shots, 3, s => s with { X = s.X + 5000 }) }), "envelope.shots[");

    [Fact]
    public void A_changed_target_is_caught() =>
        AssertCaught(
            Tamper.Replay(Completed, r => r with { Targets = Tamper.At(r.Targets, 2, t => t with { Cx = t.Cx + 1 }) }),
            "targets[2].cx: does not match the round key");

    [Fact]
    public void A_changed_window_is_caught() =>
        AssertCaught(Tamper.FirstPassedShot(Completed, s => s with { Window = 18 }), "envelope.shots[", "].window");

    [Fact]
    public void A_changed_age_is_caught() =>
        AssertCaught(Tamper.FirstPassedShot(Completed, s => s with { Age = s.Age + 1 }), "envelope.shots[", "].age");

    [Fact]
    public void A_changed_charge_is_caught()
    {
        RankedRoundRecord r = Completed;
        int charged = r.Envelope.Targets.ToList().FindIndex(t => t.StartTick > 0);
        AssertCaught(
            Tamper.Envelope(r, e => e with { Targets = Tamper.At(e.Targets, charged, t => t with { StartTick = 0 }) }),
            "envelope.targets[",
            "].startTick");
    }

    [Fact]
    public void A_ruleset_other_than_chaos_click_v1_is_caught() =>
        // Still a valid Chaos ruleset, so the runner runs it and only the pin names the ruleset.
        AssertCaught(Tamper.Replay(Completed, r => r with { Ruleset = Ruleset.ChaosClickV1 with { TargetRadius = 30 } }), "ruleset: not chaos_click_v1");

    [Fact]
    public void A_timing_rules_version_other_than_1_is_caught() =>
        AssertCaught(Tamper.Envelope(Completed, e => e with { Timing = TimingRules.V1 with { Version = 2 } }), "timing: unknown version 2");

    [Fact]
    public void Timing_rules_v1_with_a_changed_cap_are_caught() =>
        AssertCaught(Tamper.Envelope(Completed, e => e with { Timing = TimingRules.V1 with { CapTicks = 30 } }), "timing: not timing rules v1");

    [Fact]
    public void A_changed_spawn_time_is_caught() =>
        AssertCaught(
            Tamper.Envelope(Completed, e => e with { Targets = Tamper.At(e.Targets, 1, t => t with { SpawnUs = t.SpawnUs + 1_000 }) }),
            "envelope.targets[1].spawnUs: expected ");

    [Fact]
    public void A_replay_with_a_seed_is_caught() =>
        AssertCaught(Tamper.Replay(Completed, r => r with { Seed = 5 }), "replay.seed: ranked replays carry no seed");

    [Theory]
    [InlineData("unsupported", "replay: replaySchemaVersion: found 99, supported 1-2")]
    [InlineData("invalid", "replay: targets[0].dir: must be 0 for chaos")]
    public void A_replay_the_runner_refuses_is_reported_not_thrown(string change, string mismatch)
    {
        RankedRoundRecord tampered = change == "unsupported"
            ? Tamper.Replay(Completed, r => r with { ReplaySchemaVersion = 99 })
            : Tamper.Replay(Completed, r => r with { Targets = Tamper.At(r.Targets, 0, t => t with { Dir = 1 }) });
        Assert.Contains(mismatch, RankedAudit.Verify(tampered).Mismatches);
    }

    [Fact]
    public void The_mismatch_list_is_capped_at_100() =>
        Assert.Equal(
            100,
            RankedAudit.Verify(Tamper.Replay(Completed, r => r with { Shots = r.Shots.Select(s => s with { X = s.X + 1 }).ToArray() })).Mismatches.Count);

    public static TheoryData<string, string> RecordedNumbers => new()
    {
        { "formatVersion", "formatVersion: expected 2, got 1" },
        { "transport", "transport: expected a known transport, got carrier" },
        { "generatorVersion", "generatorVersion: expected 1, got 2" },
        { "boardId", $"boardId: expected {RankedBoard.CurrentId}, got other" },
        { "targetId", "envelope.targets[1].targetId: expected 1, got 5" },
        { "firstStartTick", "envelope.targets[0].startTick: expected 0, got 2" },
        { "targetCount", "envelope.targets.count: expected 176, got 175" },
        { "serverClock", "envelope.shots[0].serverClock: expected " },
        { "roundTick", "envelope.shots[0].roundTick: expected " },
        { "shotCharge", "].charge: expected 3, got 0" },
        { "pingCount", "].pingCount: expected " },
        { "unmatchedReplayShot", "]: matches no envelope shot" },
        { "rejectedReason", "].reason: expected stale, got late" },
        { "notRunningReason", "envelope.shots[0].reason: expected notRunning, got future" },
    };

    [Theory, MemberData(nameof(RecordedNumbers))]
    public void Every_recorded_number_is_checked(string change, string mismatch)
    {
        RankedRoundRecord r = change is "rejectedReason" or "notRunningReason" ? RankedScenarios.WithRejections() : Completed;
        RankedRoundRecord tampered = change switch
        {
            "formatVersion" => Tamper.Envelope(r, e => e with { FormatVersion = 1 }),
            "transport" => Tamper.Envelope(r, e => e with { Transport = "carrier" }),
            "generatorVersion" => Tamper.Envelope(r, e => e with { GeneratorVersion = 2 }),
            "boardId" => Tamper.Envelope(r, e => e with { BoardId = "other" }),
            "targetId" => Tamper.Envelope(r, e => e with { Targets = Tamper.At(e.Targets, 1, t => t with { TargetId = 5 }) }),
            "firstStartTick" => Tamper.Envelope(r, e => e with { Targets = Tamper.At(e.Targets, 0, t => t with { StartTick = 2 }) }),
            "targetCount" => Tamper.Envelope(r, e => e with { Targets = e.Targets.SkipLast(1).ToArray() }),
            "serverClock" => Tamper.FirstPassedShot(r, s => s with { ServerClock = s.ServerClock + 1 }),
            "roundTick" => Tamper.FirstPassedShot(r, s => s with { RoundTick = s.RoundTick + 1 }),
            "shotCharge" => Tamper.Shot(r, s => s.Charge > 0, s => s with { Charge = 0 }),
            "pingCount" => Tamper.Envelope(r, e => e with { Shots = Tamper.At(e.Shots, e.Shots.Count - 1, s => s with { PingCount = 0 }) }),
            "unmatchedReplayShot" => Tamper.Envelope(r, e => e with { Shots = e.Shots.SkipLast(1).ToArray() }),
            "rejectedReason" => Tamper.Shot(r, s => s.Reason == "stale", s => s with { Reason = "late" }),
            "notRunningReason" => Tamper.Shot(r, s => s.Reason == "notRunning", s => s with { Reason = "future" }),
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, null),
        };

        Assert.Contains(RankedAudit.Verify(tampered).Mismatches, m => m.Contains(mismatch, StringComparison.Ordinal));
    }

    [Fact]
    public void The_record_is_written_in_camelCase_with_lf_and_the_steam_id_as_a_decimal_string()
    {
        string json = RankedRecordSerializer.Serialize(RankedScenarios.AbortedMidRound());
        Assert.Contains("\n  \"envelope\": {\n    \"formatVersion\": 2,\n    \"roundId\": 42,\n    \"steamId\": \"76561198000000001\",", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Deserialize_refuses_input_over_the_limit() =>
        Assert.Throws<InvalidReplayException>(() => RankedRecordSerializer.Deserialize(new string(' ', RankedRecordSerializer.MaxBytes + 1)));

    public static TheoryData<string> BadShapes => new() { "unknownMember", "nullShot", "nullTarget", "steamIdAsNumber", "nullPayload" };

    [Theory, MemberData(nameof(BadShapes))]
    public void Deserialize_refuses_a_bad_shape(string shape)
    {
        JsonNode root = JsonNode.Parse(RankedRecordSerializer.Serialize(RankedScenarios.AbortedMidRound()))!;
        JsonNode envelope = root["envelope"]!;
        switch (shape)
        {
            case "unknownMember":
                envelope["extra"] = 1;
                break;
            case "nullShot":
                envelope["shots"]!.AsArray()[0] = null;
                break;
            case "nullTarget":
                root["replay"]!["targets"]!.AsArray()[0] = null;
                break;
            case "steamIdAsNumber":
                envelope["steamId"] = 76561198000000001UL;
                break;
        }

        string json = shape == "nullPayload" ? "null" : root.ToJsonString();
        Assert.Throws<JsonException>(() => RankedRecordSerializer.Deserialize(json));
    }

    private static void AssertCaught(RankedRoundRecord tampered, string prefix, string infix = "") =>
        Assert.Contains(
            RankedAudit.Verify(tampered).Mismatches,
            m => m.StartsWith(prefix, StringComparison.Ordinal) && m.Contains(infix, StringComparison.Ordinal));
}

/// <summary>Rebuilds a record with one part changed.</summary>
internal static class Tamper
{
    public static RankedRoundRecord Envelope(RankedRoundRecord r, Func<RankedEnvelope, RankedEnvelope> change) =>
        r with { Envelope = change(r.Envelope) };

    public static RankedRoundRecord Replay(RankedRoundRecord r, Func<ReplayRecord, ReplayRecord> change) =>
        r with { Replay = change(r.Replay) };

    /// <summary>Changes the first envelope shot that matches.</summary>
    public static RankedRoundRecord Shot(RankedRoundRecord r, Func<RankedShotRecord, bool> match, Func<RankedShotRecord, RankedShotRecord> change) =>
        Envelope(r, e => e with { Shots = At(e.Shots, e.Shots.ToList().FindIndex(s => match(s)), change) });

    public static RankedRoundRecord FirstPassedShot(RankedRoundRecord r, Func<RankedShotRecord, RankedShotRecord> change) =>
        Shot(r, s => s.Passed, change);

    /// <summary>The items with the one at index changed.</summary>
    public static T[] At<T>(IReadOnlyList<T> items, int index, Func<T, T> change)
    {
        if (index < 0 || index >= items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Nothing to tamper with there.");
        }

        return items.Select((item, i) => i == index ? change(item) : item).ToArray();
    }
}
