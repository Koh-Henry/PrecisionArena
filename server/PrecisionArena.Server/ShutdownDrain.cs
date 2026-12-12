using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PrecisionArena.Server;

/// <summary>
/// Stopping the server: new connections and rounds are refused and connections without a round close at once, while
/// running rounds play on, and their results reach the games, for up to <see cref="RankedServerOptions.ShutdownDrainMs"/>.
/// The rounds left then are aborted, and the round channel stops.
/// </summary>
/// <remarks>
/// All of it happens in <see cref="StoppingAsync"/>, which the host finishes before it stops any service: the scheduler
/// still ticks and Kestrel still serves meanwhile. Nothing may act on <c>ApplicationStopping</c> instead: on Ctrl+C and
/// SIGTERM it fires before the drain has begun.
/// </remarks>
internal sealed class ShutdownDrain : IHostedLifecycleService
{
    private readonly RankedServerOptions _options;
    private readonly ConnectionRegistry<PlayerConnection> _registry;
    private readonly ChannelListener? _listener;
    private readonly ILogger<ShutdownDrain> _logger;

    /// <summary><paramref name="listener"/> is null when the channel is disabled.</summary>
    public ShutdownDrain(
        RankedServerOptions options, ConnectionRegistry<PlayerConnection> registry, ChannelListener? listener, ILogger<ShutdownDrain> logger)
    {
        _options = options;
        _registry = registry;
        _listener = listener;
        _logger = logger;
    }

    /// <summary>Never throws, and waits no longer than the drain or the host's own <paramref name="cancellationToken"/>.</summary>
    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        Attempt(_registry.BeginDrain);
        _logger.LogInformation(
            "The server is stopping: {Rounds} rounds are running and have up to {DrainMs} ms to finish", _registry.RunningRounds, _options.ShutdownDrainMs);
        await WaitForRoundsAsync(cancellationToken);

        // Also counts a round that has just ended, if its game hasn't acknowledged the result yet.
        int cutOff = _registry.RunningRounds;
        Attempt(_registry.EndDrain);
        _logger.LogInformation("The shutdown drain has ended: {Rounds} rounds were cut off", cutOff);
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
        catch (Exception e)
        {
            _logger.LogError(e, "A step of the shutdown failed");
        }
    }
}
