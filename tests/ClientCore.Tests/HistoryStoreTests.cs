using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class HistoryJsonTests
{
    [Fact]
    public void Existing_v1_history_loads_at_startup_without_reflection()
    {
        HistoryParse parsed = HistoryJson.Parse("""{"schemaVersion":1,"summaries":[]}"""u8.ToArray());

        Assert.Equal(HistoryParseKind.Valid, parsed.Kind);
        Assert.Empty(parsed.Summaries);
    }

    public static IEnumerable<object[]> InvalidSummaries() => new (string, Func<PracticeSummary, PracticeSummary>)[]
    {
        ("negative roundId", s => s with { RoundId = -1 }),
        ("bad timestamp", s => s with { RecordedAtUtc = "yesterday" }),
        ("origin", s => s with { Origin = "Ranked" }),
        ("terminal", s => s with { Terminal = "running" }),
        ("abort on completed", s => s with { AbortReason = "menu" }),
        ("unknown abort", s => s with { Terminal = "aborted", AbortReason = "rageQuit" }),
        ("ruleset id", s => s with { RulesetId = "ranked_v1" }),
        ("mode", s => s with { Mode = "tracking" }),
        ("hash", s => s with { RulesHash = s.RulesHash.ToUpperInvariant() }),
        ("ruleset version", s => s with { RulesetVersion = 2 }),
        ("simulation version", s => s with { SimulationVersion = 0 }),
        ("input category", s => s with { InputCategory = string.Empty }),
        ("radius", s => s with { TargetRadius = 15 }),
        ("lifetime", s => s with { LifetimeTicks = 361 }),
        ("count", s => s with { Expired = -1 }),
        ("score", s => s with { Score = 999 }),
        ("accuracy", s => s with { AccuracyBasisPoints = 10_001 }),
        ("acquisition", s => s with { MedianAcquisitionTicks = null }),
        ("negative acquisition", s => s with { MeanAcquisitionTicksX1000 = -1 }),
        ("long string", s => s with { AbortDetail = new string('x', 65) }),
    }.Select(c => new object[] { c.Item1, c.Item2 });

    [Fact]
    public void Serialize_then_parse_round_trips()
    {
        var summaries = new[] { Summaries.Make(1, hits: 3, misses: 1), Summaries.Make(2, hits: 0, terminal: "aborted", mode: "moving") };

        HistoryParse parsed = HistoryJson.Parse(HistoryJson.Serialize(summaries));

        Assert.Equal(HistoryParseKind.Valid, parsed.Kind);
        Assert.Equal(summaries, parsed.Summaries);
    }

    [Fact]
    public void Serialize_writes_schema_two_and_schema_one_files_still_load()
    {
        Assert.Equal(2, HistoryJson.SchemaVersion);
        Assert.Contains("\"schemaVersion\": 2", Encoding.UTF8.GetString(HistoryJson.Serialize(new[] { Summaries.Make(1) })));

        string v1 = Encoding.UTF8.GetString(HistoryJson.Serialize(new[] { Summaries.Make(1), Summaries.Make(2, mode: "moving") })).Replace("\"schemaVersion\": 2", "\"schemaVersion\": 1");
        HistoryParse parsed = HistoryJson.Parse(Encoding.UTF8.GetBytes(v1));

        Assert.Equal(HistoryParseKind.Valid, parsed.Kind);
        Assert.Equal(2, parsed.Summaries.Count);
    }

    [Theory]
    [InlineData("chaos")]
    [InlineData("moving_any")]
    public void A_schema_one_file_may_not_contain_the_new_modes(string mode)
    {
        string v1 = Encoding.UTF8.GetString(HistoryJson.Serialize(new[] { Summaries.Make(1, mode: mode) })).Replace("\"schemaVersion\": 2", "\"schemaVersion\": 1");

        Assert.Equal(HistoryParseKind.Invalid, HistoryJson.Parse(Encoding.UTF8.GetBytes(v1)).Kind);
    }

    [Fact]
    public void Chaos_entries_keep_the_round_length_as_lifetime_and_moving_any_keeps_its_range()
    {
        PracticeSummary chaos = Summaries.Make(1, mode: "chaos") with { LifetimeTicks = 7200 };

        Assert.Null(HistoryJson.Validate(new[] { chaos }));
        Assert.Equal("summaries[0]: lifetimeTicks must be 7200 for chaos", HistoryJson.Validate(new[] { chaos with { LifetimeTicks = 120 } }));
        Assert.Null(HistoryJson.Validate(new[] { Summaries.Make(1, mode: "moving_any") with { LifetimeTicks = 360 } }));
        Assert.Equal("summaries[0]: lifetimeTicks must be 60-360", HistoryJson.Validate(new[] { Summaries.Make(1, mode: "moving_any") with { LifetimeTicks = 7200 } }));
    }

    [Fact]
    public void A_newer_schema_is_recognised_without_reading_its_shape() =>
        Assert.Equal(HistoryParseKind.NewerSchema, HistoryJson.Parse(Encoding.UTF8.GetBytes("""{"schemaVersion": 3, "future": [1, 2]}""")).Kind);

    [Theory]
    [InlineData("""{"schemaVersion": 1, "summaries": [""")]
    [InlineData("""{"schemaVersion": 1, "summaries": [], "extra": 1}""")]
    [InlineData("""{"schemaVersion": 1, "summaries": [], "summaries": []}""")]
    [InlineData("""{"schemaVersion": 1, "summaries": null}""")]
    [InlineData("""{"schemaVersion": 1}""")]
    [InlineData("""{"schemaVersion": 0, "summaries": []}""")]
    [InlineData("""{"schemaVersion": "1", "summaries": []}""")]
    [InlineData("""{"schemaVersion": 1, "summaries": [null]}""")]
    [InlineData("null")]
    public void Malformed_documents_are_invalid(string json) =>
        Assert.Equal(HistoryParseKind.Invalid, HistoryJson.Parse(Encoding.UTF8.GetBytes(json)).Kind);

    [Fact]
    public void Oversized_files_are_invalid_before_parsing() =>
        Assert.Equal(HistoryParseKind.Invalid, HistoryJson.Parse(new byte[HistoryJson.MaxBytes + 1]).Kind);

    [Theory]
    [MemberData(nameof(InvalidSummaries))]
    public void Each_field_rule_invalidates_the_file(string rule, Func<PracticeSummary, PracticeSummary> change)
    {
        byte[] json = HistoryJson.Serialize(new[] { Summaries.Make(1, hits: 2), change(Summaries.Make(2, hits: 2)) });

        HistoryParse parsed = HistoryJson.Parse(json);

        Assert.True(parsed.Kind == HistoryParseKind.Invalid, rule);
        Assert.StartsWith("summaries[1]", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_ids_and_too_many_entries_are_invalid()
    {
        Assert.Contains("duplicate", HistoryJson.Validate(new[] { Summaries.Make(1), Summaries.Make(1) }), StringComparison.Ordinal);
        Assert.Contains("limit", HistoryJson.Validate(Enumerable.Range(0, 501).Select(i => Summaries.Make(i)).ToList()), StringComparison.Ordinal);
    }
}

public class HistoryStoreTests
{
    private const string Dir = "data";
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 20, 0, 0, TimeSpan.Zero);
    private readonly MemoryFileStore _files = new();

    private string Main => Path.Combine(Dir, HistoryStore.FileName);

    [Fact]
    public void A_fresh_install_loads_empty_then_saves_main_and_later_a_backup()
    {
        HistoryStore store = Store();
        HistoryLoadResult loaded = store.Load();
        Assert.Equal((HistoryLoadStatus.Missing, 0, (string?)null), (loaded.Status, loaded.History.Entries.Count, loaded.Message));

        loaded.History.Add(Summaries.Make(1));
        Assert.True(store.Save(loaded.History).Saved);
        Assert.False(_files.Exists(store.BackupPath));
        loaded.History.Add(Summaries.Make(2));
        Assert.True(store.Save(loaded.History).Saved);

        Assert.Single(HistoryJson.Parse(_files.Files[store.BackupPath]).Summaries);
        Assert.Equal(2, HistoryJson.Parse(_files.Files[Main]).Summaries.Count);
        Assert.False(_files.Exists(store.TempPath));
    }

    [Fact]
    public void A_valid_file_loads()
    {
        Put(Main, Summaries.Make(1), Summaries.Make(2));

        HistoryLoadResult loaded = Store().Load();

        Assert.Equal((HistoryLoadStatus.Loaded, 2), (loaded.Status, loaded.History.Entries.Count));
    }

    [Fact]
    public void A_corrupt_file_is_kept_the_backup_restored_and_the_first_save_spares_the_backup()
    {
        byte[] garbage = Encoding.UTF8.GetBytes("{ not json");
        _files.Files[Main] = garbage;
        Put(Main + ".bak", Summaries.Make(1));
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();

        Assert.Equal((HistoryLoadStatus.RecoveredFromBackup, 1L), (loaded.Status, loaded.History.Entries.Single().RoundId));
        Assert.Contains("restored", loaded.Message, StringComparison.Ordinal);
        Assert.Equal(garbage, _files.Files[Main + ".corrupt-20261117T200000000Z"]);

        loaded.History.Add(Summaries.Make(2));
        Assert.True(store.Save(loaded.History).Saved);
        Assert.Single(HistoryJson.Parse(_files.Files[store.BackupPath]).Summaries);
        loaded.History.Add(Summaries.Make(3));
        Assert.True(store.Save(loaded.History).Saved);
        Assert.Equal(2, HistoryJson.Parse(_files.Files[store.BackupPath]).Summaries.Count);
    }

    [Fact]
    public void A_corrupt_file_without_a_good_backup_starts_a_new_history()
    {
        _files.Files[Main] = Encoding.UTF8.GetBytes("[]");
        _files.Files[Main + ".bak"] = Encoding.UTF8.GetBytes("also bad");
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();

        Assert.Equal((HistoryLoadStatus.Corrupt, 0), (loaded.Status, loaded.History.Entries.Count));
        Assert.True(store.WritesEnabled);
        Assert.Single(_files.List(Dir, HistoryStore.FileName + ".corrupt-*"));
    }

    [Fact]
    public void A_missing_main_with_a_good_backup_is_recovered()
    {
        Put(Main + ".bak", Summaries.Make(4));
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();
        Assert.True(store.Save(loaded.History).Saved);

        Assert.Equal(HistoryLoadStatus.RecoveredFromBackup, loaded.Status);
        Assert.Contains("move practice_history_v1.json", _files.Operations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_newer_schema_disables_writes_and_touches_nothing(bool inBackup)
    {
        byte[] newer = Encoding.UTF8.GetBytes("""{"schemaVersion": 3}""");
        _files.Files[inBackup ? Main + ".bak" : Main] = newer;
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();
        SaveResult saved = store.Save(new PracticeHistory(new[] { Summaries.Make(1) }));

        Assert.Equal(HistoryLoadStatus.NewerSchema, loaded.Status);
        Assert.False(saved.Saved);
        Assert.Single(_files.Files);
        Assert.Equal(newer, _files.Files.Values.Single());
    }

    [Fact]
    public void Only_the_newest_three_corrupt_copies_are_kept()
    {
        var times = new Queue<DateTimeOffset>(Enumerable.Range(0, 5).Select(i => Now.AddSeconds(i)));
        for (int i = 0; i < 5; i++)
        {
            _files.Files[Main] = Encoding.UTF8.GetBytes("bad " + i);
            new HistoryStore(_files, Dir, times.Dequeue).Load();
        }

        IReadOnlyList<string> copies = _files.List(Dir, HistoryStore.FileName + ".corrupt-*");
        Assert.Equal(3, copies.Count);
        Assert.EndsWith("20261117T200002000Z", copies[0], StringComparison.Ordinal);
    }

    [Fact]
    public void If_a_corrupt_file_cannot_be_copied_aside_writes_are_disabled()
    {
        _files.Files[Main] = Encoding.UTF8.GetBytes("bad");
        _files.Fault = (op, _) => op == "copy" ? new IOException("disk full") : null;
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();

        Assert.Equal(HistoryLoadStatus.Corrupt, loaded.Status);
        Assert.False(store.WritesEnabled);
        Assert.False(store.Save(loaded.History).Saved);
        Assert.Equal(Encoding.UTF8.GetBytes("bad"), _files.Files[Main]);
    }

    [Fact]
    public void A_read_failure_disables_writes()
    {
        Put(Main, Summaries.Make(1));
        _files.Fault = (op, _) => op == "read" ? new UnauthorizedAccessException("denied") : null;
        HistoryStore store = Store();

        HistoryLoadResult loaded = store.Load();

        Assert.Equal(HistoryLoadStatus.Corrupt, loaded.Status);
        Assert.Contains("denied", loaded.Message, StringComparison.Ordinal);
        Assert.False(store.WritesEnabled);
    }

    [Theory]
    [InlineData("write")]
    [InlineData("replace")]
    [InlineData("mkdir")]
    public void Save_failures_are_reported_not_thrown_and_leave_no_temp_file(string failing)
    {
        Put(Main, Summaries.Make(1));
        HistoryStore store = Store();
        HistoryLoadResult loaded = store.Load();
        _files.Fault = (op, _) => op == failing ? (failing == "write" ? new UnauthorizedAccessException("read-only") : new IOException("disk full")) : null;

        SaveResult saved = store.Save(loaded.History);

        Assert.False(saved.Saved);
        Assert.False(_files.Exists(store.TempPath));
        Assert.True(store.WritesEnabled);
    }

    [Fact]
    public void An_oversized_main_file_is_treated_as_corrupt()
    {
        _files.Files[Main] = new byte[HistoryJson.MaxBytes + 1];

        Assert.Equal(HistoryLoadStatus.Corrupt, Store().Load().Status);
    }

    [Fact]
    public void The_physical_store_replaces_atomically_and_recovers_on_disk()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pa-history-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = new PhysicalFileStore();
            var store = new HistoryStore(files, dir, () => Now);
            HistoryLoadResult first = store.Load();
            first.History.Add(Summaries.Make(1));
            Assert.True(store.Save(first.History).Saved);
            first.History.Add(Summaries.Make(2));
            Assert.True(store.Save(first.History).Saved);
            File.WriteAllText(store.MainPath, "corrupted on disk");

            HistoryLoadResult second = new HistoryStore(files, dir, () => Now).Load();

            Assert.Equal((HistoryLoadStatus.RecoveredFromBackup, 1), (second.Status, second.History.Entries.Count));
            Assert.Equal("corrupted on disk", File.ReadAllText(store.MainPath + ".corrupt-20261117T200000000Z"));
            Assert.Single(files.List(dir, HistoryStore.FileName + ".corrupt-*"));
            Assert.Empty(files.List(Path.Combine(dir, "missing"), "*"));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private HistoryStore Store() => new(_files, Dir, () => Now);

    private void Put(string path, params PracticeSummary[] summaries) => _files.Files[path] = HistoryJson.Serialize(summaries);
}

public class RecorderTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 17, 21, 0, 0, TimeSpan.Zero);
    private readonly MemoryFileStore _files = new();

    [Fact]
    public void Recording_saves_and_tracks_personal_bests()
    {
        PracticeRecorder recorder = Recorder();

        RecordOutcome first = recorder.Record(Driver.Play(1, hits: 2), At, saveReplay: false);
        RecordOutcome worse = recorder.Record(Driver.Play(2, hits: 1), At.AddMinutes(1), saveReplay: false);
        RecordOutcome aborted = recorder.Record(Driver.Play(3, hits: 5, stop: StopReason.Menu), At.AddMinutes(2), saveReplay: false);

        Assert.Equal((true, true, (PracticeSummary?)null), (first.Saved, first.NewPersonalBest, first.PreviousBest));
        Assert.Equal((false, 1L), (worse.NewPersonalBest, worse.PreviousBest!.RoundId));
        Assert.Equal(("aborted", "menu", false), (aborted.Summary.Terminal, aborted.Summary.AbortReason, aborted.NewPersonalBest));
        Assert.Equal(3, HistoryJson.Parse(_files.Files[Path.Combine("data", HistoryStore.FileName)]).Summaries.Count);
        Assert.Null(first.Message);
    }

    [Fact]
    public void Recording_the_same_round_twice_is_a_no_op()
    {
        PracticeRecorder recorder = Recorder();
        CompletedRound round = Driver.Play(1);
        recorder.Record(round, At, saveReplay: false);
        int operations = _files.Operations.Count;

        RecordOutcome again = recorder.Record(round, At, saveReplay: false);

        Assert.True(again.Saved);
        Assert.Equal(operations, _files.Operations.Count);
        Assert.Single(recorder.History.Entries);
    }

    [Fact]
    public void A_failed_save_keeps_the_entry_and_says_so()
    {
        PracticeRecorder recorder = Recorder();
        _files.Fault = (op, _) => op == "write" ? new IOException("disk full") : null;

        RecordOutcome outcome = recorder.Record(Driver.Play(1), At, saveReplay: false);

        Assert.False(outcome.Saved);
        Assert.Equal("Not saved: disk full", outcome.Message);
        Assert.Single(recorder.History.Entries);
    }

    [Fact]
    public void Replays_are_saved_when_enabled_and_pruned_to_twenty()
    {
        var archive = new ReplayArchive(_files, "data");
        CompletedRound round = Driver.Play(7, PracticeMode.Moving, hits: 1);
        for (int i = 0; i < 22; i++)
        {
            Assert.True(archive.Save(round.Replay, 7 + i, At.AddSeconds(i)).Saved);
        }

        IReadOnlyList<string> saved = _files.List(Path.Combine("data", "replays"), "*.json");
        Assert.Equal(20, saved.Count);
        Assert.EndsWith("20261117T210002000Z-9.json", saved[0], StringComparison.Ordinal);
        Assert.Equal(ReplaySerializer.Serialize(round.Replay), Encoding.UTF8.GetString(_files.Files[saved[^1]]));
    }

    [Fact]
    public void A_replay_failure_is_reported_alongside_a_good_history_save()
    {
        PracticeRecorder recorder = Recorder();
        _files.Fault = (op, path) => op == "write" && path.Contains("replays", StringComparison.Ordinal) ? new IOException("no space") : null;

        RecordOutcome outcome = recorder.Record(Driver.Play(1), At, saveReplay: true);

        Assert.True(outcome.Saved);
        Assert.Equal("Replay not saved: no space", outcome.Message);
    }

    [Fact]
    public void An_enabled_replay_is_written_next_to_the_history()
    {
        PracticeRecorder recorder = Recorder();

        recorder.Record(Driver.Play(11), At, saveReplay: true);

        Assert.Single(_files.List(Path.Combine("data", "replays"), "*.json"));
    }

    private PracticeRecorder Recorder() =>
        new(new PracticeHistory(), new HistoryStore(_files, "data", () => At), new ReplayArchive(_files, "data"));
}
