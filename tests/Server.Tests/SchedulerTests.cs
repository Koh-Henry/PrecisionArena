using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PrecisionArena.Server;
using Xunit;
using Xunit.Abstractions;

namespace PrecisionArena.Server.Tests;

public class SchedulerTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Scheduler_median_gap_is_at_most_four_milliseconds()
    {
        var recorder = new TickRecorder();
        var warnings = new WarningRecorder();
        var scheduler = new RoundScheduler(warnings);
        await scheduler.StartAsync(default);
        scheduler.Register(recorder);
        await Task.Delay(1000);
        await scheduler.StopAsync(default);

        // The median gap shows whether Thread.Sleep(1) sleeps about 1 ms: at Windows' default 15.6 ms timer resolution it is
        // about 15.6 ms. The tail is the host's scheduling jitter: on a shared CI VM the p95 sat right at 4 ms (3,995 µs
        // with a median of 2,015 µs; 4,824 µs in another run). The report gives the spread, when the coarse gaps fell,
        // and whether the scheduler warned that raising the resolution failed.
        string report = $"{recorder.Describe()}; {warnings.Describe()}";
        output.WriteLine(report);
        Assert.True(recorder.GapPercentileUs(50) <= 4_000, $"median gap {recorder.GapPercentileUs(50)} µs; {report}");
    }

    [Fact]
    public async Task Scheduler_keeps_ticking_others_when_one_throws()
    {
        var throwing = new ThrowingTickable();
        var recorder = new TickRecorder();
        var scheduler = new RoundScheduler(NullLogger<RoundScheduler>.Instance);
        scheduler.Register(throwing);
        scheduler.Register(recorder);
        await scheduler.StartAsync(default);
        await WaitUntil(() => recorder.Count >= 10 && throwing.Calls >= 10);
        await scheduler.StopAsync(default);

        Assert.True(recorder.Count >= 10, $"{recorder.Count} ticks");
        Assert.True(throwing.Calls >= 10, $"{throwing.Calls} calls");
    }

    [Fact]
    public async Task Scheduler_stops_ticking_an_unregistered_tickable()
    {
        var recorder = new TickRecorder();
        var scheduler = new RoundScheduler(NullLogger<RoundScheduler>.Instance);
        var remaining = new TickRecorder();
        scheduler.Register(remaining);
        scheduler.Register(recorder);
        await scheduler.StartAsync(default);
        await WaitUntil(() => recorder.Count >= 5);
        int beforeUnregister = recorder.Count;
        scheduler.Unregister(recorder);
        // Let any pass using the previous registration snapshot finish.
        int first = remaining.Count;
        await WaitUntil(() => remaining.Count >= first + 2);
        int afterUnregister = recorder.Count;
        int baseline = remaining.Count;
        await WaitUntil(() => remaining.Count >= baseline + 5);
        await scheduler.StopAsync(default);

        Assert.True(beforeUnregister >= 5, "The recorder did not tick before it was unregistered.");
        Assert.True(baseline >= first + 2, "The scheduler never moved past the previous registration snapshot.");
        Assert.True(remaining.Count >= baseline + 5, "The other recorder stopped ticking.");
        Assert.Equal(afterUnregister, recorder.Count);
    }

    private sealed class WindowsTimerFactAttribute : FactAttribute
    {
        public WindowsTimerFactAttribute()
        {
            if (!OperatingSystem.IsWindows()) Skip = "The process timer throttling API is Windows-only.";
        }
    }

    [WindowsTimerFact]
    public void On_windows_the_process_opts_out_of_timer_throttling() =>
        Assert.True(WindowsTimerResolution.TryIgnoreThrottling());

    [Fact]
    public void ServerClock_never_goes_backwards()
    {
        long previous = ServerClock.NowUs;
        for (int i = 0; i < 200_000; i++)
        {
            long now = ServerClock.NowUs;
            Assert.True(now >= previous, $"{now} after {previous}");
            previous = now;
        }
    }

    [Fact]
    public void ServerClock_counts_microseconds()
    {
        var watch = Stopwatch.StartNew();
        long start = ServerClock.NowUs;
        Thread.Sleep(100);
        long elapsedUs = ServerClock.NowUs - start;
        watch.Stop();

        Assert.InRange(elapsedUs, 90_000, (long)watch.Elapsed.TotalMicroseconds + 1);
    }

    // Stop the scheduler before asserting each observed count, even when a wait times out.
    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(5);
        }
    }

    private sealed class TickRecorder : ITickable
    {
        private readonly List<long> _ticks = new();

        public int Count
        {
            get
            {
                lock (_ticks)
                {
                    return _ticks.Count;
                }
            }
        }

        public void OnTick(long nowUs)
        {
            lock (_ticks)
            {
                _ticks.Add(nowUs);
            }
        }

        public long GapPercentileUs(int percentile)
        {
            lock (_ticks)
            {
                long[] gaps = _ticks.Zip(_ticks.Skip(1), (a, b) => b - a).Order().ToArray();
                return gaps.Length == 0 ? long.MaxValue : Percentile(gaps, percentile);
            }
        }

        /// <summary>The gap spread, and when the gaps of 10 ms or more fell, in ms from the first tick.</summary>
        public string Describe()
        {
            lock (_ticks)
            {
                if (_ticks.Count < 2)
                {
                    return $"{_ticks.Count} ticks";
                }

                long first = _ticks[0];
                var gaps = _ticks.Zip(_ticks.Skip(1), (a, b) => (AtMs: (a - first) / 1000, Us: b - a)).ToList();
                long[] sorted = gaps.Select(g => g.Us).Order().ToArray();
                var coarse = gaps.Where(g => g.Us >= 10_000).ToList();
                string coarseAt = coarse.Count == 0 ? "none" : $"{coarse.Count}, from +{coarse[0].AtMs} to +{coarse[^1].AtMs} ms";
                return $"{_ticks.Count} ticks; gaps p50 {Percentile(sorted, 50)} µs, p95 {Percentile(sorted, 95)}, " +
                    $"p99 {Percentile(sorted, 99)}, max {sorted[^1]}; over 4 ms: {gaps.Count(g => g.Us > 4_000)}; " +
                    $"10 ms or more: {coarseAt}";
            }
        }

        private static long Percentile(long[] sorted, int percentile)
        {
            int index = (int)Math.Ceiling(sorted.Length * percentile / 100.0) - 1;
            return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
        }
    }

    /// <summary>Keeps the scheduler's warnings: it logs one when raising the Windows timer resolution fails.</summary>
    private sealed class WarningRecorder : ILogger<RoundScheduler>
    {
        private readonly List<string> _warnings = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                lock (_warnings)
                {
                    _warnings.Add(formatter(state, exception));
                }
            }
        }

        public string Describe()
        {
            lock (_warnings)
            {
                return _warnings.Count == 0
                    ? "the scheduler logged no warning (timeBeginPeriod succeeded, or this isn't Windows)"
                    : $"the scheduler warned: {string.Join(" | ", _warnings)}";
            }
        }
    }

    private sealed class ThrowingTickable : ITickable
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public void OnTick(long nowUs)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("tick failed");
        }
    }
}
