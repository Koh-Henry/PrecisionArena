using System;
using System.Collections.Generic;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

/// <summary>
/// Server-side ranked round. Wraps <see cref="RoundSimulation"/> in round ticks while each target keeps its own
/// target clock, measured from when the server spawned it. Not thread-safe: the host serializes calls.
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
    private int _startTick;
    private long _spawnUs;
    private int _deadline;
    private RankedRoundRecord? _record;

    public RankedRound(RankedRoundSetup setup, long startUs)
    {
        ArgumentNullException.ThrowIfNull(setup);
        _setup = setup;
        _startUs = startUs;
        _pings = new List<PingSample>(setup.RecentPings);
        _sim = new RoundSimulation(Rules, new RankedTargetSource(setup.RoundKey, Rules));
    }

    public static string RulesHash { get; } = RulesetHash.Compute(Rules);

    public long RoundId => _setup.RoundId;

    public RankedPhase Phase { get; private set; } = RankedPhase.Countdown;

    public RankedRoundRecord Record =>
        _record ?? throw new InvalidOperationException("The round has not ended.");

    public void NotePing(PingSample sample) => _pings.Add(sample);

    public IReadOnlyList<RankedEvent> Advance(long nowUs)
    {
        var events = new List<RankedEvent>();
        if (Phase == RankedPhase.Countdown && nowUs >= _startUs + CountdownUs)
        {
            SpawnFirst(nowUs, events);
        }

        if (Phase is RankedPhase.Running or RankedPhase.Ending)
        {
            RunFeed(nowUs, events);
        }

        return events;
    }

    private int RttTicks => RttMath.EstimateTicks(_pings, _pings.Count, _setup.Timing.PingWindow);

    private void SpawnFirst(long nowUs, List<RankedEvent> events)
    {
        TargetSpawn spawn = _sim.TargetEvents[0];
        _feed = new ChaosMotion(spawn, Rules);
        _targetId = spawn.Id;
        _startTick = 0;
        _feedClock = 0;
        _spawnUs = nowUs;
        _targets.Add(new RankedTargetRecord(spawn.Id, spawn.SpawnTick, _startTick, nowUs - _startUs));
        events.Add(new TargetSpawnedEvent(spawn.Id, spawn.SpawnTick, _startTick, _feed.State));
        Phase = RankedPhase.Running;
    }

    private void RunFeed(long nowUs, List<RankedEvent> events)
    {
        ChaosMotion feed = _feed!;
        int end = Rules.DurationTicks - _startTick;
        int clock = _startTick + RankedTicks.FromMicroseconds(nowUs - _spawnUs);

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
        }

        if (Phase == RankedPhase.Ending && clock >= _deadline)
        {
            _sim.AdvanceTo(Rules.DurationTicks);
            Phase = RankedPhase.Completed;
            events.Add(new RoundEndedEvent(_sim.Result, null));
            _record = BuildRecord(RoundState.Completed, null, nowUs);
        }
    }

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
            pings,
            _targets.ToArray(),
            _shots.ToArray(),
            new RankedEndRecord(terminal, abortReason, atUs - _startUs));
        return new RankedRoundRecord(ReplayRecorder.From(_sim, Rules, seed: null), envelope);
    }
}
