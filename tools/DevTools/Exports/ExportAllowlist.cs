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

    public IReadOnlyList<string> FilesFor(string config) => config == ExportConfigs.Release ? Files.Release : Files.Debug;

    public IReadOnlyList<string> DeniedFor(string config) => config == ExportConfigs.Release ? DeniedFiles.All.Concat(DeniedFiles.Release).ToList() : DeniedFiles.All;

    /// <summary>A copy whose exact list for <paramref name="config"/> is <paramref name="paths"/>, sorted ordinally.</summary>
    public ExportAllowlist WithFiles(string config, IEnumerable<string> paths)
    {
        List<string> sorted = paths.OrderBy(p => p, StringComparer.Ordinal).ToList();
        return this with { Files = config == ExportConfigs.Release ? Files with { Release = sorted } : Files with { Debug = sorted } };
    }
}

public static class ExportConfigs
{
    public const string Debug = "debug";
    public const string Release = "release";

    public static bool IsValid(string? config) => config is Debug or Release;
}
