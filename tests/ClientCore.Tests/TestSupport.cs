using System;
using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore.Tests;

internal sealed class FakeClock : ISessionClock
{
    public long NowMicroseconds { get; set; }
}

internal sealed class ThrowingClock : ISessionClock
{
    public long Value { get; set; }

    public bool Throw { get; set; }

    public long NowMicroseconds => Throw ? throw new InvalidOperationException("clock failure") : Value;
}

/// <summary>Round IDs 100, 101, …; seeds 0, 1, ….</summary>
internal sealed class SequenceEntropy : ISessionEntropy
{
    private long _nextId = 100;
    private ulong _nextSeed;

    public long NextRoundId() => _nextId++;

    public ulong NextSeed() => _nextSeed++;
}

/// <summary>Records every event in order as (kind, payload).</summary>
internal sealed class EventLog
{
    public EventLog(ISessionClient session)
    {
        session.StateChanged += s => All.Add(("state", s));
        session.ShotResolved += o => All.Add(("shot", o));
        session.Completed += r => All.Add(("completed", r));
        session.Failed += e => All.Add(("failed", e));
    }

    public List<(string Kind, object Payload)> All { get; } = new();

    public IEnumerable<SessionSnapshot> Snapshots => All.Where(e => e.Kind == "state").Select(e => (SessionSnapshot)e.Payload);

    public IEnumerable<ShotOutcomeDto> Shots => All.Where(e => e.Kind == "shot").Select(e => (ShotOutcomeDto)e.Payload);

    public IEnumerable<SessionResultDto> Results => All.Where(e => e.Kind == "completed").Select(e => (SessionResultDto)e.Payload);

    public IEnumerable<SessionError> Errors => All.Where(e => e.Kind == "failed").Select(e => (SessionError)e.Payload);

    public SessionSnapshot LastSnapshot => Snapshots.Last();

    public void Clear() => All.Clear();
}

/// <summary>Drives a session with a fake clock. Start at clock 0 makes the epoch 3 s.</summary>
internal sealed class Driver
{
    public const long Epoch = 3_000_000;
    public const int TickRate = 120;

    public Driver(SessionLimits? limits = null)
    {
        Session = new LocalPracticeSession(Clock, new SequenceEntropy(), limits);
        Log = new EventLog(Session);
    }

    public FakeClock Clock { get; } = new();

    public LocalPracticeSession Session { get; }

    public EventLog Log { get; }

    public ShotRequestFactory Shots { get; } = new();

    /// <summary>Smallest timestamp that maps to <paramref name="tick"/>: epoch + ceil(tick × 1e6 / 120).</summary>
    public static long TimestampFor(int tick) => Epoch + ((tick * 1_000_000L) + TickRate - 1) / TickRate;

    public void Start(PracticeMode mode = PracticeMode.Static)
    {
        Session.Start(PracticeRequests.For(mode));
        Session.Pump();
    }

    /// <summary>Starts, then pumps at the epoch so the round is Running at tick 0.</summary>
    public void StartRunning(PracticeMode mode = PracticeMode.Static)
    {
        Start(mode);
        PumpAt(TimestampFor(0));
        Shots.Reset(Session.RoundId);
    }

    public void PumpAt(long nowUs)
    {
        Clock.NowMicroseconds = nowUs;
        Session.Pump();
    }

    /// <summary>Pumps every <paramref name="stepTicks"/> ticks up to <paramref name="tick"/>, staying inside the backlog limit.</summary>
    public void RunTo(int tick, int stepTicks = 10)
    {
        int current = Session.Phase == SessionPhase.Running ? Log.LastSnapshot.Tick : 0;
        while (current < tick && Session.Phase == SessionPhase.Running)
        {
            current = Math.Min(tick, current + stepTicks);
            PumpAt(TimestampFor(current));
        }
    }

    /// <summary>Submits a click stamped at <paramref name="tick"/> (it resolves on the next pump at or after that time).</summary>
    public ShotRequest Click(int tick, int x, int y)
    {
        ShotRequest request = Shots.Next(TimestampFor(tick), x, y, Log.Snapshots.LastOrDefault()?.SnapshotId ?? 0);
        Session.SubmitShot(request);
        return request;
    }

    public VisibleTargetDto ActiveTarget => Log.LastSnapshot.Targets.Single();
}
