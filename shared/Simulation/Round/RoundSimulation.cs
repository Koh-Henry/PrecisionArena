using System;
using System.Collections.Generic;

namespace PrecisionArena.Simulation;

/// <summary>Deterministic round. Advances only on ticks it is given and never reads a clock.</summary>
public sealed class RoundSimulation
{
    private const int NoSpawn = -1;

    private readonly Ruleset _rules;
    private readonly ITargetSource _targets;
    private readonly List<TargetSpawn> _targetEvents = new();
    private readonly List<ShotDecision> _decisions = new();
    private readonly List<int> _acquisitionTicks = new();
    private TargetSpawn? _active;
    private ChaosMotion? _chaos;
    private int _scheduledSpawn = NoSpawn;
    private int _lastSequence = -1;
    private int _lastShotTick = -1;
    private int _hits;
    private int _misses;
    private int _expired;
    private int _rejected;
    private AbortReason? _abortReason;
    private int _terminalTick;
    private RoundResult? _result;

    public RoundSimulation(Ruleset rules, ITargetSource targets)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(targets);
        IReadOnlyList<string> errors = RulesetValidator.Validate(rules);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join("; ", errors), nameof(rules));
        }

        _rules = rules;
        _targets = targets;
        TargetEvents = _targetEvents.AsReadOnly();
        Decisions = _decisions.AsReadOnly();
        Spawn(0);
    }

    public int CurrentTick { get; private set; }

    public RoundState State { get; private set; } = RoundState.Running;

    public IReadOnlyList<TargetSpawn> TargetEvents { get; }

    public IReadOnlyList<ShotDecision> Decisions { get; }

    public TargetSpawn? ActiveTarget => _active;

    public RoundResult Result
    {
        get
        {
            if (State == RoundState.Running)
            {
                throw new InvalidOperationException("The round is still running.");
            }

            return _result ??= BuildResult();
        }
    }

    public LogicalPoint CenterOf(TargetSpawn spawn, int tick) => TargetMotion.Center(spawn, _rules, tick);

    public int CenterXOf(TargetSpawn spawn, int tick) => CenterOf(spawn, tick).X;

    /// <summary>The active target's centre at <see cref="CurrentTick"/>, or null when none is active.</summary>
    public LogicalPoint? ActiveCenter => _chaos is { } c ? c.Center : _active is { } a ? CenterOf(a, CurrentTick) : null;

    public void AdvanceTo(int tick)
    {
        if (tick < CurrentTick)
        {
            throw new ArgumentOutOfRangeException(nameof(tick), tick, "Tick must not be earlier than CurrentTick.");
        }

        if (State != RoundState.Running)
        {
            return;
        }

        for (int b = CurrentTick + 1; b <= tick; b++)
        {
            if (b >= _rules.DurationTicks)
            {
                State = RoundState.Completed;
                _terminalTick = _rules.DurationTicks;
                CurrentTick = _rules.DurationTicks;
                return;
            }

            if (_active is { } active && b >= active.SpawnTick + _rules.LifetimeTicks)
            {
                _expired++;
                _active = null;
                _chaos = null;
                _scheduledSpawn = b + 1;
            }

            if (_active is { } moving && moving.SpawnTick < b)
            {
                _chaos?.Step();
            }

            if (b == _scheduledSpawn)
            {
                Spawn(b);
            }

            CurrentTick = b;
        }
    }

    public ShotDecision Submit(AcceptedShot shot)
    {
        if (State != RoundState.Running)
        {
            return NotRecorded(shot);
        }

        if (shot.Sequence <= _lastSequence)
        {
            return Reject(shot, RejectReason.SequenceNotIncreasing);
        }

        _lastSequence = shot.Sequence;

        if (shot.Tick < CurrentTick)
        {
            return Reject(shot, RejectReason.Retroactive);
        }

        if (shot.Tick >= _rules.DurationTicks)
        {
            AdvanceTo(_rules.DurationTicks);
            return NotRecorded(shot);
        }

        AdvanceTo(shot.Tick);

        if (shot.Tick == _lastShotTick)
        {
            return Reject(shot, RejectReason.TickAlreadyUsed);
        }

        if (!IsPlayable(shot.X, shot.Y))
        {
            return Reject(shot, RejectReason.OutOfBounds);
        }

        _lastShotTick = shot.Tick;
        if (_active is { } target && IsInside(shot))
        {
            _hits++;
            _acquisitionTicks.Add(shot.Tick - target.SpawnTick);
            _active = null;
            _chaos = null;
            _scheduledSpawn = shot.Tick + 1;
            return Record(new ShotDecision(shot.Sequence, shot.Tick, shot.X, shot.Y, ShotStatus.Hit, null, target.Id));
        }

        _misses++;
        return Record(new ShotDecision(shot.Sequence, shot.Tick, shot.X, shot.Y, ShotStatus.Miss, null, null));
    }

    public void Abort(AbortReason reason)
    {
        if (State != RoundState.Running)
        {
            return;
        }

        State = RoundState.Aborted;
        _abortReason = reason;
        _terminalTick = CurrentTick;
    }

    private static bool IsPlayable(int x, int y) =>
        x >= 0
        && x < ArenaConstants.Width * ArenaConstants.SubunitsPerUnit
        && y >= ArenaConstants.HudHeight * ArenaConstants.SubunitsPerUnit
        && y < ArenaConstants.Height * ArenaConstants.SubunitsPerUnit;

    private static ShotDecision NotRecorded(AcceptedShot shot) =>
        new(shot.Sequence, shot.Tick, shot.X, shot.Y, ShotStatus.Rejected, RejectReason.RoundNotActive, null);

    private bool IsInside(AcceptedShot shot) =>
        CircleHitTest.Contains(
            ActiveCenter!.Value,
            _rules.TargetRadius,
            new LogicalPoint(shot.X, shot.Y));

    private ShotDecision Reject(AcceptedShot shot, RejectReason reason)
    {
        _rejected++;
        return Record(new ShotDecision(shot.Sequence, shot.Tick, shot.X, shot.Y, ShotStatus.Rejected, reason, null));
    }

    private ShotDecision Record(ShotDecision decision)
    {
        _decisions.Add(decision);
        return decision;
    }

    private void Spawn(int tick)
    {
        TargetSpawn drawn = _targets.Next(_targetEvents.Count, tick);
        var spawn = new TargetSpawn(_targetEvents.Count, tick, drawn.Cx, drawn.Cy, drawn.Dir, drawn.MotionSeed);
        _targetEvents.Add(spawn);
        _active = spawn;
        _chaos = _rules.Mode == TargetMode.Chaos ? new ChaosMotion(spawn, _rules) : null;
        _scheduledSpawn = NoSpawn;
    }

    private RoundResult BuildResult()
    {
        int shots = _hits + _misses;
        int accuracy = shots == 0 ? 0 : (int)((long)_hits * 10000 / shots);
        int score = checked((int)(100L * _hits));
        (int? median, long? mean) = AcquisitionStats();
        return new RoundResult(
            State, _abortReason, _terminalTick, _hits, _misses, _expired, _rejected, score, accuracy, median, mean);
    }

    private (int? Median, long? Mean) AcquisitionStats()
    {
        int count = _acquisitionTicks.Count;
        if (count == 0)
        {
            return (null, null);
        }

        _acquisitionTicks.Sort();
        long sum = 0;
        foreach (int ticks in _acquisitionTicks)
        {
            sum += ticks;
        }

        return (_acquisitionTicks[(count - 1) / 2], sum * 1000 / count);
    }
}
