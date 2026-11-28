using System.Text.Json;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;

namespace Fetchshelf.Data.Tests;

/// <summary>Which library books a list's books are, for the Books page's and OPDS's Lists.</summary>
public sealed class ListShelfReaderTests : IDisposable
{
    private const string ListId = "file:awards";

    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-list-shelf-tests-").FullName;

    private string DbPath => Path.Combine(_root, "test.db");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly List<Library> Libraries = [new() { Name = "Books", Category = "books", LibraryDir = "/library" }];

    private static void AddTorrent(
        FetchshelfDbContext context, string id, long mamId, string title, MediaType mediaType = MediaType.Ebook, bool linked = true,
        string author = "Ann Writer", string? replacedWith = null)
    {
        var metadata = OrganizerTestSupport.BuildMetadata(title, [author]) with { MediaType = mediaType };
        var file = mediaType == MediaType.Audiobook ? $"{title}.m4b" : $"{title}.epub";
        context.Torrents.Add(new TorrentEntity
        {
            Id = id,
            MamId = mamId,
            NormalizedTitleKey = TitleNormalizer.Normalize(title),
            Title = title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = linked ? $"/library/{author}/{title}" : null,
            ChosenAudioExtension = mediaType == MediaType.Audiobook ? "m4b" : null,
            ChosenEbookExtension = mediaType == MediaType.Audiobook ? null : "epub",
            LinkedFilesJson = JsonSerializer.Serialize(new List<LinkedFileRecord> { new(file, 10) }),
            ReplacedWithTorrentId = replacedWith,
        });
    }

    private static ListItemEntity Item(
        string externalId, string title, int position, long? ebookMamId = null, string? ebookStatus = null, long? audioMamId = null,
        string? audioStatus = null, string author = "Ann Writer") => new()
        {
            ListId = ListId,
            ExternalId = externalId,
            Position = position,
            BookTitle = title,
            AuthorsJson = JsonSerializer.Serialize(new[] { author }),
            AllowAudio = true,
            AllowEbook = true,
            EbookMamId = ebookMamId,
            EbookStatus = ebookStatus,
            AudioMamId = audioMamId,
            AudioStatus = audioStatus,
            CreatedAt = DateTimeOffset.UtcNow,
        };

    private static async Task<(BookCatalog Catalog, CatalogList List)> ReadAsync(FetchshelfDbContext context)
    {
        await context.SaveChangesAsync();
        var catalog = await new BookCatalogReader(context, Libraries).ReadAsync();
        var lists = await new ListShelfReader(context).ReadAsync([(ListId, "Awards"), ("file:empty", "Empty")], catalog);
        Assert.Equal(["Awards", "Empty"], lists.Select(list => list.Name));
        return (catalog.WithLists(lists), lists[0]);
    }

    [Fact]
    public async Task ABook_IsFoundByItsMamId_ADuplicate_ABetterCopy_OrItsTitle_InTheListsOrder()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        AddTorrent(context, "by-id", 11, "The Glass Road");
        AddTorrent(context, "kept", 20, "The Salt Fields");
        context.DuplicateTorrents.Add(new DuplicateTorrentEntity
        {
            MamId = 22,
            MetadataJson = "{}",
            DuplicateOfTorrentId = "kept",
            CreatedAt = DateTimeOffset.UtcNow,
        });
        AddTorrent(context, "old", 33, "Winter Harbour", linked: false, replacedWith: "better");
        AddTorrent(context, "better", 34, "Winter Harbour");
        AddTorrent(context, "titled", 40, "A Quiet Orbit");
        AddTorrent(context, "other-author", 50, "Lanterns", author: "Someone Else");
        context.ListItems.AddRange(
            Item("4", "A Quiet Orbit", position: 3, ebookMamId: 99, ebookStatus: ListItemSideStatus.Existing),
            Item("1", "The Glass Road", position: 0, ebookMamId: 11, ebookStatus: ListItemSideStatus.Selected),
            Item("2", "The Salt Fields", position: 1, ebookMamId: 22, ebookStatus: ListItemSideStatus.Existing),
            Item("3", "Winter Harbour", position: 2, ebookMamId: 33, ebookStatus: ListItemSideStatus.Existing),
            Item("5", "Lanterns", position: 4, ebookMamId: 98, ebookStatus: ListItemSideStatus.Existing),
            Item("6", "Not Found Anywhere", position: 5, ebookStatus: ListItemSideStatus.NotFound));

        var (catalog, list) = await ReadAsync(context);

        Assert.Equal(["by-id", "kept", "better", "titled"], catalog.ByList(ListId).Select(book => book.Id));
        Assert.Equal(4, list.BooksInLibrary);
        Assert.Equal(6, list.ItemCount);
        Assert.Equal(["Awards"], catalog.Lists.Select(l => l.Name));
    }

    [Fact]
    public async Task ATitleMatch_CountsOnlyForAFormatFoundInTheLibraryOrSelected_AndInThatFormat()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        AddTorrent(context, "ebook", 10, "The Glass Road");
        context.ListItems.AddRange(
            Item("1", "The Glass Road", position: 0, audioStatus: ListItemSideStatus.Existing),
            Item("2", "The Glass Road", position: 1, ebookStatus: ListItemSideStatus.Wanted));

        var (catalog, _) = await ReadAsync(context);

        Assert.Empty(catalog.ByList(ListId));
        Assert.Empty(catalog.Lists);
    }

    [Fact]
    public async Task BothFormats_AreTwoBooksOfOneItem_ASplitCollectionsBookIsTheOneWithTheTitle_AndRemovedItemsAreLeftOut()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        AddTorrent(context, "audio", 10, "The Glass Road", MediaType.Audiobook);
        AddTorrent(context, "ebook", 11, "The Glass Road");
        AddTorrent(context, "collection", 30, "Three Books", linked: false);
        AddTorrent(context, "collection-1", 30, "Winter Harbour");
        AddTorrent(context, "collection-2", 30, "The Salt Fields");
        AddTorrent(context, "gone", 40, "Lanterns");
        var removed = Item("3", "Lanterns", position: 2, ebookMamId: 40, ebookStatus: ListItemSideStatus.Existing);
        removed.RemovedAt = DateTimeOffset.UtcNow;
        context.ListItems.AddRange(
            Item("1", "The Glass Road", position: 0, ebookMamId: 11, ebookStatus: ListItemSideStatus.Existing, audioMamId: 10,
                audioStatus: ListItemSideStatus.Existing),
            Item("2", "The Salt Fields", position: 1, ebookMamId: 30, ebookStatus: ListItemSideStatus.Selected),
            removed);

        var (catalog, list) = await ReadAsync(context);

        Assert.Equal(["audio", "ebook", "collection-2"], catalog.ByList(ListId).Select(book => book.Id));
        Assert.Equal(2, list.BooksInLibrary);
        Assert.Equal(2, list.ItemCount);

        var ebooks = catalog.Narrow(book => book.MediaType == MediaType.Ebook);
        Assert.Equal(["ebook", "collection-2"], ebooks.ByList(ListId).Select(book => book.Id));
        Assert.Equal(2, ebooks.FindList(ListId)!.BooksInLibrary);
        Assert.Empty(catalog.Narrow(book => book.MediaType == MediaType.Audiobook && book.Id != "audio").Lists);
    }
}
