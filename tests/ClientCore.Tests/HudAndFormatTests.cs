using System;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class HudAndFormatTests
{
    private static readonly PublicRulesetDto Rules = RulesetCatalog.ToDto(Ruleset.StaticClickV1);

    [Fact]
    public void Remaining_fraction_is_full_at_countdown_and_shrinks_to_zero()
    {
        Assert.Equal(1.0, HudStats.From(Snapshot(SessionStates.Countdown, -121), Rules).RemainingFraction);
        Assert.Equal(1.0, HudStats.From(Snapshot(SessionStates.Running, 0), Rules).RemainingFraction);
        Assert.Equal(0.5, HudStats.From(Snapshot(SessionStates.Running, 3600), Rules).RemainingFraction);
        Assert.Equal(0.0, HudStats.From(Snapshot(SessionStates.Running, 7200), Rules).RemainingFraction);
        Assert.Equal(1.0, HudStats.From(Snapshot(SessionStates.Running, -50), Rules).RemainingFraction);
    }

    [Fact]
    public void Score_is_grouped_with_invariant_separators()
    {
        Assert.Equal("2,400", DisplayFormat.Score(2400));
        Assert.Equal("720,000", DisplayFormat.Score(720000));
        Assert.Equal("0", DisplayFormat.Score(0));
    }

    [Fact]
    public void Configuration_of_a_request_matches_the_summary_text()
    {
        Assert.Equal("Chaos · r=40, until hit", DisplayFormat.Configuration(PracticeRequests.For(PracticeMode.Chaos, 40)));
        Assert.Equal("Static", DisplayFormat.Configuration(PracticeRequests.For(PracticeMode.Static)));
        Assert.Equal("Moving: any direction · r=64, 3.00 s", DisplayFormat.Configuration(PracticeRequests.For(PracticeMode.MovingAny, 64, 360)));
    }

    [Fact]
    public void Configuration_rejects_a_null_request()
    {
        Assert.Throws<ArgumentNullException>(() => DisplayFormat.Configuration((SessionStartRequest)null!));
    }

    [Fact]
    public void History_row_of_a_completed_round_gives_each_column()
    {
        PracticeSummary completed = Summaries.Make(1, hits: 24, misses: 3);

        HistoryRowText row = DisplayFormat.HistoryRow(completed, TimeZoneInfo.Utc);

        Assert.Equal(new HistoryRowText("2026-11-17 12:01", "Static", "Completed", "2,400", "88.88%", "24 / 3", false), row);
    }

    [Fact]
    public void History_row_of_an_aborted_round_names_the_reason_and_is_flagged()
    {
        PracticeSummary aborted = Summaries.Make(2, hits: 6, misses: 1, terminal: "aborted", mode: "moving_any") with { AbortReason = "focusLoss" };

        HistoryRowText row = DisplayFormat.HistoryRow(aborted, TimeZoneInfo.Utc);

        Assert.Equal(("Aborted: focus lost", true, "Moving: any direction", "600"), (row.Result, row.Aborted, row.Mode, row.Score));
    }

    [Fact]
    public void History_row_shows_the_time_in_the_given_zone()
    {
        TimeZoneInfo plusTwo = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");

        Assert.Equal("2026-11-17 14:01", DisplayFormat.HistoryRow(Summaries.Make(1), plusTwo).When);
    }

    private static SessionSnapshot Snapshot(string state, int tick) => new()
    {
        RoundId = 1,
        State = state,
        Tick = tick,
        SnapshotId = 1,
        RulesHash = string.Empty,
        Targets = Array.Empty<VisibleTargetDto>(),
        Hits = 0,
        Misses = 0,
        Expired = 0,
    };
}
