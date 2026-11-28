using System.Collections.Generic;

namespace PrecisionArena.Protocol;

/// <summary>
/// Trust-boundary checks for Protocol payloads. Each Validate returns null when the payload is OK,
/// otherwise the first failing rule. None of them throw. Does not reference Simulation.
/// </summary>
public static class PayloadLimits
{
    public const int MaxStringLength = 64;
    public const int MaxMessageLength = 256;
    public const int MaxVisibleTargets = 4;
    public const int MaxInputCategoryLength = 32;

    // Playable area in subunits: x in [MinX, MaxXExclusive), y in [MinY, MaxYExclusive).
    public const int MinX = 0;
    public const int MaxXExclusive = 491520;
    public const int MinY = 24576;
    public const int MaxYExclusive = 276480;

    public const string LocalPracticeOrigin = "LocalPractice";
    public const string RankedOrigin = "Ranked";
    public const string CustomPracticeRulesetId = "custom_practice";

    private const string NullPayload = "null payload";

    public static string? Validate(ShotRequest? r) => r is null
        ? NullPayload
        : Count("RoundId", r.RoundId)
            ?? Count("Sequence", r.Sequence)
            ?? Count("CallbackTimestampUs", r.CallbackTimestampUs)
            ?? Count("LastSnapshotId", r.LastSnapshotId)
            ?? Span("X", r.X, MinX, MaxXExclusive)
            ?? Span("Y", r.Y, MinY, MaxYExclusive);

    public static string? Validate(SessionStartRequest? r)
    {
        if (r is null)
            return NullPayload;
        if (r.SchemaVersion != ProtocolVersion.Current)
            return "SchemaVersion unsupported";
        if (r.RulesetId is not ("static_click_v1" or "moving_click_v1" or "moving_any_click_v1" or "chaos_click_v1" or CustomPracticeRulesetId))
            return "RulesetId unknown";
        if (!IsPrintableAscii(r.InputCategory, 1, MaxInputCategoryLength))
            return "InputCategory must be 1-32 printable ASCII characters";

        var isCustom = r.RulesetId == CustomPracticeRulesetId;
        if (isCustom && r.CustomRules is null)
            return "CustomRules required for custom_practice";
        if (!isCustom && r.CustomRules is not null)
            return "CustomRules must be null unless RulesetId is custom_practice";

        return r.CustomRules is null ? null : ValidateCustomRules(r.CustomRules);
    }

    public static string? Validate(SessionSnapshot? s) => s is null
        ? NullPayload
        : Text("State", s.State, MaxStringLength)
            ?? Text("RulesHash", s.RulesHash, MaxStringLength)
            ?? (s.Targets is null
                ? "Targets is null"
                : s.Targets.Count > MaxVisibleTargets ? "Targets exceeds MaxVisibleTargets" : NullTarget(s.Targets))
            ?? Count("Hits", s.Hits)
            ?? Count("Misses", s.Misses)
            ?? Count("Expired", s.Expired);

    public static string? Validate(ShotOutcomeDto? o) => o is null
        ? NullPayload
        : Text("Status", o.Status, MaxStringLength)
            ?? OptionalText("Reason", o.Reason, MaxStringLength)
            ?? Count("Hits", o.Hits)
            ?? Count("Misses", o.Misses);

    public static string? Validate(SessionResultDto? r) => r is null
        ? NullPayload
        : Text("Origin", r.Origin, MaxStringLength)
            ?? (r.Origin is not (LocalPracticeOrigin or RankedOrigin) ? "Origin must be LocalPractice or Ranked" : null)
            ?? Text("Terminal", r.Terminal, MaxStringLength)
            ?? OptionalText("AbortReason", r.AbortReason, MaxStringLength)
            ?? Text("RulesHash", r.RulesHash, MaxStringLength)
            ?? Count("Hits", r.Hits)
            ?? Count("Misses", r.Misses)
            ?? Count("Expired", r.Expired)
            ?? Count("Rejected", r.Rejected);

    public static string? Validate(SessionError? e) => e is null
        ? NullPayload
        : Text("Code", e.Code, MaxStringLength)
            ?? Text("Message", e.Message, MaxMessageLength);

    // Structural ranges only; RulesetValidator in Simulation does the semantic checks after mapping.
    private static string? ValidateCustomRules(PublicRulesetDto c)
    {
        if (c.RulesetVersion != 1)
            return "CustomRules.RulesetVersion must be 1";
        if (c.Mode is < 0 or > 3)
            return "CustomRules.Mode must be 0 to 3";
        if (c.TickRate is < 1 or > 1000)
            return "CustomRules.TickRate out of range";
        if (c.TargetRadius is < 16 or > 64)
            return "CustomRules.TargetRadius out of range";
        if (c.LifetimeTicks < 1)
            return "CustomRules.LifetimeTicks out of range";
        if (c.DurationTicks is < 1 or > 3_600_000)
            return "CustomRules.DurationTicks out of range";
        if (c.MoveSpeed is < 0 or > 4096)
            return "CustomRules.MoveSpeed out of range";
        return null;
    }

    private static string? NullTarget(IReadOnlyList<VisibleTargetDto> targets)
    {
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i] is null)
                return $"Targets[{i}]: null";
        }
        return null;
    }

    private static string? Count(string name, long value) => value < 0 ? $"{name} must be >= 0" : null;

    private static string? Span(string name, int value, int minInclusive, int maxExclusive) =>
        value < minInclusive || value >= maxExclusive ? $"{name} out of range" : null;

    private static string? Text(string name, string? value, int max) =>
        value is null ? $"{name} is null" : value.Length > max ? $"{name} too long" : null;

    private static string? OptionalText(string name, string? value, int max) =>
        value is not null && value.Length > max ? $"{name} too long" : null;

    private static bool IsPrintableAscii(string? value, int minLength, int maxLength)
    {
        if (value is null || value.Length < minLength || value.Length > maxLength)
            return false;
        foreach (var c in value)
        {
            if (c < ' ' || c > '~')
                return false;
        }
        return true;
    }
}
