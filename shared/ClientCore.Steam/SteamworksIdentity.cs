using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace PrecisionArena.ClientCore.Steam;

/// <summary>
/// The signed-in Steam user (Steamworks.NET, App ID 480 from steam_appid.txt). Every Steam call after start-up runs on the pump
/// thread: callers queue work, and their continuations run off it (RunContinuationsAsynchronously). <see cref="Start"/> runs
/// Init on the caller's thread before the pump begins, and <see cref="Dispose"/> runs Shutdown on the caller's thread after the pump
/// has stopped.
/// </summary>
public sealed class SteamworksIdentity : IRankedIdentity
{
    public const int PumpIntervalMs = 10;
    public const int TicketTimeoutMs = 10_000;
    public const int MaxTicketBytes = 1024;

    private const long RetryIntervalMs = 100;
    private const int MaxNameRequests = 8;
    private static readonly TimeSpan NameTimeout = TimeSpan.FromSeconds(2);

    private readonly ISteamClientApi _api;
    private readonly TimeSpan _ticketTimeout;
    private readonly TimeProvider _clock;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Dictionary<uint, Request> _byHandle = new();
    private readonly List<Request> _pending = new();
    // Every request that has not settled, so Dispose can fail one the pump never began.
    private readonly ConcurrentDictionary<Request, byte> _live = new();
    private readonly ConcurrentQueue<Action> _social = new();
    private readonly Dictionary<ulong, NameLookup> _names = new();
    private int _requestedNames;
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread? _pump;
    private readonly ulong _steamId;
    private uint _lastHandle;
    private string? _callbackFailure;
    private int _disposed;

    internal SteamworksIdentity(ISteamClientApi api, bool startPump, TimeSpan ticketTimeout, TimeProvider? clock = null)
    {
        _api = api;
        _ticketTimeout = ticketTimeout;
        _clock = clock ?? TimeProvider.System;
        SteamInitResult result = api.Init(out string detail);
        if (result != SteamInitResult.Ok)
        {
            throw new SteamStartException(Failure(result), Message(result, detail));
        }

        try
        {
            _steamId = api.SteamId;
            api.TicketReady += OnTicketReady;
            api.ShutdownRequested += OnShutdownRequested;
            if (startPump)
            {
                _pump = new Thread(PumpLoop) { Name = "steam-callbacks", IsBackground = true };
                _pump.Start();
            }
        }
        catch
        {
            api.TicketReady -= OnTicketReady;
            api.ShutdownRequested -= OnShutdownRequested;
            api.Shutdown();
            _stop.Dispose();
            throw;
        }
    }

    /// <summary>Starts Steam for App ID 480 and a pump thread. Throws <see cref="SteamStartException"/>.</summary>
    public static SteamworksIdentity Start() =>
        new(new SteamworksClientApi(), startPump: true, TimeSpan.FromMilliseconds(TicketTimeoutMs));

    /// <summary>Game entry point. Keep native startup diagnostics out of the ranked UI.</summary>
    public static IRankedIdentity StartRanked() => StartRanked(new SteamworksClientApi());

    internal static IRankedIdentity StartRanked(ISteamClientApi api)
    {
        try
        {
            return new SteamworksIdentity(api, startPump: true, TimeSpan.FromMilliseconds(TicketTimeoutMs));
        }
        catch (SteamStartException error)
        {
            throw new RankedEnvironmentException(error.Failure switch
            {
                SteamStartFailure.NativeLibraryMissing or SteamStartFailure.VersionMismatch => RankedEnvironmentException.MissingRuntime,
                SteamStartFailure.SteamNotRunning => RankedEnvironmentException.SteamClosed,
                _ => RankedEnvironmentException.AuthenticationUnavailable,
            });
        }
        catch (Exception error) when (IsSteamFailure(error))
        {
            throw new RankedEnvironmentException(FailureCode(error));
        }
    }

    public ulong SteamId => _steamId;

    public Task<ulong[]> GetImmediateFriendsAsync(CancellationToken token) =>
        QueueSocial<ulong[]>(token, source =>
        {
            ulong[]? friends;
            try
            {
                friends = _callbackFailure is null ? ReadFriends(token) : null;
            }
            catch (Exception error) when (IsSteamFailure(error))
            {
                friends = null;
            }

            if (CancelIfNeeded(source, token))
            {
                return;
            }
            if (friends is null)
            {
                source.TrySetException(new InvalidOperationException("Steam friends unavailable."));
            }
            else
            {
                source.TrySetResult(friends);
            }
        });

