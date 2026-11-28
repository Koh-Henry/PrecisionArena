using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class SchedulerTests
{
    [Fact]
    public async Task Scheduler_wakes_at_least_every_four_milliseconds()   // Review Focus 1
    {
        var recorder = new TickRecorder();
        var scheduler = new RoundScheduler(NullLogger<RoundScheduler>.Instance);
        await scheduler.StartAsync(default);
        scheduler.Register(recorder);
        await Task.Delay(1000);
        await scheduler.StopAsync(default);
        Assert.True(recorder.GapPercentileUs(95) <= 4_000, $"p95 gap {recorder.GapPercentileUs(95)} µs");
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
        scheduler.Register(recorder);
        await scheduler.StartAsync(default);
        await WaitUntil(() => recorder.Count >= 5);
        scheduler.Unregister(recorder);
        await Task.Delay(20);   // lets a pass that took the old snapshot finish
        int afterUnregister = recorder.Count;
        await Task.Delay(100);
        await scheduler.StopAsync(default);

        Assert.Equal(afterUnregister, recorder.Count);
    }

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
                if (gaps.Length == 0)
                {
                    return long.MaxValue;
                }

                int index = (int)Math.Ceiling(gaps.Length * percentile / 100.0) - 1;
                return gaps[Math.Clamp(index, 0, gaps.Length - 1)];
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
