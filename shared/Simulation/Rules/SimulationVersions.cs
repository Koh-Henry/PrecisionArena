namespace PrecisionArena.Simulation;

public static class SimulationVersions
{
    public const int RulesetVersion = 1;
    public const int SimulationVersion = 1;
    public const int GeneratorVersion = 1;
    public const int ArithmeticVersion = 1;
    /// <summary>The newest replay schema. Schema 2 adds the MovingAny and Chaos modes.</summary>
    public const int ReplaySchemaVersion = 2;

    /// <summary>The schema a replay of this mode is written with, so Static and Moving replays stay schema 1.</summary>
    public static int ReplaySchemaFor(TargetMode mode) =>
        mode is TargetMode.Static or TargetMode.Moving ? 1 : 2;
}
