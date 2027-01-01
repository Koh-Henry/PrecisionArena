using System;
using System.IO;
using System.Linq;
using PrecisionArena.ClientCore;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class BenchTests
{
    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(240)]
    public void Bench_rulesets_are_valid_sixty_second_rounds(int rate)
    {
        foreach (TargetMode mode in new[] { TargetMode.Static, TargetMode.Moving, TargetMode.MovingAny })
        {
            Ruleset rules = SimulationBench.RulesFor(rate, mode);
            Assert.Empty(RulesetValidator.Validate(rules));
            Assert.Equal(60 * rate, rules.DurationTicks);
        }

        Assert.Equal(Ruleset.StaticClickV1, SimulationBench.RulesFor(120, TargetMode.Static));
        Assert.Equal(Ruleset.MovingClickV1, SimulationBench.RulesFor(120, TargetMode.Moving));
    }

    [Fact]
    public void Moving_any_runs_at_240_units_per_second_and_chaos_only_at_120_hz()
    {
        Ruleset any = SimulationBench.RulesFor(120, TargetMode.MovingAny);
        Assert.Empty(RulesetValidator.Validate(any));
        Assert.Equal(240, any.MoveSpeed);
        Assert.Equal(new Ruleset(1, TargetMode.MovingAny, 120, 7200, 32, 120, 240), any);
        Assert.Equal(Ruleset.ChaosClickV1, SimulationBench.RulesFor(120, TargetMode.Chaos));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimulationBench.RulesFor(60, TargetMode.Chaos));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimulationBench.RulesFor(240, TargetMode.Chaos));
    }

    [Fact]
    public void A_tiny_run_measures_every_configuration_with_the_right_counts()
    {
        BenchReport report = SimulationBench.Run(rounds: 1, warmup: 0, buildId: "test");

        Assert.Equal(10, report.Simulation.Count);
        Assert.Equal(new[] { 60, 120, 240 }, report.Simulation.Where(c => c.Mode == "movingany").Select(c => c.TickRate).ToArray());
        Assert.Equal(new[] { 120 }, report.Simulation.Where(c => c.Mode == "chaos").Select(c => c.TickRate).ToArray());
        foreach (SimulationCase c in report.Simulation)
        {
            Assert.Equal((60 * c.TickRate) - 1, c.PerTick.Samples);
            Assert.Equal((60 * c.TickRate - 1) / (c.TickRate / 4), c.ShotsPerRound);
            Assert.True(c.PerTick.P50Ns <= c.PerTick.P99Ns && c.PerTick.P99Ns <= c.PerTick.MaxNs);
        }

        Assert.Equal(12, report.Adapter.Count);
        Assert.Equal(7_199, report.Adapter.Single(c => c.LagTicks == 1 && c.QueuedShots == 0).Pumps);
        Assert.Equal(7_199 / 30, report.Adapter.Single(c => c.LagTicks == 30 && c.QueuedShots == 4).Pumps);
        Assert.True(report.Lag31Aborts);
#if DEBUG
        Assert.Equal("Debug", report.BuildConfiguration);
#else
        Assert.Equal("Release", report.BuildConfiguration);
#endif
    }

    [Fact]
    public void Markdown_has_both_tables_and_the_budget_lines()
    {
        string md = SimulationBench.ToMarkdown(SimulationBench.Run(1, 0, "b"));
        MarkdownTables.AssertWellFormed(md);
#if DEBUG
        Assert.Contains("WARNING: built in Debug", md, StringComparison.Ordinal);
#else
        Assert.DoesNotContain("WARNING", md, StringComparison.Ordinal);
#endif
        Assert.Contains("| 240 Hz | moving |", md, StringComparison.Ordinal);
        Assert.Contains("| 30 | 4 |", md, StringComparison.Ordinal);
        Assert.Contains("BUDGET simulation 120 Hz P99 per tick", md, StringComparison.Ordinal);
        Assert.Contains("BUDGET 30-tick pump P99", md, StringComparison.Ordinal);
        Assert.Contains("BACKLOG 31-tick gap aborts with timingDiscontinuity: yes", md, StringComparison.Ordinal);
    }

    [Fact]
    public void Stats_use_the_ceil_rank_on_exact_samples()
    {
        BenchStats s = BenchStats.Of(Enumerable.Range(1, 100).Select(i => (long)i).Reverse().ToList());
        Assert.Equal(new BenchStats(100, 50, 95, 99, 100), s);
        Assert.Equal(new BenchStats(0, 0, 0, 0, 0), BenchStats.Of(new()));
    }

    [Fact]
    public void Cli_bench_writes_json_and_validates_its_options()
    {
        using var dir = new TempDir();
        string json = Path.Combine(dir.Path, "bench", "b.json");
        var output = new StringWriter();
        Assert.Equal(Cli.Pass, Cli.Run(new[] { "bench", "--rounds", "1", "--warmup", "0", "--out", json, "--build-id", "x" }, output, new StringWriter()));
        Assert.Contains("\"buildId\": \"x\"", File.ReadAllText(json), StringComparison.Ordinal);
        Assert.Contains("BUDGET", output.ToString(), StringComparison.Ordinal);

        var error = new StringWriter();
        Assert.Equal(Cli.UsageOrIo, Cli.Run(new[] { "bench", "--rounds", "0" }, new StringWriter(), error));
        Assert.Contains("--rounds must be an integer in 1..1000", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(Cli.UsageOrIo, Cli.Run(new[] { "bench", "--rounds", "-1" }, new StringWriter(), new StringWriter()));
        Assert.Equal(Cli.UsageOrIo, Cli.Run(new[] { "bench", "extra" }, new StringWriter(), new StringWriter()));
    }
}

