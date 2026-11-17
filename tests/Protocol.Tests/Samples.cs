namespace PrecisionArena.Protocol.Tests;

internal static class Samples
{
    public static ShotRequest Shot() => new()
    {
        RoundId = 1,
        Sequence = 0,
        CallbackTimestampUs = 1000,
        X = 100,
        Y = 30000,
        LastSnapshotId = 0,
    };

    public static PublicRulesetDto Rules() => new()
    {
        RulesetVersion = 1,
        Mode = 0,
        TickRate = 120,
        DurationTicks = 7200,
        TargetRadius = 32,
        LifetimeTicks = 120,
        MoveSpeed = 0,
    };

    public static SessionStartRequest Start() => new()
    {
        SchemaVersion = ProtocolVersion.Current,
        RulesetId = "static_click_v1",
        InputCategory = "mouse",
        CustomRules = null,
    };

    public static SessionStartRequest Custom() => Start() with { RulesetId = "custom_practice", CustomRules = Rules() };

    public static SessionSnapshot Snapshot() => new()
    {
        RoundId = 1,
        State = "Running",
        Tick = 10,
        SnapshotId = 5,
        RulesHash = "ab",
        Targets = [new VisibleTargetDto { Id = 0, Cx = 12288, Cy = 36864, Radius = 32 }],
        Hits = 0,
        Misses = 0,
        Expired = 0,
    };

    public static ShotOutcomeDto Outcome() => new()
    {
        RoundId = 1,
        Sequence = 0,
        AcceptedTick = 10,
        Status = "Hit",
        Reason = null,
        TargetId = 0,
        Hits = 1,
        Misses = 0,
    };

    public static SessionResultDto Result() => new()
    {
        RoundId = 1,
        Origin = "LocalPractice",
        Terminal = "Completed",
        AbortReason = null,
        RulesHash = "ab",
        RulesetVersion = 1,
        SimulationVersion = 1,
        ProtocolVersion = 1,
        Hits = 1,
        Misses = 0,
        Expired = 0,
        Rejected = 0,
        Score = 100,
        AccuracyBasisPoints = 10000,
        MedianAcquisitionTicks = 10,
        MeanAcquisitionTicksX1000 = 10000,
    };

    public static SessionError Error() => new() { Code = "invalid_payload", Message = "bad" };
}
