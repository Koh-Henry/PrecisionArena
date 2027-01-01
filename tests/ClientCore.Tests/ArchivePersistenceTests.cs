using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class ArchivePersistenceTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 17, 23, 0, 0, TimeSpan.FromHours(1));
    private const string NewFile = "20261117T220000000Z-99.json";
    private readonly MemoryFileStore _files = new();

    [Fact]
    public void Oversized_archives_fail_before_file_operations_and_keep_their_separate_limits()
    {
        CompletedRound round = Driver.Play(99);
        var replays = new ReplayArchive(_files, "data");
        var diagnostics = new DiagnosticsArchive(_files, "data");
        ReplayRecord replay = round.Replay with { RulesetHash = new string('x', 4 * 1024 * 1024) };
        DiagnosticsReport report = TimingReport(round) with { RulesHash = new string('x', 8 * 1024 * 1024) };

        Assert.Equal(SaveResult.Failed("the replay is larger than 4 MiB"), replays.Save(replay, 99, At));
        Assert.Equal(SaveResult.Failed("the diagnostics report is larger than 8 MiB"), diagnostics.Save(report, At));
        Assert.Empty(_files.Operations);
        Assert.True(diagnostics.Save(report with { RulesHash = replay.RulesetHash }, At).Saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_generated_names_count_toward_twenty_with_ordinal_ties(bool diagnostics)
    {
        var (directory, bytes, save) = Archive(diagnostics);
        Fill(directory);
        string[] unrelated =
        {
            "000-not-a-replay.json", "20250229T220000000Z-4.json", "20250101T250000000Z-4.json",
            "20250101T220000000Z--1.json", "20250101T220000000Z-01.json", "20250101T220000000Z-1.0.json",
            "20250101T220000000Z-9223372036854775808.json", "20250101T220000000Z-1.JSON", "20250101T220000000z-1.json",
            "20250101T220000000Z-1.json.tmp", "20250101T220000000Z-.json", "other.json",
        };
        foreach (string name in unrelated)
        {
            _files.Files[Path.Combine(directory, name)] = "keep"u8.ToArray();
        }

        Assert.Equal(SaveResult.Ok, save());

        Assert.Equal(bytes, _files.Files[Path.Combine(directory, NewFile)]);
        Assert.Equal(20 + unrelated.Length, _files.Files.Count);
        Assert.Equal("delete 20261117T210000000Z-10.json", Assert.Single(_files.Operations, op => op.StartsWith("delete ", StringComparison.Ordinal)));
        Assert.True(_files.Exists(Path.Combine(directory, "20261117T210000000Z-9.json")));
        Assert.All(unrelated, name => Assert.Equal("keep"u8.ToArray(), _files.Files[Path.Combine(directory, name)]));
    }

    [Theory]
    [InlineData(false, "list")]
    [InlineData(false, "delete")]
    [InlineData(true, "list")]
    [InlineData(true, "delete")]
    public void A_retention_failure_reports_a_warning_and_keeps_the_new_bytes(bool diagnostics, string failure)
    {
        var (directory, bytes, save) = Archive(diagnostics);
        Fill(directory);
        _files.Fault = (op, _) => op == failure
            ? op == "list" ? new IOException("cannot list") : new UnauthorizedAccessException("cannot delete")
            : null;

        SaveResult result = save();

        Assert.True(result.Saved);
        Assert.Null(result.Error);
        Assert.Contains("cannot " + failure, result.Warning, StringComparison.Ordinal);
        Assert.Equal(bytes, _files.Files[Path.Combine(directory, NewFile)]);
        Assert.Equal(21, _files.Files.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_failed_move_preserves_the_destination_and_original_error_even_when_cleanup_fails(bool diagnostics, bool cleanupFails)
    {
        var (directory, bytes, save) = Archive(diagnostics);
        string path = Path.Combine(directory, NewFile);
        _files.Files[path] = "previous"u8.ToArray();
        _files.Fault = (op, _) => op switch
        {
            "move" => new IOException("move failed"),
            "delete" when cleanupFails => new UnauthorizedAccessException("cleanup failed"),
            _ => null,
        };

        Assert.Equal(SaveResult.Failed("move failed"), save());

        Assert.Equal("previous"u8.ToArray(), _files.Files[path]);
        Assert.Contains("delete " + NewFile + ".tmp", _files.Operations);
        Assert.Equal(cleanupFails, _files.Exists(path + ".tmp"));
        if (cleanupFails)
        {
            Assert.Equal(bytes, _files.Files[path + ".tmp"]);
        }
    }

    [Fact]
    public void The_recorder_reports_replay_retention_separately_from_a_failed_history_write()
    {
        var recorder = new PracticeRecorder(new PracticeHistory(), new HistoryStore(_files, "data"), new ReplayArchive(_files, "data"));
        string directory = Path.Combine("data", "replays");
        Fill(directory);
        _files.Fault = (op, path) => op switch
        {
            "write" when path == Path.Combine("data", HistoryStore.FileName + ".tmp") => new IOException("disk full"),
            "delete" => new IOException("cannot prune"),
            _ => null,
        };

        RecordOutcome result = recorder.Record(Driver.Play(99), At, saveReplay: true);

        Assert.False(result.Saved);
        Assert.Contains("Not saved: disk full", result.Message, StringComparison.Ordinal);
        Assert.Contains("Replay saved", result.Message, StringComparison.Ordinal);
        Assert.Contains("cannot prune", result.Message, StringComparison.Ordinal);
        Assert.True(_files.Exists(Path.Combine(directory, NewFile)));
    }

    private void Fill(string directory)
    {
        // Same timestamp for every file. Ordinal order puts 10 first and 9 last.
        foreach (int id in Enumerable.Range(9, 20))
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"20261117T210000000Z-{id}.json");
            _files.Files[Path.Combine(directory, name)] = Array.Empty<byte>();
        }
    }

    private static DiagnosticsReport TimingReport(CompletedRound round)
    {
        var timing = new RoundDiagnostics(DiagnosticsLevel.Timing,
            () => new DiagnosticsEnvironment("debug", "4.7.2", "10", "Windows", "cpu", "gpu", "vendor", "opengl3",
                "Enabled", 0, 60, "Windowed", "1280x720", 1, "timing", "default", 100, "ring", false, null),
            () => new MemorySnapshot(0, 0, 0, 0, 0, 0, 0));
        return timing.Build(round, At);
    }

    private (string Directory, byte[] Bytes, Func<SaveResult> Save) Archive(bool diagnostics)
    {
        CompletedRound round = Driver.Play(99);
        if (diagnostics)
        {
            DiagnosticsReport report = TimingReport(round);
            var archive = new DiagnosticsArchive(_files, "data");
            return (Path.Combine("data", "diagnostics"), DiagnosticsSerializer.Serialize(report), () => archive.Save(report, At));
        }

        var replays = new ReplayArchive(_files, "data");
        return (Path.Combine("data", "replays"), Encoding.UTF8.GetBytes(ReplaySerializer.Serialize(round.Replay)), () => replays.Save(round.Replay, 99, At));
    }
}
