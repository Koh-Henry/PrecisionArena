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
public sealed class RankedCoordinator(IRankedEnvironment environment, ISessionClock clock, string protectionStatus) : IAsyncDisposable
{
    private readonly ConcurrentQueue<Arrival> _arrivals = new();
    private Task _lifetime = Task.CompletedTask;
    private CancellationTokenSource? _stop;
    private ActiveSession? _active;
    private bool _disposed;

    public long AttemptId { get; private set; }
    public RankedView View { get; private set; }
    public RankedNotice? Notice { get; private set; }
    /// <summary>Available from an accepted welcome until this attempt disconnects.</summary>
    public RankedLobby Lobby => _active?.Lobby ?? throw new InvalidOperationException("No signed-in ranked lobby.");
    public event Action? Changed;

    public void Open()
    {
        if (_disposed) return;

        long id = ++AttemptId;
        Disconnect();
        var stop = _stop = new CancellationTokenSource();
        Task previous = _lifetime;
        _lifetime = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            await RunAsync(id, stop.Token).ConfigureAwait(false);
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

    public void Pump()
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

        active.Session.Pump();
        if (active.Session.ClosingCode is { } code)
        {
            Problem(RankedNotice.ForCode(code));
        }
        else if (problem is not null)
        {
            Problem(problem);
        }
        else if (View == RankedView.SigningIn)
        {
            Show(RankedView.Lobby);
        }
        else if (changed)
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

    private async Task RunAsync(long id, CancellationToken token)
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
        _active?.Session.Dispose();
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

    private void Show(RankedView view, RankedNotice? notice = null)
    {
        View = view;
        Notice = notice;
        Changed?.Invoke();
    }

    private abstract record Arrival(long Id);
    private sealed record Failure(long Id, RankedNotice Notice) : Arrival(Id);
    private sealed record SignedIn(long Id, RankedConnection Connection, IRankedIdentity Identity) : Arrival(Id);

    private sealed class ActiveSession(SignedIn welcome, ISessionClock clock)
    {
        public RankedConnection Connection { get; } = welcome.Connection;
        public RankedSessionClient Session { get; } = new(welcome.Connection, clock, awaitStop: true);
        public RankedLobby Lobby { get; } = new(welcome.Connection, welcome.Identity, clock);
    }
}
