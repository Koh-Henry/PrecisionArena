using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked.Tests;

internal sealed class RoundHarness
{
    public const long StartUs = 10_000_000;

    public static byte[] Key { get; } = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    private readonly Dictionary<int, (long SpawnUs, int StartTick, int RoundTick)> _spawns = new()
    {
        [0] = (StartUs + RankedRound.CountdownUs, 0, 0),
    };

    private int _nextSequence;

    public RoundHarness()
    {
        var pings = Enumerable.Range(0, 8)
            .Select(i => new PingSample(StartUs - 2_000_000 + (i * 250_000), StartUs - 2_000_000 + (i * 250_000) + 30_000))
            .ToList();
        Setup = new RankedRoundSetup(
            42,
            Key,
            76561198000000001UL,
            RankedBoard.CurrentId,
            TimingRules.V1,
            new ClientClaims("test-build", "none", 1),
            pings);
        Round = new RankedRound(Setup, StartUs);
    }

    public RankedRoundSetup Setup { get; }

    public RankedRound Round { get; }

    /// <summary>The last time the harness passed to the round.</summary>
    public long NowUs { get; private set; }

    /// <summary>A harness whose round has just spawned target 0.</summary>
    public static RoundHarness Running()
    {
        var h = new RoundHarness();
        h.Advance(StartUs + RankedRound.CountdownUs);
        return h;
    }

    public static TargetSpawn Expected(int id, int roundTick) =>
        new RankedTargetSource(Key, Ruleset.ChaosClickV1).Next(id, roundTick);

    public long SpawnUs(int targetId) => _spawns[targetId].SpawnUs;

    public int StartTick(int targetId) => _spawns[targetId].StartTick;

    public IReadOnlyList<RankedEvent> AdvanceToClock(int targetId, int clock)
    {
        long now = SpawnUs(targetId) + RankedTicks.ToMicroseconds(clock - StartTick(targetId));
        return Advance(now);
    }

    /// <summary>
    /// Fires at the reference centre of target <paramref name="targetId"/> at target tick <paramref name="t"/>, moved
    /// <paramref name="dx"/> logical units on X, arriving <paramref name="age"/> ticks later on that target's server clock.
    /// A target that hasn't spawned yet is timed and aimed on the active one, while the claim keeps the given id.
    /// The round is advanced to the arrival first, so the result holds only the shot's own events.
    /// </summary>
    public IReadOnlyList<RankedEvent> ShotAt(int targetId, int t, int age, int dx = 0, long? roundId = null, int? sequence = null)
    {
        int k = _spawns.ContainsKey(targetId) ? targetId : _spawns.Keys.Max();
        var (spawnUs, startTick, roundTick) = _spawns[k];
        var motion = new ChaosMotion(Expected(k, roundTick), Ruleset.ChaosClickV1);
        for (int i = 0; i < t; i++)
        {
            motion.Step();
        }

        long arrival = spawnUs + RankedTicks.ToMicroseconds(t + age - startTick);
        var claim = new RankedShotClaim(
            roundId ?? Round.RoundId,
            sequence ?? _nextSequence++,
            targetId,
            t,
            motion.Center.X + (dx * ArenaConstants.SubunitsPerUnit),
            motion.Center.Y);
        Advance(arrival);
        return Track(Round.Shot(arrival, claim), arrival);
    }

    private IReadOnlyList<RankedEvent> Advance(long nowUs) => Track(Round.Advance(nowUs), nowUs);

    private IReadOnlyList<RankedEvent> Track(IReadOnlyList<RankedEvent> events, long nowUs)
    {
        NowUs = nowUs;
        foreach (TargetSpawnedEvent spawned in events.OfType<TargetSpawnedEvent>())
        {
            _spawns[spawned.TargetId] = (nowUs, spawned.StartTick, spawned.RoundTick);
        }

        return events;
    }
}
