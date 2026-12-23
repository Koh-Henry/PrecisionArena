using System;
using System.Collections.Generic;
using PrecisionArena.Ranked;

namespace PrecisionArena.Ranked.TestSupport;

public static class StoredRounds
{
    /// <summary>
    /// Every audit mismatch of every stored round, each prefixed with its round id, and a line when fewer than
    /// <paramref name="expected"/> are stored: empty when at least that many are there and all of them audit clean.
    /// </summary>
    public static IReadOnlyList<string> AuditFailures(TestStore store, int expected = 1)
    {
        ArgumentNullException.ThrowIfNull(store);
        var failures = new List<string>();
        var rows = store.StoredRows();
        foreach (var (row, sha256, gzip) in rows)
        {
            foreach (string mismatch in StoredRoundAudit.Verify(row, sha256, gzip).Mismatches)
            {
                failures.Add($"round {row.RoundId}: {mismatch}");
            }
        }

        if (rows.Count < expected)
        {
            failures.Add($"expected {expected} stored rounds, found {rows.Count}");
        }

        return failures;
    }
}
