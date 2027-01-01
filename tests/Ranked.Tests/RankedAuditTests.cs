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
                // Receipt precedes the first spawn even though the scheduler has advanced by handover.
                long spawnUs = RoundHarness.StartUs + RankedRound.CountdownUs + 50_000;
                h.Round.Advance(spawnUs);
                h.Round.Shot(spawnUs - 40_000, new RankedShotClaim(h.Round.RoundId, 0, 0, 0, 0, ArenaConstants.HudHeight * ArenaConstants.SubunitsPerUnit));
                h.Round.Abort(RankedAbortReason.Restart, spawnUs);
                Assert.Equal("notRunning", Assert.Single(h.Round.Record.Envelope.Shots).Reason);
                break;
        }

        return h.Round.Record;
    }

    [Fact]
    public void A_changed_rtt_can_shorten_the_end_wait_without_changing_the_capped_shot_window()
    {
        var record = EdgeRound("chargedPastTheEnd");
        var shortened = Tamper.Envelope(record, e => e with
        {
            Pings = Tamper.At(e.Pings, e.Pings.Count - 1, p => p with { ReceivedUs = p.SentUs + 115_000 }),
        });
        Assert.Equal(18, Assert.Single(record.Envelope.Shots).Window);
        var live = RoundHarness.Running();
        live.Round.NotePing(new PingSample(live.NowUs, live.NowUs + 115_000));
        live.ShotAt(0, 7197, age: 21);
        Assert.Empty(live.Round.Record.Envelope.Shots);
        Assert.Equal(0, live.Round.Record.Replay.Result.Hits);
        AssertCaught(shortened, "envelope.shots[0].deadline");
    }

    [Fact]
    public void The_deadline_stays_frozen_when_a_new_ping_arrives_during_the_wait()
    {
        var h = RoundHarness.Running();
        h.AdvanceToClock(0, 7200);
        h.Round.NotePing(new PingSample(h.NowUs - 490_000, h.NowUs + 10_000));
        h.AdvanceToClock(0, 7208);
        Assert.Equal(RankedPhase.Completed, h.Round.Phase);
        Assert.Empty(RankedAudit.Verify(h.Round.Record).Mismatches);
    }

    [Fact]
    public void The_audit_rejects_impossible_spawn_end_and_terminal_evidence_even_without_shots()
    {
        var h = RoundHarness.Running();
        h.AdvanceToClock(0, 7208);
        var record = h.Round.Record;
        AssertCaught(Tamper.Envelope(record, e => e with
        {
            Targets = Tamper.At(e.Targets, 0, t => t with { SpawnUs = 1 }),
        }), "envelope.targets[0].spawnUs");
        AssertCaught(Tamper.Envelope(record, e => e with { End = e.End with { AtUs = 0 } }), "envelope.end.atUs");
        AssertCaught(Tamper.Envelope(record, e => e with
        {
            End = e.End with { Terminal = RoundState.Aborted, AbortReason = "restart" },
        }), "envelope.end.terminal");
    }

    [Fact]
    public void An_abort_must_agree_with_the_simulation_reason()
    {
        var record = RankedScenarios.AbortedInCountdown();
        AssertCaught(Tamper.Envelope(record, e => e with { End = e.End with { AbortReason = "menu" } }),
            "envelope.end.terminal");
    }

    [Fact]
    public void A_ping_before_the_round_is_legal_but_negative_duration_and_future_replies_are_not()
    {
        var record = RankedScenarios.AbortedMidRound();
        Assert.Empty(RankedAudit.Verify(record).Mismatches);
        foreach (long received in new[] { -3_000_000, record.Envelope.End.AtUs + 1 })
        {
            AssertCaught(Tamper.Envelope(record, e => e with
            {
                Pings = Tamper.At(e.Pings, 0, p => p with { ReceivedUs = received }),
            }), "envelope.pings[0]");
        }
    }

    [Fact]
    public void A_recent_pong_can_be_delivered_before_a_buffered_start_and_stop()
    {
        const long start = RoundHarness.StartUs;
        var setup = new RoundHarness().Setup with { RecentPings = [new PingSample(start - 27_000, start + 3_000)] };
        var round = new RankedRound(setup, start);
        round.Abort(RankedAbortReason.Restart, start + 2_000);

        Assert.Equal(3_000, round.Record.Envelope.End.AtUs);
        Assert.Empty(RankedAudit.Verify(round.Record).Mismatches);

        // The v2 writer used the stop's receipt even when a later pong had already been processed.
        var old = Tamper.Envelope(round.Record, e => e with { FormatVersion = 2, End = e.End with { AtUs = 2_000 } });
        Assert.Empty(RankedAudit.Verify(old).Mismatches);
    }

    [Fact]
    public void A_v2_hit_must_fit_at_least_one_possible_frozen_window()
    {
        var old = Tamper.Envelope(EdgeRound("chargedPastTheEnd"), e => e with
        {
            FormatVersion = 2,
            Targets = e.Targets.Select(t => t with { EndWait = null }).ToArray(),
        });
        Assert.Empty(RankedAudit.Verify(old).Mismatches);
        var shortened = Tamper.Envelope(old, e => e with
        {
            Pings = Tamper.At(e.Pings, e.Pings.Count - 1, p => p with { ReceivedUs = p.SentUs + 115_000 }),
        });
        AssertCaught(shortened, "envelope.shots[0].deadline");
    }

    [Fact]
    public void A_first_advance_at_the_deadline_must_close_immediately_with_all_pings()
    {
        var h = RoundHarness.Running();
        h.AdvanceToClock(0, 7208);
        var record = h.Round.Record;
        AssertCaught(Tamper.Envelope(record, e => e with
        {
            Targets = Tamper.At(e.Targets, 0, t => t with { EndWait = t.EndWait! with { PingCount = 0 } }),
        }), "envelope.targets[0].endWait.pingCount");
        AssertCaught(Tamper.Envelope(record, e => e with { End = e.End with { AtUs = e.End.AtUs + 1 } }),
            "envelope.end.atUs");

        h = RoundHarness.Running();
        h.AdvanceToClock(0, 7200);
        h.Round.Abort(RankedAbortReason.Restart, h.TimeAtClock(0, 7210));
        Assert.Empty(RankedAudit.Verify(h.Round.Record).Mismatches);
        AssertCaught(Tamper.Envelope(h.Round.Record, e => e with
        {
            Targets = Tamper.At(e.Targets, 0, t => t with { EndWait = t.EndWait! with { BeganUs = e.End.AtUs } }),
        }), "envelope.end.terminal");
    }

    [Fact]
    public void A_last_tick_hit_cannot_be_followed_by_an_abort_or_more_pings()
    {
        var hit = EdgeRound("endsOnAHit");
        var changed = Tamper.Envelope(hit, e => e with
        {
            End = e.End with { Terminal = RoundState.Aborted, AbortReason = "restart" },
        });
        AssertCaught(Tamper.Replay(changed, r => r with
        {
            Terminal = new ReplayTerminal(RoundState.Aborted, AbortReason.Restart, 7199),
        }), "envelope.end.terminal");
        AssertCaught(Tamper.Envelope(hit, e => e with { Pings = [.. e.Pings, new PingSample(0, 20_000)] }),
            "envelope.shots[0].pingCount");
    }

    [Fact]
    public void A_countdown_abort_has_no_simulation_progress_or_post_countdown_shots()
    {
        var h = new RoundHarness();
        h.Round.Shot(RoundHarness.StartUs + 10_000, new RankedShotClaim(42, 0, 0, 0, 0, 0));
        h.Round.Abort(RankedAbortReason.Restart, RoundHarness.StartUs + 5_000_000);
        var record = h.Round.Record;
        Assert.Empty(RankedAudit.Verify(record).Mismatches);
        AssertCaught(Tamper.Shot(record, _ => true, s => s with { HandledUs = 4_000_000 }), "envelope.shots[0].handledUs");
        AssertCaught(Tamper.Replay(record, r => r with { Terminal = r.Terminal with { Tick = 7199 } }), "replay.terminal.tick");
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
        { "formatVersion", "formatVersion: expected 2 or 3, got 1" },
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
    public void Changing_each_listed_field_produces_its_own_mismatch(string change, string mismatch)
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
        Assert.Contains("\n  \"envelope\": {\n    \"formatVersion\": 3,\n    \"roundId\": 42,\n    \"steamId\": \"76561198000000001\",", json, StringComparison.Ordinal);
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

    public static T[] At<T>(IReadOnlyList<T> items, int index, Func<T, T> change)
    {
        if (index < 0 || index >= items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "Nothing to tamper with there.");
        }

        return items.Select((item, i) => i == index ? change(item) : item).ToArray();
    }
}
