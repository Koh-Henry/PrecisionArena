using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace PrecisionArena.DevTools;

public sealed record InventoryFile(string Path, long Bytes, string Sha256);

public sealed record InventoryPckEntry(string Path, long Bytes, bool Encrypted);

public sealed record InventoryPck(uint FormatVersion, string EngineVersion, uint Flags, int EntryCount, IReadOnlyList<InventoryPckEntry> Entries);

/// <summary>Every file of an export folder, plus its PCK directory. <see cref="PckError"/> says why <see cref="Pck"/> is null.</summary>
public sealed record ExportInventory(
    int SchemaVersion,
    string BuildId,
    string Config,
    int FileCount,
    long TotalBytes,
    IReadOnlyList<InventoryFile> Files,
    InventoryPck? Pck,
    string? PckError)
{
    public const int CurrentSchema = 1;
    public const string PckFileName = "PrecisionArena.pck";

    public static ExportInventory Build(string directory, string config, string buildId)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        string root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"export folder not found: {directory}");
        }

        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => new InventoryFile(Path.GetRelativePath(root, f).Replace('\\', '/'), new FileInfo(f).Length, Sha256Of(f)))
            .OrderBy(f => f.Path, StringComparer.Ordinal)
            .ToList();

        InventoryPck? pck = null;
        string? pckError = null;
        string pckPath = Path.Combine(root, PckFileName);
        if (!File.Exists(pckPath))
        {
            pckError = $"{PckFileName} is missing";
        }
        else
        {
            try
            {
                PckDirectory read = PckReader.Read(pckPath);
                pck = new InventoryPck(read.FormatVersion, read.EngineVersion, read.Flags, read.EntryCount, read.Entries.Select(e => new InventoryPckEntry(e.Path, e.Size, e.Encrypted)).ToList());
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                pckError = ex.Message;
            }
        }

        return new ExportInventory(CurrentSchema, buildId, config, files.Count, files.Sum(f => f.Bytes), files, pck, pckError);
    }

    public static string Sha256Of(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
