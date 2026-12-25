using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace PrecisionArena.Server;

/// <summary>
/// Proves a Steam ID with Steam's game-server auth. Every Steam call and all per-ID state live on one pump thread; other
/// threads only queue work, so a session dispose or a cancellation never waits for it. Results complete their tasks
/// asynchronously, so no caller continuation ever runs on the pump.
/// </summary>
public sealed class SteamIdentityVerifier : IIdentityVerifier, IDisposable
{
    public const uint SpacewarAppId = 480;
    public const int PumpIntervalMs = 10;

    private readonly ISteamGameServerApi _api;
    private readonly uint _appId;
    private readonly ILogger<SteamIdentityVerifier> _logger;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Dictionary<ulong, Entry> _entries = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private Thread? _thread;
    private volatile bool _disposed;

    public SteamIdentityVerifier(ISteamGameServerApi api, uint appId, ILogger<SteamIdentityVerifier> logger)
    {
        _api = api;
        _appId = appId;
        _logger = logger;
        _api.AuthResponse += OnAuthResponse;
        _api.LogOnChanged += OnLogOnChanged;
    }

    /// <summary>Starts the pump thread, which calls <see cref="Pump"/> every <see cref="PumpIntervalMs"/>.</summary>
    public void Start()
    {
        if (_thread != null || _disposed)
        {
            return;
        }

        _thread = new Thread(PumpLoop) { IsBackground = true, Name = "SteamIdentityVerifier" };
        _thread.Start();
    }

    /// <summary>Runs queued work, then the api's callbacks. Public so tests drive it.</summary>
    public void Pump()
    {
        while (_work.TryDequeue(out Action? work))
        {
            work();
        }

        _api.RunCallbacks();
    }

