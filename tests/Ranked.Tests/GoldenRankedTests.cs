using System;
using System.IO;
using System.Text;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Ranked.Tests;

public class GoldenRankedTests
{
    public static TheoryData<string> Fixtures => new() { "completed_with_charges", "aborted_in_countdown" };

    private static string FixturePath(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "ranked_rounds", name + ".json");
        Assert.True(
            File.Exists(path),
            $"Missing ranked fixture {name}.json. Write it with PA_WRITE_FIXTURES=1 and the RankedFixtureWriter filter.");
        return path;
    }

    [Theory, MemberData(nameof(Fixtures))]
    public void Fixture_stays_under_40_kb_so_its_diff_stays_reviewable(string name) =>
        Assert.InRange(new FileInfo(FixturePath(name)).Length, 1, (40 * 1024) - 1);

    [Theory, MemberData(nameof(Fixtures))]
    public void Fixture_verifies_and_reserializes_byte_identically(string name)
    {
        string text = Encoding.UTF8.GetString(File.ReadAllBytes(FixturePath(name)));

        RankedRoundRecord record = RankedRecordSerializer.Deserialize(text);
        ReplayReport report = RankedAudit.Verify(record);

        Assert.True(report.Passed, $"{name}: {string.Join(" | ", report.Mismatches)}");
        // The file ends with the newline every text file in the repository ends with.
        Assert.Equal(text, RankedRecordSerializer.Serialize(record) + "\n");
    }
}