public class BaselineReportTests
{
    private static HistogramSummary Hist(params long[] values)
    {
        var h = new LatencyHistogram();
        foreach (long v in values)
        {
            h.Add(v);
        }

        return h.Summarize();
    }

    private static long[] PumpTicks(int length = 34)
    {
        var ticks = new long[length];
        ticks[1] = 5;
        ticks[^1] = 2;
        return ticks;
    }

    private static DiagnosticsReport Report(long round, string ruleset, string diagnostics, bool? consistent, long[] frames, string vsync = "Enabled", int pumpLength = 34)
    {
        var memory = new MemorySnapshot(1, 0, 0, 1_000, 2_000, 300 * 1024 * 1024, 4_000);
        var kind = new InputKindSection(10, 0, Hist(1_000, 1_000));
        return new DiagnosticsReport(
            DiagnosticsSerializer.SchemaVersion,
            round,
            ruleset,
            new string('c', 64),
            "completed",
            null,
            "2026-11-22T00:00:00.0000000Z",
            new DiagnosticsEnvironment("release", "4.7.2", "10.0.14", "Windows", "cpu", "RTX", "NVIDIA", "opengl3", vsync, 0, 240, "Fullscreen", "2560x1600", 1.5, diagnostics, "default", 150, "ring", true, 900),
            new FrameSection(Hist(frames), Hist(500, 600), 0, 0),
            new PumpSection(Hist(20, 30), PumpTicks(pumpLength), 2),
            new ShotSection(3, 3, 0, 0, 0, 0, Hist(4_000, 5_000), Hist(100), Hist(9_000), Hist(0, 1)),
            new InputSection(consistent is null ? null : 3, 3, 0, consistent, 6, consistent is null ? null : kind, consistent is null ? null : kind, consistent is null ? null : kind),
            new MemorySection(memory, memory with { Gen0Collections = 3, AllocatedBytesThisThread = 5_000 }),
            null,
            null);
    }

    private static void Save(TempDir dir, string folder, DiagnosticsReport report) =>
        dir.File($"{folder}/{report.RoundId}.json", bytes: DiagnosticsSerializer.Serialize(report));

