namespace PrecisionArena.Simulation;

public interface ITargetSource
{
    /// <summary>Produces the target with the given id, spawned at spawnTick.</summary>
    TargetSpawn Next(int id, int spawnTick);
}
