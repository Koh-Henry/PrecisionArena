namespace PrecisionArena.ClientCore;

/// <summary>The standings returned with this round's committed server result, including any prior best's rank.</summary>
public sealed record RankedSettlement(long RoundId, bool NewBest, int? Rank);
