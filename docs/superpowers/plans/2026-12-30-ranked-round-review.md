# Ranked round review implementation plan

> **For agentic workers:** execute with superpowers:subagent-driven-development (recommended) or superpowers:executing-plans, task by task, in a worktree. Steps use `- [ ]` checkboxes for tracking.

**Spec:** [docs/superpowers/specs/2026-12-30-ranked-round-review-spec.md](../specs/2026-12-30-ranked-round-review-spec.md)

**Goal:** Add a read-only `admin review` command that measures saved ranked rounds and flags unusual ones, with limits the operator can change.

**Architecture:** A pure `RoundReview` in the ranked library measures one audited record against `ReviewLimits`. A thin `AdminReview` in the server reads the limits, picks rounds, audits each with the existing `StoredAudit`, and prints. Limits come from a new `Ranked:Review` configuration section.

**Tech stack:** .NET 10 (SDK 10.0.403), SQLite through Microsoft.Data.Sqlite, xUnit. No new packages.

## Context

- `admin stats` and `admin verify` already exist in `server/PrecisionArena.Server/Storage/AdminInspection.cs`. `AdminCommand.Run` parses arguments before the database is opened.
- Every saved round has a compressed `RankedRoundRecord`: a replay (targets, judged shots) and an envelope (timing evidence). `StoredAudit.Check` proves the two match the stored row.
- When a shot arrives late, the next target starts `StartTick` ticks into its life. Time the player saw is `shot.Tick - target.SpawnTick - envelopeTarget.StartTick`, not acquisition time.
- Out of scope: blocking, invalidating, schema or protocol changes, the client, and anything on `feature/r1-spikes`. That branch edits `RoundHarness.cs`, `RankedScenarios.cs`, `RankedAuditTests.cs` and `StoredRoundTests.cs`, so this plan doesn't.

## File map

| File | Responsibility |
|---|---|
| Create `server/PrecisionArena.Ranked/Review/ReviewLimits.cs` | The five limits, their defaults and allowed ranges |
| Create `server/PrecisionArena.Ranked/Review/RoundReview.cs` | Measures one record and names its flags |
| Create `server/PrecisionArena.Server/Storage/AdminReview.cs` | Reads limits, selects and audits rounds, prints |
| Modify `server/PrecisionArena.Server/Storage/StoredAudit.cs` | Overload that also returns the unpacked record |
| Modify `server/PrecisionArena.Server/Storage/AdminCommand.cs` | Two cases, usage text, optional settings parameter |
| Modify `server/PrecisionArena.Server/Program.cs:22-23` | Passes `Ranked:Review` |
| Modify `server/PrecisionArena.Server/appsettings.json` | Shipped defaults |
| Create `tests/Ranked.Tests/ReviewRounds.cs` | Builds rounds with chosen timing and aim |
| Create `tests/Ranked.Tests/RoundReviewTests.cs` | Measurement and flag tests |
| Create `tests/Server.Tests/AdminReviewTests.cs` | Command, settings and real-program tests |
| Modify `tests/Server.Tests/AdminInspectionTests.cs` | Shares its helpers, new malformed commands |
| Modify `tests/Server.Tests/RankedServerOptionsTests.cs` | Checks the shipped limits |
| Modify `tests/Server.Tests/PrecisionArena.Server.Tests.csproj` | Links the two round builders |
| Modify `docs/ranked-admin.md`, `GLOSSARY.md` | Operator guide and terms |

## Execution order

Sequential: Task 2 uses Task 1's types, and Task 3 documents the result. One branch, one pull request. Run `/check` once after Task 3, then `/land`.

Before any build or test, take a ticket and release it afterwards:

```bash
export PATH="$HOME/.dotnet:$PATH"
ws-admit request build --pid $PPID --json
```

## Branch 1: `feature/ranked-round-review`

### Task 1: Measure a round

**Files:** Create `ReviewLimits.cs`, `RoundReview.cs`, `tests/Ranked.Tests/ReviewRounds.cs`, `tests/Ranked.Tests/RoundReviewTests.cs`

- [x] **Step 1: Write the round builder** in `tests/Ranked.Tests/ReviewRounds.cs`

