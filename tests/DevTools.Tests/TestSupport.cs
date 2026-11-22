using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PrecisionArena.DevTools.Tests;

/// <summary>A temp folder deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pa-devtools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string relative, string? text = null, byte[]? bytes = null)
    {
        string full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        if (bytes is not null)
        {
            System.IO.File.WriteAllBytes(full, bytes);
        }
        else
        {
            System.IO.File.WriteAllText(full, text ?? string.Empty);
        }

        return full;
    }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

/// <summary>Writes a standalone PCK in the format-4 layout <see cref="PckReader"/> pins: header, 16-byte aligned file data, directory at the end.</summary>
internal sealed class PckBuilder
{
    private readonly List<(string Path, byte[] Data, uint Flags)> _files = new();

    public uint Magic { get; set; } = PckReader.Magic;

    public uint Version { get; set; } = PckReader.SupportedFormatVersion;

    public uint PackFlags { get; set; } = PckReader.RelativeFileBase;

    public int? CountOverride { get; set; }

    public ulong? EntryOffsetOverride { get; set; }

    public PckBuilder Add(string storedPath, string content, uint flags = 0) => Add(storedPath, Encoding.UTF8.GetBytes(content), flags);

    public PckBuilder Add(string storedPath, byte[] data, uint flags = 0)
    {
        _files.Add((storedPath, data, flags));
        return this;
    }

    public byte[] Build()
    {
        const int fileBase = 112;
        var data = new MemoryStream();
        var offsets = new List<long>();
        foreach ((string _, byte[] bytes, uint _) in _files)
        {
            offsets.Add(data.Length);
            data.Write(bytes);
            while (data.Length % 16 != 0)
            {
                data.WriteByte(0);
            }
        }

        var output = new MemoryStream();
        var w = new BinaryWriter(output);
        w.Write(Magic);
        w.Write(Version);
        w.Write(4u);
        w.Write(7u);
        w.Write(2u);
        w.Write(PackFlags);
        w.Write((ulong)fileBase);
        w.Write((ulong)(fileBase + data.Length));
        w.Write(new byte[fileBase - 40]);
        w.Write(data.ToArray());
        w.Write(CountOverride ?? _files.Count);
        for (int i = 0; i < _files.Count; i++)
        {
            byte[] path = Encoding.UTF8.GetBytes(_files[i].Path);
            int padded = (path.Length + 3) / 4 * 4;
            w.Write(padded);
            w.Write(path);
            w.Write(new byte[padded - path.Length]);
            w.Write(EntryOffsetOverride ?? (ulong)offsets[i]);
            w.Write((ulong)_files[i].Data.Length);
            w.Write(new byte[16]);
            w.Write(_files[i].Flags);
        }

        return output.ToArray();
    }
}
