using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;
using PrecisionArena.Server;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class RoundMessagesTests
{
    private static readonly ChaosState State = new(1_000_000, 9_000_000, 100, -200, 300, -400, 17);
    private static readonly ChaosStateDto StateDto = new() { X = 1_000_000, Y = 9_000_000, Vx = 100, Vy = -200, Dx = 300, Dy = -400 };
    private static readonly RoundResult Aborted = new(RoundState.Aborted, AbortReason.Failure, 950, 7, 3, 1, 2, 5, 7000, 45, 46_500);
    private static readonly RoundResult Completed = new(RoundState.Completed, null, 7200, 60, 9, 4, 0, 51, 8696, 52, 53_250);

    [Fact]
    public void Target_spawned_maps_every_field()
    {
        var s = new ChaosState(1_000_000, 9_000_000, 100, -200, 300, -400, 17);
        Assert.Equal(new TargetSpawnedMessage { RoundId = 9, TargetId = 3, RoundTick = 120, StartTick = 4,
                State = new ChaosStateDto { X = 1_000_000, Y = 9_000_000, Vx = 100, Vy = -200, Dx = 300, Dy = -400 } },
            RoundMessages.ToMessage(9, new TargetSpawnedEvent(3, 120, 4, s)));
    }

    [Fact]
    public void Target_changed_maps_every_field()
    {
        Assert.Equal(new TargetChangedMessage { RoundId = 9, TargetId = 3, TargetTick = 47, State = StateDto },
            RoundMessages.ToMessage(9, new TargetChangedEvent(3, 47, State)));
    }

    [Theory]
    [InlineData(ShotStatus.Hit, null, "hit", null)]
    [InlineData(ShotStatus.Miss, null, "miss", null)]
    [InlineData(ShotStatus.Rejected, "late", "rejected", "late")]
    public void Shot_decisions_use_camelCase_statuses_and_reasons(ShotStatus status, string? reason, string wireStatus, string? wireReason)
    {
        Assert.Equal(new ShotDecidedMessage { RoundId = 9, Sequence = 12, Status = wireStatus, Reason = wireReason, TargetId = 3, Hits = 5, Misses = 2 },
            RoundMessages.ToMessage(9, new ShotDecidedEvent(12, status, reason, 3, 5, 2)));
    }

    [Fact]
    public void A_terminal_event_cannot_be_posted_without_a_save_receipt()
    {
        var ended = new RoundEndedEvent(Completed, null);
        Assert.Throws<ArgumentException>(() => RoundMessages.ToMessage(9, ended));
        Assert.Throws<ArgumentNullException>(() => RoundMessages.Settled(9, ended, null!));
    }

    [Fact]
    public void Round_end_maps_the_result_and_the_exact_abort_reason()
    {
        Assert.Equal(new RoundEndedMessage
            {
                RoundId = 9,
                Terminal = "aborted",
                AbortReason = "connectionLost",
                Score = 5,
                Hits = 7,
                Misses = 3,
                Expired = 1,
                Rejected = 2,
                AccuracyBasisPoints = 7000,
                MedianAcquisitionTicks = 45,
                MeanAcquisitionTicksX1000 = 46_500,
                NewBest = false,
                Rank = null,
            },
            RoundMessages.Settled(9, new RoundEndedEvent(Aborted, "connectionLost"), new SaveReceipt(false, null)));
    }

    [Fact]
    public void A_completed_round_end_has_no_abort_reason()
    {
        var message = RoundMessages.Settled(9, new RoundEndedEvent(Completed, null), new SaveReceipt(false, 12));

        Assert.Equal(("completed", null, 51, 60, 9, 4, 0), (message.Terminal, message.AbortReason, message.Score, message.Hits,
            message.Misses, message.Expired, message.Rejected));
        Assert.Equal((8696, 52, 53_250L, false, 12), (message.AccuracyBasisPoints, message.MedianAcquisitionTicks,
            message.MeanAcquisitionTicksX1000, message.NewBest, message.Rank));
    }

    [Fact]
    public void Settled_result_includes_the_committed_rank_and_best_flag()
    {
        var message = RoundMessages.Settled(9, new RoundEndedEvent(Completed, null), new SaveReceipt(true, 7));

        Assert.Equal((9L, "completed", 51, true, 7), (message.RoundId, message.Terminal, message.Score, message.NewBest, message.Rank));
        Assert.Null(RankedPayloadLimits.Validate(message));
    }

    [Fact]
    public void Starting_names_the_countdown_and_the_rules_hash()
    {
        Assert.Equal(new RoundStartingMessage { RoundId = 9, CountdownMs = 3000, RulesHash = RankedRound.RulesHash },
            RoundMessages.Starting(9));
    }

    [Fact]
    public void Every_mapped_message_passes_the_payload_limits()
    {
        var messages = new List<RankedServerMessage>
        {
            RoundMessages.Starting(9),
            RoundMessages.ToMessage(9, new TargetSpawnedEvent(3, 120, 4, State)),
            RoundMessages.ToMessage(9, new TargetChangedEvent(3, 47, State)),
            RoundMessages.ToMessage(9, new ShotDecidedEvent(12, ShotStatus.Hit, null, 3, 5, 2)),
            RoundMessages.ToMessage(9, new ShotDecidedEvent(12, ShotStatus.Miss, null, 3, 5, 2)),
            RoundMessages.ToMessage(9, new ShotDecidedEvent(12, ShotStatus.Rejected, "late", 3, 5, 2)),
            RoundMessages.Settled(9, new RoundEndedEvent(Aborted, "connectionLost"), new SaveReceipt(false, null)),
            RoundMessages.Settled(9, new RoundEndedEvent(Completed, null), new SaveReceipt(true, 7)),
        };

        Assert.All(messages, m => Assert.Null(RankedPayloadLimits.Validate(m)));
    }
}
