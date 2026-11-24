namespace PrecisionArena.Protocol;

public sealed record PublicRulesetDto
{
    public required int RulesetVersion { get; init; }
    public required int Mode { get; init; }
    public required int TickRate { get; init; }
    public required int DurationTicks { get; init; }
    public required int TargetRadius { get; init; }
    public required int LifetimeTicks { get; init; }
    public required int MoveSpeed { get; init; }
}

/// <summary>RulesetId is static_click_v1, moving_click_v1, moving_any_click_v1, chaos_click_v1 or custom_practice. CustomRules is non-null exactly for custom_practice.</summary>
public sealed record SessionStartRequest
{
    public required int SchemaVersion { get; init; }
    public required string RulesetId { get; init; }
    public required string InputCategory { get; init; }
    public required PublicRulesetDto? CustomRules { get; init; }
}
