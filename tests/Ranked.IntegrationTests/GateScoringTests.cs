using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.ClientCore;
using PrecisionArena.RankedBot;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked.TestSupport;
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
    public void A_round_set_inside_the_budget_passes()
    {
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [Round(1000, 1000, lateTicks: 6), Round(1000, 1000, lateTicks: 6)], [Stored(), Stored()]);

        Assert.True(report.EmulatorApplied);
        Assert.Equal(0, report.AuditFailures);
        Assert.Equal(100.0, report.AcceptedPercent);
        Assert.Equal(0.05, report.MeanLostSecondsPerRound, 6);
        Assert.Equal(2, report.Rounds);
        Assert.Equal(2000, report.ShotsAccepted);
        Assert.True(report.Passed);
    }

    [Fact]
    public void Lost_time_over_the_budget_fails()
    {
        // Profile A allows 0.1 s: 13 ticks is 0.108 s on average over the rounds; the max is reported separately.
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [Round(1000, 1000, lateTicks: 14), Round(1000, 1000, lateTicks: 12)], [Stored(), Stored()]);

        Assert.Equal(13 / 120.0, report.MeanLostSecondsPerRound, 9);
        Assert.Equal(14 / 120.0, report.MaxLostSecondsPerRound, 9);
        Assert.False(report.Passed);
    }

    [Fact]
    public void Lost_time_is_a_mean_over_the_rounds_so_one_long_round_can_pass()
    {
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [Round(1000, 1000, lateTicks: 20), Round(1000, 1000, lateTicks: 0)], [Stored(), Stored()]);

        Assert.Equal(10 / 120.0, report.MeanLostSecondsPerRound, 9);
        Assert.True(report.Passed);
    }

    [Fact]
    public void Acceptance_under_the_budget_fails()
    {
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [Round(1000, 998, lateTicks: 0)], [Stored()]);

        Assert.Equal(99.8, report.AcceptedPercent, 9);
        Assert.False(report.Passed);
    }

    [Fact]
    public void An_audit_failure_fails()
    {
        RankedRoundRecord record = Stored();
        RankedRoundRecord broken = record with { Envelope = record.Envelope with { RoundKey = "" } };

        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [Round(1000, 1000, lateTicks: 0), Round(1000, 1000, lateTicks: 0)], [record, broken]);

        Assert.Equal(1, report.AuditFailures);
        Assert.False(report.Passed);
    }

    [Fact]
    public void Pings_far_from_the_profile_mean_the_emulator_was_not_applied()
    {
        GateReport report = GateScoring.Score(B, RankedTransports.Wss, [Round(1000, 1000, lateTicks: 0)], [WithRtt(Stored(), 10_000)]);

        Assert.Equal(10, report.RttP50Ms);
        Assert.False(report.EmulatorApplied);
        Assert.False(report.Passed);
    }

    [Fact]
    public void A_round_without_a_stored_record_fails_the_gate()
    {
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [Round(1000, 1000, 0), Round(1000, 1000, 0)], [Stored()]);

        Assert.Equal(2, report.Rounds);
        Assert.Equal(1, report.StoredRecords);
        Assert.False(report.Passed);
    }

    [Fact]
    public void A_round_on_another_transport_than_asked_fails_the_gate()
    {
        RankedRoundRecord wss = Stored();
        RankedRoundRecord channel = wss with { Envelope = wss.Envelope with { Transport = RankedTransports.Channel } };

        GateReport report = GateScoring.Score(A, RankedTransports.Channel, [Round(1000, 1000, 0), Round(1000, 1000, 0)], [channel, wss]);

        Assert.Equal(1, report.OtherTransportRounds);
        Assert.Equal(RankedTransports.Channel, report.Transport);
        Assert.False(report.Passed);
    }

    [Fact]
    public void A_failed_round_fails_the_gate_and_is_counted()
    {
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [Round(1000, 1000, 0)], [Stored()], ["round 1: timed out"]);

        Assert.Equal(["round 1: timed out"], report.FailedRounds);
        Assert.False(report.Passed);
    }

    [Fact]
    public void Charges_are_reported_but_never_fail_the_gate()
    {
        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [Round(1000, 1000, lateTicks: 0, chargedTicks: 240)], [Stored()]);

        Assert.Equal(2.0, report.MeanChargedSecondsPerRound, 9);
        Assert.True(report.Passed);
    }

    [Fact]
    public void Provisional_mismatches_and_dropped_shots_are_summed_but_never_fail_the_gate()
    {
        BotRoundReport a = Round(1000, 1000, 0) with { Display = new RankedDisplayStats(0, 0, 0, 2, 5, 0, 0) };
        BotRoundReport b = Round(1000, 1000, 0) with { Display = new RankedDisplayStats(0, 0, 0, 1, 0, 0, 0) };

        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [a, b], [Stored(), Stored()]);

        Assert.Equal(3, report.ProvisionalMismatches);
        Assert.Equal(5, report.DroppedShots);
        Assert.True(report.Passed);
    }

    [Fact]
    public void Rejections_are_summed_across_rounds()
    {
        BotRoundReport a = Round(10, 9, 0) with { Rejections = new Dictionary<string, int> { ["tooOld"] = 1 } };
        BotRoundReport b = Round(10, 8, 0) with { Rejections = new Dictionary<string, int> { ["tooOld"] = 1, ["x"] = 1 } };

        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [a, b], [Stored(), Stored()]);

        Assert.Equal(2, report.Rejections["tooOld"]);
        Assert.Equal(1, report.Rejections["x"]);
    }

    [Fact]
    public void Rtt_percentiles_use_nearest_rank_over_every_ping()
    {
        RankedRoundRecord record = Stored();
        long[] rtts = Enumerable.Range(1, 20).Select(i => i * 10_000L).ToArray();   // 10 ms .. 200 ms
        RankedRoundRecord shaped = record with
        {
            Envelope = record.Envelope with { Pings = rtts.Select((r, i) => new PingSample(i * 1_000_000L, (i * 1_000_000L) + r)).ToList() },
        };

        GateReport report = GateScoring.Score(A, RankedTransports.Wss, [Round(10, 10, 0)], [shaped]);

        Assert.Equal(100, report.RttP50Ms);
        Assert.Equal(190, report.RttP95Ms);
    }

    [Fact]
    public void Clock_jumps_count_as_round_time_lost_alongside_late_changes()
    {
        BotRoundReport round = Round(1000, 1000, lateTicks: 6) with { Display = new RankedDisplayStats(1, 6, 0, 0, 0, 2, 6) };

        GateReport report = GateScoring.Score(B, RankedTransports.Wss, [round], [WithRtt(Stored(), 100_000)]);

        Assert.Equal(0.1, report.MeanLostSecondsPerRound, 9);
        Assert.Equal(2, report.ClockJumps);
        Assert.Equal(0.05, report.MeanJumpSecondsPerRound, 9);
    }

    [Fact]
    public void Shot_ages_show_targets_whose_every_shot_was_late()
    {
        RankedRoundRecord record = Stored();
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

        GateShotAges ages = GateScoring.Score(A, RankedTransports.Wss, [Round(10, 10, 0)], [shaped]).ShotAges;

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

    private static RankedRoundRecord Stored()
    {
        string dir = AppContext.BaseDirectory;
        string text = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "fixtures", "ranked_rounds", "completed_with_charges.json")));
        return RankedRecordSerializer.Deserialize(text);
    }

    private static RankedRoundRecord WithRtt(RankedRoundRecord record, long rttUs) => record with
    {
        Envelope = record.Envelope with
        {
            Pings = record.Envelope.Pings.Select(p => new PingSample(p.SentUs, p.SentUs + rttUs)).ToList(),
        },
    };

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

    private static BotRoundReport Round(int fired, int hit, int lateTicks, int chargedTicks = 0) => new(
        new SessionResultDto
        {
            RoundId = 1, Origin = "Ranked", Terminal = "completed", AbortReason = null, RulesHash = "h", RulesetVersion = 1,
            SimulationVersion = 1, ProtocolVersion = 1, Hits = hit, Misses = 0, Expired = 0, Rejected = 0, Score = 100 * hit,
            AccuracyBasisPoints = 10000, MedianAcquisitionTicks = null, MeanAcquisitionTicksX1000 = null,
        },
        fired,
        hit,
        new Dictionary<string, int>(),
        new RankedDisplayStats(0, lateTicks, chargedTicks, 0, 0, 0, 0),
        TimeSpan.FromSeconds(60),
        RankedTransports.Wss);
}
