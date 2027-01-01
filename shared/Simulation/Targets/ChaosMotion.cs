using System;

namespace PrecisionArena.Simulation;

/// <summary>Chaos target state. Positions and velocities are Q8 (1/256 subunit); velocities are per tick.</summary>
public readonly record struct ChaosState(long XQ8, long YQ8, long VxQ8, long VyQ8, long DxQ8, long DyQ8, int Timer);

/// <summary>
/// Chaos v1 steers or snaps toward a desired velocity and mirrors at the bounds.
/// Replays depend on the exact draw order and integer arithmetic.
/// </summary>
/// <remarks>
/// V1 keeps the rounded heading components at spawn and for each desired velocity.
/// Their vector length can slightly exceed <see cref="SpeedMaxQ8"/> even though the drawn speed cannot.
/// <see cref="Step"/> caps the velocity before moving. Capping the initial state would change
/// the first steering calculation and requires a new motion version.
/// </remarks>
public sealed class ChaosMotion
{
    public const long SpeedMinQ8 = 32_768;
    public const long SpeedMaxQ8 = 393_216;
    public const long AccelQ8 = 10_923;
    public const int TimerMin = 18;
    public const int TimerMax = 60;
    public const int SnapOneIn = 3;
    public const int RequiredTickRate = 120;
    public const int TopSpeed = 720;

    private readonly PracticeRngV1 _rng;
    private readonly long _minXQ8;
    private readonly long _maxXQ8;
    private readonly long _minYQ8;
    private readonly long _maxYQ8;
    private ChaosState _state;

    public ChaosMotion(TargetSpawn spawn, Ruleset rules)
    {
        _rng = new PracticeRngV1(spawn.MotionSeed);
        (_minXQ8, _maxXQ8, _minYQ8, _maxYQ8) = QBounds(rules);
        (long vx, long vy) = Draw();
        (long dx, long dy) = Draw();
        int timer = _rng.NextInt32(TimerMin, TimerMax + 1);
        _state = new ChaosState((long)spawn.Cx << 8, (long)spawn.Cy << 8, vx, vy, dx, dy, timer);
    }

    /// <summary>Resumes from an explicit state with the supplied seed for future draws.</summary>
    public ChaosMotion(Ruleset rules, ChaosState state, ulong rngSeed)
    {
        _rng = new PracticeRngV1(rngSeed);
        (_minXQ8, _maxXQ8, _minYQ8, _maxYQ8) = QBounds(rules);
        _state = state;
    }

    /// <summary>
    /// Steps server-sent states without drawing: the game receives Chaos states from the server and never
    /// generates motion itself. The timer is pinned so Step never reaches a change, which is what keeps it from drawing.
    /// </summary>
    public static ChaosMotion Follower(Ruleset rules, ChaosState state) =>
        new(rules, state with { Timer = int.MaxValue }, 0);

    public ChaosState State => _state;

    public LogicalPoint Center => new((int)(_state.XQ8 >> 8), (int)(_state.YQ8 >> 8));

    public int Changes { get; private set; }

    public int Snaps { get; private set; }

    public int Bounces { get; private set; }

    public void Step()
    {
        ChaosState s = _state;
        long vx = s.VxQ8, vy = s.VyQ8, dx = s.DxQ8, dy = s.DyQ8;
        int timer = s.Timer - 1;

        if (timer == 0)
        {
            (dx, dy) = Draw();
            timer = _rng.NextInt32(TimerMin, TimerMax + 1);
            Changes++;
            if (_rng.NextInt32(0, SnapOneIn) == 0)
            {
                vx = dx;
                vy = dy;
                Snaps++;
            }
        }

        long ex = dx - vx, ey = dy - vy;
        long e2 = ex * ex + ey * ey;
        if (e2 > AccelQ8 * AccelQ8)
        {
            long len = IntMath.CeilSqrt(e2);
            ex = ex * AccelQ8 / len;
            ey = ey * AccelQ8 / len;
        }

        vx += ex;
        vy += ey;

        long s2 = vx * vx + vy * vy;
        if (s2 > SpeedMaxQ8 * SpeedMaxQ8)
        {
            long len = IntMath.CeilSqrt(s2);
            vx = vx * SpeedMaxQ8 / len;
            vy = vy * SpeedMaxQ8 / len;
        }

        long px = s.XQ8 + vx, py = s.YQ8 + vy;
        Reflect(ref px, ref vx, ref dx, _minXQ8, _maxXQ8);
        Reflect(ref py, ref vy, ref dy, _minYQ8, _maxYQ8);

        _state = new ChaosState(px, py, vx, vy, dx, dy, timer);
    }

    private static (long MinX, long MaxX, long MinY, long MaxY) QBounds(Ruleset rules)
    {
        var b = TargetBounds.For(rules.TargetRadius);
        return ((long)b.MinCx << 8, (long)b.MaxCx << 8, (long)b.MinCy << 8, (long)b.MaxCy << 8);
    }

    private (long X, long Y) Draw()
    {
        int heading = _rng.NextInt32(0, Directions.Count);
        int speed = _rng.NextInt32((int)SpeedMinQ8, (int)SpeedMaxQ8 + 1);
        return Directions.Scaled(speed, heading);
    }

    // One mirror per axis per step is enough: the smallest legal span (824 units) far exceeds the 6-unit maximum step (spec section 5).
    private void Reflect(ref long p, ref long v, ref long d, long min, long max)
    {
        if (p < min)
        {
            p = 2 * min - p;
            v = Math.Abs(v);
            d = Math.Abs(d);
            Bounces++;
        }
        else if (p > max)
        {
            p = 2 * max - p;
            v = -Math.Abs(v);
            d = -Math.Abs(d);
            Bounces++;
        }
    }
}
