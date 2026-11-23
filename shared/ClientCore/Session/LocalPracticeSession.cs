using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>A finished round as the composition root sees it. Views never receive this type.</summary>
public sealed record CompletedRound(
    SessionResultDto Result,
    string RulesetId,
    Ruleset Rules,
    string InputCategory,
    ReplayRecord Replay,
    ReplayReport SelfCheck,
    string? AbortDetail);

/// <summary>
/// Local practice adapter: maps a monotonic clock to ticks, orders queued shots before advancing,
/// and projects <see cref="RoundSimulation"/> state to Protocol DTOs. Single-threaded (Godot main thread).
/// </summary>
public sealed class LocalPracticeSession : ISessionClient
{
    public const long NoRound = -1;

    private readonly ISessionClock _clock;
    private readonly ISessionEntropy _entropy;
    private readonly SessionLimits _limits;
    private readonly Queue<ShotRequest> _shots = new();
    private readonly List<ShotOutcomeDto> _pendingOutcomes = new();
    private readonly List<SessionError> _pendingErrors = new();
    private SessionSnapshot? _pendingSnapshot;
    private SessionResultDto? _pendingResult;
    private SessionStartRequest? _pendingStart;
    private SnapshotKey? _lastSnapshotKey;
    private string _rulesetId = string.Empty;
    private string _inputCategory = string.Empty;
    private string _rulesHash = string.Empty;
    private Ruleset? _rules;
    private RoundSimulation? _sim;
    private ulong _seed;
    private long _epochUs;
    private long _now;
    private long _snapshotId;
    private int _maxBacklogTicks;
    private int _hits;
    private int _misses;
    private bool _overflowed;
    private bool _flushing;
    private bool _disposed;

    public LocalPracticeSession(ISessionClock clock, ISessionEntropy entropy, SessionLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(entropy);
        _clock = clock;
        _entropy = entropy;
        _limits = limits ?? SessionLimits.Default;
        _lastSnapshotKey = new SnapshotKey(SessionPhase.Idle, NoRound, 0, 0, 0, 0, -1, 0, 0);
    }

    public event Action<SessionSnapshot>? StateChanged;

    public event Action<ShotOutcomeDto>? ShotResolved;

    public event Action<SessionResultDto>? Completed;

    public event Action<SessionError>? Failed;

    public SessionPhase Phase { get; private set; } = SessionPhase.Idle;

    public long RoundId { get; private set; } = NoRound;

    /// <summary>The most recent round that reached Running and then ended; null until then and after the next Start is prepared.</summary>
    public CompletedRound? LastRound { get; private set; }

    /// <summary>Exceptions thrown by event subscribers and contained by the session. Each one except from a Failed handler is also reported as <c>internalError</c>.</summary>
    public int HandlerFaults { get; private set; }

    public void Start(SessionStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed)
        {
            return;
        }

        if (_pendingStart is not null || Phase is SessionPhase.Preparing or SessionPhase.Countdown or SessionPhase.Running or SessionPhase.Finalizing)
        {
            _pendingErrors.Add(Error(SessionErrorCodes.Busy, "A round is already starting or running."));
            return;
        }

