using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>
/// Application-owned, single frame-loop consumer. Public calls and Changed are on the main thread.
/// One worker owns each identity and connection until cancellation, even if no further frame runs.
/// </summary>
public sealed class RankedCoordinator(IRankedEnvironment environment, ISessionClock clock, Func<string> currentClaim) : IAsyncDisposable
{
    public RankedCoordinator(IRankedEnvironment environment, ISessionClock clock, string protectionStatus)
        : this(environment, clock, () => protectionStatus) { }

    private readonly ConcurrentQueue<Arrival> _arrivals = new();
    private Task _lifetime = Task.CompletedTask;
    private CancellationTokenSource? _stop;
    private ActiveSession? _active;
    private int _dispatchDepth;
    private bool _disposed;

    public long AttemptId { get; private set; }
    public RankedView View { get; private set; }
    public RankedNotice? Notice { get; private set; }
    /// <summary>Available from an accepted welcome until this attempt disconnects.</summary>
    public RankedLobby Lobby => _active?.Lobby ?? throw new InvalidOperationException("No signed-in ranked lobby.");
    public RankedRoundFlow Round => _active?.Round ?? throw new InvalidOperationException("No signed-in ranked session.");
    public RankedOfficial? Official { get; private set; }
    public bool RequiresReconnect => _active?.Connection.State != RankedConnectionState.Ready;
    public event Action? Changed;

