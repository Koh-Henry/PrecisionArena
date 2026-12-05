using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

public abstract record RankedEvent;

public sealed record TargetSpawnedEvent(int TargetId, int RoundTick, int StartTick, ChaosState State) : RankedEvent;

public sealed record TargetChangedEvent(int TargetId, int TargetTick, ChaosState State) : RankedEvent;

public sealed record ShotDecidedEvent(int Sequence, ShotStatus Status, string? Reason, int TargetId, int Hits, int Misses) : RankedEvent;

/// <summary>AbortReason is the exact ranked abort name, or null when the round completed.</summary>
public sealed record RoundEndedEvent(RoundResult Result, string? AbortReason) : RankedEvent;