    public Task<string?> GetNameAsync(ulong steamId, CancellationToken token)
    {
        long start = _clock.GetTimestamp();
        return QueueSocial<string?>(token, source =>
        {
            if (_callbackFailure is not null || _clock.GetElapsedTime(start) >= NameTimeout)
            {
                source.TrySetResult(null);
                return;
            }

            if (!_names.TryGetValue(steamId, out NameLookup? lookup) || _clock.GetElapsedTime(lookup.Start) >= NameTimeout)
            {
                if (lookup is not null)
                {
                    FinishName(steamId, lookup, null);
                }

                lookup = new NameLookup(start);
                _names.Add(steamId, lookup);
            }

            lookup.Waiters.Add((source, token));
        });
    }

    /// <summary>
    /// A ticket naming no recipient. Fails with SteamSignedOutException when signed out,
    /// InvalidOperationException on refusal, RankedEnvironmentException if callback dispatch failed
    /// or TimeoutException when Steam issues none in time.
    /// </summary>
    public Task<byte[]> GetTicketAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<byte[]>(cancellationToken);
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.FromException<byte[]>(new ObjectDisposedException(nameof(SteamworksIdentity)));
        }

        if (Volatile.Read(ref _callbackFailure) is { } code)
        {
            return Task.FromException<byte[]>(new RankedEnvironmentException(code));
        }

        var request = new Request(Stopwatch.GetTimestamp() + (long)(_ticketTimeout.TotalSeconds * Stopwatch.Frequency), cancellationToken);
        if (cancellationToken.CanBeCanceled)
        {
            request.Registration = cancellationToken.Register(() => _work.Enqueue(() => Finish(request, canceled: true, null)));
        }

        _live[request] = 0;
        _work.Enqueue(() => Begin(request));
        if (Volatile.Read(ref _disposed) != 0)
        {
            // Dispose may have drained before this request was tracked.
            FailDisposed(request);
        }

        return request.Source.Task;
    }

    /// <summary>Cancels the last ticket requested and fails a ticket still pending. Does nothing when none was requested.</summary>
    public void CancelTicket()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            _work.Enqueue(CancelLast);
        }
    }

    /// <summary>Stops the pump and shuts Steam down once. Pending tickets fail and social lookups are cancelled.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Set();
        if (_pump is null)
        {
            CancelBeforeShutdown();
        }
        else if (_pump != Thread.CurrentThread)
        {
            _pump.Join();
        }

        _api.TicketReady -= OnTicketReady;
        _api.ShutdownRequested -= OnShutdownRequested;
        Drain();
        PumpSocial();
        _api.Shutdown();
        _stop.Dispose();
    }

    /// <summary>Handle tickets and callbacks first so name lookups see the latest Steam cache.</summary>
    internal void Pump()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        while (_work.TryDequeue(out Action? work))
        {
            work();
        }

        long now = Stopwatch.GetTimestamp();
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            Request r = _pending[i];
            if (now >= r.Deadline)
            {
                Finish(r, canceled: false, new TimeoutException("Steam did not issue a ticket in time."));
            }
            else if (r.Handle == 0 && now >= r.NextTry)
            {
                Attempt(r);
            }
        }

        if (_callbackFailure is null)
        {
            try
            {
                _api.RunCallbacks();
            }
            catch (Exception error) when (IsSteamFailure(error))
            {
                // A broken dispatcher cannot confirm another ticket. Keep serving cancellations
                // and social fallbacks until the owner joins this pump and shuts Steam down.
                FailCallbacks(FailureCode(error));
            }
        }

        PumpSocial();
    }

    private void OnShutdownRequested()
    {
        // Quitting Steam need not withdraw an issued ticket. Cancel while IPC still works.
        // The server sees the withdrawal and owns the abort, just as for any other revoked ticket.
        FailCallbacks(RankedEnvironmentException.SteamClosed);
        CancelLast();
    }

    private void FailCallbacks(string code)
    {
        Volatile.Write(ref _callbackFailure, code);
        foreach (Request request in _live.Keys)
        {
            Finish(request, request.Token.IsCancellationRequested, new RankedEnvironmentException(code));
        }
    }

    private void PumpLoop()
    {
        while (!_stop.IsSet)
        {
            Pump();
            _stop.Wait(PumpIntervalMs);
        }

        CancelBeforeShutdown();
    }

    private void CancelBeforeShutdown()
    {
        // Dispose can overtake the queued CancelTicket. Release issued handles on the pump
        // without starting queued work or changing the disposal error for pending requests.
        foreach (uint handle in _byHandle.Keys)
        {
            CancelHandle(handle);
        }

        if (_lastHandle != 0 && !_byHandle.ContainsKey(_lastHandle))
        {
            CancelHandle(_lastHandle);
        }
    }

    private void CancelHandle(uint handle)
    {
        try
        {
            _api.CancelTicket(handle);
        }
        catch (Exception error) when (IsSteamFailure(error))
        {
            // A missing or failing native cancel must not terminate the pump or prevent Shutdown.
        }
    }

    private Task<T> QueueSocial<T>(CancellationToken token, Action<TaskCompletionSource<T>> begin)
    {
        if (token.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(token);
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.FromException<T>(new ObjectDisposedException(nameof(SteamworksIdentity)));
        }

        var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _social.Enqueue(() =>
        {
            if (!CancelIfNeeded(source, token))
            {
                begin(source);
            }
        });
        // Dispose may have drained the queue just before admission.
        CancelIfNeeded(source, token);
        return source.Task;
    }

    private bool CancelIfNeeded<T>(TaskCompletionSource<T> source, CancellationToken token)
    {
        if (!token.IsCancellationRequested && Volatile.Read(ref _disposed) == 0)
        {
            return false;
        }

        source.TrySetCanceled(token);
        return true;
    }

    private static bool IsSteamFailure(Exception error) => error is InvalidOperationException
        or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException;

    private static string FailureCode(Exception error) => SteamworksClientApi.MissingRuntime(error)
        ? RankedEnvironmentException.MissingRuntime
        : RankedEnvironmentException.AuthenticationUnavailable;

    private ulong[]? ReadFriends(CancellationToken token)
    {
        int count = _api.LoggedOn ? _api.ImmediateFriendCount() : -1;
        if (count < 0)
        {
            return null;
        }

        var friends = new ulong[count];
        for (int i = 0; i < count; i++)
        {
            if (token.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
            {
                return null;
            }

            // Steam returns the nil ID if the index is no longer valid.
            friends[i] = _api.ImmediateFriendAt(i);
            if (friends[i] == 0)
            {
                return null;
            }
        }

        return friends;
    }

    private void PumpSocial()
    {
        while (_social.TryDequeue(out Action? begin))
        {
            begin();
        }

        foreach ((ulong id, NameLookup lookup) in _names)
        {
            lookup.Waiters.RemoveAll(waiter => CancelIfNeeded(waiter.Source, waiter.Token));

            // Steam has no cancellation handle for a name. An issued request still occupies
            // its slot until the cache fills or the deadline passes, even if all callers left.
            string? name = null;
            if (_callbackFailure is null && Volatile.Read(ref _disposed) == 0 && (lookup.Waiters.Count != 0 || lookup.Requested)
                && _clock.GetElapsedTime(lookup.Start) < NameTimeout)
            {
                try
                {
                    if (!TryResolveName(id, lookup, out name))
                    {
                        continue;
                    }
                }
                catch (Exception error) when (IsSteamFailure(error))
                {
                    // A failed persona lookup leaves the player's fallback and the ticket pump usable.
                    name = null;
                }
            }

            FinishName(id, lookup, name);
        }
    }

    private void FinishName(ulong id, NameLookup lookup, string? name)
    {
        _names.Remove(id);
        if (lookup.Requested)
        {
            _requestedNames--;
        }

        foreach (var waiter in lookup.Waiters)
        {
            if (!CancelIfNeeded(waiter.Source, waiter.Token))
            {
                waiter.Source.TrySetResult(name);
            }
        }
    }

    private bool TryResolveName(ulong id, NameLookup lookup, out string? name)
    {
        name = null;
        if (!_api.LoggedOn)
        {
            return true;
        }

        name = CachedName(id);
        if (name is not null || id == _steamId)
        {
            return true;
        }

        if (lookup.Requested)
        {
            return false;
        }

        if (Volatile.Read(ref _disposed) != 0 || lookup.Waiters.TrueForAll(waiter => waiter.Token.IsCancellationRequested))
        {
            return true;
        }

        if (_requestedNames >= MaxNameRequests)
        {
            return false;
        }

        if (!_api.RequestName(id))
        {
            // The name became available between the initial read and the request.
            name = CachedName(id);
            return true;
        }

        lookup.Requested = true;
        _requestedNames++;
        return false;
    }

    private string? CachedName(ulong id)
    {
        string name = _api.PersonaName(id);
        return PlayerLabels.IsUnknown(name) ? null : name;
    }

    private void Begin(Request request)
    {
        if (request.Done)
        {
            return;
        }

        // Admission can race a failed dispatch after GetTicketAsync checked the pump.
        if (_callbackFailure is { } code)
        {
            Finish(request, request.Token.IsCancellationRequested, new RankedEnvironmentException(code));
            return;
        }

        _pending.Add(request);
        Attempt(request);
    }

    private void Attempt(Request request)
    {
        uint handle;
        int length;
        try
        {
            // Check the account both at first issue and on every retry after a zero handle.
            if (!_api.LoggedOn)
            {
                Finish(request, canceled: false, new SteamSignedOutException());
                return;
            }

            handle = _api.RequestTicket(request.Buffer, out length);
        }
        catch (Exception error) when (IsSteamFailure(error))
        {
            Finish(request, canceled: false, new InvalidOperationException("Steam could not issue a ticket."));
            return;
        }

        if (handle == 0)
        {
            // Seen once right after Steam starts: ask again on a later pump until the timeout.
            request.NextTry = Stopwatch.GetTimestamp() + (RetryIntervalMs * Stopwatch.Frequency / 1000);
            return;
        }

        request.Handle = handle;
        request.Length = Math.Clamp(length, 0, request.Buffer.Length);
        _lastHandle = handle;
        _byHandle[handle] = request;
    }

    private void OnTicketReady(uint handle, bool ok)
    {
        // The callback reaches every process of this Steam user; only our own handles count.
        if (!_byHandle.TryGetValue(handle, out Request? request))
        {
            return;
        }

        if (ok)
        {
            Finish(request, canceled: false, null);
        }
        else
        {
            Finish(request, canceled: false, new InvalidOperationException("Steam refused the ticket. Try again."));
        }
    }

    private void CancelLast()
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            Finish(_pending[i], canceled: true, null);
        }

        if (_lastHandle != 0)
        {
            CancelHandle(_lastHandle);
            _lastHandle = 0;
        }
    }

    /// <summary>Settles a request: a ticket when both <paramref name="canceled"/> and <paramref name="error"/> are unset. Any handle Steam issued but didn't deliver is cancelled.</summary>
    private void Finish(Request request, bool canceled, Exception? error)
    {
        if (request.Done)
        {
            return;
        }

        request.Done = true;
        request.Registration.Dispose();
        _live.TryRemove(request, out _);
        _pending.Remove(request);
        bool delivered = !canceled && error is null;
        if (request.Handle != 0)
        {
            _byHandle.Remove(request.Handle);
            if (!delivered)
            {
                CancelHandle(request.Handle);
                if (_lastHandle == request.Handle)
                {
                    _lastHandle = 0;
                }
            }
        }

        if (canceled)
        {
            request.Source.TrySetCanceled(request.Token);
        }
        else if (error is not null)
        {
            request.Source.TrySetException(error);
        }
        else
        {
            request.Source.TrySetResult(request.Buffer.AsSpan(0, request.Length).ToArray());
        }
    }

    private void Drain()
    {
        while (_work.TryDequeue(out Action? _))
        {
        }

        foreach (Request r in _live.Keys)
        {
            FailDisposed(r);
        }

        _pending.Clear();
        _byHandle.Clear();
    }

    private void FailDisposed(Request request)
    {
        request.Done = true;
        request.Registration.Dispose();
        _live.TryRemove(request, out _);
        request.Source.TrySetException(new ObjectDisposedException(nameof(SteamworksIdentity)));
    }

    private static SteamStartFailure Failure(SteamInitResult result) => result switch
    {
        SteamInitResult.NoSteamClient => SteamStartFailure.SteamNotRunning,
        SteamInitResult.NativeLibraryMissing => SteamStartFailure.NativeLibraryMissing,
        SteamInitResult.VersionMismatch => SteamStartFailure.VersionMismatch,
        _ => SteamStartFailure.Other,
    };

    private static string Message(SteamInitResult result, string detail) => result switch
    {
        SteamInitResult.NoSteamClient => "Steam isn't running. Start Steam and sign in, then try again.",
        SteamInitResult.NativeLibraryMissing => "Steam's library (steam_api64.dll) is missing next to the program.",
        SteamInitResult.VersionMismatch => "This Steam client is too old for the game. Update Steam and try again.",
        _ => $"Steam could not start: {detail}",
    };

    private sealed class NameLookup(long start)
    {
        public long Start { get; } = start;
        public bool Requested { get; set; }
        public List<(TaskCompletionSource<string?> Source, CancellationToken Token)> Waiters { get; } = [];
    }

    private sealed class Request(long deadline, CancellationToken token)
    {
        public TaskCompletionSource<byte[]> Source { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public byte[] Buffer { get; } = new byte[MaxTicketBytes];
        public long Deadline { get; } = deadline;
        public CancellationToken Token { get; } = token;
        public CancellationTokenRegistration Registration { get; set; }
        public uint Handle { get; set; }
        public int Length { get; set; }
        public long NextTry { get; set; }
        public bool Done { get; set; }
    }
}
