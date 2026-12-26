using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Simulation.Tests;

public class GoldenReplayTests
{
    private const string MovingHash = "5f92777218e8c00094c8843123846d74515832f804d9c8c73a2fbf4405a6abc3";
    private const string MovingAnyHash = "b4ffe8ee00c1b430db2dcaa34678f6456797e638e2592952d8aa538f8e192568";
    private const string ChaosHash = "0ffca93207c228802b03c62b57d486d558261a3fbe248cba62b6dd851cc88cda";
    private const string StaticHash = "ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c";

    public static readonly string[] RoundFixtures =
    {
        "static_zero_shots",
        "moving_three_shots",
        "static_all_miss",
        "static_mixed",
        "moving_mixed",
        "moving_wall_reflection",
        "aborted_restart",
        "event_based_static",
        "moving_any_three_shots",
        "chaos_three_shots",
        "moving_any_mixed",
        "chaos_mixed",
    };

    public static TheoryData<string> RoundFixtureNames()
    {
        var data = new TheoryData<string>();
        foreach (string name in RoundFixtures)
        {
            data.Add(name);
        }

        return data;
    }

    private static byte[] ReadFixture(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "golden_rounds", name + ".json");
        Assert.True(
            File.Exists(path),
            $"Missing golden fixture {name}.json. Generated fixtures are written with PA_WRITE_FIXTURES=1 (see tests/fixtures/README.md).");
        return File.ReadAllBytes(path);
    }

    [Theory]
    [MemberData(nameof(RoundFixtureNames))]
    public void Golden_round_replays_with_zero_mismatches(string name)
    {
        byte[] fixture = ReadFixture(name);
        ReplayRecord record = ReplaySerializer.Deserialize(fixture);

        ReplayReport report = ReplayRunner.Run(record);

        Assert.True(report.Passed, $"{name}: {string.Join(" | ", report.Mismatches)}");
        // Four independent fixtures have compact array entries. Normalize whitespace
        // without going through the replay model, preserving property order and token types.
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            JsonElement.Parse(fixture).WriteTo(writer);
        }

        Assert.Equal(Encoding.UTF8.GetString(stream.ToArray()), ReplaySerializer.Serialize(record));
    }

    [Fact]
    public void Fixture_directory_holds_exactly_the_expected_files()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "fixtures", "golden_rounds");
        Assert.True(Directory.Exists(directory), "fixtures/golden_rounds was not copied to the test output.");

        string[] actual = Directory.GetFiles(directory, "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n, StringComparer.Ordinal).ToArray()!;
        string[] expected = RoundFixtures.Append("unsupported_schema").OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Unsupported_schema_fixture_deserializes_and_is_refused_by_the_runner()
    {
        ReplayRecord record = ReplaySerializer.Deserialize(ReadFixture("unsupported_schema"));

        Assert.Equal(99, record.ReplaySchemaVersion);
        var ex = Assert.Throws<UnsupportedReplayException>(() => ReplayRunner.Run(record));
        Assert.Equal("replaySchemaVersion: found 99, supported 1-2", ex.Message);
    }

    [Fact]
    public void Static_zero_shots_fixture_has_the_hand_computed_shape()
    {
        ReplayRecord r = ReplaySerializer.Deserialize(ReadFixture("static_zero_shots"));

        Assert.Equal(StaticHash, r.RulesetHash);
        Assert.Equal(RulesetHash.Compute(Ruleset.StaticClickV1), r.RulesetHash);
        Assert.Equal(0UL, r.Seed);
        Assert.Empty(r.Shots);
        Assert.Equal(60, r.Targets.Count);
        Assert.Equal(new ReplayTarget(0, 0, 424_745, 134_962, -1), r.Targets[0]);
        Assert.Equal(new ReplayTarget(59, 7_139, 383_027, 150_670, -1), r.Targets[59]);
        Assert.Equal(new ReplayTerminal(RoundState.Completed, null, 7_200), r.Terminal);
        Assert.Equal(new ReplayResult(0, 0, 59, 0, 0, 0, null, null), r.Result);
    }

    [Fact]
    public void Moving_three_shots_fixture_has_the_hand_computed_shape()
    {
        ReplayRecord r = ReplaySerializer.Deserialize(ReadFixture("moving_three_shots"));

        Assert.Equal(MovingHash, r.RulesetHash);
        Assert.Equal(RulesetHash.Compute(Ruleset.MovingClickV1), r.RulesetHash);
        Assert.Equal(Ruleset.MovingClickV1, r.Ruleset);
        Assert.Equal(0UL, r.Seed);
        Assert.Equal(3, r.Shots.Count);
        Assert.Equal(new ReplayShot(0, 10, 419_625, 134_962, ShotStatus.Hit, null, 0), r.Shots[0]);
        Assert.Equal(new ReplayShot(1, 14, 464_100, 61_039, ShotStatus.Hit, null, 1), r.Shots[1]);
        Assert.Equal(new ReplayShot(2, 20, 0, 24_576, ShotStatus.Miss, null, null), r.Shots[2]);
        Assert.Equal(new ReplayResult(2, 1, 59, 0, 200, 6_666, 3, 6_500), r.Result);
    }

    [Fact]
    public void Moving_any_three_shots_fixture_has_the_independently_computed_shape()
    {
        ReplayRecord r = ReplaySerializer.Deserialize(ReadFixture("moving_any_three_shots"));

        Assert.Equal(2, r.ReplaySchemaVersion);
        Assert.Equal(MovingAnyHash, r.RulesetHash);
        Assert.Equal(RulesetHash.Compute(Ruleset.MovingAnyClickV1), r.RulesetHash);
        Assert.Equal(Ruleset.MovingAnyClickV1, r.Ruleset);
        Assert.Equal(0UL, r.Seed);
        Assert.Equal(new[] { ShotStatus.Hit, ShotStatus.Hit, ShotStatus.Miss }, r.Shots.Select(s => s.Status));
        Assert.Equal(new[] { 10, 14, 20 }, r.Shots.Select(s => s.Tick));
        Assert.Equal(new[] { 0, 1 }, r.Shots.Take(2).Select(s => s.TargetId!.Value));
        Assert.Equal(11, r.Targets[1].SpawnTick);
        Assert.All(r.Targets, t => Assert.Null(t.MotionSeed));
        Assert.Equal(2, r.Result.Hits);
        Assert.Equal(1, r.Result.Misses);
    }

    [Fact]
    public void Chaos_three_shots_fixture_has_the_independently_computed_shape()
    {
        ReplayRecord r = ReplaySerializer.Deserialize(ReadFixture("chaos_three_shots"));

        Assert.Equal(2, r.ReplaySchemaVersion);
        Assert.Equal(ChaosHash, r.RulesetHash);
        Assert.Equal(RulesetHash.Compute(Ruleset.ChaosClickV1), r.RulesetHash);
        Assert.Equal(Ruleset.ChaosClickV1, r.Ruleset);
        Assert.Equal(0UL, r.Seed);
        Assert.Equal(new[] { 30, 200, 250 }, r.Shots.Select(s => s.Tick));
        Assert.Equal(new[] { 0, 31, 201 }, r.Targets.Select(t => t.SpawnTick));
        Assert.All(r.Targets, t => Assert.NotNull(t.MotionSeed));
        Assert.Equal(new ReplayResult(2, 1, 0, 0, 200, 6_666, 30, 99_500), r.Result);
    }
}
