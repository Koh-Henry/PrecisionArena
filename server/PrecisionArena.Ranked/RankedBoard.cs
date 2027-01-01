namespace PrecisionArena.Ranked;

public static class RankedBoard
{
    public static string IdFor(string rulesHash, int generatorVersion, int timingVersion) =>
        $"chaos_click_v1/{rulesHash[..16]}/g{generatorVersion}/t{timingVersion}";

    public static string CurrentId { get; } =
        IdFor(RankedRound.RulesHash, RankedTargetSource.GeneratorVersion, TimingRules.V1.Version);
}
