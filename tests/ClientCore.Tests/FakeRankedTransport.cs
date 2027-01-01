using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore.Tests;

internal sealed class FakeRankedTransport : IRankedTransport
{
    private readonly ConcurrentQueue<RankedClientMessage> _sent = new();
    private readonly SemaphoreSlim _sentSignal = new(0);

    public event Action<RankedServerMessage, long>? Received;

    private event Action<string>? _closed;
    public event Action<string>? Closed
    {
        add
        {
            if (SubscribeFailure is { } failure) throw failure;
            _closed += value;
        }
        remove => _closed -= value;
    }

    public RankedTransportFailure Failure { get; private set; }

    public Exception? SubscribeFailure { get; init; }

    public Exception? ConnectFailure { get; set; }

    /// <summary>Runs inside <see cref="ConnectAsync"/>, before it returns; for what a server sends right after the upgrade.</summary>
    public Action? OnConnect { get; set; }

    public bool Disposed { get; private set; }

    public IReadOnlyCollection<RankedClientMessage> Sent => _sent.ToArray();

    public Task ConnectAsync(RankedServerEndpoint endpoint, CancellationToken cancellationToken)
    {
        OnConnect?.Invoke();
        return ConnectFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
    }

    public Task SendAsync(RankedClientMessage message, CancellationToken cancellationToken)
    {
        _sent.Enqueue(message);
        _sentSignal.Release();
        return Task.CompletedTask;
    }

    public async Task<RankedClientMessage> NextSentAsync()
    {
        if (!await _sentSignal.WaitAsync(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("nothing was sent");
        }

        // Messages are consumed in send order; the queue is only a record, so peek by count.
        return _sent.ElementAt(Interlocked.Increment(ref _consumed) - 1);
    }

    private int _consumed;

    public void Deliver(RankedServerMessage message, long receiptUs = 0) => Received?.Invoke(message, receiptUs);

    public void Close(string reason, RankedTransportFailure failure = RankedTransportFailure.None)
    {
        Failure = failure;
        _closed?.Invoke(reason);
    }

    public void Dispose() => Disposed = true;
}
