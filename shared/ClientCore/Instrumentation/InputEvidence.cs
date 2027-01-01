using System;

namespace PrecisionArena.ClientCore;

public enum InputSampleKind { Motion, Press, Release }

/// <summary>
/// One mouse event with a session-clock timestamp in microseconds. Practice applies sensitivity to raw motion,
/// clamps the virtual cursor to the arena and records its position in logical units. Synthetic positions pass through unchanged.
/// </summary>
public readonly record struct InputSample(InputSampleKind Kind, long TimestampUs, float X, float Y);

/// <summary>P4 seam: a bounded, incremental evidence sink. Called from input callbacks, so it must be O(1) and allocation-free.</summary>
public interface IInputEvidenceSink
{
    void Record(in InputSample sample);
}

public sealed class NullInputEvidenceSink : IInputEvidenceSink
{
    public static NullInputEvidenceSink Instance { get; } = new();

    public void Record(in InputSample sample)
    {
    }
}

/// <summary>
/// Keeps the first <see cref="Capacity"/> samples of a round and counts later ones as dropped, per kind. Totals and
/// per-kind interval histograms cover every event, so delivery rates never depend on capacity. Preallocated; never allocates per call.
/// </summary>
public sealed class BoundedInputRecorder : IInputEvidenceSink
{
    public const int DefaultCapacity = 16_384;
    private const int Kinds = 3;
    private readonly InputSample[] _samples;
    private readonly long[] _totals = new long[Kinds];
    private readonly long[] _dropped = new long[Kinds];
    private readonly long[] _last = new long[Kinds];
    private readonly LatencyHistogram[] _intervals = { new(), new(), new() };

    public BoundedInputRecorder(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _samples = new InputSample[capacity];
        Reset(LocalPracticeSession.NoRound);
    }

    public int Capacity => _samples.Length;

    public long RoundId { get; private set; }

    public int Stored { get; private set; }

    public ReadOnlySpan<InputSample> Samples => _samples.AsSpan(0, Stored);

    public long Total(InputSampleKind kind) => _totals[(int)kind];

    public long Dropped(InputSampleKind kind) => _dropped[(int)kind];

    /// <summary>Microseconds between consecutive events of <paramref name="kind"/>.</summary>
    public LatencyHistogram Interval(InputSampleKind kind) => _intervals[(int)kind];

    public void Reset(long roundId)
    {
        RoundId = roundId;
        Stored = 0;
        Array.Clear(_totals);
        Array.Clear(_dropped);
        Array.Fill(_last, long.MinValue);
        foreach (LatencyHistogram h in _intervals)
        {
            h.Clear();
        }
    }

    public void Record(in InputSample sample)
    {
        int k = (int)sample.Kind;
        if ((uint)k >= Kinds)
        {
            return;
        }

        _totals[k]++;
        if (_last[k] != long.MinValue)
        {
            _intervals[k].Add(sample.TimestampUs - _last[k]);
        }

        _last[k] = sample.TimestampUs;
        if (Stored < _samples.Length)
        {
            _samples[Stored++] = sample;
        }
        else
        {
            _dropped[k]++;
        }
    }
}
