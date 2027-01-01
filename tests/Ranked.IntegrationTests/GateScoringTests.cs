using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PrecisionArena.ClientCore;
using PrecisionArena.RankedBot;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
using PrecisionArena.Server;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Ranked.IntegrationTests;

public class GateScoringTests
{
    private static readonly GateProfile A = GateProfile.All.Single(p => p.Name == "A");
    private static readonly GateProfile B = GateProfile.All.Single(p => p.Name == "B");

    [Fact]
    public void Profiles_match_the_spec_table() => Assert.Equal(
        new[] { ("A", 30, 0.0, 5, 99.9, 0.1), ("B", 100, 1.0, 10, 99.5, 0.5), ("C", 150, 2.0, 15, 99.0, 1.0) },
        GateProfile.All.Select(p => (p.Name, p.RttMs, p.LossPercent, p.JitterMs, p.MinAcceptedPercent, p.MaxLostSecondsPerRound)));

    [Theory]
    [InlineData("A", "delay 15ms 2.5ms distribution normal loss 0%")]
    [InlineData("B", "delay 50ms 5ms distribution normal loss 1%")]
    [InlineData("C", "delay 75ms 7.5ms distribution normal loss 2%")]
    public void Netem_arguments_split_rtt_and_jitter_across_both_directions(string name, string args) =>
        Assert.Equal(args, GateProfile.All.Single(p => p.Name == name).NetemArguments);

    [Fact]
    public void A_one_hit_abort_is_auditable_but_cannot_pass_the_gate()
    {
        var (complete, success) = OneHit(42);
        Assert.True(GateScoring.Score(A, RankedTransports.Wss, [success], [complete]).Passed);

        var (aborted, stopped) = OneHit(43, abort: true);
        Assert.Equal((RankedTerminals.Aborted, "restart"), (stopped.Result.Terminal, stopped.Result.AbortReason));
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [stopped], [aborted]);

