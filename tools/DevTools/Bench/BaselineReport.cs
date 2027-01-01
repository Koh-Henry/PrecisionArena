using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.ClientCore;

namespace PrecisionArena.DevTools;

/// <summary>
/// Aggregates diagnostics reports for <c>research/performance_baseline.md</c>. Each immediate subfolder of the input is one
/// configuration (B1, B2, …) holding that configuration's reports, warm-up round already removed. Only rounds with
/// matching environments, ruleset IDs and rules hashes share statistics. Reports are size-limited and strictly parsed.
/// </summary>
public static class BaselineReport
{
    public const double FrameBudgetUs = 6_940;

    public static string Build(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"baseline folder not found: {directory}");
        }

        var md = new StringBuilder("# Baseline report\n");
        string[] configurations = Directory.GetDirectories(directory).OrderBy(d => d, StringComparer.Ordinal).ToArray();
        if (configurations.Length == 0)
        {
            throw new InvalidDataException($"{directory} has no configuration subfolders");
        }

        foreach (string folder in configurations)
        {
            var reports = new List<DiagnosticsReport>();
            foreach (string file in Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                if (new FileInfo(file).Length > DiagnosticsSerializer.MaxBytes)
                {
                    throw new InvalidDataException($"{file} is larger than 8 MiB");
                }

                try
                {
                    reports.Add(DiagnosticsSerializer.Parse(File.ReadAllBytes(file)));
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException($"{file}: {ex.Message}", ex);
                }
            }

            Section(md, Path.GetFileName(folder), reports);
        }

        return md.ToString();
    }

    private static void Section(StringBuilder md, string name, List<DiagnosticsReport> reports)
    {
        md.Append(CultureInfo.InvariantCulture, $"\n## {name}\n\n");
        if (reports.Count == 0)
        {
            md.Append("No reports.\n");
            return;
        }

        // Startup time is measured per launch. All other environment fields describe the conditions of the round.
        var environments = reports.GroupBy(r => r.Environment with { StartupMs = null }).ToList();
        if (environments.Count > 1)
        {
            md.Append("WARNING: mixed options in one configuration. Each environment is reported separately.\n\n");
        }

        foreach (var environment in environments)
        {
            DiagnosticsEnvironment env = environment.Key;
            md.Append(CultureInfo.InvariantCulture, $"### Adapter {env.Adapter} ({env.AdapterVendor}), driver {env.RenderingDriver}, refresh {env.RefreshHz} Hz\n\n");
            md.Append(CultureInfo.InvariantCulture, $"{environment.Count()} rounds; {env.BuildKind}, diagnostics {env.Diagnostics}, accumulation {env.InputAccumulation}, vsync {env.Vsync}, max fps {env.MaxFps}, {env.WindowMode} {env.WindowSize}, scale {env.ScreenScale}, sensitivity {env.SensitivityHundredths / 100.0:0.00}, cursor {env.CursorLook}, trail {(env.CursorTrail ? "on" : "off")}\n");
            md.Append(CultureInfo.InvariantCulture, $"{env.Os}, CPU {env.Cpu}, Godot {env.GodotVersion}, .NET {env.Runtime}, startup {Join(environment.Select(r => r.Environment.StartupMs))} ms\n");

            foreach (var rules in environment.GroupBy(r => (r.RulesetId, r.RulesHash))
                .OrderBy(g => g.Key.RulesetId, StringComparer.Ordinal).ThenBy(g => g.Key.RulesHash, StringComparer.Ordinal))
            {
                Measurements(md, rules);
            }

            md.Append('\n');
        }
    }

    private static void Measurements(StringBuilder md, IGrouping<(string RulesetId, string RulesHash), DiagnosticsReport> reports)
    {
        md.Append(CultureInfo.InvariantCulture, $"\nRules hash `{reports.Key.RulesHash}`\n\n");
        Merged frames = Merged.Of(reports.Select(r => r.Frames.IntervalUs));
        Merged process = Merged.Of(reports.Select(r => r.Frames.ProcessUs));
        md.Append("| Mode | Rounds | Frame P50 µs | P95 | P99 | Max | Within 6.94 ms at P99 | Stalls >50 ms | >250 ms | Process P50 µs | P95 | P99 | Max |\n|---|---|---|---|---|---|---|---|---|---|---|---|---|\n");
        md.Append(CultureInfo.InvariantCulture, $"| {reports.Key.RulesetId} | {reports.Count()} | {frames.P(0.50)} | {frames.P(0.95)} | {frames.P(0.99)} | {frames.Max} | {(frames.P(0.99) is { } p99 && p99 <= FrameBudgetUs ? "yes" : "no")} | {reports.Sum(r => r.Frames.StallsOver50Ms)} | {reports.Sum(r => r.Frames.StallsOver250Ms)} | {process.P(0.50)} | {process.P(0.95)} | {process.P(0.99)} | {process.Max} |\n");

        Merged pump = Merged.Of(reports.Select(r => r.Pumps.DurationUs));
        Merged decision = Merged.Of(reports.Select(r => r.Shots.CallbackToDecisionUs));
        Merged postDraw = Merged.Of(reports.Select(r => r.Shots.CallbackToPostDrawUs));
        Merged lag = Merged.Of(reports.Select(r => r.Shots.PresentedLagTicks));
        md.Append("\n| Measure | Value |\n|---|---|\n");
        md.Append(CultureInfo.InvariantCulture, $"| Pump P50 / P99 / max µs | {pump.P(0.50)} / {pump.P(0.99)} / {pump.Max} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Pumps by ticks advanced | {TicksPerPump(reports)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Max ticks in one pump | {reports.Max(r => r.Pumps.MaxTicks)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Shots submitted / resolved / unresolved / overflow | {reports.Sum(r => r.Shots.Submitted)} / {reports.Sum(r => r.Shots.Resolved)} / {reports.Sum(r => r.Shots.Unresolved)} / {reports.Sum(r => r.Shots.PendingOverflow)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Callback → decision P50 / P99 µs | {decision.P(0.50)} / {decision.P(0.99)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Callback → render submission P50 / P99 µs | {postDraw.P(0.50)} / {postDraw.P(0.99)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Presented lag P50 / P99 / max ticks | {lag.P(0.50)} / {lag.P(0.99)} / {lag.Max} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Input consistency | {Consistency(reports)} |\n");
        if (reports.Any(r => r.Input.Motion is not null))
        {
            md.Append(CultureInfo.InvariantCulture, $"| Motion events / dropped | {reports.Sum(r => r.Input.Motion?.Total ?? 0)} / {reports.Sum(r => r.Input.Motion?.Dropped ?? 0)} |\n");
            md.Append(CultureInfo.InvariantCulture, $"| Motion interval P50 / P99 µs | {Merged.Of(reports.Where(r => r.Input.Motion is not null).Select(r => r.Input.Motion!.IntervalUs)).P(0.50)} / {Merged.Of(reports.Where(r => r.Input.Motion is not null).Select(r => r.Input.Motion!.IntervalUs)).P(0.99)} |\n");
        }

        md.Append(CultureInfo.InvariantCulture, $"| Gen0 / Gen2 collections per round (max) | {reports.Max(r => r.Memory.End.Gen0Collections - r.Memory.Start.Gen0Collections)} / {reports.Max(r => r.Memory.End.Gen2Collections - r.Memory.Start.Gen2Collections)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Allocated per round on the main thread, max bytes | {reports.Max(r => r.Memory.End.AllocatedBytesThisThread - r.Memory.Start.AllocatedBytesThisThread)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Working set at round end, max MiB | {reports.Max(r => r.Memory.End.WorkingSetBytes) / (1024 * 1024)} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Render CPU / GPU P99 µs | {(reports.All(r => r.Render is null) ? "unavailable" : $"{Merged.Of(reports.Where(r => r.Render is not null).Select(r => r.Render!.CpuUs)).P(0.99)} / {Merged.Of(reports.Where(r => r.Render is not null).Select(r => r.Render!.GpuUs)).P(0.99)}")} |\n");
        md.Append(CultureInfo.InvariantCulture, $"| Timing aborts | {reports.Count(r => r.AbortReason == "timingDiscontinuity")} |\n");
    }

    private static string Consistency(IEnumerable<DiagnosticsReport> reports)
    {
        List<bool> checks = reports.Where(r => r.Input.Consistent is not null).Select(r => r.Input.Consistent!.Value).ToList();
        return checks.Count == 0 ? "not measured (timing level)" : checks.All(c => c) ? $"holds in all {checks.Count} rounds" : $"FAILED in {checks.Count(c => !c)} of {checks.Count} rounds";
    }

    /// <summary>Element-wise sum of the per-round arrays (index = ticks in a pump, last index = overflow), non-zero buckets only.</summary>
    private static string TicksPerPump(IEnumerable<DiagnosticsReport> reports)
    {
        const int expected = PumpStats.MaxTrackedTicks + 2;
        var total = new long[expected];
        foreach (DiagnosticsReport r in reports)
        {
            if (r.Pumps.TicksPerPump.Count != expected || r.Pumps.TicksPerPump.Any(c => c < 0))
            {
                throw new InvalidDataException($"ticksPerPump must have {expected} non-negative entries");
            }

            for (int i = 0; i < expected; i++)
            {
                total[i] += r.Pumps.TicksPerPump[i];
            }
        }

        string[] parts = Enumerable.Range(0, expected).Where(i => total[i] > 0)
            .Select(i => string.Create(CultureInfo.InvariantCulture, $"{i}{(i == expected - 1 ? "+" : string.Empty)}:{total[i]}")).ToArray();
        return parts.Length == 0 ? "none" : string.Join(" ", parts);
    }

    private static string Join(IEnumerable<long?> values) => string.Join("/", values.Where(v => v is not null).Distinct().Select(v => v!.Value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Sparse histograms merged by bucket; percentiles by the same ceil-rank rule, capped at the overall exact max.</summary>
    private sealed class Merged
    {
        private readonly SortedDictionary<long, long> _buckets = new();

        public long Count { get; private set; }

        public long? Max { get; private set; }

        public static Merged Of(IEnumerable<HistogramSummary> summaries)
        {
            var merged = new Merged();
            foreach (HistogramSummary s in summaries)
            {
                foreach (long[] bucket in s.Buckets)
                {
                    if (bucket.Length != 2 || bucket[1] < 0)
                    {
                        throw new InvalidDataException("a histogram bucket is not [upperBound, count]");
                    }

                    merged._buckets[bucket[0]] = merged._buckets.GetValueOrDefault(bucket[0]) + bucket[1];
                    merged.Count += bucket[1];
                }

                if (s.Max is { } max)
                {
                    merged.Max = Math.Max(merged.Max ?? max, max);
                }
            }

            return merged;
        }

        public long? P(double p)
        {
            if (Count == 0)
            {
                return null;
            }

            long rank = Math.Max(1, (long)Math.Ceiling(p * Count));
            long seen = 0;
            foreach ((long upper, long count) in _buckets)
            {
                seen += count;
                if (seen >= rank)
                {
                    return Math.Min(upper, Max ?? upper);
                }
            }

            return Max;
        }
    }
}
