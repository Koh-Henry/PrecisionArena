using System;
using System.Collections.Generic;

namespace PrecisionArena.Simulation;

/// <summary>
/// Uses the requested id as a list index and returns the recorded spawn unchanged,
/// even if its tick differs from the requested one.
/// </summary>
public sealed class ReplayTargetSource : ITargetSource
{
    private readonly IReadOnlyList<TargetSpawn> _spawns;

    public ReplayTargetSource(IReadOnlyList<TargetSpawn> spawns)
    {
        ArgumentNullException.ThrowIfNull(spawns);
        _spawns = spawns;
    }

    /// <exception cref="InvalidOperationException">There is no recorded target at this index.</exception>
    public TargetSpawn Next(int id, int spawnTick)
    {
        if (id < 0 || id >= _spawns.Count)
        {
            throw new InvalidOperationException($"Replay target source exhausted at id {id}.");
        }

        return _spawns[id];
    }
}
