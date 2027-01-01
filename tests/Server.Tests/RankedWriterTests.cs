using System;
using System.Collections.Concurrent;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PrecisionArena.Ranked;
using Xunit;

namespace PrecisionArena.Server.Tests;

public sealed class RankedWriterTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeMilliseconds(123456789);
    private static readonly RankedRoundRecord Completed = RankedFileFixture.Read("completed_with_charges");

    [Fact]
    public void A_save_outcome_cannot_claim_both_success_and_failure_or_neither()
    {
        Assert.Throws<ArgumentException>(() => new SaveOutcome(new SaveReceipt(true, 1), "saveFailed"));
        Assert.Throws<ArgumentException>(() => new SaveOutcome(null, null));
    }

    [Fact]
    public async Task Held_write_preserves_FIFO_and_reserved_capacity()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedIds = new ConcurrentQueue<long>();
        int concurrent = 0, maxConcurrentSaves = 0;
        var store = new TestStore((record, finishedUtc) =>
        {
            int active = Interlocked.Increment(ref concurrent);
            maxConcurrentSaves = Math.Max(active, maxConcurrentSaves);
            observedIds.Enqueue(record.Envelope.RoundId);
            entered.TrySetResult();
            if (!release.Wait(Limit) || finishedUtc != Now)
            {
                throw new InvalidOperationException();
            }

            Interlocked.Decrement(ref concurrent);
        });
        var writer = Writer(store, 32);
        long[] submittedIds = Enumerable.Range(1, 32).Select(i => (long)i).ToArray();
        try
        {
            var saves = submittedIds.Select(id => writer.Submit(Round(id), Now)).ToArray();
            await entered.Task.WaitAsync(Limit);
            var last = saves[^1];
            Assert.False(last.IsCompleted);
            Assert.Equal(32, writer.PendingIds.Length);
            Assert.Equal(submittedIds, writer.PendingIds);
            Assert.Single(observedIds);
            release.Set();
            var results = await Task.WhenAll(saves).WaitAsync(Limit);
            Assert.All(results, result => Assert.Equal(new SaveReceipt(false, null), result.Receipt));
            Assert.Equal(submittedIds, observedIds);
            Assert.Equal(1, maxConcurrentSaves);
            Assert.Equal(submittedIds, store.SnapshotIds());
            Assert.Empty(writer.PendingIds);
            Assert.True(writer.Healthy);
        }
        finally
        {
            release.Set();
            Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
        }
    }

    [Fact]
    public async Task Held_save_exposes_only_committed_standings_and_rejects_a_queued_duplicate()
    {
        using var file = new RankedFileFixture();
        var seed = new RankedStore(file.Database);
        var earlier = Now.AddMinutes(-1);
        seed.CheckIn(2, earlier);
        seed.Save(Round(6, 2), earlier);

        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new RankedStore(file.Database, tx =>
        {
            entered.TrySetResult();
            if (!release.Wait(Limit))
            {
                throw new TimeoutException();
            }

            tx.Commit();
        });
        store.CheckIn(1, Now);
        var writer = Writer(store, 3);
        try
        {
            var first = writer.Submit(Round(7), Now);
            await entered.Task.WaitAsync(Limit);
            var duplicate = writer.Submit(Round(7), Now.AddMinutes(1));
            var next = writer.Submit(Round(8), Now.AddMinutes(2));
            Assert.Equal([7L, 7L, 8L], writer.PendingIds);
            var snapshot = store.ReadBoard(1, null);
            Assert.Equal(new BoardRow(1, 2, 1100, 3, earlier), Assert.Single(snapshot.Entries));
            Assert.Null(snapshot.YourEntry);
            Assert.False(first.IsCompleted);
            release.Set();
            Assert.Equal(new SaveReceipt(true, 2), (await first.WaitAsync(Limit)).Receipt);
            Assert.Equal("saveFailed", (await duplicate.WaitAsync(Limit)).ErrorCode);
            Assert.Equal(new SaveReceipt(false, 2), (await next.WaitAsync(Limit)).Receipt);
            Assert.Equal(new BoardRow(2, 1, 1100, 3, Now), store.ReadBoard(1, null).YourEntry);
            Assert.Equal(2, store.CheckIn(1, Now).Best!.Rank);
            using var reader = file.Database.Open(true);
            Assert.Empty(StoredAudit.Check(reader, 6));
            Assert.Empty(StoredAudit.Check(reader, 7));
            Assert.Empty(StoredAudit.Check(reader, 8));
            Assert.Empty(writer.PendingIds);
        }
        finally
        {
            release.Set();
            Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
        }
    }

    [Fact]
    public async Task Post_commit_fault_is_uncertain_and_never_replayed()
    {
        using var file = new RankedFileFixture();
        int attempts = 0;
        var store = new RankedStore(file.Database, tx =>
        {
            attempts++;
            tx.Commit();
            throw new IOException("private commit failure");
        });
        store.CheckIn(1, Now);
        var stats = new ServerStats();
        var logger = new RecordingLogger();
        var writer = new RankedWriter(store, 1, stats, logger);
        var result = await writer.Submit(Round(4321), Now).WaitAsync(Limit);
        Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
        Assert.Equal("saveUnconfirmed", result.ErrorCode);
        Assert.Null(result.Receipt);
        using var db = file.Database.Open(true);
        Assert.Equal(1L, RankedFileFixture.Scalar(db, "SELECT count(*) FROM rounds JOIN replays USING(round_id)"));
        Assert.Equal(1, attempts);
        Assert.Equal(1, stats.TakeSnapshot(0).SaveFailures);
        string line = Assert.Single(logger.Messages);
        Assert.Contains("4321", line);
        Assert.Contains("saveUnconfirmed", line);
        Assert.DoesNotContain("private", line);
    }

    [Fact]
    public async Task A_throwing_commit_with_confirmed_rollback_is_a_definite_failure()
    {
        using var file = new RankedFileFixture();
        var store = new RankedStore(file.Database, _ => throw new IOException());
        store.CheckIn(1, Now);
        var writer = Writer(store, 1);
        var result = await writer.Submit(Round(1), Now).WaitAsync(Limit);
        Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
        Assert.Equal("saveFailed", result.ErrorCode);
        Assert.Null(result.Receipt);
        Assert.Empty(store.ReadBoard(1, null).Entries);
    }

    [Fact]
    public async Task Cleanup_after_a_confirmed_commit_cannot_replace_the_receipt()
    {
        using var file = new RankedFileFixture();
        bool cleanupFailed = false;
        var store = new RankedStore(file.Database, tx =>
        {
            var db = tx.Connection!;
            tx.Commit();
            db.StateChange += (_, args) =>
            {
                if (args.CurrentState == ConnectionState.Closed)
                {
                    cleanupFailed = true;
                    throw new IOException();
                }
            };
        });
        store.CheckIn(1, Now);
        var writer = Writer(store, 1);
        var result = await writer.Submit(Round(1), Now).WaitAsync(Limit);
        Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
        Assert.True(cleanupFailed);
        Assert.Equal(new SaveReceipt(true, 1), result.Receipt);
        Assert.Null(result.ErrorCode);
        Assert.True(writer.Healthy);
    }

    [Fact]
    public async Task Precommit_failure_requires_a_successful_probe_and_never_retries_the_save()
    {
        int saves = 0, probes = 0;
        var firstProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new TestStore((_, _) =>
        {
            saves++;
            throw new IOException("private save failure");
        }, () =>
        {
            if (++probes == 1)
            {
                firstProbe.SetResult();
                throw new IOException("private probe failure");
            }
        });
        var stats = new ServerStats();
        var logger = new RecordingLogger();
        var writer = new RankedWriter(store, 1, stats, logger);
        try
        {
            var result = await writer.Submit(Round(7654), Now).WaitAsync(Limit);
            Assert.Equal("saveFailed", result.ErrorCode);
            Assert.Null(result.Receipt);
            Assert.False(writer.Healthy);
            await firstProbe.Task.WaitAsync(Limit);
            Assert.False(writer.Healthy);
            using var timeout = new CancellationTokenSource(Limit);
            while (!writer.Healthy)
            {
                await Task.Delay(10, timeout.Token);
            }

            Assert.Equal(2, probes);
            Assert.Equal(1, saves);
            Assert.Equal(1, stats.TakeSnapshot(0).SaveFailures);
            Assert.Contains(logger.Messages, line => line.Contains("7654") && line.Contains("saveFailed"));
            Assert.DoesNotContain(logger.Messages, line => line.Contains("private"));
        }
        finally
        {
            Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
        }
    }

    [Fact]
    public async Task A_second_failed_save_cannot_postpone_a_probe_that_is_already_due()
    {
        int probes = 0, probesBeforeThird = 0;
        var store = new TestStore((record, _) =>
        {
            if (record.Envelope.RoundId == 3)
            {
                probesBeforeThird = probes;
                return;
            }

            if (record.Envelope.RoundId == 2)
            {
                // Keep the one writer busy past its one-second probe deadline.
                Thread.Sleep(TimeSpan.FromMilliseconds(1_100));
            }

            throw new IOException();
        }, () => probes++);
        var writer = Writer(store, 3);
        try
        {
            var first = writer.Submit(Round(1), Now);
            var second = writer.Submit(Round(2), Now);
            var third = writer.Submit(Round(3), Now);
            Assert.Equal("saveFailed", (await first.WaitAsync(Limit)).ErrorCode);
            Assert.Equal("saveFailed", (await second.WaitAsync(Limit)).ErrorCode);
            Assert.NotNull((await third.WaitAsync(Limit)).Receipt);
            Assert.True(probesBeforeThird > 0);
        }
        finally
        {
            Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
        }
    }

    [Fact]
    public async Task A_logging_failure_cannot_strand_the_current_or_next_save()
    {
        var store = new TestStore((record, _) =>
        {
            if (record.Envelope.RoundId == 1)
            {
                throw new IOException();
            }
        });
        var stats = new ServerStats();
        var writer = new RankedWriter(store, 2, stats, new RecordingLogger(fault: true));
        var first = writer.Submit(Round(1), Now);
        var second = writer.Submit(Round(2), Now);
        Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
        Assert.Equal("saveFailed", (await first.WaitAsync(Limit)).ErrorCode);
        Assert.NotNull((await second.WaitAsync(Limit)).Receipt);
        Assert.Equal(1, stats.TakeSnapshot(0).SaveFailures);
    }

    [Fact]
    public async Task Overflow_and_sealed_intake_fail_without_cancelling_accepted_work_at_timeout()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int probes = 0;
        var store = new TestStore((_, _) =>
        {
            entered.TrySetResult();
            if (!release.Wait(Limit))
            {
                throw new TimeoutException();
            }
        }, () => probes++);
        var stats = new ServerStats();
        var writer = new RankedWriter(store, 2, stats, NullLogger<RankedWriter>.Instance);
        try
        {
            var active = writer.Submit(Round(1), Now);
            await entered.Task.WaitAsync(Limit);
            var queued = writer.Submit(Round(2), Now);
            Assert.Equal("saveFailed", (await writer.Submit(Round(3), Now).WaitAsync(Limit)).ErrorCode);
            Assert.False(writer.Healthy);
            Assert.False(await writer.FinishAsync(new CancellationToken(canceled: true)));
            Assert.Equal([1L, 2L], writer.PendingIds);
            Assert.Equal("saveFailed", (await writer.Submit(Round(4), Now).WaitAsync(Limit)).ErrorCode);
            Assert.Equal(2, stats.TakeSnapshot(0).SaveFailures);
            release.Set();
            Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
            Assert.NotNull((await active).Receipt);
            Assert.NotNull((await queued).Receipt);
            Assert.Empty(writer.PendingIds);
            Assert.Equal(0, probes);
        }
        finally
        {
            release.Set();
            Assert.True(await writer.FinishAsync(default).WaitAsync(Limit));
        }
    }

    private static RankedWriter Writer(IRoundStore store, int capacity) =>
        new(store, capacity, new ServerStats(), NullLogger<RankedWriter>.Instance);

    private static RankedRoundRecord Round(long id, ulong player = 1) =>
        RankedFileFixture.WithIdentity(Completed, id, player);

    private sealed class TestStore(Action<RankedRoundRecord, DateTimeOffset> save, Action? probe = null) : IRoundStore
    {
        private readonly InMemoryRoundStore _memory = new();

        public Admission? CheckIn(ulong steamId, DateTimeOffset now, Func<bool> canAdmit) => throw new NotSupportedException();

        public SaveReceipt Save(RankedRoundRecord record, DateTimeOffset finishedUtc)
        {
            save(record, finishedUtc);
            return _memory.Save(record, finishedUtc);
        }

        public BoardSnapshot ReadBoard(ulong caller, ulong[]? friendIds) => throw new NotSupportedException();

        public void Probe() => probe?.Invoke();

        public long[] SnapshotIds() => _memory.Snapshot().Select(record => record.Envelope.RoundId).ToArray();
    }

    private sealed class RecordingLogger(bool fault = false) : ILogger<RankedWriter>
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (fault)
            {
                throw new IOException();
            }

            Messages.Enqueue(formatter(state, exception) + exception);
        }
    }
}
