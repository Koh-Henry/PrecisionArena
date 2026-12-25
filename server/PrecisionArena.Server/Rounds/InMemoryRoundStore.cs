using System;
using System.Collections.Generic;
using System.Threading;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

/// <summary>Thread-safe fixture for inspecting finished rounds without standings.</summary>
public sealed class InMemoryRoundStore : IRoundStore
{
    private readonly Lock _gate = new();
    private readonly List<RankedRoundRecord> _records = new();

    public Admission CheckIn(ulong steamId, DateTimeOffset now) => new(false, null);
    public Admission? CheckIn(ulong steamId, DateTimeOffset now, Func<bool> canAdmit) =>
        canAdmit() ? CheckIn(steamId, now) : null;

    public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            _records.Add(record);
        }

        return new SaveReceipt(false, null);
    }

    public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds) => new(RankedBoard.CurrentId, [], null);

    public void Probe() { }

    public IReadOnlyList<RankedRoundRecord> Snapshot()
    {
        lock (_gate)
        {
            return _records.ToArray();
        }
    }
}