```csharp
using System;
using System.Linq;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked.Tests;

/// <summary>Completed rounds with chosen hit times and aim, for the review rules.</summary>
internal static class ReviewRounds
{
    /// <summary>
    /// Hits targets 0 to hits - 1 at tick(k) of each target's life, offset(k) units right of its centre, then lets the
    /// round run out. The harness pings take 30 ms, so a shot aged over 8 ticks starts the next target late.
    /// </summary>
    public static RankedRoundRecord Play(int hits, Func<int, int> tick, Func<int, int> offset, int age = 6)
    {
        var h = RoundHarness.Running();
        int roundTick = 0;
        for (int k = 0; k < hits; k++)
        {
            roundTick = h.ShotAt(k, tick(k), age, offset(k)).OfType<TargetSpawnedEvent>().Single().RoundTick;
        }

        h.AdvanceToClock(hits, Ruleset.ChaosClickV1.DurationTicks - roundTick + TimingRules.V1.MaxAgeTicks);
        return h.Round.Record;
    }

    /// <summary>40 to 89 ticks, spread by about 22%.</summary>
    public static int VariedTick(int k) => 40 + (k * 17 % 50);

    /// <summary>0 to 24 of the 32 units in a radius, with a median near 12.</summary>
    public static int VariedOffset(int k) => k * 7 % 25;

    public static RankedRoundRecord Varied() => Play(60, VariedTick, VariedOffset);
}
```

- [x] **Step 2: Write the failing tests** in `tests/Ranked.Tests/RoundReviewTests.cs`

