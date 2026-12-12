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
public sealed class SteamworksIdentity : ISteamIdentity, IDisposable
{
    public const int PumpIntervalMs = 10;
    public const int TicketTimeoutMs = 10_000;
    public const int MaxTicketBytes = 1024;

    private const long RetryIntervalMs = 100;

    private readonly ISteamClientApi _api;
    private readonly TimeSpan _ticketTimeout;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Dictionary<uint, Request> _byHandle = new();
    private readonly List<Request> _pending = new();
    // Every request that has not settled, so Dispose can fail one the pump never began.
    private readonly ConcurrentDictionary<Request, byte> _live = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Thread? _pump;
    private readonly ulong _steamId;
    private uint _lastHandle;
    private int _disposed;

    internal SteamworksIdentity(ISteamClientApi api, bool startPump, TimeSpan ticketTimeout)
    {
        _api = api;
        _ticketTimeout = ticketTimeout;
        SteamInitResult result = api.Init(out string detail);
        if (result != SteamInitResult.Ok)
        {
            throw new SteamStartException(Failure(result), Message(result, detail));
        }

        _steamId = api.SteamId;
        api.TicketReady += OnTicketReady;
        if (startPump)
        {
            _pump = new Thread(PumpLoop) { Name = "steam-callbacks", IsBackground = true };
            _pump.Start();
        }
    }

    /// <summary>Starts Steam for App ID 480 and a pump thread. Throws <see cref="SteamStartException"/>.</summary>
    public static SteamworksIdentity Start() =>
        new(new SteamworksClientApi(), startPump: true, TimeSpan.FromMilliseconds(TicketTimeoutMs));

    public ulong SteamId => _steamId;

    /// <summary>
    /// A ticket naming no recipient. Fails with InvalidOperationException when Steam is signed out or refuses the ticket, and with
    /// TimeoutException when Steam issues none in time.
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

    /// <summary>Stops the pump and shuts Steam down, once. Tickets still pending fail.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Set();
        if (_pump is not null && _pump != Thread.CurrentThread)
        {
            _pump.Join();
        }

        _api.TicketReady -= OnTicketReady;
        Drain();
        _api.Shutdown();
        _stop.Dispose();
    }

    /// <summary>One pump step: queued work, due retries and timeouts, then Steam's callbacks.</summary>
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

        _api.RunCallbacks();
    }

    private void PumpLoop()
    {
        while (!_stop.IsSet)
        {
            Pump();
            _stop.Wait(PumpIntervalMs);
        }
    }

    private void Begin(Request request)
    {
        if (request.Done)
        {
            return;
        }

        if (!_api.LoggedOn)
        {
            Finish(request, canceled: false, new InvalidOperationException("Steam is signed out. Sign in to Steam, then try again."));
            return;
        }

        _pending.Add(request);
        Attempt(request);
    }

    private void Attempt(Request request)
    {
        if (!_api.LoggedOn)
        {
            Finish(request, canceled: false, new InvalidOperationException("Steam is signed out. Sign in to Steam, then try again."));
            return;
        }

        uint handle = _api.RequestTicket(request.Buffer, out int length);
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
            _api.CancelTicket(_lastHandle);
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
                _api.CancelTicket(request.Handle);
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
