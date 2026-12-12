using System;

namespace PrecisionArena.Server;

/// <summary>
/// How long the receive loop waits after a socket error, so a socket that keeps failing doesn't spin a core or flood the
/// log. Pure: it returns delays and never sleeps. Only the listener thread uses it, so it takes no lock.
/// </summary>
public sealed class ReceiveBackoff
{
    private const int FirstDelayMs = 1;
    private const int MaxDelayMs = 100;
    private const int LogEvery = 100;

    private int _failures;

    /// <summary>Delay before the next receive: 1 ms, doubling to at most 100 ms. <paramref name="log"/> is true for the first failure in a run and every 100th after.</summary>
    public TimeSpan Failed(out bool log)
    {
        if (_failures < int.MaxValue)
        {
            _failures++;
        }

        log = _failures == 1 || _failures % LogEvery == 0;

        // 2^7 is already past the maximum, so the shift never overflows.
        var ms = Math.Min(MaxDelayMs, FirstDelayMs << Math.Min(_failures - 1, 7));
        return TimeSpan.FromMilliseconds(ms);
    }

    public void Succeeded() => _failures = 0;
}
