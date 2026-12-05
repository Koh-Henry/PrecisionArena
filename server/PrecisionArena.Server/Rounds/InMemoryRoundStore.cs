using System;
using System.Collections.Generic;
using System.Threading;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

/// <summary>Keeps finished rounds in memory. Thread-safe: every connection saves from its own thread.</summary>
public sealed class InMemoryRoundStore : IRoundStore
{
    private readonly Lock _gate = new();
    private readonly List<RankedRoundRecord> _records = new();

    public void Save(RankedRoundRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            _records.Add(record);
        }
    }

    public IReadOnlyList<RankedRoundRecord> Snapshot()
    {
        lock (_gate)
        {
            return _records.ToArray();
        }
    }
}
