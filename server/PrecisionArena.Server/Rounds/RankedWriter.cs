using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

/// <summary>
/// One worker owns synchronous saves and write probes. A reservation includes the save in progress.
/// The submitting connection can go away without cancelling the work.
/// </summary>
public sealed class RankedWriter
{
    private const int ProbeIntervalMs = 1_000;
    private readonly IRoundStore _store;
    private readonly int _capacity;
    private readonly ServerStats _stats;
    private readonly ILogger<RankedWriter> _logger;
    private readonly Channel<Submission> _jobs;
    private readonly Task _worker;
    private readonly Lock _gate = new();

    // Guarded by _gate. IDs are diagnostic only. Two submissions with the same ID still have distinct waiters.
    private readonly Queue<long> _pending = new();
    private long? _probeAtMs;
    private long _failures;
    private bool _stopping;

    public RankedWriter(IRoundStore store, int capacity, ServerStats stats, ILogger<RankedWriter> logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _capacity = capacity;
        _stats = stats;
        _logger = logger;
        _jobs = Channel.CreateBounded<Submission>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false,
        });
        _worker = Task.Factory.StartNew(Consume, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public bool Healthy
    {
        get
        {
            lock (_gate)
            {
                return _probeAtMs is null;
            }
        }
    }

    public long[] PendingIds
    {
        get
        {
            lock (_gate)
            {
                return _pending.ToArray();
            }
        }
    }

    /// <summary>Unlike health and interval stats, a later successful probe or stats snapshot cannot hide a failed save.</summary>
    internal long FailureCount
    {
        get
        {
            lock (_gate)
            {
                return _failures;
            }
        }
    }

    /// <summary>Submit an already reserved round, even if another save has since failed.</summary>
    public Task<SaveOutcome> Submit(RankedRoundRecord record, DateTimeOffset finishedUtc)
    {
        ArgumentNullException.ThrowIfNull(record);
        var job = new Submission(record, finishedUtc);
        lock (_gate)
        {
            if (_pending.Count < _capacity && _jobs.Writer.TryWrite(job))
            {
                _pending.Enqueue(record.Envelope.RoundId);
                return job.Done.Task;
            }

            // Arm the probe before the worker can drain the last job and go idle.
            MarkFailedLocked();
        }

        return Task.FromResult(ReportFailure(record.Envelope.RoundId, RankedErrorCodes.SaveFailed));
    }

    /// <summary>Seal intake and stop probing. The limit bounds this wait, never the accepted saves.</summary>
    public async Task<bool> FinishAsync(CancellationToken limit)
    {
        lock (_gate)
        {
            _stopping = true;
            _jobs.Writer.TryComplete();
        }

        try
        {
            await _worker.WaitAsync(limit);
            return true;
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            return false;
        }
    }

    private void Consume()
    {
        // Only this dedicated thread waits. Keep the same read across probes so an idle queue
        // has one waiter, and completing the channel wakes it immediately on shutdown.
        Task<bool> ready = _jobs.Reader.WaitToReadAsync().AsTask();
        while (true)
        {
            long? probeAt;
            lock (_gate)
            {
                probeAt = _stopping ? null : _probeAtMs;
            }

            if (probeAt is long due)
            {
                long remaining = due - Environment.TickCount64;
                if (remaining <= 0 || !ready.Wait((int)remaining))
                {
                    Probe();
                    continue;
                }
            }

            if (!ready.GetAwaiter().GetResult())
            {
                return;
            }

            if (_jobs.Reader.TryRead(out var job))
            {
                SaveOutcome result = Save(job);
                lock (_gate)
                {
                    _pending.Dequeue();
                    job.Done.SetResult(result);
                }
            }

            ready = _jobs.Reader.WaitToReadAsync().AsTask();
        }
    }

    private SaveOutcome Save(Submission job)
    {
        try
        {
            return new SaveOutcome(_store.Save(job.Record, job.FinishedUtc), null);
        }
        catch (Exception failure)
        {
            lock (_gate)
            {
                MarkFailedLocked();
            }

            string code = failure is SaveUnconfirmedException ? RankedErrorCodes.SaveUnconfirmed : RankedErrorCodes.SaveFailed;
            return ReportFailure(job.Record.Envelope.RoundId, code);
        }
    }

    private void MarkFailedLocked()
    {
        _failures++;
        _probeAtMs ??= Environment.TickCount64 + ProbeIntervalMs;
    }

    private SaveOutcome ReportFailure(long id, string code)
    {
        _stats.SaveFailed();
        try
        {
            _logger.LogError("Ranked save for round {RoundId} failed with {ErrorCode}", id, code);
        }
        catch (Exception)
        {
            // A broken log sink must not strand this waiter or stop the worker.
        }

        return new SaveOutcome(null, code);
    }

    private void Probe()
    {
        long failures;
        lock (_gate)
        {
            if (_stopping)
            {
                return;
            }

            failures = _failures;
        }

        bool healthy;
        try
        {
            _store.Probe();
            healthy = true;
        }
        catch (Exception)
        {
            healthy = false;
        }

        lock (_gate)
        {
            // A newer admission failure during the probe needs its own health check.
            _probeAtMs = healthy && _failures == failures ? null : Environment.TickCount64 + ProbeIntervalMs;
        }
    }

    private sealed record Submission(RankedRoundRecord Record, DateTimeOffset FinishedUtc)
    {
        public TaskCompletionSource<SaveOutcome> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
