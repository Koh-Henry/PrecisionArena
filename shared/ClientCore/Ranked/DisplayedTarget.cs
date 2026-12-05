using System;
using System.Collections.Generic;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

/// <summary>
/// The ranked target on screen from <see cref="ShownUs"/>. Its displayed clock reads <see cref="StartTick"/> at
/// <see cref="AnchorUs"/> and counts up at 120 ticks/s; <see cref="MoveClock"/> can move the anchor earlier, which makes
/// the clock jump forward. Its motion is the server's latest state, stepped with <see cref="ChaosMotion.Follower"/>, and
/// it keeps the centre for every clock it has stepped through, so a click can be judged at the clock it was fired on.
/// </summary>
internal sealed class DisplayedTarget
{
    private static readonly Ruleset Rules = Ruleset.ChaosClickV1;

    // Index i holds the centre at clock StartTick + i.
    private readonly List<LogicalPoint> _centres = new();
    private readonly Dictionary<int, ChaosState> _pending = new();

    // Every anchor in the order they took effect: from FromUs on, the clock reads StartTick at AnchorUs.
    private readonly List<(long FromUs, long AnchorUs)> _anchors = new();
    private ChaosMotion _follower;

    public DisplayedTarget(int id, int roundTickBase, int startTick, ChaosState state, long shownUs)
    {
        Id = id;
        RoundTickBase = roundTickBase;
        StartTick = startTick;
        ShownUs = shownUs;
        _anchors.Add((long.MinValue, shownUs));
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
    public long ShownUs { get; }

    /// <summary>The latest anchor, where the clock reads <see cref="StartTick"/>: <see cref="ShownUs"/> until the clock is moved.</summary>
    public long AnchorUs => _anchors[^1].AnchorUs;

    /// <summary>E = 7200 − B, the clock at which round time reaches the end. Stepping stops at E − 1.</summary>
    public int EndClock { get; }

    /// <summary>The latest clock stepped to.</summary>
    public int SteppedClock { get; private set; }

    /// <summary>The centre at <see cref="SteppedClock"/>.</summary>
    public LogicalPoint Centre => _centres[^1];

    /// <summary>
    /// The displayed clock at <paramref name="us"/>, which must not be before <see cref="ShownUs"/>, read on the anchor in
    /// effect then: a click from before a jump keeps the clock the screen showed.
    /// </summary>
    public int ClockAt(long us) => checked(StartTick + (int)TickMath.ToTick(us - AnchorAt(us), Rules.TickRate));

    /// <summary>
    /// From <paramref name="fromUs"/> on, the clock reads <see cref="StartTick"/> at <paramref name="anchorUs"/>, so it jumps
    /// forward. Returns the ticks it gained where the jump shows: at <paramref name="fromUs"/>, or at <see cref="ShownUs"/>
    /// when that is later. An anchor no earlier than the current one changes nothing, so the clock never runs backwards.
    /// </summary>
    public int MoveClock(long fromUs, long anchorUs)
    {
        (long lastFromUs, long currentUs) = _anchors[^1];
        if (anchorUs >= currentUs)
        {
            return 0;
        }

        long from = Math.Max(fromUs, lastFromUs);
        long shownAt = Math.Max(from, ShownUs);
        int before = ClockAt(shownAt);
        _anchors.Add((from, anchorUs));
        return ClockAt(shownAt) - before;
    }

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

    private long AnchorAt(long us)
    {
        for (int i = _anchors.Count - 1; i > 0; i--)
        {
            if (us >= _anchors[i].FromUs)
            {
                return _anchors[i].AnchorUs;
            }
        }

        return _anchors[0].AnchorUs;
    }
}
