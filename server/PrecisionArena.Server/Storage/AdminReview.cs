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

        // Written after the database closes: a blocked pipe must not hold the snapshot and stall WAL checkpoints.
        var lines = new List<string>();
        var errors = new List<string>();
        long reviewed = 0;
        long flagged = 0;
        long failed = 0;
        using (var db = new RankedDatabase(databasePath).Open(readOnly: true))
        {
            IEnumerable<long> ids = roundId is long single ? [single] : RankableRoundIds(db);
            foreach (long id in ids)
            {
                var mismatches = StoredAudit.Check(db, id, out var record);
                if (record is null || mismatches.Count > 0)
                {
                    failed++;
                    errors.Add($"round={id} mismatches={string.Join(',', mismatches)}");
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

                lines.Add($"round={id} steam={record.Envelope.SteamId} hits={report.Hits} fastHits={report.FastHits} " +
                    $"timingSpread={Percent(report.TimingSpreadPercent)} centerOffset={Percent(report.CenterOffsetPercent)} " +
                    $"flags={(report.Flags.Count > 0 ? string.Join(',', report.Flags) : "none")}");
            }
        }

        errors.ForEach(error.WriteLine);
        lines.ForEach(output.WriteLine);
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
