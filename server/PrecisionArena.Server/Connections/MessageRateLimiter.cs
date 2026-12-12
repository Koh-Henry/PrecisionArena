using System;
using System.Collections.Generic;

namespace PrecisionArena.Server;

/// <summary>
/// Counts one connection's messages and shots over a sliding second. Not thread-safe: the connection calls it under its
/// own lock.
/// </summary>
public sealed class MessageRateLimiter
{
    private const long WindowUs = 1_000_000;

    private readonly int _maxMessagesPerSecond;
    private readonly int _maxShotsPerSecond;
    private readonly Queue<long> _messages = new();
    private readonly Queue<long> _shots = new();
    private long _latestUs = long.MinValue;

    public MessageRateLimiter(int maxMessagesPerSecond, int maxShotsPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMessagesPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxShotsPerSecond);
        _maxMessagesPerSecond = maxMessagesPerSecond;
        _maxShotsPerSecond = maxShotsPerSecond;
    }

    /// <summary>Which limit the last refusal hit: true for the shot limit, false for the message limit.</summary>
    public bool LastRefusalWasShots { get; private set; }

    /// <summary>
    /// False when this message would make more than the limits within the last second (now − 1 s, now]. An arrival
    /// earlier than the latest seen counts as the latest. A refused message isn't counted.
    /// </summary>
    public bool TryCount(long arrivalUs, bool isShot)
    {
        long nowUs = Math.Max(arrivalUs, _latestUs);
        _latestUs = nowUs;
        Evict(_messages, nowUs);
        Evict(_shots, nowUs);

        if (_messages.Count >= _maxMessagesPerSecond)
        {
            LastRefusalWasShots = false;
            return false;
        }

        if (isShot && _shots.Count >= _maxShotsPerSecond)
        {
            LastRefusalWasShots = true;
            return false;
        }

        _messages.Enqueue(nowUs);
        if (isShot)
        {
            _shots.Enqueue(nowUs);
        }

        return true;
    }

    private static void Evict(Queue<long> times, long nowUs)
    {
        while (times.Count > 0 && times.Peek() <= nowUs - WindowUs)
        {
            times.Dequeue();
        }
    }
}
