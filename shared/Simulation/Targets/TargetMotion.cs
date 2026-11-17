namespace PrecisionArena.Simulation;

public static class TargetMotion
{
    /// <summary>Closed-form centre X at a tick. Static mode returns Cx; moving mode reflects between the bounds.</summary>
    public static int CenterX(TargetSpawn s, Ruleset r, int tick)
    {
        if (r.Mode == TargetMode.Static)
        {
            return s.Cx;
        }

        var bounds = TargetBounds.For(r.TargetRadius);
        long span = bounds.MaxCx - bounds.MinCx;
        if (span == 0)
        {
            return bounds.MinCx;
        }

        long velocity = (long)r.MoveSpeed * ArenaConstants.SubunitsPerUnit / r.TickRate;
        long period = 2 * span;
        long start = s.Cx - bounds.MinCx;
        long elapsed = tick - s.SpawnTick;
        long unfolded = start + s.Dir * velocity * elapsed;
        long m = ((unfolded % period) + period) % period;
        return bounds.MinCx + (int)(m <= span ? m : period - m);
    }
}
