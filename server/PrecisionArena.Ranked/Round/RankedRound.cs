using System;
using System.Collections.Generic;
using System.Text.Json;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

/// <summary>
/// Server-side ranked round. Wraps <see cref="RoundSimulation"/> in round ticks while each target keeps its own
/// target clock, measured from when the server spawned it. Not thread-safe: the host serializes calls.
/// The feed, spawns and settlement advance monotonically. Shot age uses the time of first receipt.
/// </summary>
public sealed class RankedRound
{
    public const long CountdownUs = 3_000_000;

    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;

    private readonly RankedRoundSetup _setup;
    private readonly long _startUs;
    private readonly RoundSimulation _sim;
    private readonly List<PingSample> _pings;
    private readonly List<RankedTargetRecord> _targets = new();
    private readonly List<RankedShotRecord> _shots = new();

    private ChaosMotion? _feed;
    private int _feedClock;
    private int _targetId;
    private int _roundTickBase;
    private int _startTick;
    private long _spawnUs;
    private int _deadline;
    private int _lastSequence = -1;
    private long _latestUs;
    private int _hits;
    private int _misses;
    private RankedRoundRecord? _record;

    public RankedRound(RankedRoundSetup setup, long startUs)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (!RankedTransports.IsKnown(setup.Transport))
        {
            throw new ArgumentException($"unknown transport \"{setup.Transport}\"", nameof(setup));
        }

        _setup = setup;
        _startUs = startUs;
        _latestUs = startUs;
        _pings = new List<PingSample>(setup.RecentPings.Count);
        foreach (PingSample sample in setup.RecentPings)
        {
            NotePing(sample);
        }

