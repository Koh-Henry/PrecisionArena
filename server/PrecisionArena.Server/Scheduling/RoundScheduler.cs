using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PrecisionArena.Server;

/// <summary>
/// One dedicated thread that ticks every registered connection, then sleeps 1 ms. Each pass ticks a snapshot
/// of the registrations, so registering or unregistering never waits on a pass. A tickable that throws is
/// logged and the others still tick.
/// </summary>
public sealed class RoundScheduler : IHostedService
{
    private readonly ILogger<RoundScheduler> _logger;
    private readonly Lock _gate = new();
    private volatile ITickable[] _tickables = [];
    private volatile bool _stopping;
    private Thread? _thread;

    public RoundScheduler(ILogger<RoundScheduler> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public void Register(ITickable tickable)
    {
        ArgumentNullException.ThrowIfNull(tickable);
        lock (_gate)
        {
            _tickables = [.. _tickables, tickable];
        }
    }

    public void Unregister(ITickable tickable)
    {
        lock (_gate)
        {
            _tickables = _tickables.Where(t => !ReferenceEquals(t, tickable)).ToArray();
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stopping = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "RoundScheduler" };
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;
        _thread?.Join();
        _thread = null;
        return Task.CompletedTask;
    }

    private void Run()
    {
        bool raised = WindowsTimerResolution.TryRaise();
        if (!raised && OperatingSystem.IsWindows())
        {
            _logger.LogWarning("Raising the Windows timer resolution failed, so target changes may be sent up to ~16 ms late");
        }

        // Windows 11 can otherwise ignore the 1 ms request for a process with no visible window.
        if (OperatingSystem.IsWindows() && !WindowsTimerResolution.TryIgnoreThrottling())
        {
            _logger.LogWarning("Opting out of Windows timer throttling failed, so on a machine that throttles, ticks may come up to ~16 ms late");
        }

        try
        {
            while (!_stopping)
            {
                foreach (ITickable tickable in _tickables)
                {
                    try
                    {
                        tickable.OnTick(ServerClock.NowUs);
                    }
                    catch (Exception e)
                    {
                        _logger.LogError(e, "A scheduled tick failed");
                    }
                }

                Thread.Sleep(1);
            }
        }
        finally
        {
            if (raised)
            {
                WindowsTimerResolution.Restore();
            }
        }
    }
}
