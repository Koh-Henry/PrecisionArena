using System;
using System.IO;
using System.Text;
using PrecisionArena.Simulation;
using PrecisionArena.Tests;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

/// <summary>Skipped unless PA_WRITE_FIXTURES=1. CI never sets the variable.</summary>
public sealed class WriteFixturesFactAttribute : FactAttribute
{
    public WriteFixturesFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PA_WRITE_FIXTURES") != "1")
        {
            Skip = "Set PA_WRITE_FIXTURES=1 to regenerate the ranked golden fixtures.";
        }
    }
}

public sealed class RankedFixtureWriter
{
    [WriteFixturesFact]
    public void Writes_the_ranked_golden_fixtures()
    {
        string directory = Path.Combine(TestRepository.FindRoot(), "tests", "fixtures", "ranked_rounds");
        Directory.CreateDirectory(directory);

        Write(directory, "completed_with_charges", RankedScenarios.SparseCompletedWithCharges());
        Write(directory, "aborted_in_countdown", RankedScenarios.AbortedInCountdown());
    }

    private static void Write(string directory, string name, RankedRoundRecord record)
    {
        ReplayReport report = RankedAudit.Verify(record);
        Assert.True(report.Passed, $"{name}: {string.Join(" | ", report.Mismatches)}");
        string path = Path.Combine(directory, name + ".json");
        File.WriteAllText(path, RankedRecordSerializer.Serialize(record) + "\n", new UTF8Encoding(false));
    }
}
