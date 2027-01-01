using System.Collections.Generic;
using PrecisionArena.Simulation;

namespace PrecisionArena.Simulation.Tests;

internal sealed class FixedTargetSource(int cx, int cy, int dir = 1) : ITargetSource
{
    public List<(int Id, int SpawnTick)> Calls { get; } = new();

    public TargetSpawn Next(int id, int spawnTick)
    {
        Calls.Add((id, spawnTick));
        return new TargetSpawn(id, spawnTick, cx, cy, dir);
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
