using Fetchshelf.Core.Organizer;

namespace Fetchshelf.Core.Tests;

public sealed class LibraryCheckIgnoreFilterTests
{
    private static LibraryFinding Folder(string path) => new(LibraryFindingKind.UnknownFolder, path, "Audiobooks");

    private static LibraryFinding File(string path) => new(LibraryFindingKind.UnknownFile, path, "Audiobooks");

    [Fact]
    public void Apply_AnIgnoredFolderAndFile_AreLeftOut_AndCounted()
    {
        var (kept, ignored) = LibraryCheckIgnoreFilter.Apply(
            [Folder("/lib/Ada Quill/Saga"), File("/lib/readme.txt"), Folder("/lib/Dusk")],
            [new LibraryCheckIgnore("/lib/Ada Quill/Saga", IsFolder: true), new LibraryCheckIgnore("/lib/readme.txt", IsFolder: false)]);

        Assert.Equal(["/lib/Dusk"], kept.Select(f => f.Path));
        Assert.Equal(2, ignored);
    }

    [Fact]
    public void Apply_AFileOrFolderBelowAnIgnoredFolder_IsLeftOut()
    {
        var (kept, ignored) = LibraryCheckIgnoreFilter.Apply(
            [Folder("/lib/Extras/Old"), File("/lib/Extras/notes.txt")],
            [new LibraryCheckIgnore("/lib/Extras/", IsFolder: true)]);

        Assert.Empty(kept);
        Assert.Equal(2, ignored);
    }

    [Fact]
    public void Apply_AFolderWhoseNameOnlyStartsWithAnIgnoredFolders_IsKept()
    {
        var (kept, ignored) = LibraryCheckIgnoreFilter.Apply([Folder("/lib/Ada Quill")], [new LibraryCheckIgnore("/lib/Ada", IsFolder: true)]);

        Assert.Equal(["/lib/Ada Quill"], kept.Select(f => f.Path));
        Assert.Equal(0, ignored);
    }

    [Fact]
    public void Apply_BelowAnIgnoredFile_NothingIsLeftOut()
    {
        var (kept, _) = LibraryCheckIgnoreFilter.Apply([File("/lib/notes/a.txt")], [new LibraryCheckIgnore("/lib/notes", IsFolder: false)]);

        Assert.Single(kept);
    }

    [Theory]
    [InlineData(LibraryFindingKind.FolderMissing)]
    [InlineData(LibraryFindingKind.FilesMissing)]
    [InlineData(LibraryFindingKind.CollectionNotSplit)]
    public void Apply_BooksFindings_AreNeverLeftOut_EvenAtAnIgnoredPath(LibraryFindingKind kind)
    {
        var (kept, ignored) = LibraryCheckIgnoreFilter.Apply(
            [new LibraryFinding(kind, "/lib/Ada Quill/Saga", "Audiobooks")], [new LibraryCheckIgnore("/lib/Ada Quill", IsFolder: true)]);

        Assert.Single(kept);
        Assert.Equal(0, ignored);
    }
}
