using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

public sealed record RankedEndWait(long BeganUs, int PingCount);

public sealed record RankedTargetRecord(int TargetId, int RoundTick, int StartTick, long SpawnUs)
{
    // The RTT window can change between entering Ending and receiving the last shot.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RankedEndWait? EndWait { get; init; }
}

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
    int Charge)
{
    // Omitted when the receipt already advances the round to the processing time.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? HandledUs { get; init; }
}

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
    public const int CurrentFormatVersion = 3;

    public bool IsSupportedFormat() => FormatVersion is 2 or CurrentFormatVersion;
}

public sealed record RankedRoundRecord(ReplayRecord Replay, RankedEnvelope Envelope)
{
    // Several ranked reasons map to Failure in the simulation. Both representations must agree.
    public string? TerminalName()
    {
        var end = Envelope.End;
        var terminal = Replay.Terminal;
        if (end.Terminal != terminal.State)
            return null;

        return terminal.State switch
        {
            RoundState.Completed when end.AbortReason is null && terminal.AbortReason is null => "completed",
            RoundState.Aborted when Array.Exists(Enum.GetValues<RankedAbortReason>(),
                reason => RankedRound.Name(reason) == end.AbortReason
                    && RankedRound.ToSimulation(reason) == terminal.AbortReason) => "aborted",
            _ => null,
        };
    }
}
