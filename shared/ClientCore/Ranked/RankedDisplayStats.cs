namespace PrecisionArena.ClientCore;

/// <summary>
/// How a ranked round looked on this game compared with the server, for the network gate.
/// <list type="bullet">
/// <item><see cref="LateChanges"/>: direction changes that arrived after the displayed clock had passed their tick,
/// and <see cref="LateChangeTicks"/>, the ticks they were late by in total.</item>
/// <item><see cref="ChargedTicks"/>: the start ticks of the round's targets, which the server charged for late hits.</item>
/// <item><see cref="ProvisionalMismatches"/>: decisions that differed from the game's own hit test.</item>
/// <item><see cref="DroppedShots"/>: clicks while no target was shown, which were never sent.</item>
/// <item><see cref="ClockJumps"/>: times a change showed that a target's clock ran more than J ticks behind, so the
/// clock was moved forward, and <see cref="ClockJumpTicks"/>, the ticks it moved by in total.</item>
/// </list>
/// </summary>
public sealed record RankedDisplayStats(
    int LateChanges, int LateChangeTicks, int ChargedTicks, int ProvisionalMismatches, int DroppedShots, int ClockJumps, int ClockJumpTicks);
