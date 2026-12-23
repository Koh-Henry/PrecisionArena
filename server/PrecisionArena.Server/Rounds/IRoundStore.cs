using System.Collections.Generic;
using PrecisionArena.Ranked;

namespace PrecisionArena.Server;

/// <summary>
/// The players, their ranked rounds and the board (spec "Interfaces"). Every call may wait for the disk, so none is made
/// on the scheduler's thread or under a connection's lock.
/// </summary>
public interface IRoundStore
{
    /// <summary>Creates the player on first sign-in, unless blocked.</summary>
    PlayerSignIn SignIn(ulong steamId);

    /// <summary>Called by the <see cref="RoundWriter"/>'s thread only. Atomic; throws on failure.</summary>
    SavedRound Save(long playerId, RankedRoundRecord record);

    BoardPage Top(string boardId, long playerId, int offset, int count);

    BoardPage Friends(string boardId, long playerId, IReadOnlyList<ulong> steamIds);

    /// <summary>Whether each of these players is blocked; a forgotten id is absent.</summary>
    IReadOnlyDictionary<long, bool> BlockedById(IReadOnlyCollection<long> playerIds);
}
