using System;
using System.Linq;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class SettingsTests
{
    private static readonly System.Collections.Generic.IReadOnlySet<string> Known = new System.Collections.Generic.HashSet<string> { "ring" };

    [Fact]
    public void Defaults_are_valid_and_use_the_presets()
    {
        (PracticeSettings settings, var reset) = PracticeSettings.Defaults.Normalize(Known);

        Assert.Same(PracticeSettings.Defaults, settings);
        Assert.Empty(reset);
        Assert.Null(settings.CustomLabel(PracticeMode.Static));
        Assert.Equal("moving_click_v1", settings.ToStartRequest(PracticeMode.Moving).RulesetId);
    }

    [Fact]
    public void Out_of_range_fields_are_reset_and_named()
    {
        var raw = new PracticeSettings((PracticeMode)7, 70, 30, true, 101, true, 7, "../x", 37, true);

        (PracticeSettings settings, var reset) = raw.Normalize(Known);

        Assert.Equal(PracticeSettings.Defaults with { Fullscreen = true, SaveReplays = true, CursorTrail = true }, settings);
        Assert.Equal(new[] { "DefaultMode", "TargetRadius", "LifetimeTicks", "MasterVolumePercent", "SensitivityHundredths", "CursorLook", "CursorSize" }, reset);
    }

    [Fact]
    public void A_custom_radius_or_lifetime_starts_custom_practice()
    {
        PracticeSettings settings = PracticeSettings.Defaults with { LifetimeTicks = 180 };

        Assert.NotNull(settings.CustomLabel(PracticeMode.Static));
        Assert.Equal("custom_practice", settings.ToStartRequest(PracticeMode.Static).RulesetId);
        Assert.Equal(180, settings.ToStartRequest(PracticeMode.Static).CustomRules!.LifetimeTicks);
    }
}

public class HistoryTests
{
    [Fact]
    public void A_summary_copies_the_round_and_is_valid()
    {
        CompletedRound round = Driver.Play(500, PracticeMode.Moving, hits: 2, misses: 1, radius: 40, lifetimeTicks: 180);

        PracticeSummary s = PracticeSummary.From(round, new DateTimeOffset(2026, 11, 17, 18, 30, 0, TimeSpan.FromHours(-5)));

        Assert.Equal((500L, "2026-11-17T23:30:00.0000000Z", "completed", "custom_practice", "moving"), (s.RoundId, s.RecordedAtUtc, s.Terminal, s.RulesetId, s.Mode));
        Assert.Equal((40, 180, 2, 1, 200), (s.TargetRadius, s.LifetimeTicks, s.Hits, s.Misses, s.Score));
        Assert.Equal(round.Result.RulesHash, s.RulesHash);
        Assert.Null(HistoryJson.Validate(new[] { s }));
    }

    [Fact]
    public void Add_deduplicates_by_round_id()
    {
        var history = new PracticeHistory();

        Assert.True(history.Add(Summaries.Make(1)));
        Assert.False(history.Add(Summaries.Make(1, hits: 9)));
        Assert.Single(history.Entries);
    }

    [Fact]
    public void Best_is_higher_score_then_fewer_misses_then_earlier()
    {
        var history = new PracticeHistory(new[]
        {
            Summaries.Make(1, hits: 5, misses: 3),
            Summaries.Make(2, hits: 6, misses: 9),
            Summaries.Make(3, hits: 6, misses: 2),
            Summaries.Make(4, hits: 6, misses: 2),
            Summaries.Make(5, hits: 9, terminal: "aborted"),
        });

        Assert.Equal(3L, history.BestFor(new BestKey("static", Summaries.StaticHash, "mouse"))!.RoundId);
    }

    [Fact]
    public void Bests_are_separate_per_mode_and_rules_hash()
    {
        string customHash = RulesetHash.Compute(Ruleset.StaticClickV1 with { TargetRadius = 40 });
        var history = new PracticeHistory(new[]
        {
            Summaries.Make(1, hits: 3),
            Summaries.Make(2, hits: 9, mode: "moving"),
            Summaries.Make(3, hits: 7, hash: customHash),
            Summaries.Make(4, hits: 1, terminal: "aborted", mode: "moving", hash: customHash),
        });

        Assert.Equal(new long[] { 1, 2, 3 }, history.Bests().Select(b => b.RoundId));
        Assert.Null(history.BestFor(new BestKey("moving", customHash, "mouse")));
    }

