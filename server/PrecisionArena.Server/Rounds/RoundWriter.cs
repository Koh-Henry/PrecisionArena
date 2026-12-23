using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrecisionArena.Ranked;
using PrecisionArena.Simulation;

namespace PrecisionArena.Server;

/// <summary>
/// Saves finished ranked rounds on one thread of its own, first in, first out, so a slow disk never holds up the
/// scheduler's ticks. No lock is held while it saves or calls back.
/// </summary>
public sealed class RoundWriter : IHostedService
{
    /// <summary>Completed rounds are bounded by their round places; aborted ones by this.</summary>
    public const int MaxWaitingAborts = 256;

    private sealed record Job(long PlayerId, RankedRoundRecord? Record, Action<SavedRound?>? Saved, TaskCompletionSource? Reached);

    private readonly Func<long, RankedRoundRecord, SavedRound> _save;
    private readonly ILogger<RoundWriter> _logger;
    private readonly TimeSpan _stopLimit;
    private readonly object _gate = new(); // an object, not a Lock: the thread waits on it
    private readonly Queue<Job> _jobs = new();
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long? _saving;
    private int _waitingAborts;
    private bool _started;
    private bool _stopping;
    private bool _abandoned;
    private bool _gaveUp; // a stop ran out of time and left the thread running
    private bool _exited;

    public RoundWriter(Func<long, RankedRoundRecord, SavedRound> save, ILogger<RoundWriter> logger, TimeSpan? stopLimit = null)
    {
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(logger);
        _save = save;
        _logger = logger;
        _stopLimit = stopLimit ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>
    /// True once its thread has ended. False after StopAsync means a save or a callback outlived the limit; a save
    /// still uses the store.
    /// </summary>
    public bool HasFinished => _finished.Task.IsCompleted;

    /// <summary>Never blocks. False when refused: the caller treats it as a failed save, and `saved` is never called.</summary>
    public bool TryEnqueue(long playerId, RankedRoundRecord record, Action<SavedRound?>? saved)
    {
        ArgumentNullException.ThrowIfNull(record);
        bool aborted = IsAbort(record);
        lock (_gate)
        {
            if (_stopping || (aborted && _waitingAborts >= MaxWaitingAborts))
            {
                return false;
            }

            _waitingAborts += aborted ? 1 : 0;
            _jobs.Enqueue(new Job(playerId, record, saved, null));
            Monitor.Pulse(_gate);
            return true;
        }
    }

    /// <summary>
    /// Completes once everything queued before the call has been saved and called back. Cancelled if the writer gave
    /// up on any of it, or a stop gave up and its thread is still running.
    /// </summary>
    public Task WhenIdleAsync()
    {
        lock (_gate)
        {
            if (_abandoned || (_gaveUp && !_exited))
            {
                return Task.FromCanceled(new CancellationToken(canceled: true));
            }

            if (_exited)
            {
                return Task.CompletedTask;
            }

            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _jobs.Enqueue(new Job(0, null, null, reached));
            Monitor.Pulse(_gate);
            return reached.Task;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            new Thread(Run) { IsBackground = true, Name = "RoundWriter" }.Start();
            _started = true;
        }

        return Task.CompletedTask;
    }

    /// <summary>Has its own limit and ignores the host's token: a round already judged is worth the wait.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        bool started;
        lock (_gate)
        {
            _stopping = true;
            started = _started;
            Monitor.Pulse(_gate);
        }

        if (started)
        {
            try
            {
                await _finished.Task.WaitAsync(_stopLimit, CancellationToken.None);
                return;
            }
            catch (TimeoutException)
            {
            }
        }

        Abandon();
    }

    private static bool IsAbort(RankedRoundRecord record) => record.Envelope.End.Terminal != RoundState.Completed;

    /// <summary>Drops what is still queued, and says which rounds were not saved.</summary>
    private void Abandon()
    {
        var unsaved = new List<long>();
        lock (_gate)
        {
            if (!_started)
            {
                _exited = true; // there is no thread to do it
                _finished.TrySetResult();
            }

            if (_abandoned || (_exited && _jobs.Count == 0))
            {
                return; // already given up and logged, or the thread got there just in time
            }

            _gaveUp = !_exited;

            if (_saving is { } saving)
            {
                unsaved.Add(saving);
            }

            unsaved.AddRange(_jobs.Where(j => j.Record is not null).Select(j => j.Record!.Envelope.RoundId));
            _abandoned = unsaved.Count > 0;
            foreach (Job marker in _jobs.Where(j => j.Reached is not null))
            {
                // Answered either way, or its waiter would wait for ever. With no thread and nothing dropped, it is idle.
                if (_exited && !_abandoned)
                {
                    marker.Reached!.TrySetResult();
                }
                else
                {
                    marker.Reached!.TrySetCanceled();
                }
            }

            _jobs.Clear();
        }

        if (unsaved.Count > 0)
        {
            _logger.LogError("The server stopped with rounds unsaved: {RoundIds}", string.Join(", ", unsaved));
        }
    }

    private void Run()
    {
        while (Next() is { } job)
        {
            if (job.Record is not { } record)
            {
                job.Reached!.TrySetResult();
                continue;
            }

            SavedRound? result = null;
            try
            {
                result = _save(job.PlayerId, record);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Saving round {RoundId} failed", record.Envelope.RoundId);
            }

            lock (_gate)
            {
                _saving = null; // stored or logged: a slow callback doesn't make it unsaved
            }

            try
            {
                job.Saved?.Invoke(result); // no lock is held here: it takes a connection's
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Reporting the save of round {RoundId} failed", record.Envelope.RoundId);
            }
        }

        _finished.TrySetResult();
    }

    /// <summary>The next job, waiting for one; null once stopping with nothing left (abandoning empties the queue).</summary>
    private Job? Next()
    {
        lock (_gate)
        {
            while (_jobs.Count == 0 && !_stopping)
            {
                Monitor.Wait(_gate);
            }

            if (!_jobs.TryDequeue(out Job? job))
            {
                _exited = true;
                return null;
            }

            if (job.Record is { } record)
            {
                _saving = record.Envelope.RoundId;
                _waitingAborts -= IsAbort(record) ? 1 : 0;
            }

            return job;
        }
    }
}
