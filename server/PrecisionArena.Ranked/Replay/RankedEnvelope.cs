using System.Collections.Generic;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

public sealed record RankedTargetRecord(int TargetId, int RoundTick, int StartTick, long SpawnUs);

public sealed record RankedShotRecord(
    int Sequence,
    long ClaimedRoundId,
    int TargetId,
    int TargetTick,
    int X,
    int Y,
    long ArrivalUs,
    int? ServerClock,
    int? Age,
    int? Window,
    int PingCount,
    bool Passed,
    string? Reason,
    int? RoundTick,
    int Charge);

public sealed record RankedEndRecord(RoundState Terminal, string? AbortReason, long AtUs);

public sealed record RankedEnvelope(
    int FormatVersion,
    long RoundId,
    ulong SteamId,
    string BoardId,
    string RoundKey,
    int GeneratorVersion,
    TimingRules Timing,
    ClientClaims Claims,
    string Transport,
    IReadOnlyList<PingSample> Pings,
    IReadOnlyList<RankedTargetRecord> Targets,
    IReadOnlyList<RankedShotRecord> Shots,
    RankedEndRecord End)
{
    public const int CurrentFormatVersion = 2;
}

public sealed record RankedRoundRecord(ReplayRecord Replay, RankedEnvelope Envelope);