    [Fact]
    public void Eviction_drops_the_oldest_non_best_entry()
    {
        var history = new PracticeHistory();
        history.Add(Summaries.Make(0, hits: 50));
        for (int i = 1; i < PracticeHistory.MaxEntries; i++)
        {
            history.Add(Summaries.Make(i, hits: 1));
        }

        history.Add(Summaries.Make(PracticeHistory.MaxEntries, hits: 1));

        Assert.Equal(PracticeHistory.MaxEntries, history.Entries.Count);
        Assert.Equal(new long[] { 0, 2 }, history.Entries.Take(2).Select(e => e.RoundId));
    }

    [Fact]
    public void Eviction_drops_the_oldest_when_every_entry_is_a_best()
    {
        var history = new PracticeHistory();
        for (int i = 0; i < 501; i++)
        {
            Ruleset custom = Ruleset.StaticClickV1 with { TargetRadius = 40 + i / 250, LifetimeTicks = 60 + i % 250 };
            Assert.True(history.Add(Summaries.Make(i, hash: RulesetHash.Compute(custom)) with
            {
                RulesetId = "custom_practice",
                TargetRadius = custom.TargetRadius,
                LifetimeTicks = custom.LifetimeTicks,
            }));
        }

        Assert.Equal(Enumerable.Range(1, 500).Select(i => (long)i), history.Entries.Select(e => e.RoundId));
        Assert.Equal(history.Entries, history.Bests());
    }

    [Fact]
    public void Record_lines_describe_saving_and_bests()
    {
        PracticeSummary summary = Summaries.Make(9, hits: 4);
        PracticeSummary previous = Summaries.Make(3, hits: 2);

        Assert.Equal("Not recorded", DisplayFormat.RecordLine(null));
        Assert.Equal("Saved  ·  New personal best", DisplayFormat.RecordLine(new RecordOutcome(true, null, true, null, summary)));
        Assert.Equal("Saved  ·  New personal best (previous 200)", DisplayFormat.RecordLine(new RecordOutcome(true, null, true, previous, summary)));
        Assert.Equal("Personal best 200  ·  Not saved: disk full", DisplayFormat.RecordLine(new RecordOutcome(false, "Not saved: disk full", false, previous, summary)));
    }

    [Fact]
    public void Configuration_labels_cover_the_new_modes()
    {
        PracticeSummary chaos = Summaries.Make(1, hits: 2, mode: "chaos") with { RulesetId = "custom_practice", TargetRadius = 40 };
        PracticeSummary any = Summaries.Make(2, hits: 2, mode: "moving_any");

        Assert.Equal("Chaos · r=40, until hit", DisplayFormat.Configuration(chaos));
        Assert.Equal("Moving: any direction", DisplayFormat.Configuration(any));
        Assert.Equal("Static", DisplayFormat.Configuration(Summaries.Make(3)));
    }

    [Fact]
    public void Summaries_from_a_chaos_round_record_the_mode_and_lifetime()
    {
        PracticeSummary summary = PracticeSummary.From(Driver.Play(7, PracticeMode.Chaos, hits: 1), DateTimeOffset.UnixEpoch);

        Assert.Equal(("chaos", 7200, "chaos_click_v1"), (summary.Mode, summary.LifetimeTicks, summary.RulesetId));
    }

    [Fact]
    public void History_table_shows_local_time_custom_configuration_and_abort_detail()
    {
        PracticeSummary custom = Summaries.Make(1, hits: 2, misses: 1, mode: "moving") with { RulesetId = "custom_practice", TargetRadius = 40, LifetimeTicks = 180 };
        PracticeSummary aborted = Summaries.Make(2, hits: 0, terminal: "aborted") with { AbortReason = "failure", AbortDetail = "displayChanged" };
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("UTC-05", TimeSpan.FromHours(-5), "UTC-05", "UTC-05");

        Assert.Equal(new HistoryRowText("2026-11-17 07:01", "Moving · r=40, 1.50 s", "Completed", "200", "66.66%", "2 / 1", false),
            DisplayFormat.HistoryRow(custom, zone));
        Assert.Equal(new HistoryRowText("2026-11-17 07:02", "Static", "Aborted: the window changed size", "0", "0.00%", "0 / 0", true),
            DisplayFormat.HistoryRow(aborted, zone));
    }
}
