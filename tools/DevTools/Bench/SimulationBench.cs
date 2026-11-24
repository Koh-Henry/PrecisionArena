using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.ClientCore;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.DevTools;

/// <summary>Exact order statistics of one measured series, in nanoseconds.</summary>
public sealed record BenchStats(long Samples, long P50Ns, long P95Ns, long P99Ns, long MaxNs)
{
    public static BenchStats Of(List<long> ns)
    {
        ArgumentNullException.ThrowIfNull(ns);
        if (ns.Count == 0)
        {
            return new BenchStats(0, 0, 0, 0, 0);
        }

        ns.Sort();
        long At(double p) => ns[(int)Math.Max(0, Math.Ceiling(p * ns.Count) - 1)];
        return new BenchStats(ns.Count, At(0.50), At(0.95), At(0.99), ns[^1]);
    }
}

public sealed record SimulationCase(int TickRate, string Mode, int Rounds, int TicksPerRound, int ShotsPerRound, BenchStats PerTick);

public sealed record AdapterCase(int LagTicks, int QueuedShots, int Pumps, BenchStats PerPump);

public sealed record BenchReport(
    int SchemaVersion,
    string BuildId,
    string CreatedUtc,
    string Runtime,
    string Os,
    string BuildConfiguration,
    long StopwatchFrequency,
    double StopwatchResolutionNs,
    int Rounds,
    int Warmup,
    IReadOnlyList<SimulationCase> Simulation,
    IReadOnlyList<AdapterCase> Adapter,
    bool Lag31Aborts);

/// <summary>
/// Simulation per-tick cost at 60/120/240 Hz and adapter pump cost under lag. The 60 and 240 Hz rulesets exist only here,
/// to inform P2's server-cost estimate; they never ship.
/// </summary>
public static class SimulationBench
{
    public const int SchemaVersion = 1;
    public static readonly int[] TickRates = { 60, 120, 240 };
    public static readonly int[] Lags = { 1, 2, 4, 8, 16, 30 };
    public static readonly int[] QueuedShots = { 0, 4 };
    private const int EmptyLeft = 2_560;
    private const int EmptyRight = 488_960;

    /// <summary><c>(1, mode, r, 60r, 32, r, speed)</c> with speed 240 for Moving and MovingAny and 0 for Static: 60 s, one-second lifetime, valid because 240 × 256 is divisible by r. Chaos is the shipped <c>ChaosClickV1</c> preset, 120 Hz only.</summary>
    public static Ruleset RulesFor(int tickRate, TargetMode mode) => mode switch
    {
        TargetMode.Chaos => tickRate == 120 ? Ruleset.ChaosClickV1 : throw new ArgumentOutOfRangeException(nameof(tickRate), tickRate, "Chaos is defined only at 120 Hz."),
        TargetMode.Moving or TargetMode.MovingAny => new(1, mode, tickRate, 60 * tickRate, 32, tickRate, 240),
        _ => new(1, mode, tickRate, 60 * tickRate, 32, tickRate, 0),
    };

    public static BenchReport Run(int rounds, int warmup, string buildId)
    {
        var simulation = new List<SimulationCase>();
        foreach (int rate in TickRates)
        {
            foreach (TargetMode mode in new[] { TargetMode.Static, TargetMode.Moving, TargetMode.MovingAny, TargetMode.Chaos })
            {
                if (mode == TargetMode.Chaos && rate != 120)
                {
                    continue;
                }

                Ruleset rules = RulesFor(rate, mode);
                if (RulesetValidator.Validate(rules) is { Count: > 0 } errors)
                {
                    throw new InvalidOperationException($"bench ruleset {rate} Hz {mode} is invalid: {string.Join("; ", errors)}");
                }

                var samples = new List<long>();
                int shots = 0;
                for (int i = 0; i < warmup + rounds; i++)
                {
                    shots = PlayRound(rules, i < warmup ? null : samples);
                }

                simulation.Add(new SimulationCase(rate, mode.ToString().ToLowerInvariant(), rounds, rules.DurationTicks, shots, BenchStats.Of(samples)));
            }
        }

        var adapter = new List<AdapterCase>();
        foreach (int lag in Lags)
        {
            foreach (int queued in QueuedShots)
            {
                var samples = new List<long>();
                for (int i = 0; i < warmup + rounds; i++)
                {
                    PumpRound(lag, queued, i < warmup ? null : samples);
                }

                adapter.Add(new AdapterCase(lag, queued, samples.Count, BenchStats.Of(samples)));
            }
        }

        return new BenchReport(
            SchemaVersion,
            buildId,
            DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Environment.Version.ToString(),
            System.Runtime.InteropServices.RuntimeInformation.OSDescription,
#if DEBUG
            "Debug",
#else
            "Release",
#endif
            Stopwatch.Frequency,
            1e9 / Stopwatch.Frequency,
            rounds,
            warmup,
            simulation,
            adapter,
            Lag31Aborts());
    }

    /// <summary>One shot every r/4 ticks, alternating the active target's centre and an empty point; times AdvanceTo(t) plus any Submit at t.</summary>
    private static int PlayRound(Ruleset rules, List<long>? samples)
    {
        var sim = new RoundSimulation(rules, new PracticeTargetSource(1, rules));
        int every = rules.TickRate / 4;
        int sequence = 0;
        for (int t = 1; t < rules.DurationTicks; t++)
        {
            long start = Stopwatch.GetTimestamp();
            sim.AdvanceTo(t);
            if (t % every == 0)
            {
                LogicalPoint? active = sim.ActiveCenter;
                bool aim = sequence % 2 == 0 && active.HasValue;
                int x = aim ? active!.Value.X : (active is { X: > 245_760 } ? EmptyLeft : EmptyRight);
                int y = active?.Y ?? 140_000;
                sim.Submit(new AcceptedShot(sequence++, t, x, y));
            }

            long elapsed = Stopwatch.GetTimestamp() - start;
            samples?.Add(elapsed * 1_000_000_000 / Stopwatch.Frequency);
        }

        sim.AdvanceTo(rules.DurationTicks);
        return sequence;
    }