        Assert.Equal(0, report.AuditFailures);
        Assert.True(report.EmulatorApplied);
        Assert.Equal((1, 1, 100.0), (report.ShotsFired, report.ShotsAccepted, report.AcceptedPercent));
        Assert.Contains("completed", Assert.Single(report.EvidenceFailures));
        Assert.False(report.Passed);
    }

    [Fact]
    public void Each_source_must_independently_show_completion_without_an_abort_reason()
    {
        var (record, bot) = OneHit(42);
        var result = bot.Result;
        var envelope = record.Envelope;
        var replay = record.Replay;
        Assert.True(GateScoring.Score(A, RankedTransports.Wss, [bot], [record]).Passed);

        void Reject(BotRoundReport report, RankedRoundRecord stored)
        {
            var gate = GateScoring.Score(A, RankedTransports.Wss, [report], [stored]);
            // Contradictions inside a replay can also fail the replay audit. The gate must flag completion itself.
            Assert.Contains("completed", Assert.Single(gate.EvidenceFailures));
            Assert.False(gate.Passed);
        }

        Reject(bot with { Result = result with { Terminal = RankedTerminals.Aborted } }, record);
        Reject(bot with { Result = result with { AbortReason = "restart" } }, record);
        Reject(bot, record with { Envelope = envelope with { End = envelope.End with { Terminal = RoundState.Aborted } } });
        Reject(bot, record with { Envelope = envelope with { End = envelope.End with { AbortReason = "restart" } } });
        Reject(bot, record with { Replay = replay with { Terminal = replay.Terminal with { State = RoundState.Aborted } } });
        Reject(bot, record with { Replay = replay with { Terminal = replay.Terminal with { AbortReason = AbortReason.Restart } } });
    }

    [Fact]
    public void Reports_must_match_distinct_stored_rounds_in_any_order()
    {
        var (first, a) = OneHit(42);
        var (second, b) = OneHit(43);
        GateReport Score(BotRoundReport[] bots, RankedRoundRecord[] records)
        {
            var report = GateScoring.Score(A, RankedTransports.Wss, bots, records);
            Assert.Equal(0, report.AuditFailures);
            return report;
        }

        Assert.True(Score([a, b], [second, first]).Passed);
        Assert.False(Score([a, b], [first, first]).Passed);
        Assert.False(Score([a], [first, first]).Passed);
        Assert.False(Score([a, a], [first, second]).Passed);
        Assert.False(Score([a, a], [first, first]).Passed);
        Assert.False(Score([a], [first, second]).Passed);
        Assert.False(Score([a], [second]).Passed);
    }

    [Fact]
    public void A_report_belongs_to_the_bot_that_played_it_even_when_scores_are_tied()
    {
        var (first, a) = OneHit(42);
        var (second, b) = OneHit(43);
        ulong[] players = [first.Envelope.SteamId, second.Envelope.SteamId];
        GateReport Score(BotRoundReport[] reports, ulong[] expected) =>
            GateScoring.Score(A, RankedTransports.Wss, reports, [second, first], requestedRounds: 2, expectedPlayers: expected);

        Assert.Equal(a.Result.Score, b.Result.Score);
        Assert.True(Score([a, b], players).Passed);
        GateReport swapped = Score([b, a], players);
        Assert.Equal(0, swapped.AuditFailures);
        Assert.Equal(2, swapped.EvidenceFailures.Count);
        Assert.False(swapped.Passed);
        Assert.False(Score([a, b], [players[0]]).Passed);
    }

    [Fact]
    public void Each_official_field_and_the_observed_shot_counts_must_agree_with_the_record()
    {
        var (record, bot) = OneHit(42);
        GateReport Score(BotRoundReport report) => GateScoring.Score(A, RankedTransports.Wss, [report], [record]);
        Assert.True(Score(bot).Passed);
        var result = bot.Result;
        SessionResultDto[] changed =
        [
            result with { Origin = PayloadLimits.LocalPracticeOrigin },
            result with { RulesHash = "other" },
            result with { RulesetVersion = result.RulesetVersion + 1 },
            result with { SimulationVersion = result.SimulationVersion + 1 },
            result with { ProtocolVersion = result.ProtocolVersion + 1 },
            result with { Hits = result.Hits + 1 },
            result with { Misses = result.Misses + 1 },
            result with { Rejected = result.Rejected + 1 },
            result with { Expired = result.Expired + 1 },
            result with { Score = result.Score + 100 },
            result with { AccuracyBasisPoints = result.AccuracyBasisPoints - 1 },
            result with { MedianAcquisitionTicks = null },
            result with { MeanAcquisitionTicksX1000 = null },
        ];
        Assert.All(changed, altered =>
        {
            var report = Score(bot with { Result = altered });
            Assert.Equal(0, report.AuditFailures);
            Assert.Contains(report.EvidenceFailures, reason => reason.Contains("official result", StringComparison.Ordinal));
            Assert.False(report.Passed);
        });
        Assert.False(Score(bot with { ShotsHit = 2 }).Passed);
        Assert.Contains("shot counts", Assert.Single(Score(bot with { ShotsFired = 0 }).EvidenceFailures));
    }

    private static GateReport ScoreLostTime(int firstTicks, int secondTicks)
    {
        var (first, a) = OneHit(42);
        var (second, b) = OneHit(43);
        a = a with { Display = a.Display with { LateChangeTicks = firstTicks } };
        b = b with { Display = b.Display with { LateChangeTicks = secondTicks } };
        var report = GateScoring.Score(A, RankedTransports.Wss, [a, b], [first, second]);
        Assert.Equal(0, report.AuditFailures);
        Assert.Empty(report.EvidenceFailures);
        return report;
    }

    [Fact]
    public void A_round_set_inside_the_budget_passes()
    {
        GateReport report = ScoreLostTime(6, 6);

        Assert.True(report.EmulatorApplied);
        Assert.Equal(0, report.AuditFailures);
        Assert.Equal(100.0, report.AcceptedPercent);
        Assert.Equal(0.05, report.MeanLostSecondsPerRound, 6);
        Assert.Equal(2, report.Rounds);
        Assert.Equal(2, report.ShotsAccepted);
        Assert.True(report.Passed);
    }

    [Fact]
    public void Lost_time_over_the_budget_fails()
    {
        // Profile A allows 0.1 s: 13 ticks is 0.108 s on average over the rounds; the max is reported separately.
        Assert.True(ScoreLostTime(12, 12).Passed);
        GateReport report = ScoreLostTime(14, 12);

        Assert.Equal(13 / 120.0, report.MeanLostSecondsPerRound, 9);
        Assert.Equal(14 / 120.0, report.MaxLostSecondsPerRound, 9);
        Assert.False(report.Passed);
    }

    [Fact]
    public void Lost_time_is_a_mean_over_the_rounds_so_one_long_round_can_pass()
    {
        GateReport report = ScoreLostTime(20, 0);

        Assert.Equal(10 / 120.0, report.MeanLostSecondsPerRound, 9);
        Assert.True(report.Passed);
    }

    [Fact]
    public void A_shot_still_in_flight_counts_against_the_acceptance_budget()
    {
        var (record, bot) = OneHit(42);
        var pending = bot with { ShotsFired = 2 };
        GateReport Score(double minimum) =>
            GateScoring.Score(A with { MinAcceptedPercent = minimum }, RankedTransports.Wss, [pending], [record]);
        Assert.True(Score(50).Passed);
        GateReport report = Score(50.1);

        Assert.Equal(0, report.AuditFailures);
        Assert.Empty(report.EvidenceFailures);
        Assert.Equal(50, report.AcceptedPercent);
        Assert.False(report.Passed);
    }

    [Fact]
    public void An_audit_failure_fails()
    {
        var (record, bot) = OneHit(42);
        Assert.True(GateScoring.Score(A, RankedTransports.Wss, [bot], [record]).Passed);
        RankedRoundRecord broken = record with { Envelope = record.Envelope with { RoundKey = "" } };

        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [bot], [broken]);

        Assert.Equal(1, report.AuditFailures);
        Assert.Empty(report.EvidenceFailures);
        Assert.False(report.Passed);
    }

    [Fact]
    public void Stored_round_audit_reports_the_id_of_a_bad_record()
    {
        var store = new InMemoryRoundStore();
        var (record, _) = OneHit(42);
        var (bad, _) = OneHit(99);
        store.Save(record, DateTimeOffset.UnixEpoch);
        store.Save(bad with { Envelope = bad.Envelope with { RoundKey = "" } }, DateTimeOffset.UnixEpoch);

        Assert.Equal("round 99: roundKey: missing", Assert.Single(StoredRounds.AuditFailures(store)));
    }

    [Fact]
    public async Task Waiting_for_one_record_rejects_an_empty_wrong_or_duplicate_store()
    {
        var store = new InMemoryRoundStore();
        var (record, _) = OneHit(42);
        Task<RankedRoundRecord> Wait(long id) => StoredRounds.WaitForSingleAsync(store, id, TimeSpan.Zero);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Wait(42));
        store.Save(record, DateTimeOffset.UnixEpoch);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Wait(43));
        Assert.Equal(record, await Wait(42));
        store.Save(record, DateTimeOffset.UnixEpoch);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Wait(42));
    }

    [Fact]
    public void Pings_far_from_the_profile_mean_the_emulator_was_not_applied()
    {
        var (record, round) = OneHit(42);
        Assert.True(GateScoring.Score(A, RankedTransports.Wss, [round], [record]).Passed);

        GateReport report = GateScoring.Score(A with { RttMs = 100 }, RankedTransports.Wss, [round], [record]);

        Assert.Equal(0, report.AuditFailures);
        Assert.Empty(report.EvidenceFailures);
        Assert.Equal(30, report.RttP50Ms);
        Assert.False(report.EmulatorApplied);
        Assert.False(report.Passed);
    }

    [Fact]
    public void A_round_without_a_stored_record_fails_the_gate()
    {
        var (first, a) = OneHit(42);
        var (second, b) = OneHit(43);
        Assert.True(GateScoring.Score(A, RankedTransports.Wss, [a, b], [first, second]).Passed);
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [a, b], [first]);

        Assert.Equal(0, report.AuditFailures);
        Assert.Contains("round 43", Assert.Single(report.EvidenceFailures));
        Assert.Equal(2, report.Rounds);
        Assert.Equal(1, report.StoredRecords);
        Assert.False(report.Passed);
    }

    [Fact]
    public void A_transport_mismatch_at_either_end_fails_the_gate()
    {
        var (first, firstBot) = OneHit(42, RankedTransports.Channel);
        var (second, secondBot) = OneHit(43, RankedTransports.Channel);
        GateReport Score(BotRoundReport bot, RankedRoundRecord record)
        {
            var report = GateScoring.Score(A, RankedTransports.Channel, [firstBot, bot], [first, record]);
            Assert.Equal(0, report.AuditFailures);
            Assert.Empty(report.EvidenceFailures);
            return report;
        }

        GateReport baseline = Score(secondBot, second);
        Assert.True(baseline.Passed);
        Assert.Equal(RankedTransports.Channel, baseline.Transport);

        var wss = second with { Envelope = second.Envelope with { Transport = RankedTransports.Wss } };
        GateReport server = Score(secondBot, wss);
        Assert.Equal(1, server.OtherTransportRounds);
        Assert.False(server.Passed);

        var bot = secondBot with { Transport = RankedTransports.Wss };
        GateReport client = Score(bot, second);
        Assert.Equal(0, client.OtherTransportRounds);
        Assert.False(client.Passed);

        GateReport fallback = GateScoring.Score(A, RankedTransports.Channel, [bot], [wss]);
        Assert.Equal(0, fallback.AuditFailures);
        Assert.Empty(fallback.EvidenceFailures);
        Assert.Equal(1, fallback.OtherTransportRounds);
        Assert.False(fallback.Passed);
    }

    [Fact]
    public void A_failed_round_fails_the_gate_and_is_counted()
    {
        var (record, bot) = OneHit(42);
        Assert.True(GateScoring.Score(A, RankedTransports.Wss, [bot], [record], requestedRounds: 1).Passed);
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [bot], [record], ["round 1: timed out"], requestedRounds: 2);

        Assert.Equal(0, report.AuditFailures);
        Assert.Empty(report.EvidenceFailures);
        Assert.Equal((2, 1), (report.RequestedRounds, report.Rounds));
        Assert.Equal(["round 1: timed out"], report.FailedRounds);
        Assert.False(report.Passed);

        GateReport unaccounted = GateScoring.Score(A, RankedTransports.Wss, [bot], [record], requestedRounds: 2);
        Assert.Equal(0, unaccounted.AuditFailures);
        Assert.Empty(unaccounted.FailedRounds);
        Assert.Single(unaccounted.EvidenceFailures);
        Assert.False(unaccounted.Passed);
    }

    [Fact]
    public void Charges_are_reported_but_never_fail_the_gate()
    {
        var (record, bot) = OneHit(42);
        bot = bot with { Display = bot.Display with { ChargedTicks = 240 } };
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [bot], [record]);

        Assert.Equal(2.0, report.MeanChargedSecondsPerRound, 9);
        Assert.True(report.Passed);
    }

    [Fact]
    public void Provisional_mismatches_and_dropped_shots_are_summed_but_never_fail_the_gate()
    {
        var (first, a) = OneHit(42);
        var (second, b) = OneHit(43);
        a = a with { Display = a.Display with { ProvisionalMismatches = 2, DroppedShots = 5 } };
        b = b with { Display = b.Display with { ProvisionalMismatches = 1 } };

        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [a, b], [first, second]);

        Assert.Equal(3, report.ProvisionalMismatches);
        Assert.Equal(5, report.DroppedShots);
        Assert.True(report.Passed);
    }

    [Fact]
    public void Rejections_are_summed_across_rounds()
    {
        var (first, a) = OneHit(42);
        var (second, b) = OneHit(43);
        a = a with { ShotsFired = 2, Rejections = new Dictionary<string, int> { ["tooOld"] = 1 } };
        b = b with { ShotsFired = 3, Rejections = new Dictionary<string, int> { ["tooOld"] = 1, ["x"] = 1 } };

        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [a, b], [first, second]);

        Assert.Equal(0, report.AuditFailures);
        Assert.Empty(report.EvidenceFailures);
        Assert.Equal(40, report.AcceptedPercent);
        Assert.Equal(2, report.Rejections["tooOld"]);
        Assert.Equal(1, report.Rejections["x"]);
    }

    [Fact]
    public void Rtt_percentiles_use_nearest_rank_over_every_ping()
    {
        var pings = Enumerable.Range(1, 20).Select(i =>
        {
            long sent = (i - 21) * 1_000_000L;
            return new PingSample(sent, sent + i * 10_000L);   // 10 ms .. 200 ms
        }).ToArray();
        var (record, bot) = OneHit(42, pings: pings);

        GateReport report = GateScoring.Score(B, RankedTransports.Wss, [bot], [record]);

        Assert.True(report.Passed);
        Assert.Equal(100, report.RttP50Ms);
        Assert.Equal(190, report.RttP95Ms);
    }

    [Fact]
    public void Clock_jumps_count_as_round_time_lost_alongside_late_changes()
    {
        var (record, round) = OneHit(42);
        round = round with { Display = new RankedDisplayStats(1, 6, 0, 0, 0, 2, 6) };

        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [round], [record]);

        Assert.True(report.Passed);
        Assert.Equal(0.1, report.MeanLostSecondsPerRound, 9);
        Assert.Equal(2, report.ClockJumps);
        Assert.Equal(0.05, report.MeanJumpSecondsPerRound, 9);
    }

    [Fact]
    public void Shot_ages_show_targets_whose_every_shot_was_late()
    {
        var (record, bot) = OneHit(1);
        RankedRoundRecord shaped = record with
        {
            Envelope = record.Envelope with
            {
                Shots =
                [
                    AgedShot(0, targetId: 0, age: 14, late: false),
                    AgedShot(1, targetId: 0, age: 15, late: false),
                    AgedShot(2, targetId: 1, age: 75, late: true),
                    AgedShot(3, targetId: 1, age: 70, late: true),
                    AgedShot(4, targetId: 2, age: 13, late: false),
                    AgedShot(5, targetId: 2, age: 65, late: true),
                    Rejected(6, targetId: 3, RankedRejectReasons.Stale),
                ],
            },
        };

        // These synthetic ages exercise only the diagnostics collected even on an invalid replay.
        var report = GateScoring.Score(A, RankedTransports.Wss, [bot with { ShotsFired = 7 }], [shaped]);
        Assert.Equal(1, report.AuditFailures);
        Assert.False(report.Passed);
        GateShotAges ages = report.ShotAges;

        Assert.Equal((15, 75, 75), (ages.P50Ticks, ages.P95Ticks, ages.MaxTicks));
        Assert.Equal(3, ages.LateShots);
        Assert.Equal(1, ages.AllLateTargets);
        Assert.Equal(2, ages.LateShotsOnAllLateTargets);
        Assert.Equal(new[] { 70 }, ages.AllLateTargetMinAges);
    }

    private static RankedShotRecord AgedShot(int sequence, int targetId, int age, bool late) =>
        new(sequence, 1, targetId, 100, 0, 0, 1_000_000, 100 + age, age, late ? null : 14, 8, !late,
            late ? RankedRejectReasons.Late : null, late ? null : 100, 0);

    private static RankedShotRecord Rejected(int sequence, int targetId, string reason) =>
        new(sequence, 1, targetId, 100, 0, 0, 1_000_000, 900, 800, null, 8, false, reason, null, 0);

    private static (RankedRoundRecord Record, BotRoundReport Bot) OneHit(
        long id, string transport = RankedTransports.Wss, bool abort = false, IReadOnlyList<PingSample>? pings = null)
    {
        var setup = new RankedRoundSetup(id, new byte[RankedTargetSource.KeyBytes], 76561198000000000UL + (ulong)id,
            RankedBoard.CurrentId, TimingRules.V1, new ClientClaims("ranked-bot", "none", RankedProtocol.Version),
            pings ?? [new PingSample(-250_000, -220_000)], transport);
        var round = new RankedRound(setup, startUs: 0);
        var target = Assert.IsType<TargetSpawnedEvent>(Assert.Single(round.Advance(RankedRound.CountdownUs)));
        long receipt = RankedRound.CountdownUs + 50_000;
        round.Shot(receipt, new RankedShotClaim(id, 0, 0, 0, (int)(target.State.XQ8 >> 8), (int)(target.State.YQ8 >> 8)));
        var end = abort ? round.Abort(RankedAbortReason.Restart, receipt + 1000) : round.Advance(receipt + 61_000_000);
        var ended = Assert.Single(end.OfType<RoundEndedEvent>());
        var saved = new InMemoryRoundStore().Save(round.Record, DateTimeOffset.UnixEpoch);
        var result = RoundMessages.Settled(id, ended, saved);
        Assert.Equal(1, result.Hits);
        var official = new SessionResultDto
        {
            RoundId = result.RoundId, Origin = PayloadLimits.RankedOrigin, RulesHash = RankedRound.RulesHash,
            Terminal = result.Terminal, AbortReason = result.AbortReason,
            RulesetVersion = SimulationVersions.RulesetVersion, SimulationVersion = SimulationVersions.SimulationVersion,
            ProtocolVersion = RankedProtocol.Version, Hits = result.Hits, Misses = result.Misses,
            Rejected = result.Rejected, Expired = result.Expired, Score = result.Score,
            AccuracyBasisPoints = result.AccuracyBasisPoints, MedianAcquisitionTicks = result.MedianAcquisitionTicks,
            MeanAcquisitionTicksX1000 = result.MeanAcquisitionTicksX1000,
        };
        return (round.Record, new BotRoundReport(official, 1, 1, new Dictionary<string, int>(),
            new RankedDisplayStats(0, 0, 0, 0, 0, 0, 0), TimeSpan.FromMicroseconds(round.Record.Envelope.End.AtUs), transport));
    }

    [Fact]
    public void Handshakes_pass_only_when_every_one_finished_within_five_seconds()
    {
        Assert.True(GateScoring.ScoreHandshakes("A", [100, 200, 4999], []).Passed);

        HandshakeReport missing = GateScoring.ScoreHandshakes("A", [100, null], ["attempt 1: timed out"]);
        Assert.False(missing.Passed);
        Assert.Equal(1, missing.Completed);
        Assert.Equal(2, missing.Attempts);

        Assert.False(GateScoring.ScoreHandshakes("A", [100, 5001], []).Passed);
    }

    [Fact]
    public void Handshake_percentiles_use_nearest_rank()
    {
        HandshakeReport report = GateScoring.ScoreHandshakes("B", Enumerable.Range(1, 20).Select(i => (int?)i).ToArray(), []);

        Assert.Equal(10, report.P50Ms);
        Assert.Equal(19, report.P95Ms);
        Assert.Equal(20, report.MaxMs);
    }
}