```csharp
using System;
using System.Linq;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public sealed class RoundReviewTests
{
    private static readonly ReviewLimits Defaults = new();

    [Fact]
    public void A_varied_round_has_no_flags()
    {
        var record = ReviewRounds.Varied();
        Assert.Empty(RankedAudit.Verify(record).Mismatches);

        var report = RoundReview.Measure(record, Defaults);

        Assert.Equal(60, report.Hits);
        Assert.Equal(0, report.FastHits);
        Assert.InRange(report.TimingSpreadPercent!.Value, 15, 30);
        Assert.InRange(report.CenterOffsetPercent!.Value, 30, 45);
        Assert.Empty(report.Flags);
    }

    [Fact]
    public void Each_flag_is_raised_by_its_own_rule()
    {
        Assert.Equal(["fastHits"], Flags(ReviewRounds.Play(3, _ => 8, ReviewRounds.VariedOffset)));
        Assert.Equal(["evenTiming"], Flags(ReviewRounds.Play(20, _ => 60, ReviewRounds.VariedOffset)));
        Assert.Equal(["centeredHits"], Flags(ReviewRounds.Play(20, ReviewRounds.VariedTick, _ => 0)));
    }

    [Theory]
    [InlineData(2, 11, false)]
    [InlineData(3, 11, true)]
    [InlineData(3, 12, false)]
    public void Fast_hits_need_three_under_100_ms(int hits, int tick, bool flagged) =>
        Assert.Equal(flagged, Flags(ReviewRounds.Play(hits, _ => tick, ReviewRounds.VariedOffset)).Contains("fastHits"));

    [Fact]
    public void Timing_and_aim_need_ten_hits()
    {
        Assert.Empty(Flags(ReviewRounds.Play(9, _ => 60, _ => 0)));
        Assert.Equal(["evenTiming", "centeredHits"], Flags(ReviewRounds.Play(10, _ => 60, _ => 0)));
    }

    [Theory]
    [InlineData(3, 9.375, true)]
    [InlineData(4, 12.5, false)]
    public void Center_offset_is_a_share_of_the_radius(int units, double percent, bool flagged)
    {
        var report = RoundReview.Measure(ReviewRounds.Play(10, ReviewRounds.VariedTick, _ => units), Defaults);

        Assert.Equal(percent, report.CenterOffsetPercent!.Value, precision: 6);
        Assert.Equal(flagged, report.Flags.Contains("centeredHits"));
    }

    [Fact]
    public void Ticks_before_a_late_target_was_shown_do_not_count()
    {
        // Age 12 is 4 ticks over the window, so every target after the first starts at tick 4.
        var record = ReviewRounds.Play(4, _ => 14, ReviewRounds.VariedOffset, age: 12);
        Assert.Equal([0, 4, 4, 4, 4], record.Envelope.Targets.Select(t => t.StartTick));
        Assert.Equal(14, record.Replay.Result.MedianAcquisitionTicks);

        Assert.Equal(3, RoundReview.Measure(record, Defaults).FastHits);
    }

    [Fact]
    public void A_round_without_hits_has_no_measurements()
    {
        var report = RoundReview.Measure(RankedScenarios.AbortedInCountdown(), Defaults);

        Assert.Equal(0, report.Hits);
        Assert.Null(report.TimingSpreadPercent);
        Assert.Null(report.CenterOffsetPercent);
        Assert.Empty(report.Flags);
    }

    [Fact]
    public void One_hit_and_hits_at_zero_ticks_have_no_spread()
    {
        Assert.Equal(0, RoundReview.Measure(ReviewRounds.Play(1, _ => 60, _ => 12), Defaults).TimingSpreadPercent);

        var instant = RoundReview.Measure(ReviewRounds.Play(10, _ => 0, ReviewRounds.VariedOffset), Defaults);
        Assert.Equal(0, instant.TimingSpreadPercent);
        Assert.Equal(["fastHits", "evenTiming"], instant.Flags);
    }

    [Fact]
    public void Each_limit_changes_the_outcome()
    {
        var fast = ReviewRounds.Play(3, _ => 8, ReviewRounds.VariedOffset);
        Assert.Empty(Flags(fast, Defaults with { FastHitMs = 50 }));
        Assert.Empty(Flags(fast, Defaults with { MinFastHits = 4 }));

        var even = ReviewRounds.Play(20, _ => 60, _ => 0);
        Assert.Empty(Flags(even, Defaults with { MinHits = 21 }));
        Assert.Equal(["centeredHits"], Flags(even, Defaults with { MaxTimingSpreadPercent = 0 }));
        Assert.Equal(["evenTiming"], Flags(even, Defaults with { MaxCenterOffsetPercent = 0 }));

        var varied = ReviewRounds.Varied();
        Assert.Equal(["evenTiming"], Flags(varied, Defaults with { MaxTimingSpreadPercent = 50 }));
        Assert.Equal(["centeredHits"], Flags(varied, Defaults with { MaxCenterOffsetPercent = 50 }));
    }

    [Fact]
    public void Limits_out_of_range_are_invalid()
    {
        Assert.True(Defaults.IsValid());
        ReviewLimits[] invalid =
        [
            Defaults with { FastHitMs = 0 }, Defaults with { FastHitMs = 60_001 },
            Defaults with { MinFastHits = 0 }, Defaults with { MinHits = 0 },
            Defaults with { MaxTimingSpreadPercent = -1 }, Defaults with { MaxTimingSpreadPercent = double.NaN },
            Defaults with { MaxCenterOffsetPercent = 101 },
        ];
        Assert.All(invalid, limits => Assert.False(limits.IsValid()));
    }

    private static string[] Flags(RankedRoundRecord record, ReviewLimits? limits = null) =>
        RoundReview.Measure(record, limits ?? Defaults).Flags.ToArray();
}
```

- [x] **Step 3: Run them, confirm they fail** with `dotnet test tests/Ranked.Tests --filter RoundReviewTests` → build error CS0246 for `ReviewLimits`

- [x] **Step 4: Write `server/PrecisionArena.Ranked/Review/ReviewLimits.cs`**

```csharp
namespace PrecisionArena.Ranked;

/// <summary>When a round is unusual enough to flag. The defaults are uncalibrated guesses.</summary>
public sealed record ReviewLimits
{
    public int FastHitMs { get; init; } = 100;

    public int MinFastHits { get; init; } = 3;

    /// <summary>The hits a round needs before its timing or aim can be flagged.</summary>
    public int MinHits { get; init; } = 10;

    public double MaxTimingSpreadPercent { get; init; } = 10;

    public double MaxCenterOffsetPercent { get; init; } = 10;

    /// <summary>A method, so the configuration binder doesn't accept it as a setting.</summary>
    public bool IsValid() =>
        FastHitMs is >= 1 and <= 60_000
        && MinFastHits >= 1
        && MinHits >= 1
        && MaxTimingSpreadPercent is >= 0.0 and <= 100.0
        && MaxCenterOffsetPercent is >= 0.0 and <= 100.0;
}
```

- [x] **Step 5: Write `server/PrecisionArena.Ranked/Review/RoundReview.cs`**

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

