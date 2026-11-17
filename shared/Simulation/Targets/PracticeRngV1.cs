using System;

namespace PrecisionArena.Simulation;

/// <summary>SplitMix64 with a Lemire bounded draw. The seed is the initial state. Not for security use.</summary>
public sealed class PracticeRngV1
{
    private ulong _state;

    public PracticeRngV1(ulong seed)
    {
        _state = seed;
    }

    public ulong NextUInt64()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>Uniform integer in [minInclusive, maxExclusive).</summary>
    public int NextInt32(int minInclusive, int maxExclusive)
    {
        if (minInclusive >= maxExclusive)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), "maxExclusive must be greater than minInclusive.");
        if ((long)maxExclusive - minInclusive > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(maxExclusive), "The range must not exceed int.MaxValue.");

        unchecked
        {
            var n = (uint)((long)maxExclusive - minInclusive);
            var t = (uint)(0u - n) % n;
            while (true)
            {
                var r = (uint)(NextUInt64() >> 32);
                var m = (ulong)r * n;
                if ((uint)m >= t)
                    return minInclusive + (int)(m >> 32);
            }
        }
    }
}
