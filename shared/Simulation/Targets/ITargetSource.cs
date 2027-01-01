namespace PrecisionArena.Simulation;

public interface ITargetSource
{
    /// <summary>
    /// Supplies the position, direction and motion seed for a requested spawn.
    /// <see cref="RoundSimulation"/> assigns the actual id and tick, even when a replay
    /// source returns the originally recorded metadata.
    /// </summary>
    TargetSpawn Next(int id, int spawnTick);
}
