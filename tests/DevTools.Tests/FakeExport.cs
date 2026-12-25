using System;
using System.IO;
using System.Linq;

namespace PrecisionArena.DevTools.Tests;

/// <summary>Executable, PCK, fixture client, shared assemblies and the two managed dependencies.</summary>
internal static class FakeExport
{
    public const string Data = "data_PrecisionArena.Client_windows_x86_64";

    public static PckBuilder DefaultPck() => new PckBuilder()
        .Add("app/Main.cs", "\n")
        .Add("app/main.tscn.remap", "[remap]\n")
        .Add("project.binary", "binary");

    public static void Create(TempDir dir, PckBuilder? pck = null, bool withPdb = false)
    {
        dir.File("PrecisionArena.exe", "exe");
        dir.File("PrecisionArena.pck", bytes: (pck ?? DefaultPck()).Build());
        string[] names =
        [
            "PrecisionArena.Client", "PrecisionArena.ClientCore", "PrecisionArena.Simulation", "PrecisionArena.Protocol",
            "PrecisionArena.ClientCore.Channel", "PrecisionArena.ClientCore.Steam", "BouncyCastle.Cryptography", "Steamworks.NET",
        ];
        foreach (string name in names)
        {
            string target = System.IO.Path.Combine(dir.Path, Data, name + ".dll");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(System.IO.Path.Combine(AppContext.BaseDirectory, name + ".dll"), target, overwrite: true);
            if (withPdb && name.StartsWith("PrecisionArena.", StringComparison.Ordinal))
            {
                dir.File($"{Data}/{name}.pdb", "pdb");
            }
        }
    }

    public static ExportAllowlist Allowlist(TempDir dir, string config) =>
        DefaultAllowlist().WithFiles(config, ExportInventory.Build(dir.Path, config, "test").Files.Select(f => f.Path));

    public static ExportAllowlist DefaultAllowlist() => ExportAllowlist.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "export_allowlist.json"));
}
