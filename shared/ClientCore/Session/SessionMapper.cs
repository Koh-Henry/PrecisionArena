using System;
using System.Text.Json;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>Simulation state → Protocol DTOs. Enum names are camelCase, matching the replay format.</summary>
public static class SessionMapper
{
    public static string Name(SessionPhase phase) => Camel(phase.ToString());

    public static string Name(ShotStatus status) => Camel(status.ToString());

    public static string Name(RejectReason reason) => Camel(reason.ToString());

    public static string Name(AbortReason reason) => Camel(reason.ToString());

    public static string Name(RoundState state) => Camel(state.ToString());

    public static ShotOutcomeDto Outcome(long roundId, ShotDecision decision, int hits, int misses)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return new ShotOutcomeDto
        {
            RoundId = roundId,
            Sequence = decision.Sequence,
            AcceptedTick = decision.Tick,
            Status = Name(decision.Status),
            Reason = decision.Reason is { } reason ? Name(reason) : null,
            TargetId = decision.TargetId,
            Hits = hits,
            Misses = misses,
        };
    }

    public static ShotOutcomeDto Rejected(ShotRequest request, string reason, int tick, int hits, int misses)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new ShotOutcomeDto
        {
            RoundId = request.RoundId,
            Sequence = request.Sequence,
            AcceptedTick = tick,
            Status = Name(ShotStatus.Rejected),
            Reason = reason,
            TargetId = null,
            Hits = hits,
            Misses = misses,
        };
    }

    public static SessionResultDto Result(long roundId, Ruleset rules, string rulesHash, RoundResult result)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(result);
        return new SessionResultDto
        {
            RoundId = roundId,
            Origin = PayloadLimits.LocalPracticeOrigin,
            Terminal = Name(result.Terminal),
            AbortReason = result.AbortReason is { } abort ? Name(abort) : null,
            RulesHash = rulesHash,
            RulesetVersion = rules.RulesetVersion,
            SimulationVersion = SimulationVersions.SimulationVersion,
            ProtocolVersion = Protocol.ProtocolVersion.Current,
            Hits = result.Hits,
            Misses = result.Misses,
            Expired = result.Expired,
            Rejected = result.Rejected,
            Score = result.Score,
            AccuracyBasisPoints = result.AccuracyBasisPoints,
            MedianAcquisitionTicks = result.MedianAcquisitionTicks,
            MeanAcquisitionTicksX1000 = result.MeanAcquisitionTicksX1000,
        };
    }

    private static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);
}
