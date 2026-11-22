using System.IO;
using System.Linq;
using Xunit;

namespace PrecisionArena.DevTools.Tests;

public class InventoryTests
{
    [Fact]
    public void Lists_every_file_sorted_with_slash_paths_hashes_and_totals()
    {
        using var dir = new TempDir();
        dir.File("b.txt", "abc");
        dir.File("A.txt", string.Empty);
        dir.File("data_x/z.dll", "12345");
        dir.File("PrecisionArena.pck", bytes: new PckBuilder().Add("app/Main.cs", "\n").Build());

        ExportInventory inventory = ExportInventory.Build(dir.Path, "debug", "20261121T000000Z-abc1234");

        Assert.Equal(new[] { "A.txt", "PrecisionArena.pck", "b.txt", "data_x/z.dll" }, inventory.Files.Select(f => f.Path));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", inventory.Files.Single(f => f.Path == "b.txt").Sha256);
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", inventory.Files.Single(f => f.Path == "A.txt").Sha256);
        Assert.Equal(4, inventory.FileCount);
        Assert.Equal(inventory.Files.Sum(f => f.Bytes), inventory.TotalBytes);
        Assert.Equal("20261121T000000Z-abc1234", inventory.BuildId);
        Assert.Equal("res://app/Main.cs", inventory.Pck!.Entries.Single().Path);
        Assert.Null(inventory.PckError);
    }

    [Fact]
    public void A_missing_or_unreadable_pck_is_recorded_not_thrown()
    {
        using var dir = new TempDir();
        dir.File("x.txt", "x");
        ExportInventory missing = ExportInventory.Build(dir.Path, "release", "b");
        Assert.Null(missing.Pck);
        Assert.Equal("PrecisionArena.pck is missing", missing.PckError);

        dir.File("PrecisionArena.pck", bytes: new byte[64]);
        ExportInventory unreadable = ExportInventory.Build(dir.Path, "release", "b");
        Assert.Null(unreadable.Pck);
        Assert.Equal("bad magic 0x00000000", unreadable.PckError);
    }

    [Fact]
    public void A_missing_folder_throws() =>
        Assert.Throws<DirectoryNotFoundException>(() => ExportInventory.Build(Path.Combine(Path.GetTempPath(), "pa-missing-" + System.Guid.NewGuid()), "debug", "b"));
}
