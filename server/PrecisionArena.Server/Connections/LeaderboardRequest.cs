using System.Linq;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

internal sealed record QueryDecision(string Status, int RequestId, string Kind, ulong[]? Filter);

/// <summary>One connection's request sequence and at most one unfinished Friends filter. Guarded by its lock.</summary>
internal sealed class LeaderboardRequest
{
    private const long AssemblyTimeoutUs = 5_000_000;
    private sealed record Pending(LeaderboardMessage First, long DeadlineUs, bool Refused);

    private int _lastId;
    private Pending? _pending;

    public bool Assembling => _pending is not null;
    public bool Expired(long nowUs) => _pending is { } pending && nowUs >= pending.DeadlineUs;
    public void Discard() => _pending = null;

    public QueryDecision Accept(LeaderboardMessage part, long nowUs, bool busy)
    {
        QueryDecision Decide(string status, ulong[]? filter = null) => new(status, part.RequestId, part.Kind, filter);

        // The codec owns the per-frame shape, including which parts can end a request.
        if (RankedPayloadLimits.Validate(part) is not null || Expired(nowUs))
        {
            return Decide("invalid");
        }

        if (_pending is { } pending)
        {
            var first = pending.First;
            if (part.Part != 1 || part.RequestId != first.RequestId || part.Kind != first.Kind
                || first.FriendIds.Length + part.FriendIds.Length > RankedProtocol.MaxFriendIds)
            {
                return Decide("invalid");
            }

            // Admission was settled on part zero. Finishing an earlier lookup or save cannot change it.
            _pending = null;
            return pending.Refused
                ? Decide("busy")
                : Decide("ready", first.FriendIds.Concat(part.FriendIds).Distinct().ToArray());
        }

        if (part.Part != 0 || part.RequestId <= _lastId)
        {
            return Decide("invalid");
        }

        _lastId = part.RequestId;
        if (!part.Last)
        {
            _pending = new Pending(part, nowUs + AssemblyTimeoutUs, busy);
            return Decide("partial");
        }

        if (busy)
        {
            return Decide("busy");
        }

        return Decide("ready", part.Kind == RankedLeaderboardKinds.Top ? null : part.FriendIds.Distinct().ToArray());
    }
}
