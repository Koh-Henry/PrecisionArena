using PrecisionArena.Simulation;

namespace PrecisionArena.Simulation.Tests;

internal static partial class TestSupport
{
    public static RoundSimulation NewStatic(out FixedTargetSource source)
    {
        source = new FixedTargetSource(CenterX, CenterY);
        return new RoundSimulation(Ruleset.StaticClickV1, source);
    }

    public static RoundSimulation NewStatic() => NewStatic(out _);

    public static AcceptedShot HitShot(int sequence, int tick) => new(sequence, tick, CenterX, CenterY);

    public static AcceptedShot MissShot(int sequence, int tick) => new(sequence, tick, MissX, MissY);
}
