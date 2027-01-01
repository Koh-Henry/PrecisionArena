namespace PrecisionArena.Simulation;

/// <summary>
/// V1 draws X and Y, then a sign for Static and Moving, a heading for MovingAny,
/// or a 64-bit motion seed for Chaos. Static consumes the sign to preserve the sequence.
/// </summary>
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
