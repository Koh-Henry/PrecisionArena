namespace PrecisionArena.Simulation;

public sealed record Ruleset(
    int RulesetVersion,
    TargetMode Mode,
    int TickRate,
    int DurationTicks,
    int TargetRadius,
    int LifetimeTicks,
    int MoveSpeed)
{
    public static Ruleset StaticClickV1 { get; } = new(1, TargetMode.Static, 120, 7200, 32, 120, 0);

    public static Ruleset MovingClickV1 { get; } = new(1, TargetMode.Moving, 120, 7200, 32, 120, 240);

    public static Ruleset MovingAnyClickV1 { get; } = new(1, TargetMode.MovingAny, 120, 7200, 32, 120, 240);

    public static Ruleset ChaosClickV1 { get; } = new(1, TargetMode.Chaos, 120, 7200, 32, 7200, 720);
}
