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
        Save(file, Unusual, 16);
        Execute(file, "INSERT INTO boards VALUES ('old', 'x', 1, 1)");
        Execute(file, "UPDATE rounds SET board = 'old' WHERE round_id = 16");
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
    public void Review_releases_its_snapshot_before_writing()
    {
        using var file = new RankedFileFixture();
        Save(file, Unusual, 1);
        using var output = new CheckpointingWriter(file);

        Assert.Equal(0, AdminCommand.Run(["review", "all"], file.DatabasePath, output, output));
        Assert.Equal(0, output.Busy);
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

        var shipped = await AdminInspectionTests.Server(file.DatabasePath, "admin", "review", "all");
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

    // On the first line, makes a change and asks for a full checkpoint, which an open snapshot blocks.
    private sealed class CheckpointingWriter(RankedFileFixture file) : StringWriter
    {
        internal long? Busy { get; private set; }

        public override void WriteLine(string? value)
        {
            if (Busy is null)
            {
                Execute(file, "INSERT INTO players(steam) VALUES ('9')");
                using var db = file.Database.Open(false);
                using var command = db.CreateCommand();
                command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
                Busy = (long)command.ExecuteScalar()!;
            }

            base.WriteLine(value);
        }
    }
}
