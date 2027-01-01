using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.RankedBot;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked.TestSupport;

public sealed record GateReport(
    string Profile,
    string Transport,
    int OtherTransportRounds,
    int Rounds,
    int ShotsFired,
    int ShotsAccepted,
    double AcceptedPercent,
    double MeanLostSecondsPerRound,
    double MaxLostSecondsPerRound,
    int ClockJumps,
    double MeanJumpSecondsPerRound,
    double MeanChargedSecondsPerRound,
    int ProvisionalMismatches,
    int DroppedShots,
    IReadOnlyDictionary<string, int> Rejections,
    int RttP50Ms,
    int RttP95Ms,
    GateShotAges ShotAges,
    int AuditFailures,
    int StoredRecords,
    IReadOnlyList<string> FailedRounds,
    bool EmulatorApplied,
    bool Passed)
{
    public int RequestedRounds { get; init; } = Rounds + FailedRounds.Count;
    public IReadOnlyList<string> EvidenceFailures { get; init; } = [];
}

/// <summary>
/// How old the server found shots, in ticks, over the shots it either passed or rejected as late. An all-late target is
/// one whose every such shot was late: its displayed clock ran behind by more than MaxAge, so it could not be hit.
/// </summary>
public sealed record GateShotAges(
    int P50Ticks,
    int P95Ticks,
    int MaxTicks,
    int LateShots,
    int AllLateTargets,
    int LateShotsOnAllLateTargets,
    IReadOnlyList<int> AllLateTargetMinAges);

/// <summary>
/// One profile's DTLS handshake run. A handshake that never finished counts against Completed and has no duration.
/// </summary>
public sealed record HandshakeReport(string Profile, int Attempts, int Completed, int P50Ms, int P95Ms, int MaxMs, IReadOnlyList<string> Failures)
{
    public bool Passed => Completed == Attempts && MaxMs <= ChannelLimits.HandshakeTimeoutMs;
}

public static class GateScoring
{
    private const double TicksPerSecond = 120.0;

    /// <summary>Expected players follow the returned bot reports in launch order. Saves may arrive in any order.</summary>
    public static GateReport Score(
        GateProfile profile, string expectedTransport, IReadOnlyList<BotRoundReport> rounds, IReadOnlyList<RankedRoundRecord> records,
        IReadOnlyList<string>? failedRounds = null, int? requestedRounds = null, IReadOnlyList<ulong>? expectedPlayers = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(expectedTransport);
        ArgumentNullException.ThrowIfNull(rounds);
        ArgumentNullException.ThrowIfNull(records);
        failedRounds ??= [];
        int requested = requestedRounds ?? rounds.Count + failedRounds.Count;
        var evidenceFailures = CheckEvidence(rounds, records, expectedPlayers);
        if (requested <= 0 || rounds.Count + failedRounds.Count != requested)
        {
            evidenceFailures.Add($"Requested {requested} rounds, received {rounds.Count} reports and {failedRounds.Count} failures.");
        }

        int fired = rounds.Sum(r => r.ShotsFired);
        int accepted = rounds.Sum(r => r.ShotsHit);   // shots unresolved at round end are not hits, so they count as not accepted
        double acceptedPercent = fired == 0 ? 0 : 100.0 * accepted / fired;

        // Round time lost (spec): time a late change left the target in the wrong place, plus the target clock's jumps.
        double[] lost = rounds.Select(r => (r.Display.LateChangeTicks + r.Display.ClockJumpTicks) / TicksPerSecond).ToArray();
        double meanLost = lost.Length == 0 ? 0 : lost.Average();
        double maxLost = lost.Length == 0 ? 0 : lost.Max();
        int jumps = rounds.Sum(r => r.Display.ClockJumps);
        double meanJump = rounds.Count == 0 ? 0 : rounds.Average(r => r.Display.ClockJumpTicks / TicksPerSecond);
        double meanCharged = rounds.Count == 0 ? 0 : rounds.Average(r => r.Display.ChargedTicks / TicksPerSecond);

        int mismatches = rounds.Sum(r => r.Display.ProvisionalMismatches);
        int dropped = rounds.Sum(r => r.Display.DroppedShots);

        var rejections = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, int> rejection in rounds.SelectMany(r => r.Rejections))
        {
            rejections[rejection.Key] = rejections.GetValueOrDefault(rejection.Key) + rejection.Value;
        }

        long[] rttsUs = records.SelectMany(r => r.Envelope.Pings).Select(p => p.RttUs).Order().ToArray();
        int p50 = PercentileMs(rttsUs, 0.50);
        int p95 = PercentileMs(rttsUs, 0.95);
        int auditFailures = records.Count(r => !RankedAudit.Verify(r).Passed);

        // Loopback has no latency of its own: a median far from the profile means netem was not shaping the traffic.
        bool emulatorApplied = rttsUs.Length > 0 && p50 >= 0.7 * profile.RttMs && p50 <= 1.5 * profile.RttMs;
        // A round that fell back to WSS (or ran on the channel when WSS was asked) says nothing about the transport under test.
        int otherTransport = records.Count(r => r.Envelope.Transport != expectedTransport);
        bool passed = emulatorApplied
            && otherTransport == 0
            && rounds.All(r => r.Transport == expectedTransport)   // the game must agree with the server about the path
            && auditFailures == 0
            && failedRounds.Count == 0
            && evidenceFailures.Count == 0
            && acceptedPercent >= profile.MinAcceptedPercent
            && meanLost <= profile.MaxLostSecondsPerRound;

