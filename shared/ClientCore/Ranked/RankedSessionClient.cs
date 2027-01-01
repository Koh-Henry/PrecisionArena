using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>
/// A ranked round behind <see cref="ISessionClient"/>. The server runs the round; this shows its targets from the states
/// it sends, stepped locally with the shared Chaos motion, turns clicks into shots on the shown target's clock, and
/// raises only the server's numbers. Its own hit test only hides a target early until the server's decision arrives.
/// Single-threaded (the frame loop): the connection's network task only fills the queue that <see cref="Pump"/> drains.
/// </summary>
public sealed class RankedSessionClient : ISessionClient
{
    public const long NoRound = -1;

    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;
    private static readonly string ExpectedRulesHash = RulesetHash.Compute(Rules);

    // A Failed handler that throws is not reported through Failed again, which could loop.
    private static readonly Action<Exception> IgnoreFault = _ => { };

    private readonly RankedConnection _connection;
    private readonly ISessionClock _clock;
    private readonly bool _awaitStop;
    private readonly Func<bool> _isDisposed;
    private readonly Action<Exception> _reportFault;
    private readonly Queue<ShotRequest> _shots = new();
    private readonly Dictionary<int, SentShot> _sent = new();
    private readonly List<object> _pendingEvents = new();
    private (SessionSnapshot Value, RankedSettlement? Settlement)? _pendingSnapshot;
    private RankedSettlement? _settlement;
    private RankedSettlement? _dispatchSettlement;
    private SnapshotKey _lastSnapshotKey = new(SessionPhase.Idle, NoRound, 0, 0, 0, -1, 0, 0);
    private DisplayedTarget? _target;
    private string _rulesHash = string.Empty;

    // Keep the first reason until the server names the round, or until it settles when awaiting stops.
    private string? _stopPending;
    private long _countdownReceiptUs;
    private int _countdownMs;
    private long _marginUs;
    private long _jitterUs;
    private long _now;
    private long _snapshotId;
    private int _tick;
    private int _hits;
    private int _misses;
    private int _lateChanges;
    private int _lateChangeTicks;
    private int _chargedTicks;
    private int _mismatches;
    private int _dropped;
    private int _clockJumps;
    private int _clockJumpTicks;

    // The target's latest hidden period, [from, until) in µs: from a provisional hit's callback or a decided hit's
    // receipt, until the receipt of the decision that overturns a provisional hit. Until is MaxValue while it lasts.
    private long _hiddenFromUs = long.MaxValue;
    private long _hiddenUntilUs = long.MaxValue;
    private bool _flushing;
    private bool _disposed;

    public RankedSessionClient(RankedConnection connection, ISessionClock clock, bool awaitStop = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(clock);
        _connection = connection;
        _clock = clock;
        _awaitStop = awaitStop;
        _isDisposed = () => _disposed;
        _reportFault = ex =>
        {
            if (!_disposed)
            {
                _pendingEvents.Add(SessionErrors.HandlerFault(ex));
            }
        };
    }

    public event Action<SessionSnapshot>? StateChanged;

    public event Action<ShotOutcomeDto>? ShotResolved;

    public event Action<SessionResultDto>? Completed;

    public event Action<SessionError>? Failed;

    public SessionPhase Phase { get; private set; } = SessionPhase.Idle;

    /// <summary>The server's id for the round; <see cref="NoRound"/> from <see cref="Start"/> until its roundStarting.</summary>
    public long RoundId { get; private set; } = NoRound;

    /// <summary>Cleared on start. Terminal observers keep their result's metadata even if another handler starts a round.</summary>
    public RankedSettlement? Settlement => _dispatchSettlement ?? _settlement;

    /// <summary>Waiting for the ID to send a stop, or for the terminal reply when awaiting stops.</summary>
    public bool StopPending => _stopPending is not null;

    /// <summary>The server or transport closing code, retained even when no round was running.</summary>
    public string? ClosingCode { get; private set; }

    /// <summary>Display only. The first server target starts play even if this countdown has elapsed.</summary>
    public int? CountdownSeconds
    {
        get
        {
            if (Phase != SessionPhase.Countdown || StopPending)
            {
                return null;
            }

            long elapsedUs = Math.Max(0, _now - _countdownReceiptUs);
            long remainingUs = (_countdownMs * 1_000L) - elapsedUs;
            return remainingUs > 0 ? (int)((remainingUs + TickMath.MicrosecondsPerSecond - 1) / TickMath.MicrosecondsPerSecond) : null;
        }
    }

    public RankedDisplayStats Stats => new(_lateChanges, _lateChangeTicks, _chargedTicks, _mismatches, _dropped, _clockJumps, _clockJumpTicks);

