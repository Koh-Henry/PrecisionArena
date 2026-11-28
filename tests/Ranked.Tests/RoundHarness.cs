using System.Collections.Generic;
using System.Linq;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked.Tests;

internal sealed class RoundHarness
{
    public const long StartUs = 10_000_000;

    public static byte[] Key { get; } = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    private readonly Dictionary<int, (long SpawnUs, int StartTick)> _spawns = new();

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

    public static TargetSpawn Expected(int id, int roundTick) =>
        new RankedTargetSource(Key, Ruleset.ChaosClickV1).Next(id, roundTick);

    public void Spawned(int targetId, long spawnUs, int startTick) => _spawns[targetId] = (spawnUs, startTick);

    public long SpawnUs(int targetId) => targetId == 0 ? StartUs + RankedRound.CountdownUs : _spawns[targetId].SpawnUs;

    public int StartTick(int targetId) => targetId == 0 ? 0 : _spawns[targetId].StartTick;

    public IReadOnlyList<RankedEvent> AdvanceToClock(int targetId, int clock)
    {
        long now = SpawnUs(targetId) + RankedTicks.ToMicroseconds(clock - StartTick(targetId));
        return Round.Advance(now);
    }
}
