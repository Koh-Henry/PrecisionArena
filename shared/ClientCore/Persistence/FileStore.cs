using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace PrecisionArena.ClientCore;

/// <summary>The file operations persistence needs, so tests can inject faults. Paths are OS paths, never <c>user://</c>.</summary>
public interface IFileStore
{
    bool Exists(string path);

    long Length(string path);

    byte[] ReadAllBytes(string path);

    /// <summary>Creates or truncates, writes, and flushes to disk.</summary>
    void WriteFlushed(string path, byte[] bytes);

    /// <summary>Replaces <paramref name="destination"/> with <paramref name="source"/>, moving the old destination to <paramref name="backup"/>.</summary>
    void Replace(string source, string destination, string backup);

    void Move(string source, string destination, bool overwrite);

    void Copy(string source, string destination);

    void Delete(string path);

    /// <summary>Matching files in ordinal name order; empty when the directory is missing.</summary>
    IReadOnlyList<string> List(string directory, string pattern);

    void CreateDirectory(string path);
}

/// <summary>Keeps an unreadable file's original beside it as <c>&lt;name&gt;.corrupt-&lt;yyyyMMddTHHmmssfffZ&gt;</c>, pruned to the newest few.</summary>
public static class CorruptCopies
{
    public const int MaxCopies = 3;

    /// <summary>False when the copy could not be made; the original is then left untouched and must not be overwritten.</summary>
    public static bool TryPreserve(IFileStore files, string path, DateTimeOffset utcNow, int keep = MaxCopies)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(path);
        try
        {
            string stamp = utcNow.UtcDateTime.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
            files.Copy(path, $"{path}.corrupt-{stamp}");
            IReadOnlyList<string> copies = files.List(Path.GetDirectoryName(path) ?? string.Empty, Path.GetFileName(path) + ".corrupt-*");
            for (int i = 0; i < copies.Count - keep; i++)
            {
                files.Delete(copies[i]);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

public sealed class PhysicalFileStore : IFileStore
{
    public bool Exists(string path) => File.Exists(path);

    public long Length(string path) => new FileInfo(path).Length;

    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

    public void WriteFlushed(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    public void Replace(string source, string destination, string backup) =>
        File.Replace(source, destination, backup, ignoreMetadataErrors: true);

    public void Move(string source, string destination, bool overwrite) => File.Move(source, destination, overwrite);

    public void Copy(string source, string destination) => File.Copy(source, destination, overwrite: true);

    public void Delete(string path) => File.Delete(path);

    public IReadOnlyList<string> List(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            return Array.Empty<string>();
        }

        string[] files = Directory.GetFiles(directory, pattern);
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
}