/// <summary>What review measured in one round. The percentages are null when the round has no hits.</summary>
public sealed record ReviewReport(
    int Hits,
    int FastHits,
    double? TimingSpreadPercent,
    double? CenterOffsetPercent,
    IReadOnlyList<string> Flags);

/// <summary>Measures a round that passed its audit. A flag is a reason to look at a round, never proof of cheating.</summary>
public static class RoundReview
{
    public static ReviewReport Measure(RankedRoundRecord record, ReviewLimits limits)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(limits);
        ReplayRecord replay = record.Replay;
        var visible = new List<int>();
        var offsets = new List<double>();
        foreach (ReplayShot shot in replay.Shots)
        {
            if (shot.Status != ShotStatus.Hit || shot.TargetId is not { } id)
            {
                continue;
            }

            ReplayTarget target = replay.Targets[id];
            int life = shot.Tick - target.SpawnTick;
            // A late shot starts the next target partway through its life. The player never saw those ticks.
            visible.Add(life - record.Envelope.Targets[id].StartTick);
            offsets.Add(OffsetPercent(target, replay.Ruleset, life, shot));
        }

        int fast = visible.Count(ticks => ticks * 1000L < (long)limits.FastHitMs * replay.Ruleset.TickRate);
        var flags = new List<string>();
        if (fast >= limits.MinFastHits)
        {
            flags.Add("fastHits");
        }

        if (visible.Count == 0)
        {
            return new ReviewReport(0, 0, null, null, flags);
        }

        double spread = SpreadPercent(visible);
        offsets.Sort();
        double offset = offsets[(offsets.Count - 1) / 2];
        if (visible.Count >= limits.MinHits)
        {
            if (spread < limits.MaxTimingSpreadPercent)
            {
                flags.Add("evenTiming");
            }

            if (offset < limits.MaxCenterOffsetPercent)
            {
                flags.Add("centeredHits");
            }
        }

        return new ReviewReport(visible.Count, fast, spread, offset, flags);
    }

    private static double SpreadPercent(List<int> ticks)
    {
        double mean = ticks.Average();
        return mean == 0 ? 0 : 100 * Math.Sqrt(ticks.Average(t => (t - mean) * (t - mean))) / mean;
    }

    /// <summary>The shot's distance from the target's centre at that tick, as a share of the radius.</summary>
    private static double OffsetPercent(ReplayTarget target, Ruleset rules, int life, ReplayShot shot)
    {
        var motion = new ChaosMotion(
            new TargetSpawn(target.Id, target.SpawnTick, target.Cx, target.Cy, target.Dir, target.MotionSeed ?? 0), rules);
        for (int i = 0; i < life; i++)
        {
            motion.Step();
        }

        double dx = shot.X - motion.Center.X;
        double dy = shot.Y - motion.Center.Y;
        return 100 * Math.Sqrt((dx * dx) + (dy * dy)) / (rules.TargetRadius * ArenaConstants.SubunitsPerUnit);
    }
}
```

- [x] **Step 6: Run them, confirm they pass** with the Step 3 command → all pass
- [ ] **Step 7: Commit** `feat(ranked): measure saved rounds for unusual timing and aim`

**Slice check:** `dotnet test tests/Ranked.Tests` → 0 failed

### Task 2: Add the command and its settings

**Files:** Create `AdminReview.cs`, `tests/Server.Tests/AdminReviewTests.cs` · Modify `StoredAudit.cs`, `AdminCommand.cs`, `Program.cs`, `appsettings.json`, `AdminInspectionTests.cs`, `RankedServerOptionsTests.cs`, `PrecisionArena.Server.Tests.csproj`

- [x] **Step 1: Link the round builders.** In `PrecisionArena.Server.Tests.csproj`, after the fixtures `ItemGroup`:

```xml
  <ItemGroup>
    <Compile Include="../Ranked.Tests/RoundHarness.cs;../Ranked.Tests/ReviewRounds.cs" LinkBase="Ranked" />
  </ItemGroup>
