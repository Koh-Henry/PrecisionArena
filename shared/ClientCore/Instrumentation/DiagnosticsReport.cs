using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrecisionArena.ClientCore;

/// <summary>Where and how the round ran. Gathered by the Godot side at round start; <c>StartupMs</c> is per launch.</summary>
public sealed record DiagnosticsEnvironment(
    string BuildKind,
    string GodotVersion,
    string Runtime,
    string Os,
    string Cpu,
    string Adapter,
    string AdapterVendor,
    string RenderingDriver,
    string Vsync,
    int MaxFps,
    double RefreshHz,
    string WindowMode,
    string WindowSize,
    double ScreenScale,
    string Diagnostics,
    string InputAccumulation,
    int SensitivityHundredths,
    string CursorLook,
    bool CursorTrail,
    long? StartupMs);

public sealed record MemorySnapshot(int Gen0Collections, int Gen1Collections, int Gen2Collections, long AllocatedBytesThisThread, long ManagedHeapBytes, long WorkingSetBytes, long EngineStaticBytes)
{
    /// <summary>The managed values; the engine value comes from the caller (Godot's <c>OS.GetStaticMemoryUsage()</c>).</summary>
    public static MemorySnapshot Capture(long engineStaticBytes) => new(
        GC.CollectionCount(0),
        GC.CollectionCount(1),
        GC.CollectionCount(2),
        GC.GetAllocatedBytesForCurrentThread(),
        GC.GetTotalMemory(false),
        Environment.WorkingSet,
        engineStaticBytes);
}

public sealed record FrameSection(HistogramSummary IntervalUs, HistogramSummary ProcessUs, long StallsOver50Ms, long StallsOver250Ms);

public sealed record PumpSection(HistogramSummary DurationUs, IReadOnlyList<long> TicksPerPump, int MaxTicks);

public sealed record ShotSection(
    int Submitted,
    int Resolved,
    int Unresolved,
    int AwaitingPostDraw,
    int PendingOverflow,
    int Rejected,
    HistogramSummary CallbackToDecisionUs,
    HistogramSummary DecisionToPostDrawUs,
    HistogramSummary CallbackToPostDrawUs,
    HistogramSummary PresentedLagTicks);

public sealed record InputKindSection(long Total, long Dropped, HistogramSummary IntervalUs);

/// <summary>Tap counts and per-kind sections are null below the samples level.</summary>
public sealed record InputSection(
    long? TapPresses,
    long RouterSubmitted,
    long RouterIgnoredOutsideArena,
    bool? Consistent,
    int Stored,
    InputKindSection? Motion,
    InputKindSection? Press,
    InputKindSection? Release);

public sealed record MemorySection(MemorySnapshot Start, MemorySnapshot End);

public sealed record RenderSection(HistogramSummary CpuUs, HistogramSummary GpuUs);

/// <summary>Schema v2 local report with optional input samples.</summary>
public sealed record DiagnosticsReport(
    int SchemaVersion,
    long RoundId,
    string RulesetId,
    string RulesHash,
    string Terminal,
    string? AbortReason,
    string RecordedAtUtc,
    DiagnosticsEnvironment Environment,
    FrameSection Frames,
    PumpSection Pumps,
    ShotSection Shots,
    InputSection Input,
    MemorySection Memory,
    RenderSection? Render,
    IReadOnlyList<double[]>? Samples);

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(DiagnosticsReport))]
internal sealed partial class DiagnosticsJsonContext : JsonSerializerContext;

/// <summary>Strict JSON for diagnostics reports, read back as untrusted input (size limit first).</summary>
public static class DiagnosticsSerializer
{
    public const int SchemaVersion = 2;
    public const int MaxBytes = 8 * 1024 * 1024;

    private static readonly DiagnosticsJsonContext Json = new(new JsonSerializerOptions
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

    public static byte[] Serialize(DiagnosticsReport report) => JsonSerializer.SerializeToUtf8Bytes(report, Json.DiagnosticsReport);

    /// <summary>Throws <see cref="InvalidDataException"/> for anything that is not a current-schema report within the size limit.</summary>
    public static DiagnosticsReport Parse(byte[] utf8)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        if (utf8.Length > MaxBytes)
        {
            throw new InvalidDataException("the report is larger than 8 MiB");
        }

        DiagnosticsReport? report;
        try
        {
            report = JsonSerializer.Deserialize(utf8, Json.DiagnosticsReport);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }

        return report is null ? throw new InvalidDataException("the report is null")
            : report.SchemaVersion != SchemaVersion ? throw new InvalidDataException($"schemaVersion {report.SchemaVersion} is not supported")
            : report;
    }
}

/// <summary>diagnostics/&lt;utc&gt;-&lt;roundId&gt;.json, newest 20 kept. Failures are reported, never fatal.</summary>
public sealed class DiagnosticsArchive
{
    public const string DirectoryName = "diagnostics";
    public const int MaxFiles = 20;

    private readonly IFileStore _files;
    private readonly string _directory;

    public DiagnosticsArchive(IFileStore files, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        _files = files;
        _directory = Path.Combine(dataDirectory, DirectoryName);
    }

    public string Directory => _directory;

    public SaveResult Save(DiagnosticsReport report, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(report);
        string path = Path.Combine(_directory, string.Create(CultureInfo.InvariantCulture, $"{at.UtcDateTime:yyyyMMddTHHmmssfffZ}-{report.RoundId}.json"));
        string temp = path + ".tmp";
        try
        {
            byte[] bytes = DiagnosticsSerializer.Serialize(report);
            if (bytes.Length > DiagnosticsSerializer.MaxBytes)
            {
                return SaveResult.Failed("the diagnostics report is larger than 8 MiB");
            }

            _files.CreateDirectory(_directory);
            _files.WriteFlushed(temp, bytes);
            _files.Move(temp, path, overwrite: true);
            IReadOnlyList<string> saved = _files.List(_directory, "*.json");
            for (int i = 0; i < saved.Count - MaxFiles; i++)
            {
                _files.Delete(saved[i]);
            }

            return SaveResult.Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (_files.Exists(temp))
                {
                    _files.Delete(temp);
                }
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // The temp name is unique per round, so a leftover never blocks a later save.
            }

            return SaveResult.Failed(ex.Message);
        }
    }
}
