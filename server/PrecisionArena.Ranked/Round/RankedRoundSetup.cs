using System.Collections.Generic;

namespace PrecisionArena.Ranked;

public sealed record ClientClaims(string BuildId, string ProtectionStatus, int ProtocolVersion);

public sealed record RankedRoundSetup(
    long RoundId,
    byte[] RoundKey,
    ulong SteamId,
    string BoardId,
    TimingRules Timing,
    ClientClaims Claims,
    IReadOnlyList<PingSample> RecentPings,
    string Transport);
