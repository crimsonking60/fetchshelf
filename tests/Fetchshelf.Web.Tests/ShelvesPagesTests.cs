using System.Net;
using System.Text.RegularExpressions;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data;
using Fetchshelf.Data.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>Shelves on the Books page, in a book's details, and in the OPDS catalog.</summary>
public sealed partial class ShelvesPagesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-shelves-pages-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Ebooks => Path.Combine(_root, "ebooks");

    private string Audiobooks => Path.Combine(_root, "audiobooks");

    private string Config => $"""
        mam_id = ""

        [opds]

        [[library]]
        name = "Ebooks"
        category = "ebooks"
        library_dir = "{Ebooks}"

        [[library]]
        name = "Audiobooks"
        category = "audiobooks"
        library_dir = "{Audiobooks}"
        """;

    [GeneratedRegex(@"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""")]
    private static partial Regex TokenPattern();

    /// <summary>A linked book with a file, as the Books page lists it; one per series number for a series.</summary>
    private async Task SeedBookAsync(FetchshelfWebAppFixture fixture, string id, string title, int daysAgo, MediaType mediaType = MediaType.Ebook, string? series = null, int number = 1)
    {
        var audio = mediaType == MediaType.Audiobook;
        var folder = Path.Combine(audio ? Audiobooks : Ebooks, "Author", title);
        var file = $"{title}.{(audio ? "m4b" : "epub")}";
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, file), "book");
        var metadata = OrganizerTestSupport.BuildMetadata(title) with
        {
            MediaType = mediaType,
            Series = series is null ? [] : [new Series { Name = series, Entries = [SeriesEntry.ForNumber(number, number.ToString(System.Globalization.CultureInfo.InvariantCulture))] }],
        };
        await OrganizerTestSupport.SeedTorrentAsync(fixture, id, metadata, libraryPath: folder, createdAt: DateTimeOffset.UtcNow.AddDays(-daysAgo));
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        var torrent = await dbContext.Torrents.SingleAsync(t => t.Id == id);
        (torrent.ChosenAudioExtension, torrent.ChosenEbookExtension) = audio ? ("m4b", (string?)null) : ((string?)null, "epub");
        torrent.LinkedFilesJson = $$"""[{"RelativePath":"{{file}}","SizeBytes":4}]""";
        await dbContext.SaveChangesAsync();
    }

    private static async Task<int> ShelfAsync(FetchshelfWebAppFixture fixture, string name, params string[] books)
    {
        using var scope = fixture.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ShelfStore>();
        var shelf = await store.CreateAsync(name);
        await store.PutAsync(shelf.Id, books);
        return shelf.Id;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string page, string handler, params (string Name, string Value)[] fields)
    {
        var token = TokenPattern().Match(await client.GetStringAsync(page)).Groups[1].Value;
        var separator = page.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return await client.PostAsync($"{page}{separator}handler={handler}",
            new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).Append(new("__RequestVerificationToken", token))));
    }

    private static async Task<List<string>> ItemsAsync(FetchshelfWebAppFixture fixture)
    {
        using var scope = fixture.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().ShelfItems.Select(i => i.TorrentId).OrderBy(id => id).ToListAsync();
    }

    [Fact]
    public async Task ShelvesView_IsThereBeforeAnyShelf_AndListsEachShelfWithItsBooks()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 2);
        await SeedBookAsync(fixture, "sword", "Ancillary Sword", 1);
        var client = fixture.CreateClient();
        Assert.Contains("id=\"view-shelves\"", await client.GetStringAsync("/books"));
        var none = await client.GetStringAsync("/books?View=shelves");
        Assert.Contains("id=\"new-shelf\"", none);
        Assert.Contains("No shelves yet.", none);

        await ShelfAsync(fixture, "Read next", "justice", "sword");
        await ShelfAsync(fixture, "Holiday");
        var html = await client.GetStringAsync("/books?View=shelves");

        Assert.Contains("id=\"view-shelves\" class=\"book-view current\"", html);
        Assert.Matches(@">Read next</a> <span class=""muted"">2 books</span>", html);
        Assert.Matches(@">Holiday</a> <span class=""muted"">0 books</span>", html);
        Assert.True(html.IndexOf(">Read next<", StringComparison.Ordinal) < html.IndexOf(">Holiday<", StringComparison.Ordinal));
        Assert.Contains("id=\"new-shelf\"", html);
    }

    [Fact]
    public async Task AShelf_ShowsItsBooks_TheLatestPutOnFirst_OrInItsOwnOrder()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 2);
        await SeedBookAsync(fixture, "sword", "Ancillary Sword", 1);
        await SeedBookAsync(fixture, "dune", "Dune", 3);
        var shelf = await ShelfAsync(fixture, "Read next", "sword");
        using (var scope = fixture.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ShelfStore>().PutAsync(shelf, ["justice"]);
        }

        var client = fixture.CreateClient();
        var page = $"/books?Shelf={shelf}";
        var html = await client.GetStringAsync(page);
        static int At(string html, string title) => html.IndexOf($"<span class=\"book-title\">{title}</span>", StringComparison.Ordinal);

        Assert.Contains("<h3 id=\"books-heading\">Read next</h3>", html);
        Assert.True(At(html, "Ancillary Justice") < At(html, "Ancillary Sword"));
        Assert.Equal(-1, At(html, "Dune"));
        Assert.Contains("id=\"view-shelves\" class=\"book-view current\"", html);
        Assert.Contains(">Take off this shelf</button>", html);

        await PostAsync(client, page, "SortShelf", ("shelfId", shelf.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("sort", "title"));
        var byTitle = await client.GetStringAsync(page);
        Assert.True(At(byTitle, "Ancillary Justice") < At(byTitle, "Ancillary Sword"));
        Assert.Contains("Shelf order (title)", WebUtility.HtmlDecode(byTitle));
    }

    [Fact]
    public async Task AShelf_CanBeRenamed_TakenOffAndDeleted_LeavingTheBooks()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 2);
        await SeedBookAsync(fixture, "sword", "Ancillary Sword", 1);
        var shelf = await ShelfAsync(fixture, "Read next", "justice", "sword");
        var client = fixture.CreateClient();
        var page = $"/books?Shelf={shelf}";
        var id = shelf.ToString(System.Globalization.CultureInfo.InvariantCulture);

        await PostAsync(client, page, "RenameShelf", ("shelfId", id), ("name", "Next up"));
        Assert.Contains("<h3 id=\"books-heading\">Next up</h3>", await client.GetStringAsync(page));

        await PostAsync(client, page, "TakeOff", ("shelfId", id), ("bookId", "sword"), ("returnUrl", page));
        Assert.Equal(["justice"], await ItemsAsync(fixture));

        var deleted = await PostAsync(client, page, "DeleteShelf", ("shelfId", id));
        Assert.Contains("Deleted the shelf Next up. Its books are still in the library.", WebUtility.HtmlDecode(await deleted.Content.ReadAsStringAsync()));
        Assert.Empty(await ItemsAsync(fixture));
        Assert.Contains("Ancillary Justice", await client.GetStringAsync("/books"));
    }

    [Fact]
    public async Task NewShelf_MakesItAndOpensIt_OrSaysWhyNot()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 1);
        var client = fixture.CreateClient();

        var made = await PostAsync(client, "/books?View=shelves", "NewShelf", ("name", "Read next"));
        Assert.Contains("<h3 id=\"books-heading\">Read next</h3>", await made.Content.ReadAsStringAsync());

        var again = await PostAsync(client, "/books?View=shelves", "NewShelf", ("name", "read next"));
        Assert.Contains("There is a shelf called read next already.", WebUtility.HtmlDecode(await again.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task PutTheseOnAShelf_TakesEveryBookTheViewShows_AllPages_WithItsFilters()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        for (var i = 1; i <= 3; i++)
        {
            await SeedBookAsync(fixture, $"radch{i}", $"Radch {i}", i, series: "Imperial Radch", number: i);
        }

        await SeedBookAsync(fixture, "audio", "Radch Audio", 4, MediaType.Audiobook, series: "Imperial Radch", number: 4);
        await SeedBookAsync(fixture, "other", "Dune", 5);
        var shelf = await ShelfAsync(fixture, "Read next");
        var client = fixture.CreateClient();
        // A page of one book, and only the ebooks of the series.
        var page = "/books?Series=Imperial%20Radch&MediaType=Ebook&PageSize=1";

        Assert.Contains("Put these 3 books on a shelf", await client.GetStringAsync(page));
        Assert.Contains("Put this book on a shelf", await client.GetStringAsync("/books?Q=dune"));
        var response = await PostAsync(client, page, "PutOnShelf", ("targetShelf", shelf.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("returnUrl", page));

        Assert.Contains("Put 3 books on Read next.", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.Equal(["radch1", "radch2", "radch3"], await ItemsAsync(fixture));

        var onNew = await PostAsync(client, "/books?Q=dune", "PutOnShelf", ("newShelf", "Classics"), ("returnUrl", "/books?Q=dune"));
        Assert.Contains("Put 1 book on Classics.", WebUtility.HtmlDecode(await onNew.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task ABooksDetails_TickBoxesPutItOnAndOffShelves_AndMakeANewOne()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 1);
        var readNext = await ShelfAsync(fixture, "Read next");
        var holiday = await ShelfAsync(fixture, "Holiday", "justice");
        var client = fixture.CreateClient();

        var dialog = await client.GetStringAsync("/books/justice?handler=Partial");
        Assert.Contains($"name=\"shelfIds\" value=\"{readNext}\" onchange", dialog);
        Assert.Contains($"name=\"shelfIds\" value=\"{holiday}\" checked=\"checked\"", dialog);

        var token = TokenPattern().Match(await client.GetStringAsync("/books/justice")).Groups[1].Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/books/justice?handler=Shelves")
        {
            Content = new FormUrlEncodedContent(
            [
                new("shelfIds", readNext.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new("newShelf", "Classics"),
                new("__RequestVerificationToken", token),
            ]),
        };
        request.Headers.Add("HX-Request", "true");
        var row = await (await client.SendAsync(request)).Content.ReadAsStringAsync();

        Assert.StartsWith("<div id=\"book-shelves\">", row.TrimStart());
        Assert.Contains("> Classics</label>", row);
        using var scope = fixture.CreateScope();
        var items = await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().ShelfItems.Select(i => i.ShelfId).ToListAsync();
        Assert.Equal(2, items.Count);
        Assert.DoesNotContain(holiday, items);
        Assert.Contains(readNext, items);
    }

    [Fact]
    public async Task Opds_HasTheShelvesWithAnEbook_InTheirOrder()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 1);
        await SeedBookAsync(fixture, "audio", "An Audiobook", 1, MediaType.Audiobook);
        var reading = await ShelfAsync(fixture, "Read next", "justice");
        await ShelfAsync(fixture, "Listening", "audio");
        var client = fixture.CreateClient();

        var start = await client.GetStringAsync("/opds");
        var shelves = await client.GetStringAsync("/opds/shelves");
        var books = await client.GetStringAsync($"/opds/shelves/books?id={reading}");

        Assert.Contains("<title>Shelves</title>", start);
        Assert.Contains("1 shelf", start);
        Assert.Contains("<title>Read next</title>", shelves);
        Assert.DoesNotContain("Listening", shelves);
        Assert.Contains("<title>Ancillary Justice</title>", books);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/opds/shelves/books?id=999")).StatusCode);
    }
}
