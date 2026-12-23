using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace PrecisionArena.Protocol;

/// <summary>Frames the game sends to the ranked server.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(StartRoundMessage), "startRound")]
[JsonDerivedType(typeof(ShotMessage), "shot")]
[JsonDerivedType(typeof(StopRoundMessage), "stopRound")]
[JsonDerivedType(typeof(PongMessage), "pong")]
[JsonDerivedType(typeof(BindMessage), "bind")]
[JsonDerivedType(typeof(LeaderboardMessage), "leaderboard")]
public abstract record RankedClientMessage;

public sealed record HelloMessage : RankedClientMessage
{
    public required int ProtocolVersion { get; init; }
    public required string BuildId { get; init; }
    public required string ProtectionStatus { get; init; }
    public required ulong SteamId { get; init; }

    /// <summary>Lowercase hex.</summary>
    public required string Ticket { get; init; }
}

public sealed record StartRoundMessage : RankedClientMessage;

public sealed record ShotMessage : RankedClientMessage
{
    public required long RoundId { get; init; }
    public required int Sequence { get; init; }
    public required int TargetId { get; init; }
    public required int TargetTick { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
}

public sealed record StopRoundMessage : RankedClientMessage
{
    public required long RoundId { get; init; }
    public required string Reason { get; init; }
}

public sealed record PongMessage : RankedClientMessage
{
    public required long PingId { get; init; }
}

/// <summary>Binds the connection to its round channel with the token from <c>channelOffer</c>.</summary>
public sealed record BindMessage : RankedClientMessage
{
    /// <summary>64 lowercase hex characters.</summary>
    public required string Token { get; init; }
}

/// <summary>Asks for one page of the board. Lobby only, and always over WSS.</summary>
public sealed record LeaderboardMessage : RankedClientMessage
{
    public required int RequestId { get; init; }
    public required string Kind { get; init; }
    public required int Offset { get; init; }
    public required IReadOnlyList<ulong> FriendIds { get; init; }
}
