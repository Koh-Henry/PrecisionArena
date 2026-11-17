namespace PrecisionArena.Protocol;

/// <summary>Coordinates are int subunits.</summary>
public sealed record ShotRequest
{
    public required long RoundId { get; init; }
    public required int Sequence { get; init; }
    public required long CallbackTimestampUs { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    public required long LastSnapshotId { get; init; }
}

public sealed record ShotOutcomeDto
{
    public required long RoundId { get; init; }
    public required int Sequence { get; init; }
    public required int AcceptedTick { get; init; }
    public required string Status { get; init; }
    public required string? Reason { get; init; }
    public required int? TargetId { get; init; }
    public required int Hits { get; init; }
    public required int Misses { get; init; }
}
