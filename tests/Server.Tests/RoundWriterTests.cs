using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PrecisionArena.Protocol;
using PrecisionArena.Ranked;
using PrecisionArena.Server;
using PrecisionArena.Simulation;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class RoundWriterTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ShortLimit = TimeSpan.FromMilliseconds(200);
    private static readonly SavedRound Stored = new(true, 1);

    private readonly ConcurrentQueue<long> _saved = new();
    private readonly ErrorRecorder _log = new();

    [Fact]
    public async Task Saves_run_in_order_on_one_thread()
    {
        var threads = new ConcurrentQueue<int>();
        var writer = Writer((_, record) =>
        {
            threads.Enqueue(Environment.CurrentManagedThreadId);
            return Save(record);
        });
        await writer.StartAsync(default);

        long[] ids = Enumerable.Range(1, 20).Select(i => (long)i).ToArray();
        foreach (long id in ids)
        {
            Assert.True(writer.TryEnqueue(1, Record(id), null));
        }

        await writer.WhenIdleAsync().WaitAsync(Patience);

        Assert.Equal(ids, _saved);
        Assert.Single(threads.Distinct());
        await writer.StopAsync(default);
    }

    [Fact]
    public async Task Enqueueing_never_waits_for_a_save()
    {
        using var held = new HeldSave();
        var writer = Writer((_, record) => held.Run(() => Save(record)));
        await writer.StartAsync(default);

        RankedRoundRecord[] records = Enumerable.Range(1, 10).Select(id => Record(id)).ToArray();
        writer.TryEnqueue(1, records[0], null);
        held.WaitUntilEntered(); // the thread is inside a save for all the others

        await Task.Run(() =>
        {
            foreach (RankedRoundRecord record in records.Skip(1))
            {
                Assert.True(writer.TryEnqueue(1, record, null));
            }
        }).WaitAsync(Patience);

        held.Release();
        await writer.StopAsync(default);
    }

    [Fact]
    public async Task A_save_that_throws_calls_back_null_and_the_next_one_runs()
    {
        var results = new ConcurrentQueue<SavedRound?>();
        var writer = Writer((_, record) =>
            record.Envelope.RoundId == 1 ? throw new InvalidOperationException("disk") : Save(record));
        await writer.StartAsync(default);

        writer.TryEnqueue(1, Record(1), results.Enqueue);
        writer.TryEnqueue(1, Record(2), results.Enqueue);
        await writer.WhenIdleAsync().WaitAsync(Patience);

        Assert.Equal(new SavedRound?[] { null, Stored }, results);
        Assert.Contains("round 1 failed", Assert.Single(_log.Errors));
        await writer.StopAsync(default);
    }

    [Fact]
    public async Task A_callback_that_throws_does_not_stop_the_writer()
    {
        var writer = Writer((_, record) => Save(record));
        await writer.StartAsync(default);

        writer.TryEnqueue(1, Record(1), _ => throw new InvalidOperationException("connection"));
        writer.TryEnqueue(1, Record(2), null);
        await writer.WhenIdleAsync().WaitAsync(Patience);

        Assert.Equal(new long[] { 1, 2 }, _saved);
        await writer.StopAsync(default);
    }

    [Fact]
    public async Task A_callback_holds_no_lock_of_the_writer()
    {
        using var held = new HeldSave();
        var writer = Writer((_, record) => Save(record));
        await writer.StartAsync(default);
        writer.TryEnqueue(1, Record(1), _ => held.Run(() => Stored));
        held.WaitUntilEntered();

        // From another thread: a monitor would let its own holder back in.
        Assert.True(await Task.Run(() => writer.TryEnqueue(1, Record(2), null)).WaitAsync(Patience));

        held.Release();
        await writer.StopAsync(default);
    }

    [Fact]
    public async Task A_full_queue_refuses_aborts_but_not_completed_rounds()
    {
        using var held = new HeldSave();
        var writer = Writer((_, record) => held.Run(() => Save(record)));
        await writer.StartAsync(default);
        writer.TryEnqueue(1, Record(1), null);
        held.WaitUntilEntered();

        for (int i = 0; i < RoundWriter.MaxWaitingAborts; i++)
        {
            Assert.True(writer.TryEnqueue(1, Record(100 + i, RoundState.Aborted), null));
        }

        bool calledBack = false;
        Assert.False(writer.TryEnqueue(1, Record(2, RoundState.Aborted), _ => calledBack = true));
        Assert.True(writer.TryEnqueue(1, Record(3), null));

        held.Release();
        await writer.WhenIdleAsync().WaitAsync(Patience);
        Assert.False(calledBack);
        Assert.True(writer.TryEnqueue(1, Record(4, RoundState.Aborted), null)); // saved ones free their places
        await writer.StopAsync(default);
    }

    [Fact]
    public async Task Stopping_saves_what_is_queued()
    {
        using var held = new HeldSave();
        var writer = Writer((_, record) => held.Run(() => Save(record)));
        await writer.StartAsync(default);
        for (long id = 1; id <= 5; id++)
        {
            writer.TryEnqueue(1, Record(id), null);
        }

        // The host's token is already spent: the writer has its own limit.
        Task stopping = writer.StopAsync(new CancellationToken(true));
        held.Release();
        await stopping.WaitAsync(Patience);

        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, _saved);
        Assert.True(writer.HasFinished);
    }

    [Fact]
    public async Task Stopping_gives_up_after_its_limit_and_names_the_rounds()
    {
        using var held = new HeldSave();
        var writer = Writer((_, record) => held.Run(() => Save(record)), ShortLimit);
        await writer.StartAsync(default);
        writer.TryEnqueue(1, Record(7001), null);
        held.WaitUntilEntered();
        writer.TryEnqueue(1, Record(7002), null);
        writer.TryEnqueue(1, Record(7003, RoundState.Aborted), null);

        await writer.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Contains("7001, 7002, 7003", Assert.Single(_log.Errors));
    }

    [Fact]
    public async Task An_abandoned_writer_cancels_its_waiters_and_reports_that_it_has_not_finished()
    {
        using var held = new HeldSave();
        var writer = Writer((_, record) => held.Run(() => Save(record)), ShortLimit);
        await writer.StartAsync(default);
        writer.TryEnqueue(1, Record(7001), null);
        held.WaitUntilEntered();
        writer.TryEnqueue(1, Record(7002), null);
        Task waiter = writer.WhenIdleAsync();

        Task stopping = writer.StopAsync(default);
        Task late = writer.WhenIdleAsync(); // asked while stopping
        await stopping.WaitAsync(Patience);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter.WaitAsync(Patience));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => late.WaitAsync(Patience));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WhenIdleAsync().WaitAsync(Patience));
        Assert.False(writer.HasFinished);

        held.Release();
        Assert.True(SpinWait.SpinUntil(() => writer.HasFinished, Patience));
        Assert.Equal(new long[] { 7001 }, _saved);
    }

    [Fact]
    public async Task Stopping_twice_keeps_the_writer_abandoned_and_logs_once()
    {
        using var save = new HeldSave();
        using var callback = new HeldSave();
        var writer = Writer((_, record) => save.Run(() => Save(record)), ShortLimit);
        await writer.StartAsync(default);
        writer.TryEnqueue(1, Record(7001), _ => callback.Run(() => Stored));
        save.WaitUntilEntered();
        writer.TryEnqueue(1, Record(7002), null);

        await writer.StopAsync(default).WaitAsync(Patience);
        await writer.StopAsync(default).WaitAsync(Patience); // the save is still held
        save.Release();
        callback.WaitUntilEntered();
        await writer.StopAsync(default).WaitAsync(Patience); // saved now, only its callback is left

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WhenIdleAsync().WaitAsync(Patience));
        Assert.Contains("7001, 7002", Assert.Single(_log.Errors));
    }

    [Fact]
    public async Task A_stop_that_times_out_in_a_callback_reports_no_unsaved_round()
    {
        using var held = new HeldSave();
        var writer = Writer((_, record) => Save(record), ShortLimit);
        await writer.StartAsync(default);
        writer.TryEnqueue(1, Record(1), _ => held.Run(() => Stored));
        held.WaitUntilEntered();
        Task waiter = writer.WhenIdleAsync();

        await writer.StopAsync(default).WaitAsync(Patience);

        // Its callback has not returned, so the waiter is not told that it has.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter.WaitAsync(Patience));
        Assert.Empty(_log.Errors);
        Assert.False(writer.HasFinished);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WhenIdleAsync().WaitAsync(Patience));

        held.Release();
        Assert.True(SpinWait.SpinUntil(() => writer.HasFinished, Patience));
        await writer.WhenIdleAsync().WaitAsync(Patience); // the thread got through, and nothing was dropped
    }

    [Fact]
    public async Task Stopping_a_writer_that_never_started_with_only_waiters_abandons_nothing()
    {
        var writer = Writer((_, record) => Save(record));
        Task waiter = writer.WhenIdleAsync();

        await writer.StopAsync(default).WaitAsync(Patience);

        await waiter.WaitAsync(Patience);
        await writer.WhenIdleAsync().WaitAsync(Patience);
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public async Task Nothing_is_accepted_after_stopping()
    {
        var writer = Writer((_, record) => Save(record));
        await writer.StartAsync(default);
        await writer.StopAsync(default).WaitAsync(Patience);

        Assert.False(writer.TryEnqueue(1, Record(1), null));
        Assert.False(writer.TryEnqueue(1, Record(2, RoundState.Aborted), null));
        await writer.WhenIdleAsync().WaitAsync(Patience);
        Assert.True(writer.HasFinished);
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public async Task A_round_queued_before_the_start_is_saved()
    {
        var writer = Writer((_, record) => Save(record));
        writer.TryEnqueue(1, Record(1), null);
        await writer.StartAsync(default);
        await writer.WhenIdleAsync().WaitAsync(Patience);

        Assert.Equal(new long[] { 1 }, _saved);
        await writer.StopAsync(default);
    }

    [Fact]
    public async Task Stopping_a_writer_that_never_started_does_not_wait()
    {
        var writer = Writer((_, record) => Save(record), TimeSpan.FromMinutes(1));
        writer.TryEnqueue(1, Record(7001), null);
        Task waiter = writer.WhenIdleAsync();

        await writer.StopAsync(default).WaitAsync(Patience);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter.WaitAsync(Patience));
        Assert.True(writer.HasFinished);
        Assert.Contains("7001", Assert.Single(_log.Errors));
    }

    [Fact]
    public async Task Stopping_an_empty_writer_that_never_started_abandons_nothing()
    {
        var writer = Writer((_, record) => Save(record));

        await writer.StopAsync(default).WaitAsync(Patience);

        await writer.WhenIdleAsync().WaitAsync(Patience);
        Assert.True(writer.HasFinished);
        Assert.Empty(_log.Errors);
    }

    private RoundWriter Writer(Func<long, RankedRoundRecord, SavedRound> save, TimeSpan? stopLimit = null) =>
        new(save, _log, stopLimit);

    private SavedRound Save(RankedRoundRecord record)
    {
        _saved.Enqueue(record.Envelope.RoundId);
        return Stored;
    }

    private static RankedRoundRecord Record(long roundId, RoundState terminal = RoundState.Completed)
    {
        var round = new RankedRound(
            new RankedRoundSetup(
                roundId,
                new byte[32],
                76561198000000001UL,
                RankedBoard.CurrentId,
                TimingRules.V1,
                new ClientClaims("test-build", "none", 2),
                Array.Empty<PingSample>(),
                RankedTransports.Wss),
            0);
        round.Abort(RankedAbortReason.Restart, 0);
        RankedEnvelope envelope = round.Record.Envelope;
        return round.Record with { Envelope = envelope with { End = envelope.End with { Terminal = terminal } } };
    }

    /// <summary>Holds the writer's thread inside a call until released, and says when it got there.</summary>
    private sealed class HeldSave : IDisposable
    {
        private readonly ManualResetEventSlim _entered = new();
        private readonly ManualResetEventSlim _release = new();

        public SavedRound Run(Func<SavedRound> then)
        {
            _entered.Set();
            _release.Wait();
            return then();
        }

        public void WaitUntilEntered() => Assert.True(_entered.Wait(Patience), "the writer never got there");

        public void Release() => _release.Set();

        // Releases for a test that failed early; the events are left to the collector, as the thread may still use them.
        public void Dispose() => Release();
    }

    private sealed class ErrorRecorder : ILogger<RoundWriter>
    {
        private readonly ConcurrentQueue<string> _errors = new();

        public IEnumerable<string> Errors => _errors;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
            {
                _errors.Enqueue(formatter(state, exception));
            }
        }
    }
}
