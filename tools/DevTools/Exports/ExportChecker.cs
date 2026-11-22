using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PrecisionArena.DevTools;

public sealed record Violation(string Rule, string Path, string Detail);

public sealed record ExportCheckReport(int SchemaVersion, string BuildId, string Config, bool Passed, IReadOnlyList<Violation> Violations)
{
    public const int CurrentSchema = 1;
}

/// <summary>Applies the file, assembly and PCK rules to one export. Collects every violation instead of stopping at the first.</summary>
public static class ExportChecker
{
    /// <summary><c>dotnet/include_scripts_content=false</c> exports each script as a single newline (observed on 4.7.2).</summary>
    public const long MaxScriptPlaceholderBytes = 1;

    private static readonly Glob ProjectAssembly = new("data_*/PrecisionArena.*.dll");

    public static ExportCheckReport Check(string directory, ExportInventory inventory, ExportAllowlist allowlist)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(allowlist);
        string root = Path.GetFullPath(directory);
        string config = inventory.Config;
        bool release = config == ExportConfigs.Release;
        var violations = new List<Violation>();
        CheckFiles(inventory, allowlist, config, violations);
        HashSet<string>? pckPaths = CheckPck(inventory, allowlist, violations);
        CheckAssemblies(root, inventory, allowlist, release, pckPaths, violations);
        return new ExportCheckReport(ExportCheckReport.CurrentSchema, inventory.BuildId, config, violations.Count == 0, violations);
    }

    private static void CheckFiles(ExportInventory inventory, ExportAllowlist allowlist, string config, List<Violation> violations)
    {
        var actual = new HashSet<string>(inventory.Files.Select(f => f.Path), StringComparer.Ordinal);
        var expected = new HashSet<string>(allowlist.FilesFor(config), StringComparer.Ordinal);
        foreach (string path in expected.Where(p => !actual.Contains(p)).OrderBy(p => p, StringComparer.Ordinal))
        {
            violations.Add(new Violation("files.missing", path, "listed in the allowlist but not in the export"));
        }

        foreach (string path in actual.Where(p => !expected.Contains(p)).OrderBy(p => p, StringComparer.Ordinal))
        {
            violations.Add(new Violation("files.unexpected", path, "in the export but not in the allowlist"));
        }

        IReadOnlyList<Glob> denied = Glob.All(allowlist.DeniedFor(config));
        foreach (InventoryFile file in inventory.Files)
        {
            if (denied.FirstOrDefault(g => g.IsMatch(file.Path)) is { } glob)
            {
                violations.Add(new Violation("files.denied", file.Path, $"matches denied pattern {glob.Pattern}"));
            }
        }
    }

    private static HashSet<string>? CheckPck(ExportInventory inventory, ExportAllowlist allowlist, List<Violation> violations)
    {
        if (inventory.Pck is not { } pck)
        {
            violations.Add(new Violation("pck.unreadable", ExportInventory.PckFileName, inventory.PckError ?? "not read"));
            return null;
        }

        IReadOnlyList<Glob> denied = Glob.All(allowlist.Pck.Denied);
        foreach (InventoryPckEntry entry in pck.Entries)
        {
            if (denied.FirstOrDefault(g => g.IsMatch(entry.Path)) is { } glob)
            {
                violations.Add(new Violation("pck.denied", entry.Path, $"matches denied pattern {glob.Pattern}"));
            }

            if (entry.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && entry.Bytes > MaxScriptPlaceholderBytes)
            {
                violations.Add(new Violation("pck.scriptContent", entry.Path, $"{entry.Bytes} bytes; script placeholders are {MaxScriptPlaceholderBytes} byte"));
            }
        }

        return new HashSet<string>(pck.Entries.Select(e => e.Path), StringComparer.Ordinal);
    }

    private static void CheckAssemblies(string root, ExportInventory inventory, ExportAllowlist allowlist, bool release, HashSet<string>? pckPaths, List<Violation> violations)
    {
        AllowlistAssemblies rules = allowlist.Assemblies;
        IReadOnlyList<Glob> deniedReferences = Glob.All(rules.DeniedReferences);
        var deniedTypes = new HashSet<string>(rules.ReleaseDeniedTypes, StringComparer.Ordinal);
        var engineFree = new HashSet<string>(rules.EngineFree, StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (InventoryFile file in inventory.Files.Where(f => ProjectAssembly.IsMatch(f.Path)))
        {
            AssemblyFacts facts;
            try
            {
                facts = AssemblyInspector.Inspect(Path.Combine(root, file.Path));
            }
            catch (Exception ex) when (ex is InvalidDataException or BadImageFormatException)
            {
                violations.Add(new Violation("assemblies.unreadable", file.Path, ex.Message));
                continue;
            }

            found.Add(facts.Name);
            foreach (string reference in facts.References)
            {
                if (engineFree.Contains(facts.Name) && reference.StartsWith("GodotSharp", StringComparison.Ordinal))
                {
                    violations.Add(new Violation("assemblies.engineFree", file.Path, $"{facts.Name} references {reference}"));
                }

                if (deniedReferences.FirstOrDefault(g => g.IsMatch(reference)) is { } glob)
                {
                    violations.Add(new Violation("assemblies.deniedReference", file.Path, $"{facts.Name} references {reference} ({glob.Pattern})"));
                }
            }

            if (!release)
            {
                continue;
            }

            if (facts.OptimizationsDisabled)
            {
                violations.Add(new Violation("assemblies.unoptimized", file.Path, $"{facts.Name} was built with optimizations disabled"));
            }

            if (facts.Name != "PrecisionArena.Client")
            {
                continue;
            }

            foreach (string type in facts.TypeNames.Where(t => deniedTypes.Contains(t[(t.LastIndexOf('.') + 1)..])))
            {
                violations.Add(new Violation("assemblies.deniedType", file.Path, $"defines {type}"));
            }

            foreach (string resource in facts.ResourcePaths)
            {
                if (pckPaths is not null && !pckPaths.Contains(resource) && !pckPaths.Contains(resource + ".remap") && !pckPaths.Contains(resource + ".import"))
                {
                    violations.Add(new Violation("assemblies.resourcePath", file.Path, $"{resource} is not in the PCK with that exact case"));
                }
            }
        }

        foreach (string name in rules.Expected.Where(n => !found.Contains(n)))
        {
            violations.Add(new Violation("assemblies.set", name, "expected assembly is missing"));
        }

        foreach (string name in found.Where(n => !rules.Expected.Contains(n, StringComparer.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
        {
            violations.Add(new Violation("assemblies.set", name, "unexpected PrecisionArena assembly"));
        }
    }
}
