using System.Collections.Generic;

namespace PrecisionArena.Simulation;

public sealed record ReplayTarget(int Id, int SpawnTick, int Cx, int Cy, int Dir);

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
