using System;
using System.Collections.Generic;
using PrecisionArena.Simulation;

namespace PrecisionArena.Simulation.Tests;

/// <summary>Test-only target source that places targets at known positions. Repeats its last entry when it runs out.</summary>
internal sealed class FixedTargetSource : ITargetSource
{
    private readonly IReadOnlyList<(int Cx, int Cy, int Dir)> _spawns;

    public FixedTargetSource(int cx, int cy, int dir = 1)
        : this(new[] { (cx, cy, dir) })
    {
    }

    public FixedTargetSource(IReadOnlyList<(int Cx, int Cy, int Dir)> spawns)
    {
        if (spawns.Count == 0)
        {
            throw new ArgumentException("At least one spawn is required.", nameof(spawns));
        }

        _spawns = spawns;
    }

    /// <summary>Every Next call, in order, so tests can assert spawn timing.</summary>
    public List<(int Id, int SpawnTick)> Calls { get; } = new();

    public TargetSpawn Next(int id, int spawnTick)
    {
        Calls.Add((id, spawnTick));
        var s = _spawns[Math.Min(id, _spawns.Count - 1)];
        return new TargetSpawn(id, spawnTick, s.Cx, s.Cy, s.Dir);
    }
}

internal static partial class TestSupport
{
    // A legal target centre for radius 16..64, and a playable point that is outside every legal target.
    public const int CenterX = 100_000;
    public const int CenterY = 100_000;
    public const int MissX = 0;
    public const int MissY = 24_576;
}
