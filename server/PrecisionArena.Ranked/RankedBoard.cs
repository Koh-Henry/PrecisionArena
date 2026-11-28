using PrecisionArena.Simulation;

namespace PrecisionArena.Ranked;

public static class RankedBoard
{
    public static string IdFor(string rulesHash, int generatorVersion, int timingVersion) =>
        $"chaos_click_v1/{rulesHash[..16]}/g{generatorVersion}/t{timingVersion}";

    public static string CurrentId { get; } =
        IdFor(RulesetHash.Compute(Ruleset.ChaosClickV1), RankedTargetSource.GeneratorVersion, TimingRules.V1.Version);
}