        return new GateReport(
            profile.Name, expectedTransport, otherTransport, rounds.Count, fired, accepted, acceptedPercent, meanLost, maxLost, jumps, meanJump, meanCharged, mismatches, dropped,
            rejections, p50, p95, ShotAges(records), auditFailures, records.Count, failedRounds, emulatorApplied, passed)
        {
            RequestedRounds = requested,
            EvidenceFailures = evidenceFailures,
        };
    }

    private static List<string> CheckEvidence(
        IReadOnlyList<BotRoundReport> rounds, IReadOnlyList<RankedRoundRecord> records, IReadOnlyList<ulong>? expectedPlayers)
    {
        var failures = new List<string>();
        if (expectedPlayers is not null && expectedPlayers.Count != rounds.Count)
        {
            failures.Add($"Expected one player per report, got {expectedPlayers.Count} for {rounds.Count}.");
        }

        var remaining = new Dictionary<long, RankedRoundRecord>();
        foreach (var record in records)
        {
            if (!remaining.TryAdd(record.Envelope.RoundId, record))
            {
                failures.Add($"round {record.Envelope.RoundId}: duplicate stored record");
            }
        }

        for (int i = 0; i < rounds.Count; i++)
        {
            var bot = rounds[i];
            var result = bot.Result;
            long id = result.RoundId;
            if (!remaining.Remove(id, out var record))
            {
                failures.Add($"round {id}: missing stored record or duplicate report");
                continue;
            }

            var envelope = record.Envelope;
            var replay = record.Replay;
            if (expectedPlayers is not null && i < expectedPlayers.Count && envelope.SteamId != expectedPlayers[i])
            {
                failures.Add($"round {id}: wrong player");
            }

            // TerminalName checks that the envelope and replay agree on both state and abort reason.
            if (result.Terminal != RankedTerminals.Completed || result.AbortReason is not null
                || record.TerminalName() != RankedTerminals.Completed)
            {
                failures.Add($"round {id}: expected a completed round on the bot, envelope and replay");
            }

            if (result.Origin != PayloadLimits.RankedOrigin || result.ProtocolVersion != RankedProtocol.Version
                || result.RulesHash != replay.RulesetHash || result.RulesetVersion != replay.RulesetVersion
                || result.SimulationVersion != replay.SimulationVersion
                || replay.Result != new ReplayResult(result.Hits, result.Misses, result.Expired, result.Rejected, result.Score,
                    result.AccuracyBasisPoints, result.MedianAcquisitionTicks, result.MeanAcquisitionTicksX1000))
            {
                failures.Add($"round {id}: official result disagrees with the stored replay");
            }

            // A click can still be in flight at the end, but the bot cannot claim extra hits or omit recorded shots.
            if (bot.ShotsHit != result.Hits || bot.ShotsFired < envelope.Shots.Count)
            {
                failures.Add($"round {id}: inconsistent shot counts");
            }
        }

        foreach (long id in remaining.Keys)
        {
            failures.Add($"round {id}: stored record without a report");
        }

        return failures;
    }

    /// <summary>Scores handshake durations in milliseconds; a null duration is a failed handshake. Percentiles are nearest-rank over the completed ones.</summary>
    public static HandshakeReport ScoreHandshakes(string profile, IReadOnlyList<int?> durationsMs, IReadOnlyList<string> failures)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(durationsMs);
        ArgumentNullException.ThrowIfNull(failures);

        int[] sorted = durationsMs.Where(d => d.HasValue).Select(d => d!.Value).Order().ToArray();
        return new HandshakeReport(
            profile, durationsMs.Count, sorted.Length, Percentile(sorted, 0.50), Percentile(sorted, 0.95), sorted.Length == 0 ? 0 : sorted[^1], failures);
    }

    private static GateShotAges ShotAges(IReadOnlyList<RankedRoundRecord> records)
    {
        var aged = records
            .SelectMany(r => r.Envelope.Shots.Select(s => (Round: r.Envelope.RoundId, Shot: s)))
            .Where(x => x.Shot.Age is not null && (x.Shot.Passed || x.Shot.Reason == RankedRejectReasons.Late))
            .Select(x => (x.Round, x.Shot.TargetId, Age: x.Shot.Age!.Value, Late: !x.Shot.Passed))
            .ToArray();
        int[] sorted = aged.Select(x => x.Age).Order().ToArray();
        var allLate = aged.GroupBy(x => (x.Round, x.TargetId)).Where(g => g.All(x => x.Late)).ToArray();
        return new GateShotAges(
            Percentile(sorted, 0.50),
            Percentile(sorted, 0.95),
            sorted.Length == 0 ? 0 : sorted[^1],
            aged.Count(x => x.Late),
            allLate.Length,
            allLate.Sum(g => g.Count()),
            allLate.Select(g => g.Min(x => x.Age)).Order().ToArray());
    }

    private static int Percentile(int[] sorted, double fraction) =>
        sorted.Length == 0 ? 0 : sorted[Math.Max(1, (int)Math.Ceiling(fraction * sorted.Length)) - 1];

    /// <summary>Nearest-rank percentile of sorted microsecond samples, in whole milliseconds.</summary>
    private static int PercentileMs(long[] sortedUs, double fraction)
    {
        if (sortedUs.Length == 0)
        {
            return 0;
        }

        int rank = Math.Max(1, (int)Math.Ceiling(fraction * sortedUs.Length));
        return (int)Math.Round(sortedUs[rank - 1] / 1000.0, MidpointRounding.AwayFromZero);
    }
}
