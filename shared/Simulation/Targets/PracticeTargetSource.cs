namespace PrecisionArena.Simulation;

/// <summary>Seeded generator. Always makes exactly three draws per target: cx, cy, dir (a heading in [0, 256) for MovingAny; a 64-bit motion seed for Chaos).</summary>
public sealed class PracticeTargetSource : ITargetSource
{
    private readonly PracticeRngV1 _rng;
    private readonly TargetMode _mode;
    private readonly (int MinCx, int MaxCx, int MinCy, int MaxCy) _bounds;

    public PracticeTargetSource(ulong seed, Ruleset rules)
    {
        _mode = rules.Mode;
        _rng = new PracticeRngV1(seed);
        _bounds = TargetBounds.For(rules.TargetRadius);
    }

    public TargetSpawn Next(int id, int spawnTick)
    {
        int cx = _rng.NextInt32(_bounds.MinCx, _bounds.MaxCx + 1);
        int cy = _rng.NextInt32(_bounds.MinCy, _bounds.MaxCy + 1);
        if (_mode == TargetMode.Chaos)
        {
            return new TargetSpawn(id, spawnTick, cx, cy, 0, _rng.NextUInt64());
        }

        int dir = _mode == TargetMode.MovingAny ? _rng.NextInt32(0, Directions.Count) : _rng.NextInt32(0, 2) == 0 ? -1 : 1;
        return new TargetSpawn(id, spawnTick, cx, cy, dir);
    }
}
