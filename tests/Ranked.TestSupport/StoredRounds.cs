using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

public static class StoredRounds
{
    /// <summary>Seed tied scores in insertion order, keeping the shot claims tied to their new round.</summary>
    public static void SeedTiedScores(IRoundStore store, IReadOnlyList<ulong> players, DateTimeOffset now)
    {
        var fixture = RankedRecordSerializer.Deserialize(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "fixtures", "ranked_rounds", "completed_with_charges.json")));
        for (int i = 0; i < players.Count; i++)
        {
            long id = i + 1;
            var envelope = fixture.Envelope with
            {
                SteamId = players[i],
                RoundId = id,
                Shots = fixture.Envelope.Shots.Select(shot => shot with { ClaimedRoundId = id }).ToArray(),
            };
            var record = fixture with { Envelope = envelope };
            var audit = RankedAudit.Verify(record);
            if (!audit.Passed)
            {
                throw new InvalidOperationException($"Invalid seed round {id}: {string.Join(", ", audit.Mismatches)}");
            }

            store.CheckIn(players[i], now, static () => true);
            store.Save(record, now);
        }
    }

    /// <summary>After a committed end, the expected round must already be the only record.</summary>
    public static RankedRoundRecord Single(InMemoryRoundStore roundStore, long expectedId)
    {
        var records = roundStore.Snapshot();
        if (records.Count != 1 || records[0].Envelope.RoundId != expectedId)
        {
            throw new InvalidOperationException($"Expected only round {expectedId}, found [{string.Join(", ", records.Select(r => r.Envelope.RoundId))}].");
        }

        return records[0];
    }

    /// <summary>Disconnects have no committed end message to wait on. The store is append-only.</summary>
    public static async Task<RankedRoundRecord> WaitForSingleAsync(InMemoryRoundStore roundStore, long expectedId, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (roundStore.Snapshot().Count == 0 && watch.Elapsed < timeout)
        {
            await Task.Delay(10);
        }

        return Single(roundStore, expectedId);
    }

    /// <summary>Every audit mismatch of every stored round, each prefixed with its round id: empty when all of them audit clean.</summary>
    public static IReadOnlyList<string> AuditFailures(InMemoryRoundStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var failures = new List<string>();
        foreach (RankedRoundRecord record in store.Snapshot())
        {
            foreach (string mismatch in RankedAudit.Verify(record).Mismatches)
            {
                failures.Add($"round {record.Envelope.RoundId}: {mismatch}");
            }
        }

        return failures;
    }
}
