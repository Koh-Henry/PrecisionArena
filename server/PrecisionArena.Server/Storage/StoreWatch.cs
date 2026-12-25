using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PrecisionArena.Server;

/// <summary>Refresh admission decisions without doing I/O on the scheduler or under a connection lock.</summary>
internal sealed class StoreWatch(
    ConnectionRegistry<PlayerConnection> registry,
    RankedStore store,
    RankedServerOptions options,
    ILogger<StoreWatch> logger) : BackgroundService
{
    private readonly long _reserve = options.MinFreeDiskMb * 1024L * 1024L;
    private volatile HashSet<PlayerConnection> _blocked = [];
    private volatile bool _diskLow = options.MinFreeDiskMb > 0;
    private bool _diskCheckFailed;
    private bool _blockCheckFailed;

    internal bool IsDiskLow => _diskLow;
    internal bool IsBlocked(PlayerConnection connection) => _blocked.Contains(connection);

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Make the first decision before any player can start, even on a nearly full disk.
        CheckDisk();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(options.StoreWatchIntervalMs));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            CheckDisk();
            CheckPlayers();
        }
    }

    private void CheckDisk()
    {
        try
        {
            _diskLow = _reserve > 0 && store.AvailableFreeBytes() < _reserve;
            _diskCheckFailed = false;
        }
        catch (Exception)
        {
            if (!_diskCheckFailed)
            {
                logger.LogError("Could not check ranked disk space. Keeping the last admission decision.");
            }

            _diskCheckFailed = true;
        }
    }

    private void CheckPlayers()
    {
        try
        {
            var players = registry.SignedIn();
            // A late answer for an old session cannot block a replacement that just passed sign-in.
            if (players.Length == 0)
            {
                if (_blocked.Count != 0)
                {
                    _blocked = [];
                }

                return;
            }

            var blocked = store.ReadBlocks(players.Select(pair => pair.Key));
            _blocked = players.Where(pair => blocked.Contains(pair.Key)).Select(pair => pair.Value).ToHashSet();
            _blockCheckFailed = false;
        }
        catch (Exception)
        {
            if (!_blockCheckFailed)
            {
                logger.LogError("Could not refresh ranked blocks. Keeping the last admission decisions.");
            }

            _blockCheckFailed = true;
        }
    }
}
