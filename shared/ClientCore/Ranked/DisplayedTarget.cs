using System;
using System.Collections.Generic;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>
/// The ranked target on screen. Its displayed clock reads <see cref="StartTick"/> at <see cref="AnchorUs"/> and counts
/// up at 120 ticks/s. Its motion is the server's latest state, stepped with <see cref="ChaosMotion.Follower"/>, and it
/// keeps the centre for every clock it has stepped through, so a click can be judged at the clock it was fired on.
/// </summary>
internal sealed class DisplayedTarget
{
    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;

    // Index i holds the centre at clock StartTick + i.
    private readonly List<LogicalPoint> _centres = new();
    private readonly Dictionary<int, ChaosState> _pending = new();
    private ChaosMotion _follower;

    public DisplayedTarget(int id, int roundTickBase, int startTick, ChaosState state, long anchorUs)
    {
        Id = id;
        RoundTickBase = roundTickBase;
        StartTick = startTick;
        AnchorUs = anchorUs;
        EndClock = Rules.DurationTicks - roundTickBase;
        SteppedClock = startTick;
        _follower = ChaosMotion.Follower(Rules, state);
        _centres.Add(_follower.Center);
    }

    public int Id { get; }

    /// <summary>B: the round tick at this target's clock 0.</summary>
    public int RoundTickBase { get; }

    public int StartTick { get; }

    /// <summary>When the target is first shown: the spawn's receipt plus the render margin.</summary>
    public long AnchorUs { get; }

    /// <summary>E = 7200 − B, the clock at which round time reaches the end. Stepping stops at E − 1.</summary>
    public int EndClock { get; }

    /// <summary>The latest clock stepped to.</summary>
    public int SteppedClock { get; private set; }

    /// <summary>The centre at <see cref="SteppedClock"/>.</summary>
    public LogicalPoint Centre => _centres[^1];

    /// <summary>The displayed clock at <paramref name="us"/>, which must not be before the anchor.</summary>
    public int ClockAt(long us) => checked(StartTick + (int)TickMath.ToTick(us - AnchorUs, Rules.TickRate));

    /// <summary>Steps forward to <paramref name="clock"/>, but never past E − 1, applying each kept change at its tick.</summary>
    public void StepTo(int clock)
    {
        int limit = Math.Min(clock, EndClock - 1);
        while (SteppedClock < limit)
        {
            SteppedClock++;
            if (_pending.Remove(SteppedClock, out ChaosState state))
            {
                _follower = ChaosMotion.Follower(Rules, state);
            }
            else
            {
                _follower.Step();
            }

            _centres.Add(_follower.Center);
        }
    }

    /// <summary>The centre at <paramref name="clock"/>, stepping forward to it first if needed.</summary>
    public LogicalPoint CentreAt(int clock)
    {
        StepTo(clock);
        return _centres[Math.Min(clock, SteppedClock) - StartTick];
    }

    /// <summary>
    /// Takes the server's state at <paramref name="targetTick"/>. A change for a clock not yet stepped to is kept until
    /// stepping reaches it. Otherwise the state is replaced at that tick and stepped forward again, and the result is how
    /// many ticks late the change came: the stepped clock minus its tick.
    /// </summary>
    public int Change(int targetTick, ChaosState state)
    {
        if (targetTick > SteppedClock)
        {
            _pending[targetTick] = state;
            return 0;
        }

        if (targetTick < StartTick)
        {
            // Changes before the start tick are part of the spawn state, so the server never sends one.
            return 0;
        }

        int stepped = SteppedClock;
        int kept = targetTick - StartTick;
        _centres.RemoveRange(kept, _centres.Count - kept);
        _follower = ChaosMotion.Follower(Rules, state);
        _centres.Add(_follower.Center);
        SteppedClock = targetTick;
        StepTo(stepped);
        return stepped - targetTick;
    }
}
