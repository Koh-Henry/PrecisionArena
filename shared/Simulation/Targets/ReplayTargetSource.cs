using System;
using System.Collections.Generic;

namespace PrecisionArena.Simulation;

/// <summary>Replays recorded targets by id. Throws InvalidOperationException when it runs out.</summary>
public sealed class ReplayTargetSource : ITargetSource
{
    private readonly IReadOnlyList<TargetSpawn> _spawns;

    public ReplayTargetSource(IReadOnlyList<TargetSpawn> spawns)
    {
        ArgumentNullException.ThrowIfNull(spawns);
        _spawns = spawns;
    }

    public TargetSpawn Next(int id, int spawnTick)
    {
        if (id < 0 || id >= _spawns.Count)
        {
            throw new InvalidOperationException($"Replay target source exhausted at id {id}.");
        }

        return _spawns[id];
    }
}
