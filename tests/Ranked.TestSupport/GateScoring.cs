using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Protocol;
using PrecisionArena.RankedBot;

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
    bool Passed);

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

    public static GateReport Score(GateProfile profile, string expectedTransport, IReadOnlyList<BotRoundReport> rounds, IReadOnlyList<RankedRoundRecord> records, IReadOnlyList<string>? failedRounds = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(expectedTransport);
        ArgumentNullException.ThrowIfNull(rounds);
        ArgumentNullException.ThrowIfNull(records);
        failedRounds ??= [];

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
            && records.Count == rounds.Count   // a round without a stored record would escape the audit and the RTT sampling
            && acceptedPercent >= profile.MinAcceptedPercent
            && meanLost <= profile.MaxLostSecondsPerRound;

        return new GateReport(
            profile.Name, expectedTransport, otherTransport, rounds.Count, fired, accepted, acceptedPercent, meanLost, maxLost, jumps, meanJump, meanCharged, mismatches, dropped,
            rejections, p50, p95, ShotAges(records), auditFailures, records.Count, failedRounds, emulatorApplied, passed);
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
