namespace PrecisionArena.Simulation;

public readonly record struct TargetSpawn(int Id, int SpawnTick, int Cx, int Cy, int Dir, ulong MotionSeed = 0);
