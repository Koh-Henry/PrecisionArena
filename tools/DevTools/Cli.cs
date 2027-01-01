using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PrecisionArena.ClientCore;

namespace PrecisionArena.DevTools;

/// <summary>Command-line entry. Exit codes: 0 = pass, 1 = a check failed, 2 = usage or I/O error.</summary>
public static class Cli
{
    public const int Pass = 0;
    public const int CheckFailed = 1;
    public const int UsageOrIo = 2;

    public const string Usage = """
        usage:
          devtools inventory <dir> --config debug|release|nativeaot --out <file> [--build-id <id>]
          devtools check-export <dir> --config debug|release|nativeaot --allowlist <file> --out <file> [--inventory-out <file>] [--build-id <id>] [--native-inputs <dir>]
          devtools package-manifest <dir> --build-id <id> --kind offline|loopback|hosted --public-key <spki>
          devtools check-ranked-package <archive> --baseline <zip> --build-id <id> [--host <host> --port <port> --pin <pin>] [--kind offline|loopback|hosted --public-key <spki> --policy-sha256 <digest>]
          devtools allowlist-update <dir> --config debug|release --allowlist <file>
          devtools inspect <assembly.dll>
          devtools bench [--rounds <n>] [--warmup <n>] [--out <file>] [--build-id <id>]
          devtools baseline-report <dir> --out <file.md>
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            if (args.Length == 0)
            {
                throw new UsageException("no command");
            }

            var parsed = CliArgs.Parse(args.Skip(1));
            return args[0] switch
            {
                "inventory" => Inventory(parsed, output),
                "check-export" => CheckExport(parsed, output),
                "check-ranked-package" => CheckRankedPackage(parsed, output),
                "package-manifest" => CreateManifest(parsed, output),
                "allowlist-update" => AllowlistUpdate(parsed, output),
                "inspect" => Inspect(parsed, output),
                "bench" => Bench(parsed, output),
                "baseline-report" => Baseline(parsed, output),
                _ => throw new UsageException($"unknown command '{args[0]}'"),
            };
        }
        catch (UsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            error.WriteLine(Usage);
            return UsageOrIo;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or BadImageFormatException or InvalidOperationException)
        {
            error.WriteLine($"error: {ex.Message}");
            return UsageOrIo;
        }
    }

    private static int Inventory(CliArgs args, TextWriter output)
    {
        args.Allow("config", "out", "build-id");
        string dir = args.Single("<dir>");
        string config = args.Config();
        string outPath = args.Required("out");
        ExportInventory inventory = ExportInventory.Build(dir, config, args.Optional("build-id") ?? "unknown");
        WriteInventory(outPath, inventory, output);
        return Pass;
    }

    private static void WriteInventory(string outPath, ExportInventory inventory, TextWriter output)
    {
        DevJson.Write(outPath, inventory);
        output.WriteLine($"{inventory.FileCount} files, {inventory.TotalBytes} bytes, PCK {(inventory.Pck is { } p ? $"{p.EntryCount} entries" : inventory.PckError)}");
    }

    private static int CheckExport(CliArgs args, TextWriter output)
    {
        args.Allow("config", "allowlist", "out", "inventory-out", "build-id", "native-inputs");
        string dir = args.Single("<dir>");
        string config = args.Config();
        string outPath = args.Required("out");
        string? inventoryPath = args.Optional("inventory-out");
        if (inventoryPath is not null && string.Equals(Path.GetFullPath(outPath), Path.GetFullPath(inventoryPath),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new UsageException("--out and --inventory-out must be different files");
        }

        ExportAllowlist allowlist = ExportAllowlist.Load(args.Required("allowlist"));
        ExportInventory inventory = ExportInventory.Build(dir, config, args.Optional("build-id") ?? "unknown");
        ExportCheckReport report = ExportChecker.Check(dir, inventory, allowlist, args.Optional("native-inputs"));
        if (inventoryPath is not null)
        {
            WriteInventory(inventoryPath, inventory, output);
        }

        DevJson.Write(outPath, report);
        foreach (Violation v in report.Violations)
        {
            output.WriteLine($"VIOLATION {v.Rule} {v.Path}: {v.Detail}");
        }

        output.WriteLine(report.Passed ? $"CHECK PASS {report.Config}" : $"CHECK FAIL {report.Config}: {report.Violations.Count} violation(s)");
        return report.Passed ? Pass : CheckFailed;
    }

    private static PackageTrust Trust(CliArgs args) =>
        new(args.Required("build-id"), args.Required("kind"), args.Required("public-key"), "");

    private static int CreateManifest(CliArgs args, TextWriter output)
    {
        args.Allow("build-id", "kind", "public-key");
        string dir = args.Single("<dir>");
        byte[] bytes;
        try { bytes = PackageManifest.Create(Trust(args), dir); }
        catch (FormatException) { throw new UsageException("invalid --public-key"); }
        using var manifest = File.Open(Path.Combine(dir, PackageManifest.Name), FileMode.CreateNew);
        manifest.Write(bytes);
        output.WriteLine($"Created {PackageManifest.Name}");
        return Pass;
    }

    private static int CheckRankedPackage(CliArgs args, TextWriter output)
    {
        args.Allow("baseline", "build-id", "host", "port", "pin", "kind", "public-key", "policy-sha256");
        RankedServerEndpoint? endpoint = null;
        if (args.Optional("host") is not null || args.Optional("port") is not null || args.Optional("pin") is not null)
        {
            if (!int.TryParse(args.Required("port"), out int port) || port is < 1 or > 65535)
                throw new UsageException("invalid --port");
            endpoint = new RankedServerEndpoint(args.Required("host"), port, args.Required("pin"));
        }

        bool signed = args.Optional("kind") is not null || args.Optional("public-key") is not null || args.Optional("policy-sha256") is not null;
        string archive = args.Single("<archive>");
        string baseline = args.Required("baseline");
        var violations = signed
            ? RankedPackage.CheckSigned(archive, baseline, Trust(args), args.Required("policy-sha256"), endpoint)
            : RankedPackage.Check(archive, baseline, args.Required("build-id"), endpoint);
        foreach (Violation v in violations)
        {
            output.WriteLine($"VIOLATION {v.Rule} {v.Path}: {v.Detail}");
        }

        string profile = signed ? $"signed {args.Required("kind")}" : "ranked";
        output.WriteLine(violations.Count == 0 ? $"CHECK PASS {profile} package" : $"CHECK FAIL {profile} package: {violations.Count} violation(s)");
        return violations.Count == 0 ? Pass : CheckFailed;
    }

    private static int AllowlistUpdate(CliArgs args, TextWriter output)
    {
        args.Allow("config", "allowlist");
        string dir = args.Single("<dir>");
        string config = args.Config();
        string path = args.Required("allowlist");
        ExportAllowlist allowlist = ExportAllowlist.Load(path);
        ExportInventory inventory = ExportInventory.Build(dir, config, "unknown");
        var before = new HashSet<string>(allowlist.FilesFor(config), StringComparer.Ordinal);
        var after = inventory.Files.Select(f => f.Path).ToList();
        DevJson.Write(path, allowlist.WithFiles(config, after));
        output.WriteLine($"{config}: {after.Count} files ({after.Count(p => !before.Contains(p))} added, {before.Count(p => !after.Contains(p, StringComparer.Ordinal))} removed)");
        return Pass;
    }

    /// <summary>R0 evidence: what one shipped assembly exposes, read as metadata without loading it.</summary>
    private static int Inspect(CliArgs args, TextWriter output)
    {
        args.Allow();
        string path = args.Single("<assembly.dll>");
        AssemblyFacts facts;
        try
        {
            facts = AssemblyInspector.Inspect(path);
        }
        catch (BadImageFormatException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}", ex);
        }

        output.WriteLine($"assembly {facts.Name}, optimizations {(facts.OptimizationsDisabled ? "disabled" : "enabled")}");
        output.WriteLine($"references ({facts.References.Count}): {string.Join(", ", facts.References)}");
        output.WriteLine($"types ({facts.TypeNames.Count}):");
        foreach (string type in facts.TypeNames)
        {
            output.WriteLine($"  {type}");
        }

        output.WriteLine($"resource paths ({facts.ResourcePaths.Count}):");
        foreach (string resource in facts.ResourcePaths)
        {
            output.WriteLine($"  {resource}");
        }

        return Pass;
    }

    private static int Bench(CliArgs args, TextWriter output)
    {
        args.Allow("rounds", "warmup", "out", "build-id");
        args.None();
        BenchReport report = SimulationBench.Run(args.OptionalInt("rounds", 20, 1, 1_000), args.OptionalInt("warmup", 3, 0, 100), args.Optional("build-id") ?? "unknown");
        if (args.Optional("out") is { } outPath)
        {
            DevJson.Write(outPath, report);
        }

        output.Write(SimulationBench.ToMarkdown(report));
        return Pass;
    }

    private static int Baseline(CliArgs args, TextWriter output)
    {
        args.Allow("out");
        string dir = args.Single("<dir>");
        string outPath = args.Required("out");
        string markdown = BaselineReport.Build(dir);
        string? folder = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        File.WriteAllText(outPath, markdown);
        output.WriteLine($"wrote {outPath}");
        return Pass;
    }
}

public sealed class UsageException(string message) : Exception(message);

/// <summary>Positional arguments plus <c>--name value</c> options. Each option may appear once.</summary>
public sealed class CliArgs
{
    private readonly Dictionary<string, string> _options = new(StringComparer.Ordinal);
    private readonly List<string> _positional = new();

    public static CliArgs Parse(IEnumerable<string> args)
    {
        var parsed = new CliArgs();
        using IEnumerator<string> e = args.GetEnumerator();
        while (e.MoveNext())
        {
            string arg = e.Current;
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                parsed._positional.Add(arg);
                continue;
            }

            string name = arg[2..];
            if (name.Length == 0 || !e.MoveNext())
            {
                throw new UsageException($"option '{arg}' needs a value");
            }

            if (!parsed._options.TryAdd(name, e.Current))
            {
                throw new UsageException($"option '--{name}' is given twice");
            }
        }

        return parsed;
    }

    public void Allow(params string[] names)
    {
        if (_options.Keys.FirstOrDefault(k => !names.Contains(k, StringComparer.Ordinal)) is { } unknown)
        {
            throw new UsageException($"unknown option '--{unknown}'");
        }
    }

    public string Single(string what) =>
        _positional.Count == 1 ? _positional[0] : throw new UsageException($"expected exactly one {what}, got {_positional.Count}");

    public string Required(string name) =>
        _options.TryGetValue(name, out string? value) ? value : throw new UsageException($"missing --{name}");

    public string? Optional(string name) => _options.GetValueOrDefault(name);

    public void None()
    {
        if (_positional.Count > 0)
        {
            throw new UsageException($"unexpected argument '{_positional[0]}'");
        }
    }

    public int OptionalInt(string name, int fallback, int min, int max)
    {
        if (Optional(name) is not { } text)
        {
            return fallback;
        }

        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int value) && value >= min && value <= max
            ? value
            : throw new UsageException($"--{name} must be an integer in {min}..{max}");
    }

    public string Config()
    {
        string config = Required("config");
        return ExportConfigs.IsValid(config) ? config : throw new UsageException($"--config must be debug, release or nativeaot, got '{config}'");
    }
}