    public Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return Task.FromResult(IdentityResult.Unavailable);
        }

        var tcs = new TaskCompletionSource<IdentityResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] copy = ticket.ToArray();
        _work.Enqueue(() => BeginVerify(steamId, copy, withdrawn, tcs, cancellationToken));
        return tcs.Task;
    }

    /// <summary>Stops the pump thread and ends every open session.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Set();
        if (_thread != null && _thread != Thread.CurrentThread)
        {
            _thread.Join();
        }

        _api.AuthResponse -= OnAuthResponse;
        _api.LogOnChanged -= OnLogOnChanged;
        while (_work.TryDequeue(out Action? work))
        {
            work();
        }

        foreach ((ulong steamId, Entry entry) in _entries)
        {
            entry.Accepted?.Lease.Invalidate();
            entry.Pending?.TrySetResult(IdentityResult.Unavailable);
            EndSession(steamId);
        }

        _entries.Clear();
        _stop.Dispose();
    }

    private void PumpLoop()
    {
        while (!_stop.IsSet)
        {
            try
            {
                Pump();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Steam pump failed");
            }

            _stop.Wait(PumpIntervalMs);
        }
    }

    private void BeginVerify(ulong steamId, byte[] ticket, Action<string> withdrawn, TaskCompletionSource<IdentityResult> tcs, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            tcs.TrySetCanceled(ct);
            return;
        }

        if (_disposed || !_api.LoggedOn)
        {
            tcs.TrySetResult(IdentityResult.Unavailable);
            return;
        }

        _entries.TryGetValue(steamId, out Entry? existing);
        if (existing?.Pending != null)
        {
            _logger.LogWarning("Steam sign-in for {SteamId} refused: one is already pending", steamId);
            tcs.TrySetResult(IdentityResult.Rejected);
            return;
        }

        SteamBeginAuthResult begin;
        try
        {
            begin = _api.BeginAuthSession(ticket, steamId);
            if (begin == SteamBeginAuthResult.DuplicateRequest && existing?.Accepted != null)
            {
                // A second sign-in for an ID that has a session: the old one is superseded and must not end the new one.
                existing.Accepted.Lease.Invalidate();
                _entries.Remove(steamId);
                _api.EndAuthSession(steamId);
                existing = null;
                begin = _api.BeginAuthSession(ticket, steamId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Steam refused to begin a session for {SteamId}", steamId);
            tcs.TrySetResult(IdentityResult.Unavailable);
            return;
        }

        if (begin != SteamBeginAuthResult.Ok)
        {
            _logger.LogInformation("Steam refused the ticket of {SteamId}: {Result}", steamId, begin);
            tcs.TrySetResult(IdentityResult.Rejected);
            return;
        }

        existing?.Accepted?.Lease.Invalidate();
        var entry = new Entry { Pending = tcs, Withdrawn = withdrawn };
        _entries[steamId] = entry;
        if (ct.CanBeCanceled)
        {
            // The registration is left to the token: its callback only queues work and finds nothing once the entry is done.
            ct.Register(() => _work.Enqueue(() => CancelPending(steamId, tcs, ct)));
        }
    }

    private void CancelPending(ulong steamId, TaskCompletionSource<IdentityResult> tcs, CancellationToken ct)
    {
        if (_entries.TryGetValue(steamId, out Entry? entry) && ReferenceEquals(entry.Pending, tcs))
        {
            _entries.Remove(steamId);
            EndSession(steamId);
            tcs.TrySetCanceled(ct);
        }
    }

    private void OnAuthResponse(ulong steamId, SteamAuthResponse response)
    {
        if (!_entries.TryGetValue(steamId, out Entry? entry))
        {
            return;
        }

        bool ok = response == SteamAuthResponse.Ok || (response == SteamAuthResponse.NoLicenseOrExpired && _appId == SpacewarAppId);
        if (entry.Pending is { } pending)
        {
            if (ok)
            {
                entry.Pending = null;
                entry.Accepted = IdentityResult.Accepted(new Session(this, steamId));
                pending.TrySetResult(entry.Accepted);
            }
            else
            {
                _logger.LogInformation("Steam did not accept the ticket of {SteamId}: {Response}", steamId, response);
                _entries.Remove(steamId);
                EndSession(steamId);
                pending.TrySetResult(IdentityResult.Rejected);
            }

            return;
        }

        if (!ok)
        {
            entry.Accepted?.Lease.Invalidate();
            _logger.LogInformation("Steam withdrew the ticket of {SteamId}: {Response}", steamId, response);
            _entries.Remove(steamId);
            EndSession(steamId);
            try
            {
                entry.Withdrawn?.Invoke(response.ToString());
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The withdrawal callback for {SteamId} failed", steamId);
            }
        }
    }

    private void OnLogOnChanged(bool loggedOn)
    {
        _logger.LogInformation("Steam game server logged {State}", loggedOn ? "on" : "off");
        if (loggedOn)
        {
            return;
        }

        List<ulong>? lost = null;
        foreach ((ulong steamId, Entry entry) in _entries)
        {
            if (entry.Pending != null)
            {
                (lost ??= new List<ulong>()).Add(steamId);
            }
        }

        if (lost == null)
        {
            return;
        }

        foreach (ulong steamId in lost)
        {
            _entries[steamId].Pending!.TrySetResult(IdentityResult.Unavailable);
            _entries.Remove(steamId);
            EndSession(steamId);
        }
    }

    private void EndSession(ulong steamId)
    {
        try
        {
            _api.EndAuthSession(steamId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ending the Steam session of {SteamId} failed", steamId);
        }
    }

    private void ReleaseSession(ulong steamId, Session session)
    {
        if (_entries.TryGetValue(steamId, out Entry? entry) && ReferenceEquals(entry.Accepted?.Session, session))
        {
            entry.Accepted.Lease.Invalidate();
            _entries.Remove(steamId);
            EndSession(steamId);
        }
    }

    private sealed class Entry
    {
        public TaskCompletionSource<IdentityResult>? Pending { get; set; }

        public IdentityResult? Accepted { get; set; }

        public Action<string>? Withdrawn { get; set; }
    }

    private sealed class Session : IDisposable
    {
        private readonly SteamIdentityVerifier _owner;
        private readonly ulong _steamId;
        private int _disposed;

        public Session(SteamIdentityVerifier owner, ulong steamId)
        {
            _owner = owner;
            _steamId = steamId;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner._work.Enqueue(() => _owner.ReleaseSession(_steamId, this));
            }
        }
    }
}
