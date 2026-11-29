using System;
using System.Collections.Generic;
using System.Linq;

namespace PrecisionArena.Ranked.TestSupport;

public sealed record GateReport(
    string Profile,
    int Rounds,
    int ShotsFired,
    int ShotsAccepted,
    double AcceptedPercent,
    double MeanLostSecondsPerRound,
    double MaxLostSecondsPerRound,
    double MeanChargedSecondsPerRound,
    int ProvisionalMismatches,
    int DroppedShots,
    IReadOnlyDictionary<string, int> Rejections,
    int RttP50Ms,
    int RttP95Ms,
    int AuditFailures,
    int StoredRecords,
    IReadOnlyList<string> FailedRounds,
    bool EmulatorApplied,
    bool Passed);

public static class GateScoring
{
    private const double TicksPerSecond = 120.0;

    public static GateReport Score(GateProfile profile, IReadOnlyList<BotRoundReport> rounds, IReadOnlyList<RankedRoundRecord> records, IReadOnlyList<string>? failedRounds = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(rounds);
        ArgumentNullException.ThrowIfNull(records);
        failedRounds ??= [];

        int fired = rounds.Sum(r => r.ShotsFired);
        int accepted = rounds.Sum(r => r.ShotsHit);   // shots unresolved at round end are not hits, so they count as not accepted
        double acceptedPercent = fired == 0 ? 0 : 100.0 * accepted / fired;

        double[] lost = rounds.Select(r => r.Display.LateChangeTicks / TicksPerSecond).ToArray();
        double meanLost = lost.Length == 0 ? 0 : lost.Average();
        double maxLost = lost.Length == 0 ? 0 : lost.Max();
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
        bool passed = emulatorApplied
            && auditFailures == 0
            && failedRounds.Count == 0
            && records.Count == rounds.Count   // a round without a stored record would escape the audit and the RTT sampling
            && acceptedPercent >= profile.MinAcceptedPercent
            && meanLost <= profile.MaxLostSecondsPerRound;

        return new GateReport(
            profile.Name, rounds.Count, fired, accepted, acceptedPercent, meanLost, maxLost, meanCharged, mismatches, dropped,
            rejections, p50, p95, auditFailures, records.Count, failedRounds, emulatorApplied, passed);
    }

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
