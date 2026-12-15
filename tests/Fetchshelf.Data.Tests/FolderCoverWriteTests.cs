using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Opds;
using Fetchshelf.Data.Organizer;

namespace Fetchshelf.Data.Tests;

/// <summary>A cover uploaded on a book's page, written into its folder by <see cref="FolderCover.Write"/>.</summary>
public sealed class FolderCoverWriteTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-folder-cover-write-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 4, 5, 6];

    [Fact]
    public void Write_ReplacesTheCoverInAnyFormat_AndLeavesOtherImages_SoFindTakesTheNewOne()
    {
        File.WriteAllBytes(Path.Combine(_root, "cover.png"), Png);
        File.WriteAllBytes(Path.Combine(_root, "folder.jpg"), Png);

        var path = FolderCover.Write(_root, Jpeg);

        Assert.Equal(Path.Combine(_root, "cover.jpg"), path);
        Assert.Equal(["cover.jpg", "folder.jpg"], Directory.EnumerateFiles(_root).Select(Path.GetFileName).Order().ToList());
        Assert.Equal(path, FolderCover.Find(_root)!.FullName);
        Assert.Equal(Jpeg, File.ReadAllBytes(path));
    }

    [Fact]
    public void Write_ReplacesAHardLinkedCover_WithoutWritingThroughToTheTorrentsFile()
    {
        var torrentCover = Path.Combine(_root, "torrent-cover.jpg");
        File.WriteAllBytes(torrentCover, [0xFF, 0xD8, 0xFF, 9]);
        var bookFolder = Directory.CreateDirectory(Path.Combine(_root, "book")).FullName;
        FileLinker.Link(torrentCover, Path.Combine(bookFolder, "cover.jpg"), LibraryLinkMethod.Hardlink);

        FolderCover.Write(bookFolder, Jpeg);

        Assert.Equal([0xFF, 0xD8, 0xFF, 9], File.ReadAllBytes(torrentCover));
        Assert.Equal(Jpeg, File.ReadAllBytes(Path.Combine(bookFolder, "cover.jpg")));
    }

    [Fact]
    public void Write_RefusesWhatIsntAJpegPngOrWebp_AndWritesNothing()
    {
        Assert.Throws<ArgumentException>(() => FolderCover.Write(_root, "GIF89a"u8.ToArray()));
        Assert.Throws<ArgumentException>(() => FolderCover.Write(_root, "not an image"u8.ToArray()));
        Assert.Empty(Directory.EnumerateFiles(_root));
    }
}
