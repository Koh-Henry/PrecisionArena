using System;

namespace PrecisionArena.Simulation;

public static class TargetMotion
{
    /// <summary>Closed-form centre X at a tick. Static mode returns Cx; moving modes reflect between the bounds.</summary>
    public static int CenterX(TargetSpawn s, Ruleset r, int tick) => Center(s, r, tick).X;

    /// <summary>Closed-form centre at a tick for Static, Moving and MovingAny. Chaos has no closed form.</summary>
    public static LogicalPoint Center(TargetSpawn s, Ruleset r, int tick)
    {
        if (r.Mode == TargetMode.Chaos)
        {
            throw new InvalidOperationException("Chaos targets have no closed-form centre.");
        }

        if (r.Mode == TargetMode.Static)
        {
            return new LogicalPoint(s.Cx, s.Cy);
        }

        var bounds = TargetBounds.For(r.TargetRadius);
        long velocity = (long)r.MoveSpeed * ArenaConstants.SubunitsPerUnit / r.TickRate;
        long elapsed = tick - s.SpawnTick;

        if (r.Mode == TargetMode.Moving)
        {
            return new LogicalPoint(Reflect(s.Cx, s.Dir * velocity, elapsed, bounds.MinCx, bounds.MaxCx), s.Cy);
        }

        (long vx, long vy) = Directions.Scaled(velocity, s.Dir);
        return new LogicalPoint(
            Reflect(s.Cx, vx, elapsed, bounds.MinCx, bounds.MaxCx),
            Reflect(s.Cy, vy, elapsed, bounds.MinCy, bounds.MaxCy));
    }

    private static int Reflect(int start, long velocityPerTick, long elapsed, int min, int max)
    {
        long span = max - min;
        if (span == 0)
        {
            return min;
        }

        long period = 2 * span;
        long unfolded = (start - min) + velocityPerTick * elapsed;
        long m = ((unfolded % period) + period) % period;
        return min + (int)(m <= span ? m : period - m);
    }
}
