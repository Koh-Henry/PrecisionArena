using System;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;

namespace PrecisionArena.Server;

/// <summary>The messages a ranked round sends the game: one for each round event, plus the round's start.</summary>
public static class RoundMessages
{
    public static RankedServerMessage ToMessage(long roundId, RankedEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e switch
        {
            TargetSpawnedEvent s => new TargetSpawnedMessage
            {
                RoundId = roundId,
                TargetId = s.TargetId,
                RoundTick = s.RoundTick,
                StartTick = s.StartTick,
                State = ToDto(s.State),
            },
            TargetChangedEvent c => new TargetChangedMessage
            {
                RoundId = roundId,
                TargetId = c.TargetId,
                TargetTick = c.TargetTick,
                State = ToDto(c.State),
            },
            ShotDecidedEvent d => new ShotDecidedMessage
            {
                RoundId = roundId,
                Sequence = d.Sequence,
                Status = Status(d.Status),
                Reason = d.Reason,
                TargetId = d.TargetId,
                Hits = d.Hits,
                Misses = d.Misses,
            },
            RoundEndedEvent r => Ended(roundId, r),
            _ => throw new ArgumentException($"No message maps {e.GetType().Name}.", nameof(e)),
        };
    }

    /// <summary>The state without its timer, which only the server's motion uses.</summary>
    public static ChaosStateDto ToDto(ChaosState s) =>
        new() { X = s.XQ8, Y = s.YQ8, Vx = s.VxQ8, Vy = s.VyQ8, Dx = s.DxQ8, Dy = s.DyQ8 };

    public static RoundStartingMessage Starting(long roundId) => new()
    {
        RoundId = roundId,
        CountdownMs = (int)(RankedRound.CountdownUs / 1000),
        RulesHash = RankedRound.RulesHash,
    };

    private static string Status(ShotStatus status) => status switch
    {
        ShotStatus.Hit => RankedShotStatuses.Hit,
        ShotStatus.Miss => RankedShotStatuses.Miss,
        ShotStatus.Rejected => RankedShotStatuses.Rejected,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown shot status."),
    };

    /// <summary>Only a committed save can supply official standings.</summary>
    public static RoundEndedMessage Settled(long roundId, RoundEndedEvent ended, SaveReceipt receipt) =>
        Ended(roundId, ended) with { NewBest = receipt.NewBest, Rank = receipt.Rank };

    /// <summary>The abort reason is the round's exact ranked name.</summary>
    private static RoundEndedMessage Ended(long roundId, RoundEndedEvent e)
    {
        RoundResult r = e.Result;
        return new RoundEndedMessage
        {
            RoundId = roundId,
            Terminal = r.Terminal switch
            {
                RoundState.Completed => RankedTerminals.Completed,
                RoundState.Aborted => RankedTerminals.Aborted,
                _ => throw new ArgumentException($"A round that ended cannot be {r.Terminal}.", nameof(e)),
            },
            AbortReason = e.AbortReason,
            Score = r.Score,
            Hits = r.Hits,
            Misses = r.Misses,
            Expired = r.Expired,
            Rejected = r.Rejected,
            AccuracyBasisPoints = r.AccuracyBasisPoints,
            MedianAcquisitionTicks = r.MedianAcquisitionTicks,
            MeanAcquisitionTicksX1000 = r.MeanAcquisitionTicksX1000,
            NewBest = false,
            Rank = null,
        };
    }
}