```

- [x] **Step 2: Share the test helpers.** In `AdminInspectionTests.cs`, change `private static` to `internal static` on `Save`, `Run` and `Execute`. Replace the `Server` method's signature line with these, keeping its body in `ServerWith`:

```csharp
    internal static Task<(int Exit, string Output, string Error)> Server(string path, params string[] args) =>
        ServerWith(path, [], args);

    internal static async Task<(int Exit, string Output, string Error)> ServerWith(
        string path, (string Name, string Value)[] settings, string[] args)
```

In that body, after `start.Environment["Ranked__DatabasePath"] = path;` add:

```csharp
        foreach (var (name, value) in settings)
        {
            start.Environment[name] = value;
        }
```

In `Malformed_commands_show_usage_before_opening_the_database`, add to the `malformed` array:

```csharp
            ["review"], ["review", "ALL"], ["review", "-1"], ["review", "0\0"], ["review", "all", "extra"],
```

- [x] **Step 3: Write the failing tests** in `tests/Server.Tests/AdminReviewTests.cs`

```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using PrecisionArena.Ranked;
using PrecisionArena.Ranked.Tests;
using Xunit;
using static PrecisionArena.Server.Tests.AdminInspectionTests;

namespace PrecisionArena.Server.Tests;

public sealed class AdminReviewTests
{
    private const string DefaultLimits =
        "limits FastHitMs=100 MinFastHits=3 MinHits=10 MaxTimingSpreadPercent=10 MaxCenterOffsetPercent=10";

    // Eleven hits at the same target age on the exact centre, so its timing and aim are both flagged.
    private static readonly RankedRoundRecord Unusual = RankedFileFixture.Read("completed_with_charges");
    private static readonly RankedRoundRecord Aborted = RankedFileFixture.Read("aborted_in_countdown");
    private static readonly RankedRoundRecord Varied = ReviewRounds.Varied();

    [Fact]
    public void Review_all_prints_only_flagged_rounds_that_can_rank()
    {
        using var file = new RankedFileFixture();
        Save(file, Unusual, 11);
        Save(file, Varied, 12);
        Save(file, Unusual, 13);
        Save(file, Unusual, 14, 2);
        Save(file, Aborted, 15);
        Assert.Equal(0, Run(file.DatabasePath, "invalidate", "13", "checked").Exit);
        Assert.Equal(0, Run(file.DatabasePath, "block", "2").Exit);

        var (exit, stdout, stderr) = Run(file.DatabasePath, "review", "all");

        Assert.Equal(0, exit);
        Assert.Empty(stderr);
        string[] lines = stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("round=11 steam=1 hits=11 fastHits=0 timingSpread=", lines[0]);
        Assert.EndsWith(" centerOffset=0.0% flags=evenTiming,centeredHits", lines[0]);
        Assert.Equal("reviewed=2 flagged=1 failed=0", lines[1]);
        Assert.Equal(DefaultLimits, lines[2]);
        Assert.DoesNotContain(Unusual.Envelope.RoundKey, stdout);
    }

    [Fact]
    public void Review_of_one_round_prints_it_in_any_state()
    {
        using var file = new RankedFileFixture();
        Save(file, Varied, 1);
        Save(file, Aborted, 2);
        Save(file, Unusual, 3);
        Assert.Equal(0, Run(file.DatabasePath, "invalidate", "3", "checked").Exit);

        var varied = Run(file.DatabasePath, "review", "1");
        Assert.Equal(0, varied.Exit);
        Assert.Contains("round=1 steam=1 hits=60 ", varied.Output);
        Assert.Contains(" flags=none", varied.Output);
        Assert.Contains("reviewed=1 flagged=0 failed=0", varied.Output);

        Assert.Contains(
            "round=2 steam=1 hits=0 fastHits=0 timingSpread=- centerOffset=- flags=none",
            Run(file.DatabasePath, "review", "2").Output);
        Assert.Contains("flags=evenTiming,centeredHits", Run(file.DatabasePath, "review", "3").Output);
    }

    [Fact]
    public void An_empty_database_has_nothing_to_review()
    {
        using var file = new RankedFileFixture();
        var (exit, stdout, stderr) = Run(file.DatabasePath, "review", "--all");
        Assert.Equal(0, exit);
        Assert.StartsWith("reviewed=0 flagged=0 failed=0", stdout);
        Assert.Empty(stderr);
    }

