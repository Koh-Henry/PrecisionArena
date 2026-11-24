using System;
using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class PckReaderTests
{
    private static PckDirectory Read(byte[] bytes) => PckReader.Read(new MemoryStream(bytes));

    private static string Fails(byte[] bytes) => Assert.Throws<InvalidDataException>(() => Read(bytes)).Message;

    [Fact]
    public void Reads_header_and_entries()
    {
        byte[] bytes = new PckBuilder()
            .Add("app/Main.cs", "\n")
            .Add("app/main.tscn.remap", "[remap]\npath=\"res://x.scn\"\n")
            .Add("secret.bin", "xxxxxxxx", PckReader.FileEncrypted)
            .Build();

        PckDirectory pck = Read(bytes);

        Assert.Equal(4u, pck.FormatVersion);
        Assert.Equal("4.7.2", pck.EngineVersion);
        Assert.Equal(PckReader.RelativeFileBase, pck.Flags);
        Assert.Equal(112, pck.FileBase);
        Assert.Equal(3, pck.EntryCount);
        Assert.Equal(new[] { "res://app/Main.cs", "res://app/main.tscn.remap", "res://secret.bin" }, pck.Entries.Select(e => e.Path));
        Assert.Equal(new long[] { 1, 27, 8 }, pck.Entries.Select(e => e.Size));
        Assert.Equal(new[] { false, false, true }, pck.Entries.Select(e => e.Encrypted));
        Assert.Equal(new long[] { 0, 16, 48 }, pck.Entries.Select(e => e.Offset));
    }

    [Fact]
    public void Reads_an_empty_pack() => Assert.Empty(Read(new PckBuilder().Build()).Entries);

    [Fact]
    public void Rejects_bad_magic() => Assert.Contains("bad magic 0x", Fails(new PckBuilder { Magic = 0x12345678 }.Add("a", "b").Build()), StringComparison.Ordinal);

    [Theory]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(5u)]
    public void Rejects_unsupported_versions_by_value(uint version) =>
        Assert.Equal($"unsupported format version {version}", Fails(new PckBuilder { Version = version }.Build()));

    [Fact]
    public void Rejects_short_files() => Assert.Contains("shorter than the 40-byte header", Fails(new byte[20]), StringComparison.Ordinal);

    [Fact]
    public void Rejects_a_truncated_directory()
    {
        byte[] bytes = new PckBuilder().Add("app/Main.cs", "\n").Build();
        Assert.Contains("truncated", Fails(bytes[..^10]), StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_directory_offset_past_the_end()
    {
        byte[] bytes = new PckBuilder().Build();
        BitConverter.GetBytes(10_000UL).CopyTo(bytes, 32);
        Assert.Contains("directory offset 10000 is past the end", Fails(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_file_base_past_the_end()
    {
        byte[] bytes = new PckBuilder().Build();
        BitConverter.GetBytes(10_000UL).CopyTo(bytes, 24);
        Assert.Contains("file base 10000 is past the end", Fails(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_entry_data_past_the_end() =>
        Assert.Contains("is past the end", Fails(new PckBuilder { EntryOffsetOverride = ulong.MaxValue - 4 }.Add("a.txt", "x").Build()), StringComparison.Ordinal);

    [Theory]
    [InlineData(-1)]
    [InlineData(100_001)]
    public void Rejects_entry_counts_outside_the_limit(int count) =>
        Assert.Contains($"entry count {count} is outside 0..100000", Fails(new PckBuilder { CountOverride = count }.Build()), StringComparison.Ordinal);

    [Fact]
    public void Rejects_paths_longer_than_the_limit() =>
        Assert.Contains("path length 4100 is outside 1..4096", Fails(new PckBuilder().Add(new string('a', 4_100), "x").Build()), StringComparison.Ordinal);

    [Fact]
    public void Rejects_paths_that_escape_res() =>
        Assert.Contains("escapes res://", Fails(new PckBuilder().Add("../outside.txt", "x").Build()), StringComparison.Ordinal);

    [Fact]
    public void Reports_an_encrypted_directory_instead_of_guessing() =>
        Assert.Contains("the directory is encrypted (pack flags 0x3)", Fails(new PckBuilder { PackFlags = PckReader.RelativeFileBase | PckReader.DirectoryEncrypted }.Add("a", "b").Build()), StringComparison.Ordinal);

    [Fact]
    public void Rejects_sparse_bundles() =>
        Assert.Equal("sparse bundles are not supported", Fails(new PckBuilder { PackFlags = PckReader.SparseBundle }.Build()));

    [Fact]
    public void Reads_from_a_file()
    {
        using var dir = new TempDir();
        string path = dir.File("p.pck", bytes: new PckBuilder().Add("icon.svg", "<svg/>").Build());
        Assert.Equal("res://icon.svg", PckReader.Read(path).Entries.Single().Path);
    }
}