    /// <summary>A static 120 Hz round on a bench clock, pumped every <paramref name="lag"/> ticks with <paramref name="queued"/> shots per pump.</summary>
    private static void PumpRound(int lag, int queued, List<long>? samples)
    {
        var clock = new BenchClock();
        var session = new LocalPracticeSession(clock, new BenchEntropy());
        SessionSnapshot? last = null;
        session.StateChanged += s => last = s;
        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        long epoch = clock.NowMicroseconds + SessionLimits.Default.CountdownMicroseconds;
        clock.NowMicroseconds = epoch;
        session.Pump();
        var factory = new ShotRequestFactory();
        factory.Reset(session.RoundId);
        for (int tick = lag; session.Phase == SessionPhase.Running && tick < 7_200; tick += lag)
        {
            long now = epoch + TimestampOffset(tick);
            for (int q = 0; q < queued; q++)
            {
                // Ascending within the pump's window, like real clicks; at a lag of 1 they share a tick (tickAlreadyUsed).
                int back = (queued - 1 - q) * lag / queued;
                session.SubmitShot(factory.Next(epoch + TimestampOffset(tick - back), 960 * 256, 540 * 256, last?.SnapshotId ?? 0));
            }

            clock.NowMicroseconds = now;
            long start = Stopwatch.GetTimestamp();
            session.Pump();
            samples?.Add((Stopwatch.GetTimestamp() - start) * 1_000_000_000 / Stopwatch.Frequency);
        }
    }

    /// <summary>The backlog limit: a 31-tick gap at 120 Hz (over 250 ms) must abort with timingDiscontinuity.</summary>
    private static bool Lag31Aborts()
    {
        var clock = new BenchClock();
        var session = new LocalPracticeSession(clock, new BenchEntropy());
        session.Start(PracticeRequests.For(PracticeMode.Static));
        session.Pump();
        long epoch = clock.NowMicroseconds + SessionLimits.Default.CountdownMicroseconds;
        clock.NowMicroseconds = epoch;
        session.Pump();
        clock.NowMicroseconds = epoch + TimestampOffset(31);
        session.Pump();
        return session.LastRound?.Result.AbortReason == "timingDiscontinuity";
    }

    /// <summary>Smallest offset that maps to <paramref name="tick"/> at 120 Hz: ceil(tick × 1e6 / 120).</summary>
    private static long TimestampOffset(int tick) => ((tick * 1_000_000L) + 119) / 120;

    public static string ToMarkdown(BenchReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var md = new StringBuilder();
        md.Append(CultureInfo.InvariantCulture, $"Bench {report.BuildId} ({report.BuildConfiguration}, .NET {report.Runtime}, {report.Os}), {report.Rounds} rounds after {report.Warmup} warm-up, Stopwatch resolution {report.StopwatchResolutionNs:0.#} ns\n\n");
        if (report.BuildConfiguration != "Release")
        {
            md.Append("WARNING: built in Debug; these numbers are not a baseline. Run with -c Release.\n\n");
        }

        md.Append("| Tick rate | Mode | Ticks | Shots/round | P50 ns | P95 ns | P99 ns | Max ns |\n|---|---|---|---|---|---|---|---|\n");
        foreach (SimulationCase c in report.Simulation)
        {
            md.Append(CultureInfo.InvariantCulture, $"| {c.TickRate} Hz | {c.Mode} | {c.PerTick.Samples} | {c.ShotsPerRound} | {c.PerTick.P50Ns} | {c.PerTick.P95Ns} | {c.PerTick.P99Ns} | {c.PerTick.MaxNs} |\n");
        }

        md.Append("\n| Pump lag (ticks) | Queued shots | Pumps | P50 ns | P95 ns | P99 ns | Max ns |\n|---|---|---|---|---|---|---|\n");
        foreach (AdapterCase c in report.Adapter)
        {
            md.Append(CultureInfo.InvariantCulture, $"| {c.LagTicks} | {c.QueuedShots} | {c.Pumps} | {c.PerPump.P50Ns} | {c.PerPump.P95Ns} | {c.PerPump.P99Ns} | {c.PerPump.MaxNs} |\n");
        }

        long simP99 = report.Simulation.Where(c => c.TickRate == 120).Select(c => c.PerTick.P99Ns).DefaultIfEmpty(0).Max();
        long pumpP99 = report.Adapter.Where(c => c.LagTicks == 30).Select(c => c.PerPump.P99Ns).DefaultIfEmpty(0).Max();
        md.Append(CultureInfo.InvariantCulture, $"\nBUDGET simulation 120 Hz P99 per tick {simP99} ns vs 500000 ns: {(simP99 < 500_000 ? "within" : "OVER")}\n");
        md.Append(CultureInfo.InvariantCulture, $"BUDGET 30-tick pump P99 {pumpP99} ns vs 6940000 ns frame: {(pumpP99 < 6_940_000 ? "within" : "OVER")}\n");
        md.Append(CultureInfo.InvariantCulture, $"BACKLOG 31-tick gap aborts with timingDiscontinuity: {(report.Lag31Aborts ? "yes" : "NO")}\n");
        return md.ToString();
    }

    private sealed class BenchClock : ISessionClock
    {
        public long NowMicroseconds { get; set; } = 1_000_000;
    }

    private sealed class BenchEntropy : ISessionEntropy
    {
        private long _id = 1;

        public long NextRoundId() => _id++;

        public ulong NextSeed() => 1;
    }
}
