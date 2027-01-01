using System;
using System.Collections.Generic;

namespace PrecisionArena.Ranked;

public static class RttMath
{
    /// <summary>Largest RTT among samples[max(0, count - window) .. count), rounded up to ticks; 0 when count is 0.</summary>
    public static int EstimateTicks(IReadOnlyList<PingSample> samples, int count, int window)
    {
        long largest = 0;
        for (int i = Math.Max(0, count - window); i < count; i++)
        {
            largest = Math.Max(largest, samples[i].RttUs);
        }

        // RTT is a duration rounded up to whole ticks, not a timestamp on the target clock.
        long ticks = (largest * RankedTicks.TickRate + 999_999) / 1_000_000;
        return (int)ticks;
    }
}
