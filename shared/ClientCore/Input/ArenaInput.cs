using System;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>Arena geometry for views, which must not reference Simulation types.</summary>
public static class ArenaLayout
{
    public const int Width = ArenaConstants.Width;
    public const int Height = ArenaConstants.Height;
    public const int HudHeight = ArenaConstants.HudHeight;
    public const float SubunitsPerUnit = ArenaConstants.SubunitsPerUnit;
}

/// <summary><see cref="ShotOutcomeDto.Status"/> values.</summary>
public static class ShotStatuses
{
    public const string Hit = "hit";
    public const string Miss = "miss";
    public const string Rejected = "rejected";
}

public static class ArenaQuantizer
{
    /// <summary>
    /// Arena-local logical units → subunits. Rejects non-finite values and anything outside the half-open playable
    /// rectangle, both before and after nearest-subunit rounding, so an edge or letterbox click never clamps inward.
    /// </summary>
    public static bool TryQuantize(double localX, double localY, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (!double.IsFinite(localX) || !double.IsFinite(localY)
            || localX < 0 || localX >= ArenaConstants.Width
            || localY < ArenaConstants.HudHeight || localY >= ArenaConstants.Height)
        {
            return false;
        }

        int qx = (int)Math.Floor(localX * ArenaConstants.SubunitsPerUnit + 0.5);
        int qy = (int)Math.Floor(localY * ArenaConstants.SubunitsPerUnit + 0.5);
        if (qx < PayloadLimits.MinX || qx >= PayloadLimits.MaxXExclusive || qy < PayloadLimits.MinY || qy >= PayloadLimits.MaxYExclusive)
        {
            return false;
        }

        x = qx;
        y = qy;
        return true;
    }
}

/// <summary>Per-round shot sequence numbers, starting at 0.</summary>
public sealed class ShotRequestFactory
{
    private int _next;

    public long RoundId { get; private set; } = -1;

    public void Reset(long roundId)
    {
        RoundId = roundId;
        _next = 0;
    }

    public ShotRequest Next(long timestampUs, int x, int y, long lastSnapshotId) => new()
    {
        RoundId = RoundId,
        Sequence = _next++,
        CallbackTimestampUs = timestampUs,
        X = x,
        Y = y,
        LastSnapshotId = lastSnapshotId,
    };
}
