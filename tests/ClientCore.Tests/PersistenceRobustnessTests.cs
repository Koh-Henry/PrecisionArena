using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class PersistenceRobustnessTests
{
    private const string Dir = "data";
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 22, 0, 0, TimeSpan.Zero);
    private readonly MemoryFileStore _files = new();

    [Fact]
    public void Corrupt_copies_of_any_file_are_pruned_to_the_newest_three()
    {
        string path = Path.Combine(Dir, "settings.cfg");
        string unrelated = path + ".corrupt-user-notes";
        _files.Files[unrelated] = "keep"u8.ToArray();
        for (int i = 0; i < 5; i++)
        {
            _files.Files[path] = Encoding.UTF8.GetBytes("bad " + i);
            Assert.True(CorruptCopies.TryPreserve(_files, path, Now.AddSeconds(i)));
        }

        IReadOnlyList<string> copies = _files.List(Dir, "settings.cfg.corrupt-2*");
        Assert.Equal("keep"u8.ToArray(), _files.Files[unrelated]);
        Assert.Equal(
            new[] { "20261117T220002000Z", "20261117T220003000Z", "20261117T220004000Z" },
            copies.Select(c => Path.GetFileName(c)["settings.cfg.corrupt-".Length..]));
        Assert.Equal("bad 4", Encoding.UTF8.GetString(_files.Files[copies[^1]]));
        Assert.True(_files.Exists(path));
    }

    [Fact]
    public void A_corrupt_copy_collision_does_not_overwrite_an_earlier_original()
    {
        string path = Path.Combine(Dir, HistoryStore.FileName);
        _files.Files[path] = "first"u8.ToArray();
        Assert.True(CorruptCopies.TryPreserve(_files, path, Now));
        _files.Files[path] = "second"u8.ToArray();

        var store = new HistoryStore(_files, Dir, () => Now);
        HistoryLoadResult loaded = store.Load();

        Assert.False(store.Save(loaded.History).Saved);
        Assert.Equal("second"u8.ToArray(), _files.Files[path]);
        Assert.Equal("first"u8.ToArray(), _files.Files[path + ".corrupt-20261117T220000000Z"]);
    }

    [Fact]
    public void A_clock_rollback_cannot_report_success_for_an_immediately_pruned_copy()
    {
        string path = Path.Combine(Dir, HistoryStore.FileName);
        _files.Files[path] = "first"u8.ToArray();
        Assert.True(CorruptCopies.TryPreserve(_files, path, Now, keep: 1));
        _files.Files[path] = "second"u8.ToArray();

        Assert.False(CorruptCopies.TryPreserve(_files, path, Now.AddDays(-1), keep: 1));
        Assert.Equal(2, _files.Files.Count);
        Assert.Equal("first"u8.ToArray(), _files.Files[path + ".corrupt-20261117T220000000Z"]);
        Assert.Equal("second"u8.ToArray(), _files.Files[path]);
    }

    [Fact]
    public void A_failed_corrupt_copy_reports_false_and_deletes_nothing()
    {
        string path = Path.Combine(Dir, "settings.cfg");
        _files.Files[path] = Encoding.UTF8.GetBytes("bad");
        _files.Fault = (operation, _) => operation == "copy" ? new UnauthorizedAccessException("denied") : null;

        Assert.False(CorruptCopies.TryPreserve(_files, path, Now));
        Assert.Equal(path, Assert.Single(_files.Files.Keys));
        Assert.DoesNotContain(_files.Operations, o => o.StartsWith("delete", StringComparison.Ordinal));
    }

    [Fact]
    public void A_newer_schema_backup_still_shows_a_valid_main_history_with_writes_disabled()
    {
        string main = Path.Combine(Dir, HistoryStore.FileName);
        byte[] current = HistoryJson.Serialize(new[] { Summaries.Make(1), Summaries.Make(2) });
        byte[] newer = Encoding.UTF8.GetBytes("""{"schemaVersion": 3}""");
        _files.Files[main] = current;
        _files.Files[main + ".bak"] = newer;
        var store = new HistoryStore(_files, Dir, () => Now);

        HistoryLoadResult loaded = store.Load();
        SaveResult saved = store.Save(loaded.History);

        Assert.Equal(HistoryLoadStatus.NewerSchema, loaded.Status);
        Assert.Equal(new long[] { 1, 2 }, loaded.History.Entries.Select(e => e.RoundId));
        Assert.Contains("History is shown", loaded.Message, StringComparison.Ordinal);
        Assert.False(store.WritesEnabled);
        Assert.False(saved.Saved);
        Assert.Equal((current, newer), (_files.Files[main], _files.Files[main + ".bak"]));
        Assert.Equal(2, _files.Files.Count);
    }

    [Fact]
    public void A_failed_replay_move_removes_its_temp_file()
    {
        _files.Fault = (operation, _) => operation == "move" ? new IOException("disk full") : null;
        var archive = new ReplayArchive(_files, Dir);

        SaveResult saved = archive.Save(Driver.Play(5).Replay, 5, Now);

        Assert.Equal(SaveResult.Failed("disk full"), saved);
        Assert.Empty(_files.Files);
        Assert.Contains("delete 20261117T220000000Z-5.json.tmp", _files.Operations);
    }

    [Theory]
    [InlineData(PracticeMode.Static)]
    [InlineData(PracticeMode.Moving)]
    public void Tick_rate_for_a_mode_is_its_presets(PracticeMode mode) =>
        Assert.Equal(RulesetCatalog.PresetFor(mode).TickRate, RulesetCatalog.TickRateFor(mode));

    [Fact]
    public void Custom_configuration_labels_use_the_modes_tick_rate()
    {
        PracticeSummary custom = PracticeSummary.From(Driver.Play(9, PracticeMode.Moving, radius: 40, lifetimeTicks: 180), Now);

        Assert.Equal("Moving · r=40, 1.50 s", DisplayFormat.Configuration(custom));
    }
}
