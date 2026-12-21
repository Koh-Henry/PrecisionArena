using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PrecisionArena.Server;

/// <summary>
/// Stopping the server: new connections and rounds are refused and connections without a round close at once, while
/// running rounds play on, and their results reach the games, for up to <see cref="RankedServerOptions.ShutdownDrainMs"/>.
/// The rounds left then are aborted. The channel stays up during a bounded flush of writes and closing deliveries.
/// </summary>
/// <remarks>
/// All of it happens in <see cref="StoppingAsync"/>, which the host finishes before it stops any service: the scheduler
/// still ticks and Kestrel still serves meanwhile. Nothing may act on <c>ApplicationStopping</c> instead: on Ctrl+C and
/// SIGTERM it fires before the drain has begun.
/// </remarks>
internal sealed class ShutdownDrain : IHostedLifecycleService
{
    // Leave 3 s of the host's 15 s margin for socket and service cleanup.
    private static readonly TimeSpan FlushLimit = TimeSpan.FromSeconds(12);
    private readonly RankedServerOptions _options;
    private readonly ConnectionRegistry<PlayerConnection> _registry;
    private readonly RankedWriter _writer;
    private readonly ShutdownStatus _status;
    private readonly ChannelListener? _listener;
    private readonly ILogger<ShutdownDrain> _logger;

    /// <summary><paramref name="listener"/> is null when the channel is disabled.</summary>
    public ShutdownDrain(
        RankedServerOptions options, ConnectionRegistry<PlayerConnection> registry, RankedWriter writer, ShutdownStatus status,
        ChannelListener? listener, ILogger<ShutdownDrain> logger)
    {
        _options = options;
        _registry = registry;
        _writer = writer;
        _status = status;
        _listener = listener;
        _logger = logger;
    }

    /// <summary>The host's <paramref name="cancellationToken"/> can shorten both the drain and the final flush.</summary>
    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        long failures = _writer.FailureCount;
        Attempt(_registry.BeginDrain);
        _logger.LogInformation(
            "The server is stopping: {Rounds} rounds are running and have up to {DrainMs} ms to finish", _registry.RunningRounds, _options.ShutdownDrainMs);
        await WaitForRoundsAsync(cancellationToken);

        // EndDrain submits the last aborts and registers outstanding deliveries before FinishAsync seals intake.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(FlushLimit);
        _logger.LogInformation("The shutdown drain has ended with {Rounds} round places still held", _registry.RunningRounds);
        Attempt(_registry.EndDrain);
        await FlushAsync(limit.Token);
        _status.Failed |= _writer.FailureCount != failures || _status.UnfinishedIds.Length != 0;
        if (_status.Failed)
        {
            _logger.LogError("Ranked shutdown failed with {Count} unfinished saves", _status.UnfinishedIds.Length);
            foreach (long id in _status.UnfinishedIds)
            {
                _logger.LogError("Unfinished ranked save for round {RoundId}", id);
            }
        }

        if (_listener is not null)
        {
            Attempt(_listener.Dispose);
        }
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task FlushAsync(CancellationToken limit)
    {
        long[]? atDeadline = null;
        try
        {
            // Worker completion can precede settlement. A committed channel result can still be
            // waiting behind a full datagram after settlement released its round place.
            Task<bool> finished = _writer.FinishAsync(limit);
            Task flush = Task.WhenAll(finished, _registry.WhenNoRoundsAsync(limit), _status.WhenDeliveredAsync(limit));
            // Snapshot before late completions can remove IDs while cancelled waiters resume.
            using var snapshot = limit.Register(() => atDeadline = _writer.PendingIds);
            await flush;
            _status.Failed |= !await finished;
        }
        catch (Exception)
        {
            // Includes the shared deadline. A late save is still observed by its original connection.
            _status.Failed = true;
        }

        _status.UnfinishedIds = atDeadline ?? _writer.PendingIds;
    }

    private async Task WaitForRoundsAsync(CancellationToken cancellationToken)
    {
        if (_options.ShutdownDrainMs == 0)
        {
            return;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_options.ShutdownDrainMs);
        try
        {
            await _registry.WhenNoRoundsAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            // The drain's time, or the host's, is up: the rounds still running are cut off.
        }
    }

    /// <summary>Runs one step of the stop. A connection that fails while closing must not keep the steps after it from running.</summary>
    private void Attempt(Action step)
    {
        try
        {
            step();
        }
        catch (Exception)
        {
            _status.Failed = true;
            _logger.LogError("A step of the ranked shutdown failed");
        }
    }
}
