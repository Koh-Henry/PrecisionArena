using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PrecisionArena.Server;

/// <summary>A connection that <see cref="StoreWatch"/> tells what the store now says about its player.</summary>
public interface IWatchedPlayer
{
    /// <summary>Null until the player has signed in.</summary>
    long? PlayerId { get; }

    void SetAccess(PlayerAccess access);
}

/// <summary>
/// Once every interval, asks the store whether the signed-in players are blocked or forgotten and reads the free disk
/// space. It does this on its own, so that no round start waits for the disk or holds a lock across it. A check that
/// fails keeps the last answers and logs once until it recovers.
/// </summary>
public sealed class StoreWatch : BackgroundService
{
    private readonly Func<IReadOnlyCollection<IWatchedPlayer>> _players;
    private readonly Func<IReadOnlyCollection<long>, IReadOnlyDictionary<long, bool>> _blockedById;
    private readonly Func<long> _freeBytes;
    private readonly long _minFreeBytes;
    private readonly TimeSpan _interval;
    private readonly ILogger<StoreWatch> _logger;
    private volatile bool _isDiskLow;
    private bool _playerCheckFailed;
    private bool _diskCheckFailed;

    public StoreWatch(
        Func<IReadOnlyCollection<IWatchedPlayer>> players,
        Func<IReadOnlyCollection<long>, IReadOnlyDictionary<long, bool>> blockedById,
        Func<long> freeBytes, long minFreeBytes, TimeSpan interval, ILogger<StoreWatch> logger)
    {
        _players = players;
        _blockedById = blockedById;
        _freeBytes = freeBytes;
        _minFreeBytes = minFreeBytes;
        _interval = interval;
        _logger = logger;
    }

    public bool IsDiskLow => _isDiskLow;

    internal void CheckOnce()
    {
        CheckPlayers();
        CheckDisk();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield(); // the first check must not hold up the host's start
        using var timer = new PeriodicTimer(_interval);
        try
        {
            do
            {
                CheckOnce();
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // The host is stopping.
        }
    }

    private void CheckPlayers()
    {
        try
        {
            // Each id is read once: a connection that changes during the query is judged on the next check.
            var signedIn = new List<(IWatchedPlayer Player, long Id)>();
            foreach (IWatchedPlayer player in _players())
            {
                if (player.PlayerId is { } id)
                {
                    signedIn.Add((player, id));
                }
            }

            IReadOnlyDictionary<long, bool> blocked = _blockedById(signedIn.Select(p => p.Id).ToArray());
            foreach ((IWatchedPlayer player, long id) in signedIn)
            {
                player.SetAccess(
                    !blocked.TryGetValue(id, out bool isBlocked) ? PlayerAccess.Forgotten
                    : isBlocked ? PlayerAccess.Blocked
                    : PlayerAccess.Allowed);
            }

            _playerCheckFailed = false;
        }
        catch (Exception e)
        {
            if (!_playerCheckFailed)
            {
                _logger.LogError(e, "Checking for blocked and forgotten players failed");
            }

            _playerCheckFailed = true;
        }
    }

    private void CheckDisk()
    {
        try
        {
            _isDiskLow = _freeBytes() < _minFreeBytes;
            _diskCheckFailed = false;
        }
        catch (Exception e)
        {
            if (!_diskCheckFailed)
            {
                _logger.LogError(e, "Reading the free disk space failed");
            }

            _diskCheckFailed = true;
        }
    }
}