    [Fact]
    public void Altered_and_missing_rounds_are_reported_without_a_measurement()
    {
        using var file = new RankedFileFixture();
        Save(file, Unusual, 1);
        Save(file, Unusual, 2);
        Execute(file, "UPDATE rounds SET score = score + 100 WHERE round_id = 1");

        var all = Run(file.DatabasePath, "review", "all");
        Assert.Equal(1, all.Exit);
        Assert.Contains("round=1 mismatches=score", all.Error);
        Assert.DoesNotContain("round=1 ", all.Output);
        Assert.Contains("round=2 ", all.Output);
        Assert.Contains("reviewed=1 flagged=1 failed=1", all.Output);

        var missing = Run(file.DatabasePath, "review", "99");
        Assert.Equal(1, missing.Exit);
        Assert.Contains("round=99 mismatches=missing", missing.Error);
        Assert.Contains("reviewed=0 flagged=0 failed=1", missing.Output);
    }

    [Theory]
    [InlineData("MinHit", "20")]
    [InlineData("MinHits", "many")]
    [InlineData("MinHits", "0")]
    [InlineData("MaxTimingSpreadPercent", "NaN")]
    public void Invalid_settings_stop_review_but_not_other_commands(string name, string value)
    {
        using var file = new RankedFileFixture();
        var settings = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [name] = value })
            .Build();
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(1, AdminCommand.Run(["review", "all"], file.DatabasePath + ".missing", output, error, settings));
        Assert.Empty(output.ToString());
        Assert.Equal("Review settings are invalid. Check Ranked:Review." + Environment.NewLine, error.ToString());
        Assert.Equal(0, AdminCommand.Run(["stats"], file.DatabasePath, output, error, settings));
    }

    [Fact]
    public async Task The_server_program_reviews_rounds_with_overridden_settings()
    {
        using var file = new RankedFileFixture();
        Save(file, Unusual, 1);

        var shipped = await Server(file.DatabasePath, "admin", "review", "all");
        Assert.Equal(0, shipped.Exit);
        Assert.Contains("flags=evenTiming,centeredHits", shipped.Output);
        Assert.Contains(DefaultLimits, shipped.Output);
        Assert.Empty(shipped.Error);

        var overridden = await ServerWith(
            file.DatabasePath, [("Ranked__Review__MinHits", "12")], ["admin", "review", "all"]);
        Assert.Equal(0, overridden.Exit);
        Assert.Contains("reviewed=1 flagged=0 failed=0", overridden.Output);
        Assert.Contains(" MinHits=12 ", overridden.Output);
    }
}
```

- [x] **Step 4: Check the shipped limits.** Add to `RankedServerOptionsTests.cs`:

```csharp
    [Fact]
    public void The_shipped_appsettings_hold_every_review_limit_at_its_default()
    {
        var path = Path.Combine(RepositoryRoot(), "server", "PrecisionArena.Server", "appsettings.json");
        var section = new ConfigurationBuilder().AddJsonFile(path, optional: false).Build().GetSection("Ranked:Review");

        Assert.All(typeof(ReviewLimits).GetProperties(), p => Assert.NotNull(section[p.Name]));
        Assert.Equal(new ReviewLimits(), section.Get<ReviewLimits>());
    }
