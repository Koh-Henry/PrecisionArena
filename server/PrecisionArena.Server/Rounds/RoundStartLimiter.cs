using System;
using System.Collections.Generic;
using System.Threading;

namespace PrecisionArena.Server;

/// <summary>
/// Limits how often each Steam ID starts a round: a burst, then one per interval. Shared by every connection, so
/// reconnecting doesn't reset it. Thread-safe.
/// </summary>
/// <remarks>
/// Each player's bucket is one number, the time it is full again. A full bucket is the same as none, so those are dropped,
/// which keeps the memory to the players who started a round lately.
/// </remarks>
public sealed class RoundStartLimiter
{
    private const int PruneAbove = 1024;

    private readonly Lock _gate = new();
    private readonly long _intervalUs;
    private readonly long _toleranceUs;
    private readonly Dictionary<ulong, long> _fullAtUs = new();
    private long _latestUs = long.MinValue;
    private long _nextPruneUs = long.MinValue;

    public RoundStartLimiter(int burst, int intervalMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(burst);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(intervalMs);
        _intervalUs = intervalMs * 1000L;
        _toleranceUs = checked((burst - 1) * _intervalUs);
    }

    internal int Tracked
    {
        get
        {
            lock (_gate)
            {
                return _fullAtUs.Count;
            }
        }
    }

    /// <summary>
    /// False when the player has no start left; a refused start isn't counted. A time earlier than the latest seen counts
    /// as the latest.
    /// </summary>
    public bool TryStart(ulong steamId, long nowUs)
    {
        lock (_gate)
        {
            nowUs = Math.Max(nowUs, _latestUs);
            _latestUs = nowUs;
            Prune(nowUs);

            long fullAtUs = Math.Max(_fullAtUs.GetValueOrDefault(steamId, nowUs), nowUs);
            if (fullAtUs - nowUs > _toleranceUs)
            {
                return false;
            }

            _fullAtUs[steamId] = fullAtUs + _intervalUs;
            return true;
        }
    }

    // At most one scan per interval: when no bucket can be dropped, starts must not each pay for looking.
    private void Prune(long nowUs)
    {
        if (_fullAtUs.Count <= PruneAbove || nowUs < _nextPruneUs)
        {
            return;
        }

        _nextPruneUs = nowUs + _intervalUs;
        foreach ((ulong steamId, long fullAtUs) in _fullAtUs)
        {
            if (fullAtUs <= nowUs)
            {
                _fullAtUs.Remove(steamId);
            }
        }
    }
}
