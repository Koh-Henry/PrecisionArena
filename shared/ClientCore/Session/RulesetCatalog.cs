using System.Diagnostics.CodeAnalysis;
using PrecisionArena.Protocol;
using PrecisionArena.Simulation;

namespace PrecisionArena.ClientCore;

public enum PracticeMode { Static = 0, Moving = 1, MovingAny = 2, Chaos = 3 }

/// <summary>Maps start requests to rules: the two presets, or custom practice that changes only radius and lifetime.</summary>
public static class RulesetCatalog
{
    public const string StaticClickV1Id = "static_click_v1";
    public const string MovingClickV1Id = "moving_click_v1";
    public const string MovingAnyClickV1Id = "moving_any_click_v1";
    public const string ChaosClickV1Id = "chaos_click_v1";
    public const string MouseInputCategory = "mouse";
    public const int MinCustomRadius = 16;
    public const int MaxCustomRadius = 64;
    public const int MinCustomLifetimeTicks = 60;
    public const int MaxCustomLifetimeTicks = 360;

    public static Ruleset PresetFor(PracticeMode mode) => mode switch
    {
        PracticeMode.Moving => Ruleset.MovingClickV1,
        PracticeMode.MovingAny => Ruleset.MovingAnyClickV1,
        PracticeMode.Chaos => Ruleset.ChaosClickV1,
        _ => Ruleset.StaticClickV1,
    };

    /// <summary>Custom practice keeps its preset's tick rate, so this is the rate for every configuration of the mode.</summary>
    public static int TickRateFor(PracticeMode mode) => PresetFor(mode).TickRate;

    public static string PresetIdFor(PracticeMode mode) => mode switch
    {
        PracticeMode.Moving => MovingClickV1Id,
        PracticeMode.MovingAny => MovingAnyClickV1Id,
        PracticeMode.Chaos => ChaosClickV1Id,
        _ => StaticClickV1Id,
    };

    public static bool TryResolve(
        SessionStartRequest request,
        [NotNullWhen(true)] out Ruleset? rules,
        [NotNullWhen(false)] out SessionError? error)
    {
        rules = null;
        string? invalid = PayloadLimits.Validate(request);
        if (invalid is not null)
        {
            error = Error(SessionErrorCodes.InvalidRequest, invalid);
            return false;
        }

        if (request.InputCategory != MouseInputCategory)
        {
            error = Error(SessionErrorCodes.InvalidRequest, "InputCategory must be mouse");
            return false;
        }

        switch (request.RulesetId)
        {
            case StaticClickV1Id:
                rules = Ruleset.StaticClickV1;
                error = null;
                return true;
            case MovingClickV1Id:
                rules = Ruleset.MovingClickV1;
                error = null;
                return true;
            case MovingAnyClickV1Id:
                rules = Ruleset.MovingAnyClickV1;
                error = null;
                return true;
            case ChaosClickV1Id:
                rules = Ruleset.ChaosClickV1;
                error = null;
                return true;
            default:
                return TryCustom(request.CustomRules!, out rules, out error);
        }
    }

    /// <summary>The public rules a valid request resolves to, or null. Views use this for timing and labels.</summary>
    public static PublicRulesetDto? Describe(SessionStartRequest request) =>
        TryResolve(request, out Ruleset? rules, out _) ? ToDto(rules) : null;

    public static PublicRulesetDto ToDto(Ruleset rules) => new()
    {
        RulesetVersion = rules.RulesetVersion,
        Mode = (int)rules.Mode,
        TickRate = rules.TickRate,
        DurationTicks = rules.DurationTicks,
        TargetRadius = rules.TargetRadius,
        LifetimeTicks = rules.LifetimeTicks,
        MoveSpeed = rules.MoveSpeed,
    };

    private static bool TryCustom(PublicRulesetDto dto, [NotNullWhen(true)] out Ruleset? rules, [NotNullWhen(false)] out SessionError? error)
    {
        rules = null;
        var mode = (PracticeMode)dto.Mode;
        Ruleset preset = PresetFor(mode);
        var candidate = new Ruleset(dto.RulesetVersion, (TargetMode)dto.Mode, dto.TickRate, dto.DurationTicks, dto.TargetRadius, dto.LifetimeTicks, dto.MoveSpeed);
        bool chaos = mode == PracticeMode.Chaos;
        if (chaos
            ? candidate with { TargetRadius = preset.TargetRadius } != preset
            : candidate with { TargetRadius = preset.TargetRadius, LifetimeTicks = preset.LifetimeTicks } != preset)
        {
            error = Error(
                SessionErrorCodes.InvalidRules,
                chaos ? "custom chaos practice may change only targetRadius" : "custom practice may change only targetRadius and lifetimeTicks");
            return false;
        }

        if (candidate.TargetRadius is < MinCustomRadius or > MaxCustomRadius)
        {
            error = Error(SessionErrorCodes.InvalidRules, "targetRadius must be 16-64");
            return false;
        }

        if (!chaos && candidate.LifetimeTicks is < MinCustomLifetimeTicks or > MaxCustomLifetimeTicks)
        {
            error = Error(SessionErrorCodes.InvalidRules, "lifetimeTicks must be 60-360");
            return false;
        }

        // A preset with radius in [16, 64] and lifetime in [60, 360] always passes RulesetValidator,
        // and RoundSimulation validates again on construction.
        rules = candidate;
        error = null;
        return true;
    }

    private static SessionError Error(string code, string message) => new() { Code = code, Message = message };
}

/// <summary>Builds start requests for the menu and settings: a preset when radius and lifetime are the defaults, otherwise custom practice.</summary>
public static class PracticeRequests
{
    public const int DefaultRadius = 32;
    public const int DefaultLifetimeTicks = 120;

    public static SessionStartRequest For(PracticeMode mode, int targetRadius = DefaultRadius, int lifetimeTicks = DefaultLifetimeTicks)
    {
        Ruleset basis = RulesetCatalog.PresetFor(mode);
        // Chaos lasts the whole round, so its lifetime is not a setting.
        bool chaos = mode == PracticeMode.Chaos;
        bool preset = targetRadius == DefaultRadius && (chaos || lifetimeTicks == DefaultLifetimeTicks);
        return new SessionStartRequest
        {
            SchemaVersion = ProtocolVersion.Current,
            RulesetId = preset ? RulesetCatalog.PresetIdFor(mode) : PayloadLimits.CustomPracticeRulesetId,
            InputCategory = RulesetCatalog.MouseInputCategory,
            CustomRules = preset ? null : RulesetCatalog.ToDto(chaos ? basis with { TargetRadius = targetRadius } : basis with { TargetRadius = targetRadius, LifetimeTicks = lifetimeTicks }),
        };
    }
}
