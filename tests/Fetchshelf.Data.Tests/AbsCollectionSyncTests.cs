using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fetchshelf.Clients.Abs;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Tests;

/// <summary>Shelves kept as Audiobookshelf collections, against an Audiobookshelf kept in memory.</summary>
public sealed class AbsCollectionSyncTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-abs-collections-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly List<Library> Libraries =
    [
        new() { Name = "Audiobooks", Category = "audiobooks", LibraryDir = "/library/audiobooks" },
        new() { Name = "Ebooks", Category = "ebooks", LibraryDir = "/library/ebooks" },
    ];

    /// <summary>Audiobookshelf's collections API, in memory, as its server answers: one library per folder.</summary>
    private sealed class FakeAudiobookshelf
    {
        public Dictionary<string, (string LibraryId, string Name, List<string> Books)> Collections { get; } = [];

        public List<string> Calls { get; } = [];

        private int _next;

        public HttpResponseMessage Answer(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? null : JsonNode.Parse(request.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            Calls.Add($"{request.Method} {path}");
            if (path == "/api/libraries")
            {
                return Json(new
                {
                    libraries = new[]
                    {
                        new { id = "lib-audio", name = "Audiobooks", folders = new[] { new { id = "f1", fullPath = "/library/audiobooks" } } },
                        new { id = "lib-ebook", name = "Ebooks", folders = new[] { new { id = "f2", fullPath = "/library/ebooks" } } },
                    },
                });
            }

            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries); // api, collections, id, batch, add
            if (request.Method == HttpMethod.Post && parts.Length == 2)
            {
                var id = $"col{++_next}";
                Collections[id] = ((string)body!["libraryId"]!, (string)body["name"]!, Books(body));
                return Collection(id);
            }

            if (!Collections.TryGetValue(parts[2], out var collection))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            switch (request.Method.Method, parts.Length > 3 ? parts[4] : null)
            {
                case ("GET", null):
                    break;
                case ("DELETE", null):
                    Collections.Remove(parts[2]);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                case ("POST", "add"):
                    collection.Books.AddRange(Books(body!).Where(b => !collection.Books.Contains(b)));
                    break;
                case ("POST", "remove"):
                    collection.Books.RemoveAll(Books(body!).Contains);
                    break;
                case ("PATCH", null):
                    var order = Books(body!);
                    Collections[parts[2]] = (collection.LibraryId, (string)body!["name"]!, collection.Books.OrderBy(order.IndexOf).ToList());
                    break;
            }

            return Collection(parts[2]);
        }

        private static List<string> Books(JsonNode body) => body["books"]!.AsArray().Select(b => (string)b!).ToList();

        private HttpResponseMessage Collection(string id)
        {
            var (libraryId, name, books) = Collections[id];
            return Json(new { id, libraryId, name, books = books.Select(b => new { id = b }) });
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };
    }

    private sealed class CatalogFromDatabase(FetchshelfDbContext context) : IBookCatalogSource
    {
        public Task<BookCatalog> GetAsync(CancellationToken cancellationToken = default) => new BookCatalogReader(context, Libraries).ReadAsync(cancellationToken);
    }

    private FetchshelfDbContext Context() => OrganizerTestSupport.CreateContext(Path.Combine(_root, "test.db"));

    /// <summary>A linked book, matched to Audiobookshelf item <paramref name="absId"/> unless null.</summary>
    private static async Task BookAsync(FetchshelfDbContext context, string id, string? absId, string library = "audiobooks", int daysAgo = 1)
    {
        var metadata = OrganizerTestSupport.BuildMetadata(title: $"Book {id}") with { MediaType = library == "audiobooks" ? MediaType.Audiobook : MediaType.Ebook };
        var extension = library == "audiobooks" ? "m4b" : "epub";
        context.Torrents.Add(new TorrentEntity
        {
            Id = id,
            MamId = 1,
            NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
            Title = metadata.Title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo),
            LibraryPath = $"/library/{library}/Author/{id}",
            ChosenAudioExtension = library == "audiobooks" ? extension : null,
            ChosenEbookExtension = library == "audiobooks" ? null : extension,
            LinkedFilesJson = JsonSerializer.Serialize(new[] { new LinkedFileRecord($"{id}.{extension}", 10) }),
            AbsId = absId,
        });
        await context.SaveChangesAsync();
    }

    private static async Task<int> ShelfAsync(FetchshelfDbContext context, string name, params string[] bookIds)
    {
        var store = new ShelfStore(context);
        var shelf = await store.CreateAsync(name);
        await store.PutAsync(shelf.Id, bookIds);
        await store.SetInAudiobookshelfAsync(shelf.Id, true);
        return shelf.Id;
    }

    private static AbsCollectionSync Sync(FetchshelfDbContext context, FakeAudiobookshelf abs) => new(
        context,
        new AbsClient(new HttpClient(new FakeHttpMessageHandler(abs.Answer)), new AbsClientOptions { BaseUrl = "http://abs.local", Token = "token" }),
        new ShelfStore(context),
        new CatalogFromDatabase(context));

    [Fact]
    public async Task Run_MakesACollectionPerLibrary_OfTheShelfsMatchedBooks()
    {
        using var context = Context();
        await BookAsync(context, "a", "item-a");
        await BookAsync(context, "b", null); // not matched yet
        await BookAsync(context, "e", "item-e", "ebooks");
        await ShelfAsync(context, "Read next", "a", "b", "e");
        var abs = new FakeAudiobookshelf();

        var summary = await Sync(context, abs).RunAsync();

        Assert.Equal(2, summary.Created);
        Assert.Equal(
            [("lib-audio", "Read next", "item-a"), ("lib-ebook", "Read next", "item-e")],
            abs.Collections.Values.Select(c => (c.LibraryId, c.Name, string.Join(",", c.Books))).OrderBy(c => c.LibraryId));
        Assert.Equal(2, await context.ShelfAbsCollections.CountAsync());

        // In step: nothing more is changed.
        abs.Calls.Clear();
        Assert.False((await Sync(context, abs).RunAsync()).Any);
        Assert.DoesNotContain(abs.Calls, call => !call.StartsWith("GET", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_FollowsTheShelf_AddingTakingOutReorderingAndRenaming_AndUndoesChangesMadeInAudiobookshelf()
    {
        using var context = Context();
        await BookAsync(context, "a", "item-a", daysAgo: 3);
        await BookAsync(context, "b", "item-b", daysAgo: 2);
        await BookAsync(context, "c", "item-c", daysAgo: 1);
        var shelfId = await ShelfAsync(context, "Read next", "a", "b");
        var abs = new FakeAudiobookshelf();
        await Sync(context, abs).RunAsync();

        var store = new ShelfStore(context);
        await store.TakeOffAsync(shelfId, "a");
        await store.PutAsync(shelfId, ["c"]);
        await store.RenameAsync(shelfId, "Holiday");
        await store.SetSortAsync(shelfId, CatalogSort.Title);
        abs.Collections.Values.Single().Books.Reverse(); // moved in Audiobookshelf

        var summary = await Sync(context, abs).RunAsync();

        Assert.Equal(1, summary.Updated);
        var collection = abs.Collections.Values.Single();
        Assert.Equal("Holiday", collection.Name);
        Assert.Equal(["item-b", "item-c"], collection.Books);
    }

    [Fact]
    public async Task Run_ABookAddedOrTakenOutInAudiobookshelf_GoesOnOrComesOffTheShelf_AndOneWithoutARecordStays()
    {
        using var context = Context();
        await BookAsync(context, "a", "item-a", daysAgo: 3);
        await BookAsync(context, "b", "item-b", daysAgo: 2);
        await BookAsync(context, "c", "item-c", daysAgo: 1);
        var shelfId = await ShelfAsync(context, "Read next", "a", "b");
        var abs = new FakeAudiobookshelf();
        await Sync(context, abs).RunAsync();

        var books = abs.Collections.Values.Single().Books;
        books.Remove("item-a");
        books.Add("item-c");
        books.Add("item-x"); // Audiobookshelf's own book, without a record in Fetchshelf

        var summary = await Sync(context, abs).RunAsync();

        Assert.Equal((1, 1), (summary.PutOn, summary.TakenOff));
        var shelf = (await new ShelfStore(context).ReadAsync()).Find(shelfId)!;
        Assert.Equal(["b", "c"], shelf.Items.Select(i => i.TorrentId).Order());
        Assert.Equal(["item-c", "item-b", "item-x"], abs.Collections.Values.Single().Books);

        // In step: nothing more is changed, and the book without a record stays.
        Assert.False((await Sync(context, abs).RunAsync()).Any);
        Assert.Equal(["item-c", "item-b", "item-x"], abs.Collections.Values.Single().Books);
    }

    [Fact]
    public async Task Run_ACollectionMadeBeforeItsBooksWereKept_KeepsTheBooksAddedThere_OnTheShelf()
    {
        using var context = Context();
        await BookAsync(context, "a", "item-a", daysAgo: 2);
        await BookAsync(context, "b", "item-b", daysAgo: 1);
        var shelfId = await ShelfAsync(context, "Read next", "a");
        var abs = new FakeAudiobookshelf();
        await Sync(context, abs).RunAsync();
        await context.ShelfAbsCollections.ExecuteUpdateAsync(c => c.SetProperty(r => r.LastBooksJson, (string?)null));
        abs.Collections.Values.Single().Books.Add("item-b");

        var summary = await Sync(context, abs).RunAsync();

        Assert.Equal((1, 0), (summary.PutOn, summary.TakenOff));
        Assert.Equal(["a", "b"], (await new ShelfStore(context).ReadAsync()).Find(shelfId)!.Items.Select(i => i.TorrentId).Order());
        Assert.Equal(["item-a", "item-b"], abs.Collections.Values.Single().Books.Order());
    }

    [Fact]
    public async Task Run_AMagicShelfsCollection_KeepsABookAddedThere_WithoutPuttingItOnTheShelf()
    {
        using var context = Context();
        await BookAsync(context, "a", "item-a", daysAgo: 2);
        await BookAsync(context, "b", "item-b", daysAgo: 1);
        var store = new ShelfStore(context);
        var magic = await store.CreateMagicAsync(
            "Book a", new ShelfRuleGroup(ShelfRuleJoin.And, [new ShelfRule(ShelfRuleFields.Title, ShelfRuleFields.Contains, ["Book a"])]));
        await store.SetInAudiobookshelfAsync(magic.Id, true);
        var abs = new FakeAudiobookshelf();
        await Sync(context, abs).RunAsync();
        abs.Collections.Values.Single().Books.Add("item-b");

        var summary = await Sync(context, abs).RunAsync();

        Assert.False(summary.Any);
        Assert.Equal(["item-a", "item-b"], abs.Collections.Values.Single().Books);
    }

    [Fact]
    public async Task Run_ACollectionDeletedInAudiobookshelf_IsMadeAgain_AndOneOfAShelfTurnedOffOrDeleted_IsDeleted()
    {
        using var context = Context();
        await BookAsync(context, "a", "item-a");
        var kept = await ShelfAsync(context, "Kept", "a");
        var turnedOff = await ShelfAsync(context, "Turned off", "a");
        var deleted = await ShelfAsync(context, "Deleted", "a");
        var abs = new FakeAudiobookshelf();
        await Sync(context, abs).RunAsync();
        Assert.Equal(3, abs.Collections.Count);

        abs.Collections.Remove((await context.ShelfAbsCollections.SingleAsync(c => c.ShelfId == kept)).CollectionId);
        var store = new ShelfStore(context);
        await store.SetInAudiobookshelfAsync(turnedOff, false);
        await store.DeleteAsync(deleted);

        var summary = await Sync(context, abs).RunAsync();

        Assert.Equal((1, 2), (summary.Created, summary.Deleted));
        Assert.Equal(["Kept"], abs.Collections.Values.Select(c => c.Name));
        Assert.Equal([kept], await context.ShelfAbsCollections.Select(c => c.ShelfId).ToListAsync());
    }

    [Fact]
    public async Task Run_NoShelfKeptAndNoneMade_AsksAudiobookshelfNothing()
    {
        using var context = Context();
        await BookAsync(context, "a", "item-a");
        await new ShelfStore(context).CreateAsync("Not kept");
        var abs = new FakeAudiobookshelf();

        await Sync(context, abs).RunAsync();

        Assert.Empty(abs.Calls);
    }
}
