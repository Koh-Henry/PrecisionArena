using System.Collections.Generic;

namespace PrecisionArena.Protocol;

public sealed record VisibleTargetDto
{
    public required int Id { get; init; }
    public required int Cx { get; init; }
    public required int Cy { get; init; }
    public required int Radius { get; init; }
}

/// <summary>No seed and no schedule: the client sees only what is on screen.</summary>
public sealed record SessionSnapshot
{
    public required long RoundId { get; init; }
    public required string State { get; init; }
    public required int Tick { get; init; }
    public required long SnapshotId { get; init; }
    public required string RulesHash { get; init; }
    public required IReadOnlyList<VisibleTargetDto> Targets { get; init; }
    public required int Hits { get; init; }
    public required int Misses { get; init; }
    public required int Expired { get; init; }
}

public sealed record SessionResultDto
{
    public required long RoundId { get; init; }
    public required string Origin { get; init; }
    public required string Terminal { get; init; }
    public required string? AbortReason { get; init; }
    public required string RulesHash { get; init; }
    public required int RulesetVersion { get; init; }
    public required int SimulationVersion { get; init; }
    public required int ProtocolVersion { get; init; }
    public required int Hits { get; init; }
    public required int Misses { get; init; }
    public required int Expired { get; init; }
    public required int Rejected { get; init; }
    public required int Score { get; init; }
    public required int AccuracyBasisPoints { get; init; }
    public required int? MedianAcquisitionTicks { get; init; }
    public required long? MeanAcquisitionTicksX1000 { get; init; }
}

public sealed record SessionError
{
    public required string Code { get; init; }
    public required string Message { get; init; }
}
