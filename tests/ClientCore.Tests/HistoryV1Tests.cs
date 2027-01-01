using System.Text.Json;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class HistoryV1Tests
{
    [Fact]
    public void Loading_and_saving_v1_keeps_every_entry_and_the_original_backup()
    {
        var files = new MemoryFileStore();
        var store = new HistoryStore(files, "data");
        files.Files[store.MainPath] = Original;

        HistoryLoadResult loaded = store.Load();

        Assert.Equal(HistoryLoadStatus.Loaded, loaded.Status);
        Assert.Collection(loaded.History.Entries,
            s => Assert.Equal((51L, "static", 2, 1, 200), (s.RoundId, s.Mode, s.Hits, s.Misses, s.Score)),
            s => Assert.Equal((52L, "moving", "completed"), (s.RoundId, s.Mode, s.Terminal)),
            s => Assert.Equal((53L, "moving", "aborted", "menu", 40, 180),
                (s.RoundId, s.Mode, s.Terminal, s.AbortReason, s.TargetRadius, s.LifetimeTicks)));
        Assert.True(store.Save(loaded.History).Saved);
        Assert.Equal(Original, files.Files[store.BackupPath]);
        byte[] rewritten = files.Files[store.MainPath];
        using JsonDocument document = JsonDocument.Parse(rewritten);
        Assert.Equal(2, document.RootElement.GetProperty("schemaVersion").GetInt32());
        HistoryParse parsed = HistoryJson.Parse(rewritten);
        Assert.Equal(HistoryParseKind.Valid, parsed.Kind);
        Assert.Equal(loaded.History.Entries, parsed.Summaries);
    }

    // Output of the v1 writer and Driver.Play at 5453298 for static, moving and aborted custom practice.
    private static byte[] Original => """
        {
          "schemaVersion": 1,
          "summaries": [
            {
              "roundId": 51,
              "recordedAtUtc": "1970-01-01T00:00:00.0000000Z",
              "origin": "LocalPractice",
              "terminal": "completed",
              "abortReason": null,
              "abortDetail": null,
              "rulesetId": "static_click_v1",
              "mode": "static",
              "rulesHash": "ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c",
              "rulesetVersion": 1,
              "simulationVersion": 1,
              "inputCategory": "mouse",
              "targetRadius": 32,
              "lifetimeTicks": 120,
              "hits": 2,
              "misses": 1,
              "expired": 59,
              "rejected": 0,
              "score": 200,
              "accuracyBasisPoints": 6666,
              "medianAcquisitionTicks": 9,
              "meanAcquisitionTicksX1000": 9500
            },
            {
              "roundId": 52,
              "recordedAtUtc": "1970-01-01T00:01:00.0000000Z",
              "origin": "LocalPractice",
              "terminal": "completed",
              "abortReason": null,
              "abortDetail": null,
              "rulesetId": "moving_click_v1",
              "mode": "moving",
              "rulesHash": "5f92777218e8c00094c8843123846d74515832f804d9c8c73a2fbf4405a6abc3",
              "rulesetVersion": 1,
              "simulationVersion": 1,
              "inputCategory": "mouse",
              "targetRadius": 32,
              "lifetimeTicks": 120,
              "hits": 1,
              "misses": 0,
              "expired": 59,
              "rejected": 0,
              "score": 100,
              "accuracyBasisPoints": 10000,
              "medianAcquisitionTicks": 10,
              "meanAcquisitionTicksX1000": 10000
            },
            {
              "roundId": 53,
              "recordedAtUtc": "1970-01-01T00:02:00.0000000Z",
              "origin": "LocalPractice",
              "terminal": "aborted",
              "abortReason": "menu",
              "abortDetail": null,
              "rulesetId": "custom_practice",
              "mode": "moving",
              "rulesHash": "b4f85f13bba4fc188f8c9516c609b06698ad7614dc1f782a1878a6b422ef0adb",
              "rulesetVersion": 1,
              "simulationVersion": 1,
              "inputCategory": "mouse",
              "targetRadius": 40,
              "lifetimeTicks": 180,
              "hits": 1,
              "misses": 0,
              "expired": 0,
              "rejected": 0,
              "score": 100,
              "accuracyBasisPoints": 10000,
              "medianAcquisitionTicks": 10,
              "meanAcquisitionTicksX1000": 10000
            }
          ]
        }
        """u8.ToArray();
}
