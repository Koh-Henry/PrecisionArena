using System;
using System.Collections.Generic;

namespace PrecisionArena.ClientCore;

/// <summary>
/// Fixed-bucket histogram of non-negative integers (microseconds, or ticks for presented lag). Buckets are 10 wide below
/// 1,000, 100 wide to 100,000, 10,000 wide to 10,000,000, then one overflow bucket. Count, sum, min and max are exact;
/// <see cref="Add"/> never allocates.
/// </summary>
public sealed class LatencyHistogram
{
    public const int BucketCount = 2_081;
    private const int OverflowBucket = BucketCount - 1;
    private readonly long[] _counts = new long[BucketCount];

    public long Count { get; private set; }

    public long Sum { get; private set; }

    public long Min { get; private set; }

    public long Max { get; private set; }

    /// <summary>Inputs below zero, each counted as 0.</summary>
    public long NegativeSamples { get; private set; }

    /// <summary>Bucket holding <paramref name="value"/>; each bucket covers [previous upper bound, its upper bound).</summary>
    public static int IndexOf(long value) =>
        value < 1_000 ? (int)(Math.Max(value, 0) / 10)
        : value < 100_000 ? 100 + (int)((value - 1_000) / 100)
        : value < 10_000_000 ? 1_090 + (int)((value - 100_000) / 10_000)
        : OverflowBucket;

    /// <summary>Exclusive upper bound of bucket <paramref name="index"/>; <see cref="long.MaxValue"/> for overflow.</summary>
    public static long UpperBound(int index) =>
        index < 100 ? (index + 1) * 10L
        : index < 1_090 ? 1_000 + ((index - 99) * 100L)
        : index < OverflowBucket ? 100_000 + ((index - 1_089) * 10_000L)
        : long.MaxValue;

    public void Add(long value)
    {
        if (value < 0)
        {
            NegativeSamples++;
            value = 0;
        }

        _counts[IndexOf(value)]++;
        Min = Count == 0 ? value : Math.Min(Min, value);
        Max = Count == 0 ? value : Math.Max(Max, value);
        Count++;
        Sum += value;
    }

    /// <summary>Rank ceil(p × n), 1-based; the upper bound of the bucket holding it, capped at the exact max. Null when empty.</summary>
    public long? Percentile(double p)
    {
        if (p is <= 0 or > 1 || double.IsNaN(p))
        {
            throw new ArgumentOutOfRangeException(nameof(p), p, "p must be in (0, 1]");
        }

        if (Count == 0)
        {
            return null;
        }

        long rank = Math.Max(1, (long)Math.Ceiling(p * Count));
        long seen = 0;
        for (int i = 0; i < BucketCount; i++)
        {
            seen += _counts[i];
            if (seen >= rank)
            {
                return Math.Min(UpperBound(i), Max);
            }
        }

        return Max;
    }

    public void Clear()
    {
        Array.Clear(_counts);
        Count = 0;
        Sum = 0;
        Min = 0;
        Max = 0;
        NegativeSamples = 0;
    }

    public HistogramSummary Summarize()
    {
        var buckets = new List<long[]>();
        for (int i = 0; i < BucketCount; i++)
        {
            if (_counts[i] > 0)
            {
                buckets.Add(new[] { UpperBound(i), _counts[i] });
            }
        }

        bool any = Count > 0;
        return new HistogramSummary(Count, Sum, any ? Min : null, any ? Max : null, NegativeSamples, Percentile(0.50), Percentile(0.95), Percentile(0.99), buckets);
    }
}

/// <summary>Serialized form: exact count, sum, min, max; P50/P95/P99 by the bucket rule; sparse <c>[upperBound, count]</c> pairs.</summary>
public sealed record HistogramSummary(long Count, long Sum, long? Min, long? Max, long NegativeSamples, long? P50, long? P95, long? P99, IReadOnlyList<long[]> Buckets);
