using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PrecisionArena.Server;
using Xunit;

namespace PrecisionArena.Server.Tests;

public class StoreWatchTests
{
    private const long MinFree = 1000;

    private readonly List<IWatchedPlayer> _players = new();
    private readonly Dictionary<long, bool> _blocked = new();
    private readonly RecordingLogger _logger = new();
    private long _free = MinFree;
    private bool _storeFails;
    private bool _diskFails;

    private StoreWatch Watch(TimeSpan? interval = null) => new(
        () => _players,
        ids => _storeFails ? throw new InvalidOperationException("store") : ids.Where(_blocked.ContainsKey).Distinct().ToDictionary(id => id, id => _blocked[id]),
        () => _diskFails ? throw new InvalidOperationException("disk") : _free,
        MinFree,
        interval ?? TimeSpan.FromSeconds(1),
        _logger);

    private Player Add(long? id)
    {
        var player = new Player(id);
        _players.Add(player);
        return player;
    }

    [Fact]
    public void A_blocked_player_and_a_forgotten_one_are_told()
    {
        Player blocked = Add(1), allowed = Add(2), forgotten = Add(3);
        _blocked[1] = true;
        _blocked[2] = false;

        Watch().CheckOnce();

        Assert.Equal(PlayerAccess.Blocked, blocked.Access);
        Assert.Equal(PlayerAccess.Allowed, allowed.Access);
        Assert.Equal(PlayerAccess.Forgotten, forgotten.Access);
    }

    [Fact]
    public void An_unblocked_player_is_allowed_again()
    {
        Player player = Add(1);
        StoreWatch watch = Watch();
        _blocked[1] = true;
        watch.CheckOnce();

        _blocked[1] = false;
        watch.CheckOnce();

        Assert.Equal(PlayerAccess.Allowed, player.Access);
    }

    [Fact]
    public void A_player_still_signing_in_is_skipped()
    {
        Player player = Add(null);

        Watch().CheckOnce();

        Assert.Null(player.Access);
    }

    [Fact]
    public void Each_player_id_is_read_once_per_check()
    {
        Player player = Add(1);
        _blocked[1] = false;

        Watch().CheckOnce();

        Assert.Equal(1, player.Reads);
    }

    [Fact]
    public void Low_disk_space_is_seen_and_clears()
    {
        StoreWatch watch = Watch();
        watch.CheckOnce();
        Assert.False(watch.IsDiskLow);

        _free = MinFree - 1;
        watch.CheckOnce();
        Assert.True(watch.IsDiskLow);

        _free = MinFree;
        watch.CheckOnce();
        Assert.False(watch.IsDiskLow);
    }

    [Fact]
    public void A_failed_check_keeps_the_last_answers_and_logs_once_until_it_recovers()
    {
        Player player = Add(1);
        _blocked[1] = true;
        _free = 0;
        StoreWatch watch = Watch();
        watch.CheckOnce();

        _blocked[1] = false;
        _free = MinFree;
        _storeFails = _diskFails = true;
        watch.CheckOnce();
        watch.CheckOnce();

        Assert.Equal(PlayerAccess.Blocked, player.Access);
        Assert.True(watch.IsDiskLow);
        Assert.Equal(2, _logger.Errors.Count); // one for each check that fails

        _storeFails = _diskFails = false;
        watch.CheckOnce();
        _storeFails = _diskFails = true;
        watch.CheckOnce();

        Assert.Equal(4, _logger.Errors.Count);
    }

    [Fact]
    public void A_failed_player_check_does_not_stop_the_disk_check()
    {
        Add(1);
        _storeFails = true;
        _free = 0;
        StoreWatch watch = Watch();

        watch.CheckOnce();

        Assert.True(watch.IsDiskLow);
    }

    [Fact]
    public async Task The_service_keeps_checking_after_a_failure_and_stops_with_the_host()
    {
        Player player = Add(1);
        _blocked[1] = true;
        _storeFails = true;
        using StoreWatch watch = Watch(TimeSpan.FromMilliseconds(10));

        await watch.StartAsync(CancellationToken.None);
        await Until(() => !_logger.Errors.IsEmpty);
        _storeFails = false;
        await Until(() => player.Access == PlayerAccess.Blocked);
        await watch.StopAsync(CancellationToken.None);

        Assert.True(watch.ExecuteTask!.IsCompletedSuccessfully);
    }

    private static async Task Until(Func<bool> done)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!done())
        {
            await Task.Delay(5, limit.Token);
        }
    }

    private sealed class Player(long? id) : IWatchedPlayer
    {
        public int Reads { get; private set; }

        public PlayerAccess? Access { get; private set; }

        public long? PlayerId
        {
            get
            {
                Reads++;
                return id;
            }
        }

        public void SetAccess(PlayerAccess access) => Access = access;
    }

    private sealed class RecordingLogger : ILogger<StoreWatch>
    {
        public ConcurrentQueue<string> Errors { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Errors.Enqueue(formatter(state, exception));
    }
}
