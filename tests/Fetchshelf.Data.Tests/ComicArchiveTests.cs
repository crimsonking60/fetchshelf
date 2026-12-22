using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Opds;
using Fetchshelf.Tests.Shared;

namespace Fetchshelf.Data.Tests;

public sealed class ComicArchiveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-comic-archive-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly byte[] Page1 = TestImages.Jpeg(100, 150);
    private static readonly byte[] Page2 = TestImages.Png(100, 150);
    private static readonly byte[] Page10 = TestImages.Gif(100, 150);

    private string WriteZip(string name, params (string Name, byte[] Bytes)[] entries)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, TestImages.Zip(entries));
        return path;
    }

    [Fact]
    public void Zip_PagesInNaturalOrder_WithoutMacFolders_OrHiddenFiles()
    {
        var path = WriteZip(
            "Saga.cbz", ("page10.gif", Page10), ("__MACOSX/._page1.jpg", [1]), ("page1.jpg", Page1), (".DS_Store", [1]), ("page2.png", Page2));

        var listing = ComicArchive.List(path);

        Assert.Equal(ComicArchiveKind.Zip, listing.Kind);
        Assert.Equal(["page1.jpg", "page2.png", "page10.gif"], listing.Pages);
        Assert.Equal(5, listing.Entries.Count);
        Assert.True(listing.Readable);
        Assert.Equal(Page2, ComicArchive.ReadEntry(path, listing, "page2.png", 1024));
    }

    [Fact]
    public void Rar_ByItsBytes_EvenNamedCbz_ReadsAnEntry()
    {
        var path = TestRar.Write(_root, "Saga.cbz", ("Saga\\page10.gif", Page10), ("Saga\\page1.jpg", Page1), ("Saga\\page2.png", Page2));

        var listing = ComicArchive.List(path);

        Assert.Equal(ComicArchiveKind.Rar, listing.Kind);
        Assert.False(listing.Solid);
        Assert.Equal(["Saga/page1.jpg", "Saga/page2.png", "Saga/page10.gif"], listing.Pages);
        Assert.Equal(Page10, ComicArchive.ReadEntry(path, listing, "Saga/page10.gif", 1024));
    }

    [Fact]
    public void SolidRar_IsReadForward_ForAnEntry_AndForHeads()
    {
        var path = TestRar.Write(_root, "Saga.cbr", solid: true, ("page1.jpg", Page1), ("page2.png", Page2), ("page10.gif", Page10));

        var listing = ComicArchive.List(path);
        var heads = ComicArchive.ReadHeads(path, listing, ["page10.gif", "page1.jpg"], 8);

        Assert.True(listing.Solid);
        Assert.Equal(Page2, ComicArchive.ReadEntry(path, listing, "page2.png", 1024));
        Assert.Equal(["page1.jpg", "page10.gif"], heads.Select(h => h.Name));
        Assert.Equal(Page10[..8], heads[1].Bytes);
    }

    [Fact]
    public void ReadEntry_LargerThanTheLimit_OrUnknown_IsNull()
    {
        var path = WriteZip("Saga.cbz", ("page1.jpg", Page1));
        var listing = ComicArchive.List(path);

        Assert.Null(ComicArchive.ReadEntry(path, listing, "page1.jpg", 10));
        Assert.Null(ComicArchive.ReadEntry(path, listing, "page9.jpg", 1024));
    }

    [Fact]
    public void NotAnArchive_ListsTheProblem()
    {
        var path = Path.Combine(_root, "Saga.cbz");
        File.WriteAllText(path, "not a comic");

        var listing = ComicArchive.List(path);

        Assert.Null(listing.Kind);
        Assert.NotNull(listing.Problem);
        Assert.False(listing.Readable);
    }
}
