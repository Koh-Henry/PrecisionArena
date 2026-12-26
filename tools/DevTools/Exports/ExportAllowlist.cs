using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PrecisionArena.DevTools;

public sealed record AllowlistFiles(IReadOnlyList<string> Debug, IReadOnlyList<string> Release);

public sealed record AllowlistDenied(IReadOnlyList<string> All, IReadOnlyList<string> Release);

public sealed record AllowlistAssemblies(
    IReadOnlyList<string> Expected,
    IReadOnlyList<string> EngineFree,
    IReadOnlyList<string> DeniedReferences,
    IReadOnlyList<string> ReleaseDeniedTypes);

public sealed record AllowlistPck(IReadOnlyList<string> Denied);

/// <summary><c>tools/export_allowlist.json</c>: the exact reviewed file list per configuration, plus denied patterns and assembly rules.</summary>
public sealed record ExportAllowlist(int SchemaVersion, AllowlistFiles Files, AllowlistDenied DeniedFiles, AllowlistAssemblies Assemblies, AllowlistPck Pck)
{
    public const int CurrentSchema = 1;
    public const long MaxBytes = 1024 * 1024;

    public static ExportAllowlist Load(string path)
    {
        ExportAllowlist allowlist = DevJson.Read<ExportAllowlist>(path, MaxBytes);
        return allowlist.SchemaVersion == CurrentSchema ? allowlist : throw new InvalidDataException($"{path}: schemaVersion {allowlist.SchemaVersion} is not supported");
    }

    public IReadOnlyList<string> FilesFor(string config) => config switch
    {
        ExportConfigs.Debug => Files.Debug,
        ExportConfigs.Release => Files.Release,
        ExportConfigs.NativeAot => ["PrecisionArena.exe", ExportInventory.PckFileName, ExportConfigs.NativeLibrary],
        _ => throw new ArgumentException("Unknown export configuration.", nameof(config)),
    };

    public IReadOnlyList<string> DeniedFor(string config) => config == ExportConfigs.Debug ? DeniedFiles.All : DeniedFiles.All.Concat(DeniedFiles.Release).ToList();

    /// <summary>A copy whose exact list for <paramref name="config"/> is <paramref name="paths"/>, sorted ordinally.</summary>
    public ExportAllowlist WithFiles(string config, IEnumerable<string> paths)
    {
        if (config == ExportConfigs.NativeAot)
            throw new ArgumentException("The NativeAOT file set is fixed.", nameof(config));

        List<string> sorted = paths.OrderBy(p => p, StringComparer.Ordinal).ToList();
        return this with { Files = config == ExportConfigs.Release ? Files with { Release = sorted } : Files with { Debug = sorted } };
    }
}

public static class ExportConfigs
{
    public const string Debug = "debug";
    public const string Release = "release";
    public const string NativeAot = "nativeaot";
    public const string NativeLibrary = "data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Client.dll";

    public static bool IsValid(string? config) => config is Debug or Release or NativeAot;
}
