using System.Text.Json.Serialization;

namespace PrecisionArena.Protocol;

/// <summary>Frames the ranked server sends to the game.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(WelcomeMessage), "welcome")]
[JsonDerivedType(typeof(RoundStartingMessage), "roundStarting")]
[JsonDerivedType(typeof(TargetSpawnedMessage), "targetSpawned")]
[JsonDerivedType(typeof(TargetChangedMessage), "targetChanged")]
[JsonDerivedType(typeof(ShotDecidedMessage), "shotDecided")]
[JsonDerivedType(typeof(RoundEndedMessage), "roundEnded")]
[JsonDerivedType(typeof(PingMessage), "ping")]
[JsonDerivedType(typeof(ServerErrorMessage), "error")]
[JsonDerivedType(typeof(ChannelOfferMessage), "channelOffer")]
[JsonDerivedType(typeof(BoundMessage), "bound")]
[JsonDerivedType(typeof(LeaderboardPageMessage), "leaderboardPage")]
[JsonDerivedType(typeof(LeaderboardBusyMessage), "leaderboardBusy")]
public abstract record RankedServerMessage;

/// <summary>Chaos target state in Q8 subunits (as ChaosState without its timer).</summary>
public sealed record ChaosStateDto
{
    public required long X { get; init; }
    public required long Y { get; init; }
    public required long Vx { get; init; }
    public required long Vy { get; init; }
    public required long Dx { get; init; }
    public required long Dy { get; init; }
}

public sealed record TimingRulesDto
{
    public required int Version { get; init; }
    public required int RenderMarginTicks { get; init; }
    public required int JitterTicks { get; init; }
    public required int CapTicks { get; init; }
    public required int MaxAgeTicks { get; init; }
    public required int PingIntervalMs { get; init; }
    public required int PingWindow { get; init; }
}

public sealed record BestEntryDto
{
    public required int Score { get; init; }
    public required int Misses { get; init; }
    public required int Rank { get; init; }
}

public sealed record WelcomeMessage : RankedServerMessage
{
    public required ulong SteamId { get; init; }
    public required string ServerVersion { get; init; }
    public required string BoardId { get; init; }
    public required TimingRulesDto Timing { get; init; }
    public required BestEntryDto? Best { get; init; }
}

public sealed record RoundStartingMessage : RankedServerMessage
{
    public required long RoundId { get; init; }
    public required int CountdownMs { get; init; }
    public required string RulesHash { get; init; }
}

public sealed record TargetSpawnedMessage : RankedServerMessage
{
    public required long RoundId { get; init; }
    public required int TargetId { get; init; }
    public required int RoundTick { get; init; }
    public required int StartTick { get; init; }
    public required ChaosStateDto State { get; init; }
}

public sealed record TargetChangedMessage : RankedServerMessage
{
    public required long RoundId { get; init; }
    public required int TargetId { get; init; }
    public required int TargetTick { get; init; }
    public required ChaosStateDto State { get; init; }
}

public sealed record ShotDecidedMessage : RankedServerMessage
{
    public required long RoundId { get; init; }
    public required int Sequence { get; init; }
    public required string Status { get; init; }
    public required string? Reason { get; init; }
    public required int TargetId { get; init; }
    public required int Hits { get; init; }
    public required int Misses { get; init; }
}

public sealed record RoundEndedMessage : RankedServerMessage
{
    public required long RoundId { get; init; }
    public required string Terminal { get; init; }
    public required string? AbortReason { get; init; }
    public required int Score { get; init; }
    public required int Hits { get; init; }
    public required int Misses { get; init; }
    public required int Expired { get; init; }
    public required int Rejected { get; init; }
    public required int AccuracyBasisPoints { get; init; }
    public required int? MedianAcquisitionTicks { get; init; }
    public required long? MeanAcquisitionTicksX1000 { get; init; }
    public required bool NewBest { get; init; }
    public required int? Rank { get; init; }
}

public sealed record PingMessage : RankedServerMessage
{
    public required long PingId { get; init; }
    public required int RttMs { get; init; }
}

public sealed record ServerErrorMessage : RankedServerMessage
{
    public required string Code { get; init; }
    public required string Message { get; init; }
}

/// <summary>Offers the UDP round channel after <c>welcome</c>; always sent over WSS.</summary>
public sealed record ChannelOfferMessage : RankedServerMessage
{
    public required int Port { get; init; }

    /// <summary>Single-use, 64 lowercase hex characters.</summary>
    public required string Token { get; init; }
}

/// <summary>Answers a successful <c>bind</c> on the channel.</summary>
public sealed record BoundMessage : RankedServerMessage;

public sealed record LeaderboardEntryDto
{
    public required int Rank { get; init; }
    public required ulong SteamId { get; init; }
    public required int Score { get; init; }
    public required int Misses { get; init; }
    public required string AchievedUtc { get; init; }
}

public sealed record LeaderboardPageMessage : RankedServerMessage
{
    public required int RequestId { get; init; }
    public required string Kind { get; init; }
    public required string BoardId { get; init; }
    public required int Page { get; init; }
    public required bool Last { get; init; }
    public required LeaderboardEntryDto[] Entries { get; init; }
    public required LeaderboardEntryDto? YourEntry { get; init; }
}

public sealed record LeaderboardBusyMessage : RankedServerMessage
{
    public required int RequestId { get; init; }
}