    [Fact]
    public void Groups_by_configuration_folder_and_mode()
    {
        using var dir = new TempDir();
        Save(dir, "B1", Report(1, "static_click_v1", "timing", null, new long[] { 4_100, 4_200, 4_150 }));
        Save(dir, "B1", Report(2, "moving_click_v1", "timing", null, new long[] { 4_100, 9_000 }));
        Save(dir, "B3", Report(3, "moving_click_v1", "samples", true, new long[] { 4_160 }));

        string md = BaselineReport.Build(dir.Path);
        MarkdownTables.AssertWellFormed(md);

        Assert.Contains("## B1", md, StringComparison.Ordinal);
        Assert.Contains("## B3", md, StringComparison.Ordinal);
        Assert.Contains("2 rounds; release, diagnostics timing, accumulation default, vsync Enabled", md, StringComparison.Ordinal);
        Assert.Contains("| static_click_v1 | 1 | 4200 | 4200 | 4200 | 4200 | yes |", md, StringComparison.Ordinal);
        Assert.Contains("| moving_click_v1 | 1 | 4200 | 9000 | 9000 | 9000 | no |", md, StringComparison.Ordinal);
        Assert.Contains("sensitivity 1.50, cursor ring, trail on", md, StringComparison.Ordinal);
        Assert.Contains("| Input consistency | not measured (timing level) |", md, StringComparison.Ordinal);
        Assert.Contains("| Input consistency | holds in all 1 rounds |", md, StringComparison.Ordinal);
        Assert.Contains("| Motion events / dropped | 10 / 0 |", md, StringComparison.Ordinal);
        Assert.Contains("| Gen0 / Gen2 collections per round (max) | 2 / 0 |", md, StringComparison.Ordinal);
        Assert.Contains("| Render CPU / GPU P99 µs | unavailable |", md, StringComparison.Ordinal);
        Assert.Contains("| Pumps by ticks advanced | 1:5 33+:2 |", md, StringComparison.Ordinal);
        Assert.DoesNotContain("| Pumps by ticks advanced | 1:10 33+:4 |", md, StringComparison.Ordinal);
        Assert.Contains("| Process P50 µs | P95 | P99 | Max |", md, StringComparison.Ordinal);
        Assert.Contains("| 0 | 0 | 510 | 600 | 600 | 600 |", md, StringComparison.Ordinal);
        Assert.DoesNotContain("WARNING", md, StringComparison.Ordinal);
    }

    [Fact]
    public void Reports_mixed_options_and_input_consistency_separately()
    {
        using var dir = new TempDir();
        Save(dir, "B2", Report(1, "moving_click_v1", "samples", false, new long[] { 3_000 }, vsync: "Disabled"));
        Save(dir, "B2", Report(2, "moving_click_v1", "samples", true, new long[] { 3_000 }));
        Save(dir, "B2", Report(3, "moving_click_v1", "samples", true, [3_000], vsync: "Disabled"));
        Directory.CreateDirectory(Path.Combine(dir.Path, "B9"));

        string md = BaselineReport.Build(dir.Path);
        MarkdownTables.AssertWellFormed(md);

        Assert.Contains("WARNING: mixed options in one configuration", md, StringComparison.Ordinal);
        Assert.Contains("| Input consistency | FAILED in 1 of 2 rounds |", md, StringComparison.Ordinal);
        Assert.Contains("| Input consistency | holds in all 1 rounds |", md, StringComparison.Ordinal);
        Assert.Contains("## B9\n\nNo reports.", md, StringComparison.Ordinal);
    }

