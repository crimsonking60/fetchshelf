using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Tests;

public sealed class LibraryNameSyncTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-library-name-sync-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private FetchshelfDbContext Context() => OrganizerTestSupport.CreateContext(Path.Combine(_root, "test.db"));

    private static void Seed(FetchshelfDbContext context, string id, string? libraryPath, string? linkerName)
    {
        context.Torrents.Add(new TorrentEntity
        {
            Id = id,
            MamId = Math.Abs(id.GetHashCode(StringComparison.Ordinal)),
            NormalizedTitleKey = TitleNormalizer.Normalize(id),
            Title = id,
            MetadataJson = TorrentMetadataSerializer.Serialize(OrganizerTestSupport.BuildMetadata(id)),
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = libraryPath,
            LinkerName = linkerName,
        });
        context.SaveChanges();
    }

    private static Dictionary<string, string?> Names(FetchshelfDbContext context) =>
        context.Torrents.AsNoTracking().ToDictionary(t => t.Id, t => t.LinkerName);

    [Fact]
    public void Sync_GivesBooksTheCurrentNameOfTheLibraryThatHoldsThem()
    {
        using var context = Context();
        Seed(context, "renamed", "/data/comics/Author/Book", "comics");
        Seed(context, "current", "/data/comics/Author/Other", "Comics and Magazines");
        Seed(context, "moved", "/data/ebooks/Author/Book", "comics");
        List<Library> libraries =
        [
            new() { Name = "Comics and Magazines", LibraryDir = "/data/comics" },
            new() { Name = "Ebooks", LibraryDir = "/data/ebooks" },
        ];

        var changed = LibraryNameSync.Sync(context, libraries);

        Assert.Equal(2, changed);
        var names = Names(context);
        Assert.Equal("Comics and Magazines", names["renamed"]);
        Assert.Equal("Comics and Magazines", names["current"]);
        Assert.Equal("Ebooks", names["moved"]);
    }

    [Fact]
    public void Sync_TakesTheDeepestLibrary_WhenFoldersNest()
    {
        using var context = Context();
        Seed(context, "nested", "/data/books/sff/Author/Book", "Books");
        List<Library> libraries =
        [
            new() { Name = "Books", LibraryDir = "/data/books" },
            new() { Name = "SFF", LibraryDir = "/data/books/sff" },
        ];

        Assert.Equal(1, LibraryNameSync.Sync(context, libraries));
        Assert.Equal("SFF", Names(context)["nested"]);
    }

    [Fact]
    public void Sync_LeavesBooksOutsideEveryLibrary_AndBooksNoLongerLinked()
    {
        using var context = Context();
        Seed(context, "outside", "/elsewhere/Author/Book", "old");
        Seed(context, "unlinked", null, "old");
        List<Library> libraries = [new() { Name = "Books", LibraryDir = "/data/books" }];

        Assert.Equal(0, LibraryNameSync.Sync(context, libraries));
        var names = Names(context);
        Assert.Equal("old", names["outside"]);
        Assert.Equal("old", names["unlinked"]);
    }

    [Fact]
    public void Sync_ClearsTheName_WhenTheLibraryHasNone()
    {
        using var context = Context();
        Seed(context, "book", "/data/books/Author/Book", "Books");
        List<Library> libraries = [new() { LibraryDir = "/data/books" }];

        Assert.Equal(1, LibraryNameSync.Sync(context, libraries));
        Assert.Null(Names(context)["book"]);
    }
}
