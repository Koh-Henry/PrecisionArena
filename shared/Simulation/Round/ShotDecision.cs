namespace PrecisionArena.Simulation;

public sealed record ShotDecision(
    int Sequence,
    int Tick,
    int X,
    int Y,
    ShotStatus Status,
    RejectReason? Reason,
    int? TargetId);
