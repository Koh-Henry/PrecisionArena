using System;
using System.IO;
using System.Threading;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>Ranked round records for store tests, made from the committed fixtures.</summary>
public static class StoreRecords
{
    private static long _lastRoundId = 1_000_000;

    /// <summary>The fixture unchanged, so it audits clean. Its round id is fixed: store it once per database.</summary>
    public static RankedRoundRecord Genuine(bool completed = true) =>
        Read(completed ? "completed_with_charges" : "aborted_in_countdown");

    /// <summary>A fresh round id, this player and this result, on RankedBoard.CurrentId. It does not audit clean.</summary>
    public static RankedRoundRecord Completed(ulong steamId, int score, int misses)
    {
        RankedRoundRecord record = Fresh(Genuine(), steamId);
        return record with
        {
            Replay = record.Replay with { Result = record.Replay.Result with { Score = score, Misses = misses } },
        };
    }

    public static RankedRoundRecord Aborted(ulong steamId) => Fresh(Genuine(completed: false), steamId);

    private static RankedRoundRecord Fresh(RankedRoundRecord record, ulong steamId) => record with
    {
        Envelope = record.Envelope with
        {
            RoundId = Interlocked.Increment(ref _lastRoundId),
            SteamId = steamId,
            BoardId = RankedBoard.CurrentId,
        },
    };

    private static RankedRoundRecord Read(string name) => RankedRecordSerializer.Deserialize(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "ranked_rounds", name + ".json")));
}
