using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PrecisionArena.Simulation;

/// <summary>MotionSeed is present only for Chaos targets and is written as a decimal string.</summary>
public sealed record ReplayTarget(
    int Id,
    int SpawnTick,
    int Cx,
    int Cy,
    int Dir,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ulong? MotionSeed = null);

public sealed record ReplayShot(
    int Sequence,
    int Tick,
    int X,
    int Y,
    ShotStatus Status,
    RejectReason? Reason,
    int? TargetId);

public sealed record ReplayTerminal(RoundState State, AbortReason? AbortReason, int Tick);

public sealed record ReplayResult(
    int Hits,
    int Misses,
    int Expired,
    int Rejected,
    int Score,
    int AccuracyBasisPoints,
    int? MedianAcquisitionTicks,
    long? MeanAcquisitionTicksX1000);

public sealed record ReplayRecord(
    int ReplaySchemaVersion,
    int RulesetVersion,
    int SimulationVersion,
    int GeneratorVersion,
    int ArithmeticVersion,
    string RulesetHash,
    Ruleset Ruleset,
    ulong? Seed,
    IReadOnlyList<ReplayTarget> Targets,
    IReadOnlyList<ReplayShot> Shots,
    ReplayTerminal Terminal,
    ReplayResult Result);
