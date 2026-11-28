using System;
using System.Collections.Generic;
using PrecisionArena.Server;

namespace PrecisionArena.Ranked.TestSupport;

public static class StoredRounds
{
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