    private bool InProgress => Phase is SessionPhase.Preparing or SessionPhase.Countdown or SessionPhase.Running or SessionPhase.Finalizing;

    private bool Hidden => _hiddenFromUs != long.MaxValue && _hiddenUntilUs == long.MaxValue;

    public void Start(SessionStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed)
        {
            return;
        }

        string? invalid = PayloadLimits.Validate(request)
            ?? (request.RulesetId == RulesetCatalog.ChaosClickV1Id ? null : "Ranked rounds use chaos_click_v1");
        if (invalid is not null)
        {
            _pendingEvents.Add(SessionErrors.Create(SessionErrorCodes.InvalidRequest, invalid));
            return;
        }

        if ((_awaitStop && ClosingCode is not null) ||
            _connection.State != RankedConnectionState.Ready || _connection.Welcome is not { } welcome)
        {
            _pendingEvents.Add(SessionErrors.Create(SessionErrorCodes.NotSignedIn, "Sign in to the ranked server before starting a round."));
            return;
        }

        if (InProgress || StopPending)
        {
            _pendingEvents.Add(SessionErrors.Create(SessionErrorCodes.Busy, "A ranked round is already starting, running or stopping."));
            return;
        }

        // The render margin is never shorter than M whole ticks.
        _marginUs = TicksToUs(welcome.Timing.RenderMarginTicks);
        _jitterUs = TicksToUs(welcome.Timing.JitterTicks);
        RoundId = NoRound;
        _settlement = null;
        _rulesHash = string.Empty;
        _target = null;
        _sent.Clear();
        _tick = 0;
        _hits = 0;
        _misses = 0;
        _lateChanges = 0;
        _lateChangeTicks = 0;
        _chargedTicks = 0;
        _mismatches = 0;
        _dropped = 0;
        _clockJumps = 0;
        _clockJumpTicks = 0;
        _hiddenFromUs = _hiddenUntilUs = long.MaxValue;
        Phase = SessionPhase.Preparing;
        _connection.Post(new StartRoundMessage());
    }

    public void SubmitShot(ShotRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_disposed)
        {
            _shots.Enqueue(request);
        }
    }

    /// <summary>
    /// Requests one stop. The game waits for the server's decision. Default callers abort locally at once
    /// and suppress the stopped round's <see cref="Completed"/> event.
    /// </summary>
    public void Stop(StopReason reason)
    {
        if (_disposed)
        {
            return;
        }

        string name = reason switch
        {
            StopReason.Restart => RankedStopReasons.Restart,
            StopReason.Menu => RankedStopReasons.Menu,
            StopReason.FocusLoss => RankedStopReasons.FocusLoss,
            StopReason.DisplayChange => RankedStopReasons.DisplayChange,
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown stop reason."),
        };
        try
        {
            if (InProgress && !StopPending)
            {
                _target = null;
                if (_awaitStop || Phase == SessionPhase.Preparing)
                {
                    _stopPending = name;
                }

                if (Phase != SessionPhase.Preparing)
                {
                    _connection.Post(new StopRoundMessage { RoundId = RoundId, Reason = name });
                }

                if (!_awaitStop)
                {
                    Phase = SessionPhase.Aborted;
                }
            }

            StageSnapshot();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }

        Flush();
    }

    public void Pump()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _now = _clock.NowMicroseconds;

            // Read before draining: everything received before the close is then in the queue and applied first.
            bool closed = _connection.State == RankedConnectionState.Closed;
            while (_connection.TryDequeue(out RankedServerMessage message, out long receiptUs))
            {
                Apply(message, receiptUs);
            }

            if (closed)
            {
                ClosingCode ??= _connection.TransportFailure == RankedTransportFailure.PinMismatch
                    ? RankedSignInException.PinMismatch
                    : SessionErrorCodes.ConnectionLost;
            }

            // WSS can deliver a closing error before the round channel delivers the committed result.
            if (_awaitStop && InProgress && ClosingCode is { } code)
            {
                Abort(code, "The ranked connection closed.");
            }
            else if (closed && InProgress && ClosingCode is { } reason)
            {
                Abort(reason, "The ranked connection closed: " + _connection.CloseReason);
            }

            while (_shots.Count > 0)
            {
                Process(_shots.Dequeue());
            }

            Step();
            StageSnapshot();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }

        Flush();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StateChanged = null;
        ShotResolved = null;
        Completed = null;
        Failed = null;
        _shots.Clear();
        _pendingEvents.Clear();
        _pendingSnapshot = null;
    }

    private static ChaosState ToState(ChaosStateDto s) => new(s.X, s.Y, s.Vx, s.Vy, s.Dx, s.Dy, 0);

    /// <summary>True for a message of the current round while it is under way; anything else is a finished round's.</summary>
    private bool Live(long roundId) => roundId == RoundId && Phase is SessionPhase.Countdown or SessionPhase.Running or SessionPhase.Finalizing;

    private void Apply(RankedServerMessage message, long receiptUs)
    {
        switch (message)
        {
            case RoundStartingMessage m when Phase == SessionPhase.Preparing:
                RoundId = m.RoundId;
                _rulesHash = m.RulesHash;
                bool mismatch = m.RulesHash != ExpectedRulesHash;
                if (StopPending || mismatch)
                {
                    _connection.Post(new StopRoundMessage { RoundId = m.RoundId, Reason = _stopPending ?? RankedStopReasons.Restart });
                }

                if (mismatch)
                {
                    Abort(SessionErrorCodes.RulesMismatch, "The server's round uses different rules than this game.");
                    break;
                }

                _countdownReceiptUs = receiptUs;
                _countdownMs = m.CountdownMs;
                Phase = SessionPhase.Countdown;
                break;
            case RoundStartingMessage m when !_awaitStop && _stopPending is { } reason:
                _connection.Post(new StopRoundMessage { RoundId = m.RoundId, Reason = reason });
                _stopPending = null;
                break;
            case ServerErrorMessage m:
                if (m.Code != RankedErrorCodes.Busy)
                {
                    ClosingCode ??= RankedErrorCodes.IsKnown(m.Code) ? m.Code : SessionErrorCodes.ConnectionLost;
                }

                if (!_awaitStop)
                {
                    _stopPending = null;
                    if (InProgress)
                    {
                        Abort(m.Code, m.Message);
                    }
                }
                else if (m.Code == RankedErrorCodes.Busy && Phase == SessionPhase.Preparing)
                {
                    // The refused start will never supply a round ID, but the connection can be used again.
                    Abort(m.Code, "The ranked server is busy.");
                }

                break;
            case TargetSpawnedMessage m when Live(m.RoundId) && !StopPending:
                _target = new DisplayedTarget(m.TargetId, m.RoundTick, m.StartTick, ToState(m.State), receiptUs + _marginUs);
                _hiddenFromUs = _hiddenUntilUs = long.MaxValue;
                _chargedTicks += m.StartTick;
                Phase = SessionPhase.Running;
                break;
            case TargetChangedMessage m when Live(m.RoundId) && _target is { } target && target.Id == m.TargetId:
                MoveClockIfBehind(target, m.TargetTick, receiptUs);
                if (receiptUs >= target.ShownUs)
                {
                    target.StepTo(target.ClockAt(receiptUs));
                }

                int late = target.Change(m.TargetTick, ToState(m.State));
                if (late > 0)
                {
                    _lateChanges++;
                    _lateChangeTicks += late;
                }

                break;
            case ShotDecidedMessage m when Live(m.RoundId):
                OnDecided(m, receiptUs);
                break;
            case RoundEndedMessage m when Live(m.RoundId):
                OnEnded(m);
                break;
        }
    }

    /// <summary>
    /// The server sends a change when its own clock reaches the change's tick, so the game should get it about M ticks
    /// before showing that tick. Got further ahead than M + J, the change shows that this target's clock started late
    /// (its spawn was held up, by a lost packet say), and every shot at it would arrive that much older. The clock then
    /// jumps forward to where the change puts it (spec "Target clocks"); the jump counts as round time lost.
    /// </summary>
    private void MoveClockIfBehind(DisplayedTarget target, int changeTick, long receiptUs)
    {
        long anchorUs = receiptUs + _marginUs - TicksToUs(changeTick - target.StartTick);
        if (anchorUs < target.AnchorUs - _jitterUs)
        {
            _clockJumps++;
            _clockJumpTicks += target.MoveClock(receiptUs, anchorUs);
        }
    }

    /// <summary>ceil(ticks × 1e6 / 120): the shortest time that is <paramref name="ticks"/> whole ticks, for ticks of 0 or more.</summary>
    private static long TicksToUs(long ticks) => ((ticks * TickMath.MicrosecondsPerSecond) + Rules.TickRate - 1) / Rules.TickRate;

    /// <summary>Raises the server's decision and reconciles the game's provisional view with it as of its receipt.</summary>
    private void OnDecided(ShotDecidedMessage m, long receiptUs)
    {
        _hits = m.Hits;
        _misses = m.Misses;
        bool known = _sent.Remove(m.Sequence, out SentShot sent);
        var outcome = new ShotOutcomeDto
        {
            RoundId = m.RoundId,
            Sequence = m.Sequence,
            AcceptedTick = known ? sent.RoundTick : _tick,
            Status = m.Status,
            Reason = m.Reason,
            TargetId = m.TargetId,
            Hits = m.Hits,
            Misses = m.Misses,
        };
        _pendingEvents.Add(SessionErrors.Checked(outcome, PayloadLimits.Validate(outcome)));

        bool hit = m.Status == RankedShotStatuses.Hit;
        if (known && sent.Provisional != hit)
        {
            _mismatches++;
        }

        // After a hit the server's next message for the round is the next spawn or roundEnded, so no later decision
        // can overturn a decided hit before the target is replaced.
        if (_target?.Id != m.TargetId)
        {
            return;
        }

        if (hit)
        {
            Hide(receiptUs);
        }
        else if (known && sent.Provisional && Hidden)
        {
            _hiddenUntilUs = receiptUs;
        }
    }

    /// <summary>Opens a hidden period at <paramref name="fromUs"/>, unless one is already open.</summary>
    private void Hide(long fromUs)
    {
        if (!Hidden)
        {
            _hiddenFromUs = fromUs;
            _hiddenUntilUs = long.MaxValue;
        }
    }

    private void OnEnded(RoundEndedMessage m)
    {
        _hits = m.Hits;
        _misses = m.Misses;
        var result = new SessionResultDto
        {
            RoundId = m.RoundId,
            Origin = PayloadLimits.RankedOrigin,
            Terminal = m.Terminal,
            AbortReason = m.AbortReason,
            RulesHash = _rulesHash,
            RulesetVersion = SimulationVersions.RulesetVersion,
            SimulationVersion = SimulationVersions.SimulationVersion,
            ProtocolVersion = RankedProtocol.Version,
            Hits = m.Hits,
            Misses = m.Misses,
            Expired = m.Expired,
            Rejected = m.Rejected,
            Score = m.Score,
            AccuracyBasisPoints = m.AccuracyBasisPoints,
            MedianAcquisitionTicks = m.MedianAcquisitionTicks,
            MeanAcquisitionTicksX1000 = m.MeanAcquisitionTicksX1000,
        };
        SessionErrors.Checked(result, PayloadLimits.Validate(result));
        _settlement = new RankedSettlement(m.RoundId, m.NewBest, m.Rank);
        _pendingEvents.Add(new SettledResult(result, _settlement));
        _stopPending = null;
        Phase = m.Terminal == RankedTerminals.Completed ? SessionPhase.Completed : SessionPhase.Aborted;
    }

    /// <summary>Checks one click and, when it lands on the shown target, sends it as a shot on that target's clock.</summary>
    private void Process(ShotRequest r)
    {
        string? reason = PayloadLimits.Validate(r) is not null ? ShotReasons.InvalidPayload
            : r.RoundId != RoundId ? ShotReasons.WrongRound
            : Phase != SessionPhase.Running || StopPending ? ShotReasons.NotRunning
            : r.CallbackTimestampUs > _now ? ShotReasons.FutureTimestamp
            : null;
        if (reason is not null)
        {
            Reject(r, reason);
            return;
        }

        // Judged as the screen was at the click: a later decision that showed the target again doesn't count.
        long at = r.CallbackTimestampUs;
        if (_target is not { } target || at < target.ShownUs || (at >= _hiddenFromUs && at < _hiddenUntilUs))
        {
            _dropped++;
            Reject(r, ShotReasons.NoTarget);
            return;
        }

        int t = target.ClockAt(at);
        if (t >= target.EndClock)
        {
            Reject(r, ShotReasons.NotRunning);
            return;
        }

        _connection.Post(new ShotMessage { RoundId = RoundId, Sequence = r.Sequence, TargetId = target.Id, TargetTick = t, X = r.X, Y = r.Y });
        bool provisional = CircleHitTest.Contains(target.CentreAt(t), Rules.TargetRadius, new LogicalPoint(r.X, r.Y));
        _sent[r.Sequence] = new SentShot(target.RoundTickBase + t, provisional);
        if (provisional)
        {
            // Round time stops at the hit, as the server's does: the next target continues from B + t + 1.
            Hide(r.CallbackTimestampUs);
            _tick = Math.Max(_tick, target.RoundTickBase + t);
        }
    }

    private void Reject(ShotRequest r, string reason)
    {
        ShotOutcomeDto outcome = SessionMapper.Rejected(r, reason, _tick, _hits, _misses);
        _pendingEvents.Add(SessionErrors.Checked(outcome, PayloadLimits.Validate(outcome)));
    }

    private void Abort(string code, string message)
    {
        _stopPending = null;
        _pendingEvents.Add(SessionErrors.Create(code, message));
        Phase = SessionPhase.Aborted;
    }

    private void Fail(Exception ex)
    {
        _pendingEvents.Add(SessionErrors.Create(SessionErrorCodes.InternalError, ex.GetType().Name));
        if (InProgress)
        {
            _stopPending = null;
            Phase = SessionPhase.Aborted;
        }

        try
        {
            StageSnapshot();
        }
        catch (InvalidOperationException)
        {
            _pendingSnapshot = null;
        }
    }

    /// <summary>
    /// Steps the target to now; it keeps moving while hidden, so a provisional hit the server overturns shows it again
    /// at its current clock. Round time follows the shown target and holds while none is shown. Reaching 7200 ends
    /// the round locally until the server says otherwise.
    /// </summary>
    private void Step()
    {
        if (Phase != SessionPhase.Running || _target is not { } target || _now < target.ShownUs)
        {
            return;
        }

        int clock = target.ClockAt(_now);
        target.StepTo(clock);
        if (clock >= target.EndClock)
        {
            Phase = SessionPhase.Finalizing;
            if (!Hidden)
            {
                _tick = target.RoundTickBase + target.EndClock;
            }
        }
        else if (!Hidden)
        {
            _tick = target.RoundTickBase + clock;
        }
    }

    private void StageSnapshot()
    {
        VisibleTargetDto? shown = null;
        if (Phase == SessionPhase.Running && _target is { } target && !Hidden && _now >= target.ShownUs)
        {
            shown = new VisibleTargetDto
            {
                Id = target.Id,
                Cx = target.Centre.X,
                Cy = target.Centre.Y,
                Radius = Rules.TargetRadius * ArenaConstants.SubunitsPerUnit,
            };
        }

        var key = new SnapshotKey(Phase, RoundId, _tick, _hits, _misses, shown?.Id ?? -1, shown?.Cx ?? 0, shown?.Cy ?? 0);
        if (_lastSnapshotKey == key)
        {
            return;
        }

        _lastSnapshotKey = key;
        var snapshot = new SessionSnapshot
        {
            RoundId = RoundId,
            State = SessionMapper.Name(Phase),
            Tick = _tick,
            SnapshotId = ++_snapshotId,
            RulesHash = _rulesHash,
            Targets = shown is null ? Array.Empty<VisibleTargetDto>() : new[] { shown },
            Hits = _hits,
            Misses = _misses,
            Expired = 0,
        };
        _pendingSnapshot = (SessionErrors.Checked(snapshot, PayloadLimits.Validate(snapshot)), _settlement);
    }

    /// <summary>
    /// Raises staged events: the snapshot, then decisions, results and errors in the order they arose. Commands issued by
    /// handlers are flushed by the same loop.
    /// </summary>
    private void Flush()
    {
        if (_flushing)
        {
            return;
        }

        _flushing = true;
        try
        {
            while (!_disposed && (_pendingSnapshot is not null || _pendingEvents.Count > 0))
            {
                var pendingSnapshot = _pendingSnapshot;
                _pendingSnapshot = null;
                object[] events = _pendingEvents.ToArray();
                _pendingEvents.Clear();

                if (pendingSnapshot is { } snapshot)
                {
                    _dispatchSettlement = snapshot.Settlement;
                    SessionEvents.Raise(StateChanged, snapshot.Value, _isDisposed, _reportFault);
                    _dispatchSettlement = null;
                }

                foreach (object e in events)
                {
                    switch (e)
                    {
                        case ShotOutcomeDto outcome:
                            SessionEvents.Raise(ShotResolved, outcome, _isDisposed, _reportFault);
                            break;
                        case SettledResult ended:
                            _dispatchSettlement = ended.Settlement;
                            SessionEvents.Raise(Completed, ended.Result, _isDisposed, _reportFault);
                            _dispatchSettlement = null;
                            break;
                        case SessionError error:
                            SessionEvents.Raise(Failed, error, _isDisposed, IgnoreFault);
                            break;
                    }
                }
            }
        }
        finally
        {
            _flushing = false;
        }
    }

    private sealed record SettledResult(SessionResultDto Result, RankedSettlement Settlement);

    /// <summary>A sent shot: its round tick B + t, and whether the game's own hit test called it a hit.</summary>
    private readonly record struct SentShot(int RoundTick, bool Provisional);

    private readonly record struct SnapshotKey(SessionPhase Phase, long RoundId, int Tick, int Hits, int Misses, int TargetId, int TargetCx, int TargetCy);
}