    [Fact]
    public void A_slow_custom_ruleset_cannot_pass_by_sharing_frames_with_a_faster_ruleset()
    {
        using var dir = new TempDir();
        var fast = Report(1, "custom_practice", "timing", null, Enumerable.Repeat(4_000L, 100).ToArray());
        var slow = Report(2, "custom_practice", "timing", null, [8_000]) with { RulesHash = new string('d', 64) };
        Save(dir, "B1", fast);
        Save(dir, "B1", slow with { Pumps = slow.Pumps with { DurationUs = Hist(1_200) } });

        string md = BaselineReport.Build(dir.Path);
        MarkdownTables.AssertWellFormed(md);
        string[] groups = md.Split("\nRules hash ", StringSplitOptions.None);
        string fastGroup = Assert.Single(groups, g => g.Contains(fast.RulesHash, StringComparison.Ordinal));
        string slowGroup = Assert.Single(groups, g => g.Contains(slow.RulesHash, StringComparison.Ordinal));
        Assert.Contains("| custom_practice | 1 | 4000 | 4000 | 4000 | 4000 | yes |", fastGroup, StringComparison.Ordinal);
        Assert.Contains("| custom_practice | 1 | 8000 | 8000 | 8000 | 8000 | no |", slowGroup, StringComparison.Ordinal);
        Assert.Contains("| Pump P50 / P99 / max µs | 1200 / 1200 / 1200 |", slowGroup, StringComparison.Ordinal);
        Assert.DoesNotContain("| custom_practice | 2 |", md, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GTX", 240)]
    [InlineData("RTX", 144)]
    public void A_change_of_adapter_or_refresh_rate_keeps_the_slow_environment_visible(string adapter, int hz)
    {
        using var dir = new TempDir();
        Save(dir, "B1", Report(1, "moving_click_v1", "timing", null, Enumerable.Repeat(4_000L, 100).ToArray()));
        var slow = Report(2, "moving_click_v1", "timing", null, [8_000]);
        Save(dir, "B1", slow with { Environment = slow.Environment with { Adapter = adapter, RefreshHz = hz } });

        string md = BaselineReport.Build(dir.Path);
        Assert.Contains("WARNING: mixed options in one configuration", md, StringComparison.Ordinal);
        string[] groups = md.Split("\n### ", StringSplitOptions.None);
        string fastGroup = Assert.Single(groups, g => g.StartsWith("Adapter RTX (NVIDIA), driver opengl3, refresh 240 Hz", StringComparison.Ordinal));
        string slowGroup = Assert.Single(groups, g => g.StartsWith($"Adapter {adapter} (NVIDIA), driver opengl3, refresh {hz} Hz", StringComparison.Ordinal));
        Assert.Contains("| moving_click_v1 | 1 | 4000 | 4000 | 4000 | 4000 | yes |", fastGroup, StringComparison.Ordinal);
        Assert.Contains("| moving_click_v1 | 1 | 8000 | 8000 | 8000 | 8000 | no |", slowGroup, StringComparison.Ordinal);
    }

    [Fact]
    public void Comparable_rounds_share_percentiles_even_when_startup_time_varies()
    {
        using var dir = new TempDir();
        Save(dir, "B1", Report(1, "moving_click_v1", "timing", null, Enumerable.Repeat(4_000L, 100).ToArray()));
        var second = Report(2, "moving_click_v1", "timing", null, [8_000]);
        Save(dir, "B1", second with { Environment = second.Environment with { StartupMs = 950 } });

        string md = BaselineReport.Build(dir.Path);
        Assert.DoesNotContain("WARNING", md, StringComparison.Ordinal);
        Assert.Contains("startup 900/950 ms", md, StringComparison.Ordinal);
        Assert.Contains("| moving_click_v1 | 2 | 4100 | 4100 | 4100 | 8000 | yes |", md, StringComparison.Ordinal);
        Assert.Contains("| Pumps by ticks advanced | 1:10 33+:4 |", md, StringComparison.Ordinal);
    }

    [Fact]
    public void A_ticks_per_pump_array_of_the_wrong_length_is_rejected()
    {
        using var dir = new TempDir();
        Save(dir, "B1", Report(1, "static_click_v1", "timing", null, new long[] { 4_000 }, pumpLength: 33));
        Assert.Contains("ticksPerPump", Assert.Throws<InvalidDataException>(() => BaselineReport.Build(dir.Path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Bad_input_is_rejected()
    {
        using var empty = new TempDir();
        Assert.Throws<InvalidDataException>(() => BaselineReport.Build(empty.Path));
        Assert.Throws<DirectoryNotFoundException>(() => BaselineReport.Build(Path.Combine(empty.Path, "missing")));

        using var dir = new TempDir();
        dir.File("B1/bad.json", "{ \"schemaVersion\": 1 }");
        Assert.Contains("bad.json", Assert.Throws<InvalidDataException>(() => BaselineReport.Build(dir.Path)).Message, StringComparison.Ordinal);

        using var big = new TempDir();
        big.File("B1/big.json", new string(' ', DiagnosticsSerializer.MaxBytes + 1));
        Assert.Contains("larger than 8 MiB", Assert.Throws<InvalidDataException>(() => BaselineReport.Build(big.Path)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_writes_the_markdown()
    {
        using var dir = new TempDir();
        Save(dir, "B1", Report(1, "static_click_v1", "timing", null, new long[] { 4_000 }));
        string outFile = Path.Combine(dir.Path, "out", "baseline.md");
        var output = new StringWriter();

        Assert.Equal(Cli.Pass, Cli.Run(new[] { "baseline-report", dir.Path, "--out", outFile }, output, new StringWriter()));
        Assert.StartsWith("# Baseline report", File.ReadAllText(outFile), StringComparison.Ordinal);
        Assert.Contains("wrote ", output.ToString(), StringComparison.Ordinal);
    }
}

internal static class MarkdownTables
{
    /// <summary>Every table header line must be followed by a delimiter row with the same number of cells, or GitHub will not render it.</summary>
    public static void AssertWellFormed(string markdown)
    {
        string[] lines = markdown.Split('\n');
        int tables = 0;
        for (int i = 0; i + 1 < lines.Length; i++)
        {
            if (lines[i].StartsWith('|') && lines[i + 1].StartsWith("|---", StringComparison.Ordinal))
            {
                tables++;
                Assert.True(Cells(lines[i]) == Cells(lines[i + 1]), $"table header has {Cells(lines[i])} cells but the delimiter row has {Cells(lines[i + 1])}: {lines[i]}");
            }
        }

        Assert.True(tables > 0, "no markdown table found");
    }

    private static int Cells(string row) => row.Trim().Trim('|').Split('|').Length;
}
