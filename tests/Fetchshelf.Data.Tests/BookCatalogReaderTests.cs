using System.Text.Json;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Opds;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Tests;

public sealed class BookCatalogReaderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-catalog-reader-tests-").FullName;

    private string DbPath => Path.Combine(_root, "test.db");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly List<Library> Libraries =
    [
        new() { Name = "Ebooks", Category = "ebooks", LibraryDir = "/library/ebooks" },
        new() { Category = "comics", LibraryDir = "/library/comics/" },
        new() { Name = "Audiobooks", Category = "audiobooks", LibraryDir = "/library/audiobooks" },
    ];

    private static async Task SeedAsync(
        FetchshelfDbContext context, string id, string? libraryPath, string? ebookExtension = "epub",
        MediaType mediaType = MediaType.Ebook, string? audioExtension = null, params string[] files)
    {
        var metadata = OrganizerTestSupport.BuildMetadata(title: $"Book {id}") with { MediaType = mediaType };
        context.Torrents.Add(new TorrentEntity
        {
            Id = id,
            MamId = 1,
            NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
            Title = metadata.Title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = libraryPath,
            ChosenAudioExtension = audioExtension,
            ChosenEbookExtension = ebookExtension,
            LinkedFilesJson = JsonSerializer.Serialize((files.Length == 0 ? [$"Book {id}.epub"] : files).Select(f => new LinkedFileRecord(f, 10)).ToList()),
        });
        await context.SaveChangesAsync();
    }

    private static Task<BookCatalog> ReadAsync(FetchshelfDbContext context) => new BookCatalogReader(context, Libraries).ReadAsync();

    [Fact]
    public async Task ReadAsync_ReadsEveryLinkedBookInALibrary_AndLeavesOutTheRest()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "served", "/library/ebooks/Author/Book");
        await SeedAsync(context, "comic", "/library/comics/Artist/Comic", "cbz", MediaType.ComicBook, files: "Comic.cbz");
        await SeedAsync(context, "unlinked", libraryPath: null);
        await SeedAsync(context, "nothing-chosen", "/library/ebooks/Author/Other", ebookExtension: null);
        await SeedAsync(context, "listen", "/library/audiobooks/Author/Listen", "pdf", MediaType.Audiobook, "m4b", "Listen.m4b", "Listen.pdf");
        await SeedAsync(context, "outside", "/elsewhere/Author/Book");

        var catalog = await ReadAsync(context);

        Assert.Equal(["comic", "listen", "served"], catalog.Books.Select(book => book.Id).Order());
        Assert.Equal(1, catalog.Find("comic")!.LibraryIndex);
        Assert.Equal("/library/ebooks/Author/Book", catalog.Find("served")!.Folder);
        Assert.Equal([new("Book served.epub", 10, "epub")], catalog.Find("served")!.EbookFiles);
        Assert.Equal([new("Listen.m4b", 10, "m4b")], catalog.Find("listen")!.AudioFiles);
        Assert.Equal([new("Listen.pdf", 10, "pdf")], catalog.Find("listen")!.EbookFiles);
    }

    [Fact]
    public async Task ReadAsync_TheYearSetByHand_ComesBeforeTheLookedUpOne_AndTheLookedUpDescriptionOnlyWhenAskedFor()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "looked", "/library/ebooks/Author/Looked");
        await SeedAsync(context, "edited", "/library/ebooks/Author/Edited");
        (await context.Torrents.SingleAsync(t => t.Id == "edited")).EditedPublishedYear = 1950;
        foreach (var id in new[] { "looked", "edited" })
        {
            context.BookLookups.Add(new BookLookupEntity { TorrentId = id, Source = "Hardcover", PublishedYear = 1937, Description = "Looked up.", CheckedAt = DateTimeOffset.UtcNow });
        }

        await context.SaveChangesAsync();

        var catalog = await ReadAsync(context);
        Assert.Equal((1937, 1950), (catalog.Find("looked")!.PublishedYear, catalog.Find("edited")!.PublishedYear));
        Assert.NotEqual("Looked up.", catalog.Find("looked")!.Description);

        var withLookedUpDescription = await new BookCatalogReader(context, Libraries, lookedUpDescription: true).ReadAsync();
        Assert.Equal("Looked up.", withLookedUpDescription.Find("looked")!.Description);
    }

    [Fact]
    public async Task ReadAsync_GivesTheLookedUpPages_AlsoOfALookupWithoutAYear()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "paged", "/library/ebooks/Author/Paged");
        await SeedAsync(context, "plain", "/library/ebooks/Author/Plain");
        context.BookLookups.Add(new BookLookupEntity { TorrentId = "paged", Source = "Hardcover", Pages = 310, CheckedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync();

        var catalog = await ReadAsync(context);

        Assert.Equal((310, (int?)null), (catalog.Find("paged")!.Pages, catalog.Find("plain")!.Pages));
    }

    [Fact]
    public async Task ReadAsync_GivesMamsValidIsbn_ElseTheLookedUpOneOfTheBooksFormat()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "mam", "/library/ebooks/Author/Mam");
        await SeedAsync(context, "filled", "/library/ebooks/Author/Filled");
        await SeedAsync(context, "none", "/library/ebooks/Author/None");
        foreach (var (id, isbn) in new[] { ("mam", "978-0-441-01359-3"), ("filled", "not an isbn"), ("none", (string?)null) })
        {
            var torrent = await context.Torrents.SingleAsync(t => t.Id == id);
            torrent.MetadataJson = TorrentMetadataSerializer.Serialize(TorrentMetadataSerializer.Deserialize(torrent.MetadataJson) with { Isbn = isbn });
        }

        context.BookLookups.Add(new BookLookupEntity { TorrentId = "mam", Source = "Hardcover", MatchedBy = "title", Isbn = "9780000000002", CheckedAt = DateTimeOffset.UtcNow });
        context.BookLookups.Add(new BookLookupEntity { TorrentId = "filled", Source = "Hardcover", MatchedBy = "title", Isbn = "9780593135204", CheckedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync();

        var catalog = await ReadAsync(context);

        Assert.Equal("9780441013593", catalog.Find("mam")!.Isbn);
        Assert.Equal("9780593135204", catalog.Find("filled")!.Isbn);
        Assert.Null(catalog.Find("none")!.Isbn);
    }

    [Fact]
    public async Task ReadAsync_ADescriptionWrittenByHand_ComesBeforeTheLookedUpOne()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "edited", "/library/ebooks/Author/Edited");
        var torrent = await context.Torrents.SingleAsync(t => t.Id == "edited");
        torrent.MetadataJson = TorrentMetadataSerializer.Serialize(TorrentMetadataSerializer.Deserialize(torrent.MetadataJson) with
        {
            Description = "Written by hand.",
            DescriptionEditedByHand = true,
            MetadataSource = MetadataSource.Manual,
        });
        context.BookLookups.Add(new BookLookupEntity { TorrentId = "edited", Source = "Hardcover", Description = "Looked up.", CheckedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync();

        var catalog = await new BookCatalogReader(context, Libraries, lookedUpDescription: true).ReadAsync();

        Assert.Equal("Written by hand.", catalog.Find("edited")!.Description);
    }

    [Theory]
    [InlineData(false, "Looked up.")]
    [InlineData(true, null)]
    public void LookedUpDetails_TheLookedUpDescription_OnlyWhenNoneWasWrittenByHand(bool byHand, string? expected)
    {
        var metadata = OrganizerTestSupport.BuildMetadata("Book") with { Description = "Mine.", DescriptionEditedByHand = byHand };
        var lookup = new BookLookupEntity { TorrentId = "t", Source = "Hardcover", Description = "Looked up.", CheckedAt = DateTimeOffset.UtcNow };

        Assert.Equal(expected, BookLookupDetails.From(lookup, null, metadata, lookedUpDescription: true).Description);
    }

    [Fact]
    public async Task ReadAsync_SplitCollection_HasEachBookButNotTheCollection()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "collection", libraryPath: null, ebookExtension: null);
        await SeedAsync(context, "collection-1", "/library/ebooks/Author/First", files: "First.epub");
        await SeedAsync(context, "collection-2", "/library/ebooks/Author/Second", files: "Second.epub");

        var catalog = await ReadAsync(context);

        Assert.Equal(["collection-1", "collection-2"], catalog.Books.Select(book => book.Id).Order());
        Assert.Equal("First.epub", Assert.Single(catalog.Find("collection-1")!.EbookFiles).RelativePath);
    }

    [Fact]
    public async Task ReadAsync_SaysWhatGrabbedEachBook_ByItsLatestGrabbedEvent_ACollectionsBooksByTheCollections()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "auto", "/library/ebooks/Author/Auto");
        await SeedAsync(context, "mine", "/library/ebooks/Author/Mine");
        await SeedAsync(context, "collection", libraryPath: null, ebookExtension: null);
        await SeedAsync(context, "collection-1", "/library/ebooks/Author/First", files: "First.epub");
        (await context.Torrents.SingleAsync(t => t.Id == "collection-1")).CollectionTorrentId = "collection";
        var at = DateTimeOffset.UtcNow;
        context.Events.AddRange(
            new EventEntity { Kind = EventKind.Grabbed, TorrentId = "auto", GrabberName = "Manual search", OccurredAt = at },
            new EventEntity { Kind = EventKind.Grabbed, TorrentId = "auto", GrabberName = "New fantasy", OccurredAt = at },
            new EventEntity { Kind = EventKind.Grabbed, TorrentId = "collection", GrabberName = "Follow: Ann Leckie", OccurredAt = at });
        await context.SaveChangesAsync();

        var catalog = await ReadAsync(context);

        Assert.Equal("New fantasy", catalog.Find("auto")!.GrabbedBy);
        Assert.Null(catalog.Find("mine")!.GrabbedBy);
        Assert.Equal("Follow: Ann Leckie", catalog.Find("collection-1")!.GrabbedBy);
    }

    [Fact]
    public async Task ReadAsync_TwoBooksInOneSeriesFolder_AreReadOnceEach_WithTheirOwnFile()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "saga1", "/library/comics/Saga", "cbz", MediaType.ComicBook, files: "Saga #001 - Saga, Volume 1.cbz");
        await SeedAsync(context, "saga2", "/library/comics/Saga", "cbz", MediaType.ComicBook, files: "Saga #002 - Saga, Volume 2.cbz");

        var catalog = await ReadAsync(context);

        Assert.Equal(["saga1", "saga2"], catalog.Books.Select(book => book.Id).Order());
        Assert.Equal("Saga #001 - Saga, Volume 1.cbz", Assert.Single(catalog.Find("saga1")!.EbookFiles).RelativePath);
        Assert.Equal("Saga #002 - Saga, Volume 2.cbz", Assert.Single(catalog.Find("saga2")!.EbookFiles).RelativePath);
    }

    [Fact]
    public async Task ReadAsync_BooksInASeriesLayoutLibrary_ShareTheirFolder()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "saga1", "/library/comics/Saga", "cbz", MediaType.ComicBook, files: "Saga 1.cbz");
        await SeedAsync(context, "served", "/library/ebooks/Author/Book");
        List<Library> libraries = [Libraries[0], new() { Category = "comics", LibraryDir = "/library/comics", Layout = LibraryLayout.Series }];

        var catalog = await new BookCatalogReader(context, libraries).ReadAsync();

        Assert.False(catalog.Find("saga1")!.HasOwnFolder);
        Assert.True(catalog.Find("served")!.HasOwnFolder);
    }

    [Fact]
    public async Task OpdsLibrariesSetting_NarrowsWhatIsServed()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "served", "/library/ebooks/Author/Book");
        await SeedAsync(context, "comic", "/library/comics/Artist/Comic", "cbz", MediaType.ComicBook, files: "Comic.cbz");
        await SeedAsync(context, "listen", "/library/ebooks/Author/Listen", null, MediaType.Audiobook, "m4b", "Listen.m4b");

        var catalog = await ReadAsync(context);
        var opds = OpdsCatalog.From(catalog, new OpdsSettings { Libraries = ["Ebooks"] }.ServedLibraryIndexes(Libraries));

        Assert.Equal(["served"], opds.Books.Select(book => book.Id));
        Assert.Equal(["Ebooks"], opds.Libraries.Select(library => library.Name));
        Assert.Null(new OpdsSettings().ServedLibraryIndexes(Libraries));
    }

    [Fact]
    public async Task ReadAsync_UnnamedLibrary_IsShownByItsFolderName()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedAsync(context, "comic", "/library/comics/Artist/Comic", "cbz", MediaType.ComicBook, files: "Comic.cbz");

        var catalog = await ReadAsync(context);

        Assert.Equal([new(1, "comics")], catalog.Libraries);
    }
}
