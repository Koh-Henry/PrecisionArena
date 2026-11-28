using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>
/// A ranked round behind <see cref="ISessionClient"/>. The server runs the round; this shows its targets from the states
/// it sends, stepped locally with the shared Chaos motion, and raises only the server's numbers. Single-threaded (the
/// frame loop): the connection's network task only fills the queue that <see cref="Pump"/> drains.
/// </summary>
public sealed class RankedSessionClient : ISessionClient
{
    public const long NoRound = -1;

    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;

    private readonly RankedConnection _connection;
    private readonly ISessionClock _clock;
    private readonly Queue<ShotRequest> _shots = new();
    private readonly List<object> _pendingEvents = new();
    private SessionSnapshot? _pendingSnapshot;
    private SnapshotKey _lastSnapshotKey = new(SessionPhase.Idle, NoRound, 0, 0, 0, -1, 0, 0);
    private DisplayedTarget? _target;
    private string _rulesHash = string.Empty;
    private long _marginUs;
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
    private bool _flushing;
    private bool _disposed;

    public RankedSessionClient(RankedConnection connection, ISessionClock clock)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(clock);
        _connection = connection;
        _clock = clock;
    }

    public event Action<SessionSnapshot>? StateChanged;

    public event Action<ShotOutcomeDto>? ShotResolved;

    public event Action<SessionResultDto>? Completed;

    public event Action<SessionError>? Failed;

    public SessionPhase Phase { get; private set; } = SessionPhase.Idle;

    /// <summary>The server's id for the round; <see cref="NoRound"/> from <see cref="Start"/> until its roundStarting.</summary>
    public long RoundId { get; private set; } = NoRound;

    public RankedDisplayStats Stats => new(_lateChanges, _lateChangeTicks, _chargedTicks, _mismatches, _dropped);

    private bool InProgress => Phase is SessionPhase.Preparing or SessionPhase.Countdown or SessionPhase.Running or SessionPhase.Finalizing;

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
            _pendingEvents.Add(Error(SessionErrorCodes.InvalidRequest, invalid));
            return;
        }

        if (_connection.State != RankedConnectionState.Ready || _connection.Welcome is not { } welcome)
        {
            _pendingEvents.Add(Error(SessionErrorCodes.NotSignedIn, "Sign in to the ranked server before starting a round."));
            return;
        }

        if (InProgress)
        {
            _pendingEvents.Add(Error(SessionErrorCodes.Busy, "A ranked round is already starting or running."));
            return;
        }

        // ceil(M × 1e6 / 120): the render margin is never shorter than M whole ticks.
        _marginUs = ((welcome.Timing.RenderMarginTicks * TickMath.MicrosecondsPerSecond) + Rules.TickRate - 1) / Rules.TickRate;
        RoundId = NoRound;
        _rulesHash = string.Empty;
        _target = null;
        _tick = 0;
        _hits = 0;
        _misses = 0;
        _lateChanges = 0;
        _lateChangeTicks = 0;
        _chargedTicks = 0;
        _mismatches = 0;
        _dropped = 0;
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

    public void Stop(StopReason reason)
    {
    }

    public void Pump()
    {
        if (_disposed)
        {
            return;
        }

        _now = _clock.NowMicroseconds;
        while (_connection.TryDequeue(out RankedServerMessage message, out long receiptUs))
        {
            Apply(message, receiptUs);
        }

        Step();
        StageSnapshot();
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

    private static SessionError Error(string code, string message) => new()
    {
        Code = code,
        Message = message.Length <= PayloadLimits.MaxMessageLength ? message : message[..PayloadLimits.MaxMessageLength],
    };

    private static T Checked<T>(T dto, string? problem) =>
        problem is null ? dto : throw new InvalidOperationException($"outbound {typeof(T).Name}: {problem}");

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
                Phase = SessionPhase.Countdown;
                break;
            case TargetSpawnedMessage m when Live(m.RoundId):
                _target = new DisplayedTarget(m.TargetId, m.RoundTick, m.StartTick, ToState(m.State), receiptUs + _marginUs);
                _chargedTicks += m.StartTick;
                Phase = SessionPhase.Running;
                break;
            case TargetChangedMessage m when Live(m.RoundId) && _target is { } target && target.Id == m.TargetId:
                if (receiptUs >= target.AnchorUs)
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
        }
    }

    /// <summary>Steps the shown target to now. Round time reaching 7200 ends the round locally until the server says otherwise.</summary>
    private void Step()
    {
        if (Phase != SessionPhase.Running || _target is not { } target || _now < target.AnchorUs)
        {
            return;
        }

        int clock = target.ClockAt(_now);
        target.StepTo(clock);
        if (clock >= target.EndClock)
        {
            Phase = SessionPhase.Finalizing;
            _tick = target.RoundTickBase + target.EndClock;
        }
        else
        {
            _tick = target.RoundTickBase + clock;
        }
    }

    private void StageSnapshot()
    {
        VisibleTargetDto? shown = null;
        if (Phase == SessionPhase.Running && _target is { } target && _now >= target.AnchorUs)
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
        _pendingSnapshot = Checked(snapshot, PayloadLimits.Validate(snapshot));
    }

    /// <summary>
    /// Raises staged events: the snapshot, then decisions, results and errors in the order they arose. Commands issued by
    /// handlers are flushed by the same loop. Each subscriber is invoked on its own, so one that throws neither skips the
    /// others nor escapes into the caller's frame.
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
                SessionSnapshot? snapshot = _pendingSnapshot;
                _pendingSnapshot = null;
                object[] events = _pendingEvents.ToArray();
                _pendingEvents.Clear();

                if (snapshot is not null)
                {
                    Raise(StateChanged, snapshot, reportFault: true);
                }

                foreach (object e in events)
                {
                    switch (e)
                    {
                        case ShotOutcomeDto outcome:
                            Raise(ShotResolved, outcome, reportFault: true);
                            break;
                        case SessionResultDto result:
                            Raise(Completed, result, reportFault: true);
                            break;
                        case SessionError error:
                            // A Failed handler that throws is not reported through Failed again, which could loop.
                            Raise(Failed, error, reportFault: false);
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

    private void Raise<T>(Action<T>? handlers, T value, bool reportFault)
    {
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                ((Action<T>)handler)(value);
            }
            catch (Exception ex)
            {
                if (reportFault && !_disposed)
                {
                    _pendingEvents.Add(Error(SessionErrorCodes.InternalError, $"An event handler threw {ex.GetType().Name}."));
                }
            }
        }
    }

    private readonly record struct SnapshotKey(SessionPhase Phase, long RoundId, int Tick, int Hits, int Misses, int TargetId, int TargetCx, int TargetCy);
}
