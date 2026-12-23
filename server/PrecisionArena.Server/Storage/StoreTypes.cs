using System.Collections.Generic;
using PrecisionArena.Protocol;

namespace PrecisionArena.Server;

/// <summary>What the store knows about a player who signs in.</summary>
/// <param name="PlayerId">The database's own id. It dies with <c>forget</c>, so a save that is late for a forgotten player fails.</param>
/// <param name="Blocked">The player may not play ranked.</param>
/// <param name="Best">Their entry on the current board, or null without one.</param>
public sealed record PlayerSignIn(long PlayerId, bool Blocked, BestEntryDto? Best);

/// <summary>A stored round: whether it became the player's best, and their rank, which is null for an aborted round or a blocked player.</summary>
public sealed record SavedRound(bool NewBest, int? Rank);

/// <summary>A page of a board and the asking player's own entry, which is null without one or when they are blocked.</summary>
public sealed record BoardPage(IReadOnlyList<LeaderboardEntryDto> Entries, LeaderboardEntryDto? YourEntry);

/// <summary>Whether a signed-in player may start another round.</summary>
public enum PlayerAccess
{
    Allowed,
    Blocked,

    /// <summary>The owner removed the player's data: they have to sign in again.</summary>
    Forgotten,
}
