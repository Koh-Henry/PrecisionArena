using System;
using System.Linq;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class LatencyHistogramTests
{
    [Theory]
    [InlineData(0, 0, 10)]
    [InlineData(9, 0, 10)]
    [InlineData(999, 99, 1_000)]
    [InlineData(1_000, 100, 1_100)]
    [InlineData(99_999, 1_089, 100_000)]
    [InlineData(100_000, 1_090, 110_000)]
    [InlineData(9_999_999, 2_079, 10_000_000)]
    [InlineData(10_000_000, 2_080, long.MaxValue)]
    public void Bucket_edges(long value, int index, long upper)
    {
        Assert.Equal(index, LatencyHistogram.IndexOf(value));
        Assert.Equal(upper, LatencyHistogram.UpperBound(index));
    }

    [Fact]
    public void Percentile_uses_the_ceil_rank_and_the_bucket_upper_bound_capped_at_max()
    {
        var h = new LatencyHistogram();
        foreach (long v in new long[] { 5, 15, 25, 35, 1_234 })
        {
            h.Add(v);
        }

        Assert.Equal(10, h.Percentile(0.2));    // rank 1 → bucket [0,10)
        Assert.Equal(20, h.Percentile(0.21));   // rank ceil(1.05) = 2 → [10,20)
        Assert.Equal(40, h.Percentile(0.8));    // rank 4 → [30,40)
        Assert.Equal(1_234, h.Percentile(1.0)); // [1200,1300) capped at the exact max
        Assert.Equal((5, 1_234, 5, 1_314L), (h.Min, h.Max, h.Count, h.Sum));
    }

    [Fact]
    public void Overflow_and_negative_samples()
    {
        var h = new LatencyHistogram();
        h.Add(-5);
        h.Add(20_000_000);

        Assert.Equal(1, h.NegativeSamples);
        Assert.Equal(0, h.Min);
        Assert.Equal(20_000_000, h.Max);
        Assert.Equal(20_000_000, h.Percentile(0.99));
        HistogramSummary s = h.Summarize();
        Assert.Equal(new[] { new long[] { 10, 1 }, new long[] { long.MaxValue, 1 } }, s.Buckets);
    }

    [Fact]
    public void Empty_histograms_summarize_to_nulls()
    {
        HistogramSummary s = new LatencyHistogram().Summarize();
        Assert.Equal(new HistogramSummary(0, 0, null, null, 0, null, null, null, s.Buckets), s);
        Assert.Empty(s.Buckets);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.1)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void Percentile_rejects_p_outside_0_to_1(double p) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new LatencyHistogram().Percentile(p));

    [Fact]
    public void Clear_resets_everything()
    {
        var h = new LatencyHistogram();
        h.Add(-1);
        h.Add(500);
        h.Clear();
        Assert.Equal((0L, 0L, 0L, 0L, 0L), (h.Count, h.Sum, h.Min, h.Max, h.NegativeSamples));
        Assert.Null(h.Percentile(0.5));
    }
}

public class BoundedInputRecorderTests
{
    [Fact]
    public void Keeps_the_first_samples_and_counts_the_rest_as_dropped_per_kind()
    {
        var r = new BoundedInputRecorder(capacity: 3);
        r.Reset(42);
        r.Record(new InputSample(InputSampleKind.Motion, 1_000, 1, 2));
        r.Record(new InputSample(InputSampleKind.Press, 1_500, 3, 4));
        r.Record(new InputSample(InputSampleKind.Motion, 2_000, 5, 6));
        r.Record(new InputSample(InputSampleKind.Motion, 3_000, 7, 8));
        r.Record(new InputSample(InputSampleKind.Release, 3_100, 9, 10));

        Assert.Equal(42, r.RoundId);
        Assert.Equal(3, r.Stored);
        Assert.Equal(new[] { 1_000L, 1_500, 2_000 }, r.Samples.ToArray().Select(s => s.TimestampUs));
        Assert.Equal((3L, 1L, 1L), (r.Total(InputSampleKind.Motion), r.Total(InputSampleKind.Press), r.Total(InputSampleKind.Release)));
        Assert.Equal((1L, 0L, 1L), (r.Dropped(InputSampleKind.Motion), r.Dropped(InputSampleKind.Press), r.Dropped(InputSampleKind.Release)));
        // Intervals cover dropped events too: motion 1000 → 2000 → 3000.
        Assert.Equal(2, r.Interval(InputSampleKind.Motion).Count);
        Assert.Equal(2_000, r.Interval(InputSampleKind.Motion).Sum);
        Assert.Equal(0, r.Interval(InputSampleKind.Press).Count);
    }

    [Fact]
    public void Reset_clears_samples_totals_and_intervals()
    {
        var r = new BoundedInputRecorder(capacity: 2);
        r.Record(new InputSample(InputSampleKind.Motion, 1, 0, 0));
        r.Record(new InputSample(InputSampleKind.Motion, 2, 0, 0));
        r.Reset(7);
        r.Record(new InputSample(InputSampleKind.Motion, 100, 0, 0));

        Assert.Equal(1, r.Stored);
        Assert.Equal(1, r.Total(InputSampleKind.Motion));
        Assert.Equal(0, r.Interval(InputSampleKind.Motion).Count);
        Assert.Equal(BoundedInputRecorder.DefaultCapacity, new BoundedInputRecorder().Capacity);
    }

    [Fact]
    public void Unknown_kinds_are_ignored()
    {
        var r = new BoundedInputRecorder(capacity: 2);
        r.Record(new InputSample((InputSampleKind)9, 1, 0, 0));
        Assert.Equal(0, r.Stored);
    }

    [Fact]
    public void Record_allocates_nothing_even_when_full()
    {
        var recorder = new BoundedInputRecorder(capacity: 64);
        // Warm the same code path, including the first stored and first dropped press.
        Measure(recorder);
        recorder.Reset(7);
        long allocated = Measure(recorder);

        Assert.Equal((64, 9_936L), (recorder.Stored, recorder.Dropped(InputSampleKind.Press)));
        Assert.Equal(0, allocated);

        static long Measure(BoundedInputRecorder target)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10_000; i++)
            {
                target.Record(new InputSample(InputSampleKind.Press, i, i, i));
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void Capacity_must_be_positive() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedInputRecorder(0));
}