        _sim = new RoundSimulation(Rules, new RankedTargetSource(setup.RoundKey, Rules));
    }

    public static string RulesHash { get; } = RulesetHash.Compute(Rules);

    public long RoundId => _setup.RoundId;

    public RankedPhase Phase { get; private set; } = RankedPhase.Countdown;

    public RankedRoundRecord Record =>
        _record ?? throw new InvalidOperationException("The round has not ended.");

    public void NotePing(PingSample sample)
    {
        _pings.Add(sample);
        _latestUs = Math.Max(_latestUs, sample.ReceivedUs);
    }

    public IReadOnlyList<RankedEvent> Advance(long nowUs)
    {
        var events = new List<RankedEvent>();
        AdvanceTo(NotBefore(nowUs), events);
        return events;
    }

    private void AdvanceTo(long nowUs, List<RankedEvent> events)
    {
        if (Phase == RankedPhase.Countdown && nowUs >= _startUs + CountdownUs)
        {
            SpawnFirst(nowUs, events);
        }

        if (Phase is RankedPhase.Running or RankedPhase.Ending)
        {
            RunFeed(nowUs, events);
        }
    }

    /// <summary>A completed round is final. While a target is live, scheduler wakeups cannot age a claim.</summary>
    public IReadOnlyList<RankedEvent> Shot(long arrivalUs, RankedShotClaim claim, long? handledUs = null)
    {
        arrivalUs = Math.Max(_startUs, arrivalUs);
        var events = new List<RankedEvent>();
        AdvanceTo(NotBefore(Math.Max(arrivalUs, handledUs ?? arrivalUs)), events);
        switch (Phase)
        {
            case RankedPhase.Countdown:
            case RankedPhase.Running or RankedPhase.Ending when arrivalUs - _startUs < _targets[0].SpawnUs:
                RecordShot(claim, arrivalUs, null, null, null, RankedRejectReasons.NotRunning, null, 0);
                events.Add(Decided(claim, ShotStatus.Rejected, RankedRejectReasons.NotRunning));
                break;
            case RankedPhase.Running or RankedPhase.Ending:
                Judge(arrivalUs, claim, events);
                break;
            default:
                // The record is already built, so a shot after the end is answered but not recorded.
                events.Add(Decided(claim, ShotStatus.Rejected, RankedRejectReasons.NotRunning));
                break;
        }

        return events;
    }

    /// <summary>
    /// Aborts the round where it stands, without advancing it, keeping the exact reason. Nothing happens once the
    /// round has ended.
    /// </summary>
    public IReadOnlyList<RankedEvent> Abort(RankedAbortReason reason, long nowUs)
    {
        nowUs = NotBefore(nowUs);
        if (Phase is RankedPhase.Completed or RankedPhase.Aborted)
        {
            return Array.Empty<RankedEvent>();
        }

        string name = Name(reason);
        _sim.Abort(ToSimulation(reason));
        Phase = RankedPhase.Aborted;
        _record = BuildRecord(RoundState.Aborted, name, nowUs);
        return new RankedEvent[] { new RoundEndedEvent(_sim.Result, name) };
    }

    /// <summary>The simulation's reason: restart, menu and focus loss map to themselves, and every other reason is a failure.</summary>
    public static AbortReason ToSimulation(RankedAbortReason reason) => reason switch
    {
        RankedAbortReason.Restart => AbortReason.Restart,
        RankedAbortReason.Menu => AbortReason.Menu,
        RankedAbortReason.FocusLoss => AbortReason.FocusLoss,
        _ => AbortReason.Failure,
    };

    /// <summary>The exact abort name, in camelCase: "restart" … "steamInvalid".</summary>
    public static string Name(RankedAbortReason reason) => Camel(reason.ToString());

    private int RttTicks => RttMath.EstimateTicks(_pings, _pings.Count, _setup.Timing.PingWindow);

    private long NotBefore(long timeUs) => _latestUs = Math.Max(timeUs, _latestUs);

    private int ClockAt(long nowUs) => _startTick + RankedTicks.FromMicroseconds(nowUs - _spawnUs);

    private void SpawnFirst(long nowUs, List<RankedEvent> events) => StartTarget(_sim.TargetEvents[0], 0, nowUs, events);

    private void StartTarget(TargetSpawn spawn, int startTick, long spawnUs, List<RankedEvent> events)
    {
        // A charged target appears startTick ticks into its life; changes in those ticks are part of the spawn state.
        var feed = new ChaosMotion(spawn, Rules);
        for (int i = 0; i < startTick; i++)
        {
            feed.Step();
        }

        _feed = feed;
        _targetId = spawn.Id;
        _roundTickBase = spawn.SpawnTick;
        _startTick = startTick;
        _feedClock = startTick;
        _spawnUs = spawnUs;
        _targets.Add(new RankedTargetRecord(spawn.Id, spawn.SpawnTick, startTick, spawnUs - _startUs));
        events.Add(new TargetSpawnedEvent(spawn.Id, spawn.SpawnTick, startTick, feed.State));
        Phase = RankedPhase.Running;
    }

    private void RunFeed(long nowUs, List<RankedEvent> events)
    {
        ChaosMotion feed = _feed!;
        int end = Rules.DurationTicks - _roundTickBase;
        int clock = ClockAt(nowUs);

        int limit = Math.Min(clock, end - 1);
        while (_feedClock < limit)
        {
            int before = feed.Changes;
            feed.Step();
            _feedClock++;
            if (feed.Changes > before)
            {
                events.Add(new TargetChangedEvent(_targetId, _feedClock, feed.State));
            }
        }

        if (Phase == RankedPhase.Running && clock >= end)
        {
            Phase = RankedPhase.Ending;
            _deadline = end + _setup.Timing.EndWait(RttTicks);
            _targets[^1] = _targets[^1] with { EndWait = new RankedEndWait(nowUs - _startUs, _pings.Count) };
        }

        if (Phase == RankedPhase.Ending && clock >= _deadline)
        {
            _sim.AdvanceTo(Rules.DurationTicks);
            Phase = RankedPhase.Completed;
            events.Add(new RoundEndedEvent(_sim.Result, null));
            _record = BuildRecord(RoundState.Completed, null, nowUs);
        }
    }

    private void Judge(long arrivalUs, RankedShotClaim claim, List<RankedEvent> events)
    {
        int clock = ClockAt(arrivalUs);
        var facts = new ShotFacts(
            claim.RoundId == _setup.RoundId,
            claim.Sequence,
            _lastSequence,
            claim.TargetId,
            _targetId,
            claim.TargetTick,
            _startTick,
            clock,
            _roundTickBase,
            _setup.Timing.MaxAgeTicks,
            Rules.DurationTicks);
        _lastSequence = facts.NextSequence;
        string? failure = ShotChecks.FirstFailure(facts);
        if (failure is not null)
        {
            RecordShot(claim, arrivalUs, clock, facts.Age, null, failure, null, 0);
            events.Add(Decided(claim, ShotStatus.Rejected, failure));
            return;
        }

        int window = _setup.Timing.Window(RttTicks);
        int roundTick = facts.RoundTick;
        ShotDecision decision = _sim.Submit(new AcceptedShot(claim.Sequence, roundTick, claim.X, claim.Y));
        int charge = 0;
        if (decision.Status == ShotStatus.Hit)
        {
            _hits++;
            charge = facts.HitCharge(window);
        }
        else if (decision.Status == ShotStatus.Miss)
        {
            _misses++;
        }

        RecordShot(claim, arrivalUs, clock, facts.Age, window, null, roundTick, charge);
        events.Add(Decided(claim, decision.Status, decision.Reason is { } reason ? Camel(reason.ToString()) : null));
        if (decision.Status == ShotStatus.Hit)
        {
            SpawnNext(roundTick, charge, _latestUs, events);
        }
    }

    private void SpawnNext(int hitTick, int charge, long handledUs, List<RankedEvent> events)
    {
        _sim.AdvanceTo(Math.Min(hitTick + 1, Rules.DurationTicks));
        if (_sim.State == RoundState.Completed)
        {
            Phase = RankedPhase.Completed;
            events.Add(new RoundEndedEvent(_sim.Result, null));
            _record = BuildRecord(RoundState.Completed, null, handledUs);
            return;
        }

        StartTarget(_sim.ActiveTarget!.Value, charge, handledUs, events);
    }

    private ShotDecidedEvent Decided(RankedShotClaim claim, ShotStatus status, string? reason) =>
        new(claim.Sequence, status, reason, claim.TargetId, _hits, _misses);

    /// <summary>A shot is passed to the simulation exactly when it has no ranked reject reason.</summary>
    private void RecordShot(
        RankedShotClaim claim, long arrivalUs, int? clock, int? age, int? window, string? reason, int? roundTick, int charge) =>
        _shots.Add(new RankedShotRecord(
            claim.Sequence,
            claim.RoundId,
            claim.TargetId,
            claim.TargetTick,
            claim.X,
            claim.Y,
            arrivalUs - _startUs,
            clock,
            age,
            window,
            _pings.Count,
            reason is null,
            reason,
            roundTick,
            charge)
        {
            HandledUs = _latestUs == arrivalUs ? null : _latestUs - _startUs,
        });

    private static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    private RankedRoundRecord BuildRecord(RoundState terminal, string? abortReason, long atUs)
    {
        var pings = new List<PingSample>(_pings.Count);
        foreach (PingSample p in _pings)
        {
            pings.Add(new PingSample(p.SentUs - _startUs, p.ReceivedUs - _startUs));
        }

        var envelope = new RankedEnvelope(
            RankedEnvelope.CurrentFormatVersion,
            _setup.RoundId,
            _setup.SteamId,
            _setup.BoardId,
            Convert.ToHexString(_setup.RoundKey).ToLowerInvariant(),
            RankedTargetSource.GeneratorVersion,
            _setup.Timing,
            _setup.Claims,
            _setup.Transport,
            pings,
            _targets.ToArray(),
            _shots.ToArray(),
            new RankedEndRecord(terminal, abortReason, atUs - _startUs));
        return new RankedRoundRecord(ReplayRecorder.From(_sim, Rules, seed: null), envelope);
    }
}
