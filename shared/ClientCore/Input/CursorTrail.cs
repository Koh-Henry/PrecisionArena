using System;

namespace PrecisionArena.ClientCore;

public readonly record struct TrailPoint(long TimestampUs, float X, float Y);

/// <summary>Recent cursor positions in a fixed ring buffer, so a high-rate mouse cannot grow it or allocate.</summary>
public sealed class CursorTrail
{
    public const int Capacity = 64;
    public const long WindowUs = 120_000;

    private readonly TrailPoint[] _points = new TrailPoint[Capacity];
    private int _start;

    public int Count { get; private set; }

    /// <summary>Oldest first.</summary>
    public TrailPoint this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return _points[(_start + index) % Capacity];
        }
    }

    /// <summary>Adds a point; when full the oldest is dropped.</summary>
    public void Add(long timestampUs, float x, float y)
    {
        if (Count == Capacity)
        {
            _start = (_start + 1) % Capacity;
            Count--;
        }

        _points[(_start + Count) % Capacity] = new TrailPoint(timestampUs, x, y);
        Count++;
    }

    /// <summary>Drops points older than the window.</summary>
    public void Prune(long nowUs)
    {
        long cutoff = nowUs - WindowUs;
        while (Count > 0 && _points[_start].TimestampUs < cutoff)
        {
            _start = (_start + 1) % Capacity;
            Count--;
        }
    }

    public void Clear()
    {
        _start = 0;
        Count = 0;
    }
}
