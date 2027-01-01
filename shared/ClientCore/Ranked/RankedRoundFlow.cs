using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

/// <summary>One committed server result and its standings, retained independently of the connection.</summary>
public sealed record RankedOfficial(SessionResultDto Result, RankedSettlement Settlement);

/// <summary>One signed-in session. Its events collect data, and the coordinator resolves it once after both inboxes drain.</summary>
public sealed class RankedRoundFlow
{
    private const long TimeoutUs = 10_000_000;
    private readonly RankedConnection _connection;
    private readonly RankedSessionClient _session;
    private readonly ISessionClock _clock;
    private (SessionResultDto Result, RankedSettlement Settlement)? _terminal;
    private string? _failure;
    private StopReason? _stop;
    private bool _restartCancelled;
    private long? _waitingSince;
    private long? _stoppingSince;

    internal RankedRoundFlow(RankedConnection connection, ISessionClock clock)
    {
        _connection = connection;
        _clock = clock;
        _session = new RankedSessionClient(connection, clock, awaitStop: true);
        _session.StateChanged += snapshot =>
        {
            Presented = snapshot;
            if (snapshot.State == SessionStates.Finalizing) _waitingSince ??= _clock.NowMicroseconds;
        };
        _session.Failed += error =>
        {
            if (_session.Phase == SessionPhase.Aborted) _failure ??= error.Code;
        };
        _session.Completed += result =>
        {
            // The session matches the live round and pins its settlement for the duration of this callback.
            if (_session.Settlement is { } settlement && settlement.RoundId == result.RoundId)
                _terminal = (result, settlement);
            else
                _failure = SessionErrorCodes.InternalError;
        };
    }

    public SessionStartRequest Request { get; } = PracticeRequests.For(PracticeMode.Chaos);
    public ISessionClient Session => _session;
    public SessionSnapshot? Presented { get; private set; }
    public SessionPhase Phase => _session.Phase;
    public int? CountdownSeconds => _session.CountdownSeconds;
    public bool Waiting => _waitingSince.HasValue;
    public bool Stopping => _stoppingSince.HasValue;
    public bool Interrupted => _stop is StopReason.FocusLoss or StopReason.DisplayChange;
    public bool CanShoot => Phase == SessionPhase.Running && !Stopping && !Waiting && !Interrupted
        && Presented is { Targets.Count: > 0 } && _connection.State == RankedConnectionState.Ready;

    internal string? ClosingCode => _session.ClosingCode;

    internal bool Start()
    {
        if (ClosingCode is not null || _connection.State != RankedConnectionState.Ready) return false;
        _session.Start(Request);
        if (Phase != SessionPhase.Preparing) return false;

        Reset();
        return true;
    }

    internal void Close()
    {
        Reset();
        _session.Dispose();
    }

    private void Reset()
    {
        Presented = null;
        _terminal = null;
        _failure = null;
        _stop = null;
        _restartCancelled = false;
        _waitingSince = null;
        _stoppingSince = null;
    }

    internal void Interrupt(StopReason reason)
    {
        if (Stopping)
        {
            // Preserve the first stop on the wire. Losing focus, resizing or leaving also cancels a queued restart.
            if (_stop == StopReason.Restart && reason != StopReason.Restart) _restartCancelled = true;
            return;
        }

        if (Waiting)
        {
            if (reason is StopReason.FocusLoss or StopReason.DisplayChange) _stop ??= reason;
            return;
        }

        if (Phase is SessionPhase.Preparing or SessionPhase.Countdown or SessionPhase.Running)
        {
            _stop = reason;
            _stoppingSince = _clock.NowMicroseconds;
            _session.Stop(reason);
        }
    }

    internal sealed record Transition(RankedView View, RankedNotice? Notice = null, RankedOfficial? Official = null);

    /// <summary>A null decision keeps the current arena, including an acknowledged restart on the same session.</summary>
    internal Transition? Decide(RankedNotice? boardProblem)
    {
        if (_terminal is { } terminal)
        {
            bool restart = _stop == StopReason.Restart && !_restartCancelled;
            Reset();
            if (terminal.Result.Terminal == RankedTerminals.Completed)
                return new(RankedView.Official, Official: new RankedOfficial(terminal.Result, terminal.Settlement));

            var reason = terminal.Result.AbortReason;
            if (restart && reason == RankedStopReasons.Restart && boardProblem is null && Start()) return null;
            return Aborted(reason, boardProblem is not null || ClosingCode is not null || _connection.State != RankedConnectionState.Ready);
        }

        if (_failure == RankedErrorCodes.Busy)
        {
            // A refused start has no round to stop or save, even if a close follows in the same frame.
            Reset();
            if (ClosingCode is null && boardProblem is null)
                return new(RankedView.Lobby, new RankedNotice("The ranked server is busy.", "Try starting another round.", false));
        }

        if (ClosingCode is { } code)
        {
            if (code == RankedSignInException.PinMismatch)
                return new(RankedView.Problem, RankedNotice.ForCode(code));
            if (code == RankedErrorCodes.SaveFailed)
                return new(RankedView.Problem, new RankedNotice("Couldn’t save this round",
                    "The server couldn’t save your result. This round won’t count toward your best.", true)
                    { ResultProblem = RankedResultProblem.SaveFailed });
            if (code == RankedErrorCodes.SaveUnconfirmed || Waiting || Stopping) return Unconfirmed(code);
            return new(RankedView.Problem, RankedNotice.ForCode(code));
        }

        if (boardProblem is not null) return new(RankedView.Problem, boardProblem);
        if (_failure is not null)
            return new(RankedView.Problem, new RankedNotice("Couldn’t continue the ranked round.", "Reconnect to play again.", true));

        if (Waiting && Phase == SessionPhase.Running)
        {
            // A late spawn can resume play. A remembered interruption must stop it before the next input callback.
            _waitingSince = null;
            if (_stop is { } reason) Interrupt(reason);
        }

        if ((_stoppingSince ?? _waitingSince) is long since && _clock.NowMicroseconds - since >= TimeoutUs)
            return Unconfirmed();

        return null;
    }

    private static Transition Aborted(string? reason, bool disconnected)
    {
        if (reason == "steamInvalid") reason = RankedErrorCodes.AuthFailed;
        if (reason is RankedErrorCodes.Replaced or RankedErrorCodes.AuthFailed or RankedErrorCodes.ServerShutdown)
            return new(RankedView.Problem, RankedNotice.ForCode(reason));

        string title = reason switch
        {
            RankedStopReasons.FocusLoss => "Round stopped because the game lost focus.",
            RankedStopReasons.DisplayChange => "Round stopped because the display changed.",
            SessionErrorCodes.ConnectionLost => "Round stopped because the connection closed.",
            RankedErrorCodes.ProtocolViolation => "The server stopped the round.",
            _ => "Round stopped.",
        };
        if (disconnected || reason is SessionErrorCodes.ConnectionLost or RankedErrorCodes.ProtocolViolation)
            return new(RankedView.Problem, new RankedNotice(title, "Reconnect to play again.", true));

        return new(RankedView.Lobby, new RankedNotice(title, "This round won’t count toward your best.", false));
    }

    private static Transition Unconfirmed(string? code = null)
    {
        string detail = "Reconnect to check your best and rank.";
        if (code is RankedErrorCodes.Replaced or RankedErrorCodes.AuthFailed or RankedErrorCodes.ServerShutdown)
            detail += "\n" + RankedNotice.ForCode(code).Title;

        return new(RankedView.Problem, new RankedNotice("Result unconfirmed", detail, true)
            { ResultProblem = RankedResultProblem.Unconfirmed });
    }
}