        _pendingStart = request;
    }

    public void SubmitShot(ShotRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed)
        {
            return;
        }

        string? reason = PayloadLimits.Validate(request) is not null ? ShotReasons.InvalidPayload
            : request.RoundId != RoundId ? ShotReasons.WrongRound
            : Phase != SessionPhase.Running ? ShotReasons.NotRunning
            : _shots.Count >= _limits.ShotQueueCapacity ? ShotReasons.QueueOverflow
            : null;
        if (reason is null)
        {
            _shots.Enqueue(request);
            return;
        }

        if (reason == ShotReasons.QueueOverflow)
        {
            _overflowed = true;
        }

        RejectShot(request, reason);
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
            if (_pendingStart is { } start)
            {
                _pendingStart = null;
                Prepare(start);
            }

            if (Phase == SessionPhase.Countdown && _now >= _epochUs)
            {
                _sim = new RoundSimulation(_rules!, new PracticeTargetSource(_seed, _rules!));
                Phase = SessionPhase.Running;
            }

            if (Phase == SessionPhase.Running)
            {
                if (_overflowed)
                {
                    AbortRound(AbortReason.QueueOverflow, null);
                }
                else
                {
                    Step();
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

    public void Stop(StopReason reason)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _now = _clock.NowMicroseconds;
            _pendingStart = null;
            if (Phase == SessionPhase.Countdown)
            {
                Phase = SessionPhase.Aborted;
            }
            else if (Phase == SessionPhase.Running)
            {
                if (_overflowed)
                {
                    AbortRound(AbortReason.QueueOverflow, null);
                }
                else
                {
                    Step();
                }

                if (Phase == SessionPhase.Running)
                {
                    bool display = reason == StopReason.DisplayChange;
                    AbortRound(ToAbortReason(reason), display ? SessionErrorCodes.DisplayChanged : null);
                    if (display)
                    {
                        _pendingErrors.Add(Error(SessionErrorCodes.DisplayChanged, "The window changed size during the round."));
                    }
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
        _pendingOutcomes.Clear();
        _pendingErrors.Clear();
        _pendingSnapshot = null;
        _pendingResult = null;
        _pendingStart = null;
    }

    private static AbortReason ToAbortReason(StopReason reason) => reason switch
    {
        StopReason.Restart => AbortReason.Restart,
        StopReason.Menu => AbortReason.Menu,
        StopReason.FocusLoss => AbortReason.FocusLoss,
        _ => AbortReason.Failure,
    };

    private static SessionError Error(string code, string message) => new()
    {
        Code = code,
        Message = message.Length <= PayloadLimits.MaxMessageLength ? message : message[..PayloadLimits.MaxMessageLength],
    };

    private static T Checked<T>(T dto, string? problem) =>
        problem is null ? dto : throw new InvalidOperationException($"outbound {typeof(T).Name}: {problem}");

    private void Prepare(SessionStartRequest start)
    {
        SessionPhase previous = Phase;
        Phase = SessionPhase.Preparing;
        if (!RulesetCatalog.TryResolve(start, out Ruleset? rules, out SessionError? error))
        {
            Phase = previous;
            _pendingErrors.Add(error);
            return;
        }

        RoundId = _entropy.NextRoundId();
        _seed = _entropy.NextSeed();
        _rules = rules;
        _rulesHash = RulesetHash.Compute(rules);
        _rulesetId = start.RulesetId;
        _inputCategory = start.InputCategory;
        _maxBacklogTicks = (int)TickMath.FloorDiv(checked(_limits.MaxBacklogMicroseconds * rules.TickRate), TickMath.MicrosecondsPerSecond);
        _epochUs = checked(_now + _limits.CountdownMicroseconds);
        _sim = null;
        _hits = 0;
        _misses = 0;
        _overflowed = false;
        LastRound = null;
        Phase = SessionPhase.Countdown;
    }

    private void Step()
    {
        RoundSimulation sim = _sim!;
        Ruleset rules = _rules!;
        long raw = TickMath.ToTick(_now - _epochUs, rules.TickRate);
        int horizon = (int)Math.Min(raw, rules.DurationTicks);
        if (horizon - sim.CurrentTick > _maxBacklogTicks)
        {
            AbortRound(AbortReason.TimingDiscontinuity, null);
            return;
        }

        int target = Math.Min(horizon, sim.CurrentTick + _limits.MaxCatchUpTicksPerPump);
        while (_shots.Count > 0 && sim.State == RoundState.Running)
        {
            ShotRequest shot = _shots.Peek();
            if (shot.CallbackTimestampUs < _epochUs)
            {
                RejectShot(_shots.Dequeue(), ShotReasons.BeforeStart);
                continue;
            }

            if (shot.CallbackTimestampUs > _now)
            {
                RejectShot(_shots.Dequeue(), ShotReasons.FutureTimestamp);
                continue;
            }

            long tick = TickMath.ToTick(shot.CallbackTimestampUs - _epochUs, rules.TickRate);
            if (tick > target)
            {
                break;
            }

            _shots.Dequeue();
            ShotDecision decision = sim.Submit(new AcceptedShot(shot.Sequence, (int)tick, shot.X, shot.Y));
            if (decision.Status == ShotStatus.Hit)
            {
                _hits++;
            }
            else if (decision.Status == ShotStatus.Miss)
            {
                _misses++;
            }

            ShotOutcomeDto outcome = SessionMapper.Outcome(RoundId, decision, _hits, _misses);
            _pendingOutcomes.Add(Checked(outcome, PayloadLimits.Validate(outcome)));
        }

        if (sim.State == RoundState.Running)
        {
            sim.AdvanceTo(target);
        }

        if (sim.State != RoundState.Running)
        {
            FinalizeRound(null);
        }
    }

    private void AbortRound(AbortReason reason, string? abortDetail)
    {
        if (Phase == SessionPhase.Countdown)
        {
            Phase = SessionPhase.Aborted;
            return;
        }

        if (Phase != SessionPhase.Running)
        {
            return;
        }

        _sim!.Abort(reason);
        FinalizeRound(abortDetail);
    }

    private void FinalizeRound(string? abortDetail)
    {
        RoundSimulation sim = _sim!;
        Ruleset rules = _rules!;
        Phase = SessionPhase.Finalizing;
        while (_shots.Count > 0)
        {
            RejectShot(_shots.Dequeue(), ShotReasons.RoundNotActive);
        }

        RoundResult result = sim.Result;
        ReplayRecord replay = ReplayRecorder.From(sim, rules, _seed);
        ReplayReport selfCheck = ReplaySelfCheck.Run(replay);
        SessionResultDto dto = SessionMapper.Result(RoundId, rules, _rulesHash, result);
        dto = Checked(dto, PayloadLimits.Validate(dto));
        LastRound = new CompletedRound(dto, _rulesetId, rules, _inputCategory, replay, selfCheck, abortDetail);
        Phase = result.Terminal == RoundState.Completed ? SessionPhase.Completed : SessionPhase.Aborted;
        _pendingResult = dto;
    }

    private void RejectShot(ShotRequest request, string reason)
    {
        int tick = _sim?.CurrentTick ?? 0;
        ShotOutcomeDto outcome = SessionMapper.Rejected(request, reason, tick, _hits, _misses);
        _pendingOutcomes.Add(Checked(outcome, PayloadLimits.Validate(outcome)));
    }

    private void Fail(Exception ex)
    {
        _pendingErrors.Add(Error(SessionErrorCodes.InternalError, ex.GetType().Name));
        try
        {
            if (Phase == SessionPhase.Running && _sim is { State: RoundState.Running } sim)
            {
                sim.Abort(AbortReason.Failure);
                FinalizeRound(null);
            }
        }
        catch (Exception nested) when (nested is not OutOfMemoryException)
        {
            _pendingResult = null;
        }

        if (Phase is SessionPhase.Preparing or SessionPhase.Countdown or SessionPhase.Running or SessionPhase.Finalizing)
        {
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

    private void StageSnapshot()
    {
        int tick = 0;
        int hits = 0;
        int misses = 0;
        int expired = 0;
        VisibleTargetDto? target = null;
        if (Phase == SessionPhase.Countdown)
        {
            tick = (int)TickMath.ToTick(_now - _epochUs, _rules!.TickRate);
        }
        else if (_sim is { } sim && Phase == SessionPhase.Running)
        {
            tick = sim.CurrentTick;
            hits = _hits;
            misses = _misses;
            expired = sim.TargetEvents.Count - _hits - (sim.ActiveTarget is null ? 0 : 1);
            if (sim.ActiveTarget is { } active && sim.ActiveCenter is { } center)
            {
                target = new VisibleTargetDto
                {
                    Id = active.Id,
                    Cx = center.X,
                    Cy = center.Y,
                    Radius = _rules!.TargetRadius * ArenaConstants.SubunitsPerUnit,
                };
            }
        }
        else if (_sim is { State: not RoundState.Running } finished && Phase is SessionPhase.Completed or SessionPhase.Aborted)
        {
            RoundResult result = finished.Result;
            tick = result.TerminalTick;
            hits = result.Hits;
            misses = result.Misses;
            expired = result.Expired;
        }

        var key = new SnapshotKey(Phase, RoundId, tick, hits, misses, expired, target?.Id ?? -1, target?.Cx ?? 0, target?.Cy ?? 0);
        if (_lastSnapshotKey == key)
        {
            return;
        }

        _lastSnapshotKey = key;
        var snapshot = new SessionSnapshot
        {
            RoundId = RoundId,
            State = SessionMapper.Name(Phase),
            Tick = tick,
            SnapshotId = ++_snapshotId,
            RulesHash = _rulesHash,
            Targets = target is null ? Array.Empty<VisibleTargetDto>() : new[] { target },
            Hits = hits,
            Misses = misses,
            Expired = expired,
        };
        _pendingSnapshot = Checked(snapshot, PayloadLimits.Validate(snapshot));
    }

    /// <summary>
    /// Raises staged events: outcomes, then one snapshot, then errors, then the result. Commands issued by handlers are flushed by the same loop.
    /// Each subscriber is invoked on its own, so one that throws neither skips the others nor escapes into the caller's frame.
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
            while (!_disposed && (_pendingOutcomes.Count > 0 || _pendingSnapshot is not null || _pendingErrors.Count > 0 || _pendingResult is not null))
            {
                ShotOutcomeDto[] outcomes = _pendingOutcomes.ToArray();
                _pendingOutcomes.Clear();
                SessionSnapshot? snapshot = _pendingSnapshot;
                _pendingSnapshot = null;
                SessionError[] errors = _pendingErrors.ToArray();
                _pendingErrors.Clear();
                SessionResultDto? result = _pendingResult;
                _pendingResult = null;

                foreach (ShotOutcomeDto outcome in outcomes)
                {
                    Raise(ShotResolved, outcome, reportFault: true);
                }

                if (snapshot is not null)
                {
                    Raise(StateChanged, snapshot, reportFault: true);
                }

                foreach (SessionError error in errors)
                {
                    // A Failed handler that throws is only counted; reporting it through Failed again could loop.
                    Raise(Failed, error, reportFault: false);
                }

                if (result is not null)
                {
                    Raise(Completed, result, reportFault: true);
                }
            }
        }
        finally
        {
            _flushing = false;
        }
    }

    private void Raise<T>(Action<T>? handlers, T value, bool reportFault)
    {
        if (handlers is null)
        {
            return;
        }

        if (handlers.HasSingleTarget)
        {
            Invoke(handlers, value, reportFault);
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            if (_disposed)
            {
                return;
            }

            Invoke((Action<T>)handler, value, reportFault);
        }
    }

    private void Invoke<T>(Action<T> handler, T value, bool reportFault)
    {
        try
        {
            handler(value);
        }
        catch (Exception ex)
        {
            HandlerFaults++;
            if (reportFault && !_disposed)
            {
                _pendingErrors.Add(Error(SessionErrorCodes.InternalError, $"An event handler threw {ex.GetType().Name}."));
            }
        }
    }

    private readonly record struct SnapshotKey(SessionPhase Phase, long RoundId, int Tick, int Hits, int Misses, int Expired, int TargetId, int TargetCx, int TargetCy);
}