```

Add `using PrecisionArena.Ranked;` if the file lacks it.

- [x] **Step 5: Run them, confirm they fail** with `dotnet test tests/Server.Tests --filter "AdminReviewTests|AdminInspectionTests|RankedServerOptionsTests"` → build error CS1501, `AdminCommand.Run` has no overload with 5 arguments

- [x] **Step 6: Return the record from the audit.** In `StoredAudit.cs`, replace the signature line and the unpacking block:

```csharp
    internal static IReadOnlyList<string> Check(SqliteConnection db, long roundId) => Check(db, roundId, out _);

    /// <summary>Also returns the unpacked record, or null when the round or its replay can't be read.</summary>
    internal static IReadOnlyList<string> Check(SqliteConnection db, long roundId, out RankedRoundRecord? record)
    {
        record = null;
```

Delete the later line `RankedRoundRecord record;`. The `try` block that assigns `record` stays as it is.

- [x] **Step 7: Write `server/PrecisionArena.Server/Storage/AdminReview.cs`**

```csharp
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

/// <summary>Reports unusual saved rounds. It never changes a round or a player.</summary>
internal static class AdminReview
{
    internal static int Run(
        string databasePath, long? roundId, IConfiguration? settings, TextWriter output, TextWriter error)
    {
        if (ReadLimits(settings) is not { } limits)
        {
            error.WriteLine("Review settings are invalid. Check Ranked:Review.");
            return 1;
        }

        using var db = new RankedDatabase(databasePath).Open(readOnly: true);
        IEnumerable<long> ids = roundId is long single ? [single] : RankableRoundIds(db);
        long reviewed = 0;
        long flagged = 0;
        long failed = 0;
        foreach (long id in ids)
        {
            var mismatches = StoredAudit.Check(db, id, out var record);
            if (record is null || mismatches.Count > 0)
            {
                failed++;
                error.WriteLine($"round={id} mismatches={string.Join(',', mismatches)}");
                continue;
            }

            reviewed++;
            var report = RoundReview.Measure(record, limits);
            if (report.Flags.Count > 0)
            {
                flagged++;
            }
            else if (roundId is null)
            {
                continue;
            }

            output.WriteLine($"round={id} steam={record.Envelope.SteamId} hits={report.Hits} fastHits={report.FastHits} " +
                $"timingSpread={Percent(report.TimingSpreadPercent)} centerOffset={Percent(report.CenterOffsetPercent)} " +
                $"flags={(report.Flags.Count > 0 ? string.Join(',', report.Flags) : "none")}");
        }

        output.WriteLine($"reviewed={reviewed} flagged={flagged} failed={failed}");
        output.WriteLine(FormattableString.Invariant(
            $"limits FastHitMs={limits.FastHitMs} MinFastHits={limits.MinFastHits} MinHits={limits.MinHits} MaxTimingSpreadPercent={limits.MaxTimingSpreadPercent} MaxCenterOffsetPercent={limits.MaxCenterOffsetPercent}"));
        return failed == 0 ? 0 : 1;
    }

    private static ReviewLimits? ReadLimits(IConfiguration? settings)
    {
        try
        {
            // Unknown names are errors, so a misspelled limit can't be ignored.
            var limits = settings?.Get<ReviewLimits>(options => options.ErrorOnUnknownConfiguration = true) ?? new ReviewLimits();
            return limits.IsValid() ? limits : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // The leaderboard's conditions (BoardQueries.Ranking), for every round rather than each player's best.
    // As in AdminInspection, the open reader keeps every audit on one snapshot.
    private static IEnumerable<long> RankableRoundIds(SqliteConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT r.round_id FROM rounds r JOIN players p ON p.steam = r.steam
            WHERE r.board = $board AND r.terminal = 'completed' AND r.invalidated = 0 AND p.blocked = 0
            ORDER BY r.seq
            """;
        command.Parameters.AddWithValue("$board", RankedBoard.CurrentId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            yield return reader.GetInt64(0);
        }
    }

    private static string Percent(double? value) =>
        value is { } percent ? FormattableString.Invariant($"{percent:F1}%") : "-";
}
```

- [x] **Step 8: Connect it.** In `AdminCommand.cs`, add `using Microsoft.Extensions.Configuration;`, change the signature, add the cases after the `verify` ones and extend the usage text:

```csharp
    public static int Run(
        string[] args, string databasePath, TextWriter output, TextWriter error, IConfiguration? reviewSettings = null)
```

```csharp
                case ["review", "all" or "--all"]:
                    return AdminReview.Run(databasePath, null, reviewSettings, output, error);
                case ["review", var id] when TryRoundId(id, out long roundId):
                    return AdminReview.Run(databasePath, roundId, reviewSettings, output, error);
```

```csharp
        error.WriteLine("Usage: PrecisionArena.Server admin stats | verify <roundId|all|--all> | review <roundId|all|--all> | " +
            "invalidate <roundId> <reason|--undo> | block <steamId> [reason] | unblock <steamId> | " +
            "forget <steamId> [--confirm] | backup <path>");
```

In `Program.cs`, replace the `return AdminCommand.Run(...)` line:

```csharp
        return AdminCommand.Run(
            command, configuration["Ranked:DatabasePath"] ?? "", Console.Out, Console.Error,
            configuration.GetSection("Ranked:Review"));
```

In `appsettings.json`, add a comma after `"KeepAliveTimeoutMs": 15000` and then:

```json
    "Review": {
      "FastHitMs": 100,
      "MinFastHits": 3,
      "MinHits": 10,
      "MaxTimingSpreadPercent": 10,
      "MaxCenterOffsetPercent": 10
    }
```

- [x] **Step 9: Run them, confirm they pass** with the Step 5 command → all pass
- [ ] **Step 10: Commit** `feat(ranked): add the admin review command and its limits`

**Slice check:** `dotnet test tests/Server.Tests` → 0 failed

### Task 3: Document it

**Files:** Modify `docs/ranked-admin.md`, `GLOSSARY.md`

- [x] **Step 1: Add the command row** to the table in `docs/ranked-admin.md`, after the `verify` row:

```markdown
| `review <roundId>`, `review all` or `review --all` | Measure saved rounds and flag [unusual timing or aim](#review-unusual-rounds). `all` checks completed rounds that can rank and prints only flagged ones. It changes nothing. |
```

- [x] **Step 2: Add this section** before `## Protect moderation and erasure during recovery`:

````markdown
## Review unusual rounds

`review` helps you choose rounds to look at. **A flag is not proof of cheating.** The limits are guesses that haven't been checked against real players, and a bot with random timing and aim can pass. Never block or invalidate on a flag alone.

~~~text
round=42 steam=76561198000000001 hits=61 fastHits=0 timingSpread=3.1% centerOffset=2.4% flags=evenTiming,centeredHits
reviewed=180 flagged=1 failed=0
limits FastHitMs=100 MinFastHits=3 MinHits=10 MaxTimingSpreadPercent=10 MaxCenterOffsetPercent=10
~~~

| Flag | Raised when |
| --- | --- |
| `fastHits` | At least `MinFastHits` hits came less than `FastHitMs` after the target was first shown. |
| `evenTiming` | The time to each hit varies by less than `MaxTimingSpreadPercent` of its average. |
| `centeredHits` | Half of the hits are within `MaxCenterOffsetPercent` of the radius from the target's centre. |

The last two need at least `MinHits` hits. Set either percentage to `0` to turn that flag off.

Change the limits in `Ranked:Review` in `appsettings.json`, or for one run with an environment variable such as `Ranked__Review__MinHits=20`. On the hosted server use environment variables only, because editing a release file fails its checksum. Limits are read on every run and apply to old rounds too. An invalid or misspelled limit stops `review` and nothing else.

Each round is verified first. A round that fails is reported on stderr as in `verify`, is not measured, and makes the exit code `1`. A flagged round does not.

`review all` replays every eligible round, so on a small host run it while few people are playing. The output contains Steam IDs. Delete saved copies when you erase that player.
````

- [x] **Step 3: Add these terms** to `GLOSSARY.md` after **Invalidated round**:

```markdown
**Round review**:
A local admin command that measures stored rounds and flags unusual timing or aim. A flag is a reason to look at a round. It never changes a round or a player.
_Avoid_: Cheat detection

**Visible time**:
Ticks from the first tick of a ranked target that was shown to the hit on it. Unlike **Acquisition time**, it leaves out ticks skipped after a late shot.
_Avoid_: Reaction time
```

- [ ] **Step 4: Commit** `docs(ranked): explain round review and its limits`

**Slice check:** `grep -c 'review-unusual-rounds' docs/ranked-admin.md` → `1`

## Verification

```bash
export PATH="$HOME/.dotnet:$PATH"
(for p in tests/Ranked.Tests tests/Server.Tests tests/Ranked.IntegrationTests; do
  dotnet restore "$p" --locked-mode && dotnet test "$p" --no-restore || exit 1
done)
git diff --stat origin/main
```

- Expected: 0 failed in each project, and only the files in the file map, the spec and this plan changed.
- `Ranked.IntegrationTests` covers the existing `AdminCommand.Run` callers, which compile unchanged.
- Windows is not needed. CI runs the same tests there.
- Review: `code-reviewer` on the diff, plus `security-reviewer` because the command prints Steam IDs.

| Spec requirement | Task |
|---|---|
| Measurements, flags, visible time, no hits | 1 |
| Limits and their ranges | 1 (rules), 2 (settings) |
| Round selection, audit first, output, exit codes, usage | 2 |
| Works in the real program with an override | 2 |
| Guide, personal data note, terms | 3 |
