using System.Collections.Generic;

namespace PrecisionArena.Protocol.Tests;

internal static class RankedSamples
{
    public static readonly string Hash64 = new('a', 64);

    public static HelloMessage Hello() => new()
    {
        ProtocolVersion = RankedProtocol.Version,
        BuildId = "build-1",
        ProtectionStatus = "none",
        SteamId = 76561198000000000UL,
        Ticket = "0a1b2c",
    };

    public static ShotMessage Shot() => new() { RoundId = 1, Sequence = 0, TargetId = 2, TargetTick = 100, X = 100, Y = 30000 };

    public static StopRoundMessage Stop() => new() { RoundId = 1, Reason = RankedStopReasons.Menu };

    public static PongMessage Pong() => new() { PingId = 3 };

    public static ChaosStateDto State() => new() { X = 1000, Y = 7000000, Vx = -5, Vy = 6, Dx = 1, Dy = -1 };

    public static TimingRulesDto Timing() => new()
    {
        Version = 1,
        RenderMarginTicks = 2,
        JitterTicks = 2,
        CapTicks = 18,
        MaxAgeTicks = 60,
        PingIntervalMs = 250,
        PingWindow = 8,
    };

    public static WelcomeMessage Welcome() => new()
    {
        SteamId = 76561198000000000UL,
        ServerVersion = "1.0.0",
        BoardId = "chaos_click_v1",
        Timing = Timing(),
        Best = new BestEntryDto { Score = 100, Misses = 1, Rank = 3 },
    };

    public static RoundStartingMessage Starting() => new() { RoundId = 1, CountdownMs = 3000, RulesHash = Hash64 };

    public static TargetSpawnedMessage Spawned() => new() { RoundId = 1, TargetId = 0, RoundTick = 10, StartTick = 0, State = State() };

    public static TargetChangedMessage Changed() => new() { RoundId = 1, TargetId = 0, TargetTick = 50, State = State() };

    public static ShotDecidedMessage Decided() => new()
    {
        RoundId = 1, Sequence = 0, Status = RankedShotStatuses.Hit, Reason = null, TargetId = 0, Hits = 1, Misses = 0,
    };

    public static RoundEndedMessage Ended() => new()
    {
        RoundId = 1, Terminal = RankedTerminals.Completed, AbortReason = null, Score = 100, Hits = 1, Misses = 0,
        Expired = 0, Rejected = 0, AccuracyBasisPoints = 10000, MedianAcquisitionTicks = 10,
        MeanAcquisitionTicksX1000 = 10000, NewBest = true, Rank = 1,
    };

    public static PingMessage Ping() => new() { PingId = 3, RttMs = 40 };

    public static ServerErrorMessage ServerError() => new() { Code = RankedErrorCodes.Busy, Message = "busy" };

    public static readonly string Token64 = new('b', 64);

    public static BindMessage Bind() => new() { Token = Token64 };

    public static ChannelOfferMessage Offer() => new() { Port = 40000, Token = Token64 };

    public static IEnumerable<object[]> ClientMessages()
    {
        yield return new object[] { Hello() };
        yield return new object[] { new StartRoundMessage() };
        yield return new object[] { Shot() };
        yield return new object[] { Stop() };
        yield return new object[] { Pong() };
        yield return new object[] { Bind() };
    }

    public static IEnumerable<object[]> ServerMessages()
    {
        yield return new object[] { Welcome() };
        yield return new object[] { Welcome() with { Best = null } };
        yield return new object[] { Starting() };
        yield return new object[] { Spawned() };
        yield return new object[] { Changed() };
        yield return new object[] { Decided() };
        yield return new object[] { Decided() with { Status = RankedShotStatuses.Rejected, Reason = "late" } };
        yield return new object[] { Ended() };
        yield return new object[] { Ended() with { Terminal = RankedTerminals.Aborted, AbortReason = "menu", MedianAcquisitionTicks = null, MeanAcquisitionTicksX1000 = null, NewBest = false, Rank = null } };
        yield return new object[] { Ping() };
        yield return new object[] { ServerError() };
        yield return new object[] { Offer() };
        yield return new object[] { new BoundMessage() };
    }
}
