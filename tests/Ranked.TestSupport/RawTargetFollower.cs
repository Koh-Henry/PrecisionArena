using System;
using System.Collections.Generic;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>
/// Follows the latest target the way the game shows it: from the spawn's receipt plus the render margin, its
/// displayed clock counts up from its start tick, and its centre comes from the server's states, stepped with
/// <see cref="ChaosMotion.Follower"/> from the latest state at or before that clock.
/// </summary>
public sealed class RawTargetFollower
{
    private static readonly long MarginUs = RankedTicks.ToMicroseconds(TimingRules.V1.RenderMarginTicks);

    private readonly SortedList<int, ChaosState> _states = new();
    private int _targetId = -1;
    private int _startTick;
    private long _anchorUs;

    public void OnSpawned(TargetSpawnedMessage m, long receiptUs)
    {
        ArgumentNullException.ThrowIfNull(m);
        _targetId = m.TargetId;
        _startTick = m.StartTick;
        _anchorUs = receiptUs + MarginUs;
        _states.Clear();
        _states[m.StartTick] = ToState(m.State);
    }

    /// <summary>Keeps a change of the followed target; a change for any other target is ignored.</summary>
    public void OnChanged(TargetChangedMessage m)
    {
        ArgumentNullException.ThrowIfNull(m);
        if (m.TargetId == _targetId)
        {
            _states[m.TargetTick] = ToState(m.State);
        }
    }

    /// <summary>The target, its displayed clock and its centre in subunits. Before the anchor the clock reads the start tick.</summary>
    public (int TargetId, int Tick, int X, int Y) AimNow(long nowUs)
    {
        if (_targetId < 0)
        {
            throw new InvalidOperationException("No target has spawned.");
        }

        int tick = _startTick + Math.Max(0, RankedTicks.FromMicroseconds(nowUs - _anchorUs));
        int from = _startTick;
        foreach (int changeTick in _states.Keys)
        {
            if (changeTick > tick)
            {
                break;
            }

            from = changeTick;
        }

        var motion = ChaosMotion.Follower(Ruleset.ChaosClickV1, _states[from]);
        for (int t = from; t < tick; t++)
        {
            motion.Step();
        }

        return (_targetId, tick, motion.Center.X, motion.Center.Y);
    }

    private static ChaosState ToState(ChaosStateDto s) => new(s.X, s.Y, s.Vx, s.Vy, s.Dx, s.Dy, 0);
}
