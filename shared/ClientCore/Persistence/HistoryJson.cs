using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

public sealed record HistoryDocument(int SchemaVersion, IReadOnlyList<PracticeSummary> Summaries);

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(HistoryDocument))]
internal sealed partial class HistoryJsonContext : JsonSerializerContext;

public enum HistoryParseKind { Valid, NewerSchema, Invalid }

public sealed record HistoryParse(HistoryParseKind Kind, IReadOnlyList<PracticeSummary> Summaries, string? Error)
{
    public static HistoryParse Invalid(string error) => new(HistoryParseKind.Invalid, Array.Empty<PracticeSummary>(), error);
}

/// <summary>Strict history file format. The file is user-editable and untrusted: size-limited, strictly parsed and validated as a whole.</summary>
public static class HistoryJson
{
    public const int SchemaVersion = 2;
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxCount = 3_601_024;

    private static readonly HistoryJsonContext Json = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8,
        AllowDuplicateProperties = false,
    });

    private static readonly HashSet<string> AbortReasons = new(StringComparer.Ordinal)
    {
        "restart", "focusLoss", "menu", "timingDiscontinuity", "queueOverflow", "failure",
    };

    private static readonly HashSet<string> RulesetIds = new(StringComparer.Ordinal)
    {
        RulesetCatalog.StaticClickV1Id, RulesetCatalog.MovingClickV1Id, RulesetCatalog.MovingAnyClickV1Id, RulesetCatalog.ChaosClickV1Id, PayloadLimits.CustomPracticeRulesetId,
    };

    public static byte[] Serialize(IReadOnlyList<PracticeSummary> summaries) =>
        JsonSerializer.SerializeToUtf8Bytes(new HistoryDocument(SchemaVersion, summaries), Json.HistoryDocument);

    public static HistoryParse Parse(byte[] utf8)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        if (utf8.Length > MaxBytes)
        {
            return HistoryParse.Invalid("the file is larger than 2 MiB");
        }

        HistoryDocument? document;
        try
        {
            if (HasNewerSchema(utf8))
            {
                return new HistoryParse(HistoryParseKind.NewerSchema, Array.Empty<PracticeSummary>(), null);
            }

            document = JsonSerializer.Deserialize(utf8, Json.HistoryDocument);
        }
        catch (JsonException ex)
        {
            return HistoryParse.Invalid(ex.Message);
        }

        if (document is null)
        {
            return HistoryParse.Invalid("the document is null");
        }

        if (document.SchemaVersion is < 1 or > SchemaVersion)
        {
            return HistoryParse.Invalid($"schemaVersion {document.SchemaVersion} is not supported");
        }

        string? problem = Validate(document.Summaries, document.SchemaVersion);
        return problem is null ? new HistoryParse(HistoryParseKind.Valid, document.Summaries, null) : HistoryParse.Invalid(problem);
    }

    /// <summary>First violation, or null. Any violation invalidates the whole file.</summary>
    public static string? Validate(IReadOnlyList<PracticeSummary> summaries, int schemaVersion = SchemaVersion)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        if (summaries.Count > PracticeHistory.MaxEntries)
        {
            return $"summaries: {summaries.Count} entries, the limit is {PracticeHistory.MaxEntries}";
        }

        var ids = new HashSet<long>();
        for (int i = 0; i < summaries.Count; i++)
        {
            PracticeSummary? s = summaries[i];
            string? problem = s is null ? "null entry" : Check(s, ids, schemaVersion);
            if (problem is not null)
            {
                return $"summaries[{i}]: {problem}";
            }
        }

        return null;
    }

    private static string? Check(PracticeSummary s, HashSet<long> ids, int schemaVersion)
    {
        foreach (string? text in new[] { s.RecordedAtUtc, s.Origin, s.Terminal, s.AbortReason, s.AbortDetail, s.RulesetId, s.Mode, s.RulesHash, s.InputCategory })
        {
            if (text is { Length: > PayloadLimits.MaxStringLength })
            {
                return "a string is longer than 64 characters";
            }
        }

        bool completed = s.Terminal == PracticeSummary.Completed;
        return s.RoundId < 0 ? "roundId must be >= 0"
            : !ids.Add(s.RoundId) ? "duplicate roundId"
            : !DateTimeOffset.TryParse(s.RecordedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _) ? "recordedAtUtc is not a timestamp"
            : s.Origin != PayloadLimits.LocalPracticeOrigin ? "origin must be LocalPractice"
            : s.Terminal is not (PracticeSummary.Completed or PracticeSummary.Aborted) ? "terminal must be completed or aborted"
            : completed != (s.AbortReason is null) ? "abortReason must be null exactly when completed"
            : s.AbortReason is not null && !AbortReasons.Contains(s.AbortReason) ? "abortReason is unknown"
            : !RulesetIds.Contains(s.RulesetId) ? "rulesetId is unknown"
            : !PracticeModes.TryParseHistoryName(s.Mode, out PracticeMode mode) ? "mode must be static, moving, moving_any or chaos"
            : schemaVersion < 2 && mode is PracticeMode.MovingAny or PracticeMode.Chaos ? "mode must be static or moving in a schema 1 file"
            : !IsLowerHex64(s.RulesHash) ? "rulesHash must be 64 lowercase hex characters"
            : s.RulesetVersion != 1 ? "rulesetVersion must be 1"
            : s.SimulationVersion < 1 ? "simulationVersion must be >= 1"
            : s.InputCategory.Length is < 1 or > PayloadLimits.MaxInputCategoryLength ? "inputCategory must be 1-32 characters"
            : s.TargetRadius is < RulesetCatalog.MinCustomRadius or > RulesetCatalog.MaxCustomRadius ? "targetRadius must be 16-64"
            : LifetimeProblem(mode, s.LifetimeTicks) is { } lifetime ? lifetime
            : !InCount(s.Hits) || !InCount(s.Misses) || !InCount(s.Expired) || !InCount(s.Rejected) ? "counts must be 0-3601024"
            : s.Score != 100L * s.Hits ? "score must be 100 x hits"
            : s.AccuracyBasisPoints is < 0 or > 10_000 ? "accuracyBasisPoints must be 0-10000"
            : (s.Hits == 0) != (s.MedianAcquisitionTicks is null) || (s.Hits == 0) != (s.MeanAcquisitionTicksX1000 is null) ? "acquisition values must be null exactly when hits is 0"
            : s.MedianAcquisitionTicks < 0 || s.MeanAcquisitionTicksX1000 < 0 ? "acquisition values must be >= 0"
            : null;
    }

    private static string? LifetimeProblem(PracticeMode mode, int lifetimeTicks) => mode == PracticeMode.Chaos
        ? lifetimeTicks != 7200 ? "lifetimeTicks must be 7200 for chaos" : null
        : lifetimeTicks is < RulesetCatalog.MinCustomLifetimeTicks or > RulesetCatalog.MaxCustomLifetimeTicks ? "lifetimeTicks must be 60-360" : null;

    private static bool InCount(int value) => value is >= 0 and <= MaxCount;

    private static bool IsLowerHex64(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasNewerSchema(ReadOnlySpan<byte> utf8)
    {
        // A future version may follow deeply nested data. Scan only for a root version, bounded by the
        // already checked byte count. Deserialization below still enforces depth 8 for supported files.
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = utf8.Length });
        while (reader.Read())
        {
            if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName
                && reader.ValueTextEquals("schemaVersion"u8) && reader.Read()
                && reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out long version)
                && version > SchemaVersion)
            {
                return true;
            }
        }

        return false;
    }
}
