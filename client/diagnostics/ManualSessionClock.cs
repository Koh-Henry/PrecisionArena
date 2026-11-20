using System;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>Development-only clock the smoke harness advances by hand.</summary>
public sealed class ManualSessionClock : ISessionClock
{
    public long NowMicroseconds { get; private set; } = 1_000_000;

    public void Advance(long microseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(microseconds);
        NowMicroseconds += microseconds;
    }
}

/// <summary>Development-only entropy: round IDs 1000, 1001, …; seeds 0, 1, ….</summary>
public sealed class FixedSessionEntropy : ISessionEntropy
{
    private long _nextId = 1000;
    private ulong _nextSeed;

    public long NextRoundId() => _nextId++;

    public ulong NextSeed() => _nextSeed++;
}