    public void Open()
    {
        if (_disposed) return;

        long id = ++AttemptId;
        string protectionStatus = currentClaim();
        Disconnect();
        var stop = _stop = new CancellationTokenSource();
        Task previous = _lifetime;
        _lifetime = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            await RunAsync(id, protectionStatus, stop.Token).ConfigureAwait(false);
        });
        Show(RankedView.SigningIn);
    }

    public void Leave()
    {
        if (View == RankedView.Closed) return;

        AttemptId++;
        Disconnect();
        Show(RankedView.Closed);
    }

    public void Select(string kind)
    {
        if (View != RankedView.Lobby) return;

        Lobby.Select(kind);
        Changed?.Invoke();
    }

    public void Refresh()
    {
        if (View == RankedView.Lobby) Select(Lobby.Kind);
    }

    public bool Play()
    {
        if (View is not (RankedView.Lobby or RankedView.Official)) return false;
        if (View == RankedView.Lobby && !Lobby.CanPlay) return false;
        if (_active is not { } active || !active.Round.Start())
        {
            if (View == RankedView.Official) Open();
            return false;
        }

        active.Lobby.Close();
        Show(RankedView.Round);
        return true;
    }

    public void Interrupt(StopReason reason)
    {
        if (View != RankedView.Round) return;

        // Stop publishes a snapshot synchronously. It can also run inside a frame callback.
        _dispatchDepth++;
        try
        {
            if (Round.Waiting && reason == StopReason.Menu) Leave();
            else Round.Interrupt(reason);
        }
        finally
        {
            _dispatchDepth--;
        }
    }

    public void ShowBoard()
    {
        if (View != RankedView.Official) return;
        if (RequiresReconnect)
        {
            Open();
            return;
        }

        Lobby.Select(RankedLeaderboardKinds.Top);
        Show(RankedView.Lobby);
    }

    public void Pump()
    {
        // A session observer cannot decide a partial frame before Completed has run.
        if (_dispatchDepth != 0) return;
        _dispatchDepth++;
        try
        {
            PumpFrame();
        }
        finally
        {
            _dispatchDepth--;
        }
    }

    private void PumpFrame()
    {
        while (_arrivals.TryDequeue(out var arrival))
        {
            if (arrival.Id != AttemptId || View != RankedView.SigningIn) continue;

            if (arrival is Failure failure)
            {
                Problem(failure.Notice);
                return;
            }

            _active = new ActiveSession((SignedIn)arrival, clock);
        }

        if (_active is not { } active) return;
        bool changed = false;
        RankedNotice? problem = null;
        try
        {
            problem = active.Lobby.Pump(out changed);
        }
        catch (InvalidDataException)
        {
            problem = new RankedNotice("Invalid leaderboard response.", "Reconnect to refresh the leaderboard.", true);
        }
        catch (InvalidOperationException) when (active.Connection.State == RankedConnectionState.Closed)
        {
            // A close raced Begin. Drain the session for the server's specific reason below.
        }

        active.Round.Session.Pump();
        // An observer may have explicitly left Ranked during the session callbacks.
        if (_active != active) return;
        if (View == RankedView.Round)
        {
            var next = active.Round.Decide(problem);
            if (next is null || _active != active) return;

            if (next.View == RankedView.Lobby) active.Lobby.Select(active.Lobby.Kind);
            else if (next.View == RankedView.Problem || problem is not null || active.Round.ClosingCode is not null || RequiresReconnect)
                Disconnect();
            Show(next.View, next.Notice, next.Official);
            return;
        }

        if (active.Round.ClosingCode is { } code) problem = RankedNotice.ForCode(code);
        if (problem is not null)
        {
            if (View == RankedView.Official)
            {
                Disconnect();
                Changed?.Invoke();
            }
            else
            {
                Problem(problem);
            }
        }
        else if (View == RankedView.SigningIn)
        {
            Show(RankedView.Lobby);
        }
        else if (changed && View == RankedView.Lobby)
        {
            Changed?.Invoke();
        }
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        Changed = null;
        Leave();
        return new ValueTask(_lifetime);
    }

    private async Task RunAsync(long id, string protectionStatus, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;

        RankedConfig config;
        try
        {
            config = environment.ReadConfig();
        }
        catch (Exception)
        {
            _arrivals.Enqueue(new Failure(id, RankedNotice.InvalidConfig));
            return;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            using var identity = environment.StartIdentity();
            token.ThrowIfCancellationRequested();
            using var connection = new RankedConnection(environment.CreateTransport(clock), clock);
            token.ThrowIfCancellationRequested();
            var welcome = await connection.SignInAsync(config.Endpoint, identity, config.BuildId, protectionStatus, token)
                .ConfigureAwait(false);
            if (welcome.SteamId != identity.SteamId)
                throw new RankedSignInException(RankedErrorCodes.AuthFailed, "Welcome for a different player.");

            token.ThrowIfCancellationRequested();
            _arrivals.Enqueue(new SignedIn(id, connection, identity));
            // The frame loop borrows these resources until Disconnect detaches its consumers.
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;

            string code = error switch
            {
                RankedEnvironmentException startup => startup.Code,
                RankedSignInException signIn => signIn.Code,
                _ => RankedSignInException.ConnectionFailed,
            };
            _arrivals.Enqueue(new Failure(id, RankedNotice.ForCode(code)));
        }
    }

    private void Disconnect()
    {
        _active?.Lobby.Close();
        _active?.Round.Close();
        _active = null;
        if (_stop is not { } stop) return;

        _stop = null;
        _lifetime = FinishAsync(stop, _lifetime);
    }

    private async Task FinishAsync(CancellationTokenSource stop, Task worker)
    {
        using (stop)
        {
            // Signal immediately, dispatch potentially blocking cancellation callbacks off the frame.
            try
            {
                await stop.CancelAsync().ConfigureAwait(false);
            }
            catch (AggregateException)
            {
                // A failed callback belongs to the retired attempt. Still await its resource owner.
            }

            await worker.ConfigureAwait(false);
            _arrivals.Clear();
        }
    }

    private void Problem(RankedNotice notice)
    {
        Disconnect();
        Show(RankedView.Problem, notice);
    }

    private void Show(RankedView view, RankedNotice? notice = null, RankedOfficial? official = null)
    {
        View = view;
        Notice = notice;
        Official = official;
        Changed?.Invoke();
    }

    private abstract record Arrival(long Id);
    private sealed record Failure(long Id, RankedNotice Notice) : Arrival(Id);
    private sealed record SignedIn(long Id, RankedConnection Connection, IRankedIdentity Identity) : Arrival(Id);

    private sealed class ActiveSession(SignedIn welcome, ISessionClock clock)
    {
        public RankedConnection Connection { get; } = welcome.Connection;
        public RankedRoundFlow Round { get; } = new(welcome.Connection, clock);
        public RankedLobby Lobby { get; } = new(welcome.Connection, welcome.Identity, clock);
    }
}
