using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PrecisionArena.DevTools;

public sealed record PckEntry(string Path, long Offset, long Size, uint Flags)
{
    public bool Encrypted => (Flags & PckReader.FileEncrypted) != 0;
}

public sealed record PckDirectory(uint FormatVersion, string EngineVersion, uint Flags, long FileBase, int EntryCount, IReadOnlyList<PckEntry> Entries);

/// <summary>
/// Reads the header and directory of a standalone PCK in the format Godot 4.7.2 writes (format version 4,
/// pinned from core/io/file_access_pack.cpp at tag 4.7.2-stable and checked on a real export). Every read is
/// bounded and offset-checked; anything it cannot read fully throws <see cref="InvalidDataException"/> with the value.
/// </summary>
/// <remarks>
/// Layout, little-endian: magic "GDPC"; u32 format version; u32 major, minor, patch; u32 pack flags; u64 file base;
/// u64 directory offset (both relative to the pack start); then at the directory offset u32 entry count and per entry
/// u32 path length, the path (UTF-8, zero-padded to that length, stored without <c>res://</c>), u64 offset (relative
/// to the file base), u64 size, 16-byte MD5, u32 file flags.
/// </remarks>
public static class PckReader
{
    public const uint Magic = 0x43504447;
    public const uint SupportedFormatVersion = 4;
    public const uint DirectoryEncrypted = 1;
    public const uint RelativeFileBase = 2;
    public const uint SparseBundle = 4;
    public const uint FileEncrypted = 1;
    public const uint FileRemoval = 2;
    public const uint FileDelta = 4;
    public const int MaxEntries = 100_000;
    public const int MaxPathBytes = 4_096;
    public const int HeaderBytes = 40;

    public static PckDirectory Read(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Read(stream);
    }

    public static PckDirectory Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        long length = stream.Length;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        Require(length >= HeaderBytes, $"file is {length} bytes, shorter than the {HeaderBytes}-byte header");
        stream.Position = 0;
        uint magic = reader.ReadUInt32();
        Require(magic == Magic, $"bad magic 0x{magic:x8}");
        uint version = reader.ReadUInt32();
        Require(version == SupportedFormatVersion, $"unsupported format version {version}");
        string engine = $"{reader.ReadUInt32()}.{reader.ReadUInt32()}.{reader.ReadUInt32()}";
        uint flags = reader.ReadUInt32();
        Require((flags & SparseBundle) == 0, "sparse bundles are not supported");
        ulong fileBase = reader.ReadUInt64();
        ulong directory = reader.ReadUInt64();
        Require(fileBase <= (ulong)length, $"file base {fileBase} is past the end ({length})");
        Require(directory <= (ulong)length - 4, $"directory offset {directory} is past the end ({length})");
        stream.Position = (long)directory;
        int count = reader.ReadInt32();
        Require(count is >= 0 and <= MaxEntries, $"entry count {count} is outside 0..{MaxEntries}");
        if ((flags & DirectoryEncrypted) != 0)
        {
            throw new InvalidDataException($"the directory is encrypted (pack flags 0x{flags:x}); entries cannot be listed");
        }

        var entries = new List<PckEntry>(count);
        for (int i = 0; i < count; i++)
        {
            Require(length - stream.Position >= 4, $"entry {i}: truncated");
            int pathBytes = reader.ReadInt32();
            Require(pathBytes is > 0 and <= MaxPathBytes, $"entry {i}: path length {pathBytes} is outside 1..{MaxPathBytes}");
            Require(length - stream.Position >= pathBytes + 36L, $"entry {i}: truncated");
            string stored = Encoding.UTF8.GetString(reader.ReadBytes(pathBytes)).TrimEnd('\0');
            string resPath = ExportPaths.ToResPath(stored) ?? throw new InvalidDataException($"entry {i}: path '{stored}' escapes res://");
            ulong offset = reader.ReadUInt64();
            ulong size = reader.ReadUInt64();
            stream.Position += 16;
            uint fileFlags = reader.ReadUInt32();
            Require(offset <= (ulong)length - fileBase && size <= (ulong)length - fileBase - offset, $"entry {i} ({resPath}): offset {offset} + size {size} is past the end");
            entries.Add(new PckEntry(resPath, (long)offset, (long)size, fileFlags));
        }

        return new PckDirectory(version, engine, flags, (long)fileBase, count, entries);
    }

    /// <summary>The entry's stored bytes (still encrypted if the entry is), at most <paramref name="maxBytes"/>.</summary>
    public static byte[] ReadContent(Stream stream, PckDirectory pck, PckEntry entry, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(pck);
        ArgumentNullException.ThrowIfNull(entry);
        stream.Position = pck.FileBase + entry.Offset;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        return reader.ReadBytes((int)Math.Min(entry.Size, maxBytes));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }
}
