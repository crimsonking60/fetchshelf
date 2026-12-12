using System.Net;
using System.Text.RegularExpressions;
using Fetchshelf.Core.Catalog;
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

        await PostAsync(client, page, "SortShelf", ("shelfId", shelf.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("sort", CatalogSort.Title));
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
    public async Task AShelfsConfigure_IsClosed_UntilOneOfItsSettingsWasSaved()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var shelf = await ShelfAsync(fixture, "Read next");
        var client = fixture.CreateClient();
        var page = $"/books?Shelf={shelf}";
        var id = shelf.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var closed = await client.GetStringAsync(page);
        Assert.Contains("<details id=\"shelf-configure\" class=\"filter-panel\">", closed);
        Assert.Contains("<summary>Configure</summary>", closed);

        var saved = await PostAsync(client, page, "SortShelf", ("shelfId", id), ("sort", CatalogSort.Title));

        Assert.Contains("<details id=\"shelf-configure\" class=\"filter-panel\" open=\"open\">", await saved.Content.ReadAsStringAsync());
        Assert.Contains("<details id=\"shelf-configure\" class=\"filter-panel\">", await client.GetStringAsync(page));
    }

    [Fact]
    public async Task InAudiobookshelf_IsOfferedOnlyWithAudiobookshelf_AndKeptOnTheShelf()
    {
        using (var without = new FetchshelfWebAppFixture(Config))
        {
            var plain = await ShelfAsync(without, "Read next");
            Assert.DoesNotContain("shelf-in-audiobookshelf", await without.CreateClient().GetStringAsync($"/books?Shelf={plain}"));
        }

        using var fixture = new FetchshelfWebAppFixture(Config + """


            [audiobookshelf]
            url = "http://abs.local"
            token = "token"
            interval = 0
            """);
        var shelf = await ShelfAsync(fixture, "Read next");
        var client = fixture.CreateClient();
        var page = $"/books?Shelf={shelf}";
        var id = shelf.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("Show in Audiobookshelf", await client.GetStringAsync(page));

        var on = await PostAsync(client, page, "InAudiobookshelf", ("shelfId", id), ("inAudiobookshelf", "true"), ("inAudiobookshelf", "false"));
        Assert.Contains("makes the shelf a collection there", WebUtility.HtmlDecode(await on.Content.ReadAsStringAsync()));
        Assert.True(await InAudiobookshelfAsync());

        await PostAsync(client, page, "InAudiobookshelf", ("shelfId", id), ("inAudiobookshelf", "false"));
        Assert.False(await InAudiobookshelfAsync());

        async Task<bool> InAudiobookshelfAsync()
        {
            using var scope = fixture.CreateScope();
            return (await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().Shelves.SingleAsync()).InAudiobookshelf;
        }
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
    public async Task PutTheseOnAShelf_ComesAlongWithTheSearchBoxsSwap_SoItCountsTheBooksFound()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "radch1", "Radch 1", 1);
        await SeedBookAsync(fixture, "other", "Dune", 2);
        var client = fixture.CreateClient();

        var all = await client.GetStringAsync("/books");
        var oob = Regex.Match(all, @"name=""Q""[\s\S]*?hx-select-oob=""([^""]*)""").Groups[1].Value;
        Assert.Contains("#put-on-shelf-area", oob.Split(','));

        // What the swap takes from the answer to a search: the area, with the found books' count, or empty.
        Assert.Matches(@"<div id=""put-on-shelf-area"">\s*<details id=""put-on-shelf"">\s*<summary>Put this book on a shelf", await client.GetStringAsync("/books?Q=dune"));
        Assert.Matches(@"<div id=""put-on-shelf-area"">\s*</div>", await client.GetStringAsync("/books?Q=nothing-matches"));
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
    public async Task ReadStatus_IsOffByDefault_WithNoBoxAndNoFilter()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 1);
        var client = fixture.CreateClient();

        Assert.DoesNotContain("I have read this", await client.GetStringAsync("/books/justice?handler=Partial"));
        Assert.DoesNotContain("name=\"Read\"", await client.GetStringAsync("/Books"));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(client, "/books/justice", "Read", ("read", "true"))).StatusCode);
    }

    [Fact]
    public async Task ReadStatus_ABooksBoxMarksItRead_AndTheBooksPageFiltersByIt()
    {
        using var fixture = new FetchshelfWebAppFixture("read_status = true\n" + Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 2);
        await SeedBookAsync(fixture, "sword", "Ancillary Sword", 1);
        var client = fixture.CreateClient();

        Assert.Matches("<input id=\"book-read-box\" type=\"checkbox\" name=\"read\" value=\"true\" onchange", await client.GetStringAsync("/books/justice?handler=Partial"));

        var token = TokenPattern().Match(await client.GetStringAsync("/books/justice")).Groups[1].Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/books/justice?handler=Read")
        {
            Content = new FormUrlEncodedContent([new("read", "true"), new("read", "false"), new("__RequestVerificationToken", token)]),
        };
        request.Headers.Add("HX-Request", "true");
        var box = await (await client.SendAsync(request)).Content.ReadAsStringAsync();

        Assert.StartsWith("<div id=\"book-read\">", box.TrimStart());
        Assert.Contains("value=\"true\" checked=\"checked\"", box);
        Assert.Contains("checked=\"checked\"", await client.GetStringAsync("/books/justice"));

        var all = await client.GetStringAsync("/Books");
        Assert.Contains("<option value=\"\">Read and unread</option>", all);
        Assert.Contains("Ancillary Sword", all);
        var read = await client.GetStringAsync("/Books?Read=read");
        Assert.Contains("Ancillary Justice", read);
        Assert.DoesNotContain("Ancillary Sword", read);
        Assert.Contains("<option value=\"read\" selected=\"selected\">Read</option>", read);
        var unread = await client.GetStringAsync("/Books?Read=unread");
        Assert.Contains("Ancillary Sword", unread);
        Assert.DoesNotContain("Ancillary Justice", unread);

        // Unticked, the box sends only the hidden false.
        var back = await PostAsync(client, "/books/justice", "Read", ("read", "false"));
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        Assert.DoesNotContain("Ancillary Justice", await client.GetStringAsync("/Books?Read=read"));
    }

    [Fact]
    public async Task ReadStatus_MarkTheseAsRead_MarksEveryBookShown_ThenOffersUnread()
    {
        using var fixture = new FetchshelfWebAppFixture("read_status = true\n" + Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 3);
        await SeedBookAsync(fixture, "sword", "Ancillary Sword", 2);
        await SeedBookAsync(fixture, "mercy", "Ancillary Mercy", 1, MediaType.Audiobook);
        var client = fixture.CreateClient();

        Assert.DoesNotContain("id=\"mark-read\"", await client.GetStringAsync("/Books?View=authors"));
        var ebooks = await client.GetStringAsync("/Books?MediaType=Ebook");
        Assert.Contains(">Mark these 2 books as read</button>", ebooks);
        Assert.Contains("data-confirm=\"Mark these 2 books as read?\"", ebooks);

        await PostAsync(client, "/Books?MediaType=Ebook", "MarkRead", ("read", "true"), ("returnUrl", "/Books?MediaType=Ebook"));
        var unread = await client.GetStringAsync("/Books?Read=unread");
        Assert.Contains("Ancillary Mercy", unread);
        Assert.DoesNotContain("Ancillary Sword", unread);
        Assert.Contains(">Mark this book as read</button>", unread);
        Assert.DoesNotContain("data-confirm=\"Mark this", unread);
        Assert.Contains(">Mark these 2 books as unread</button>", await client.GetStringAsync("/Books?MediaType=Ebook"));
        Assert.Contains(">Mark these 3 books as read</button>", await client.GetStringAsync("/Books"));

        await PostAsync(client, "/Books?Read=read", "MarkRead", ("read", "false"));
        Assert.Contains(">Mark these 3 books as read</button>", await client.GetStringAsync("/Books?Read=unread"));
    }

    [Fact]
    public async Task ReadStatus_Off_HasNoMarkTheseAsRead()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 1);
        var client = fixture.CreateClient();

        Assert.DoesNotContain("id=\"mark-read\"", await client.GetStringAsync("/Books"));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(client, "/Books", "MarkRead", ("read", "true"))).StatusCode);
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

    private static async Task<int> MagicShelfAsync(FetchshelfWebAppFixture fixture, string name, params ShelfRuleNode[] rules)
    {
        using var scope = fixture.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<ShelfStore>().CreateMagicAsync(name, new ShelfRuleGroup(ShelfRuleJoin.And, rules))).Id;
    }

    private static readonly ShelfRule AudiobookRule = new(ShelfRuleFields.MediaType, ShelfRuleFields.EqualsOp, ["Audiobook"]);

    /// <summary>The editor's form posted as htmx posts it: the top group, one rule, and the button.</summary>
    private static async Task<HttpResponseMessage> EditorPostAsync(HttpClient client, string handler, params (string Name, string Value)[] fields)
    {
        var token = TokenPattern().Match(await client.GetStringAsync("/Shelves/Edit")).Groups[1].Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/Shelves/Edit?handler={handler}")
        {
            Content = new FormUrlEncodedContent(
                fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).Append(new("__RequestVerificationToken", token))),
        };
        request.Headers.Add("HX-Request", "true");
        return await client.SendAsync(request);
    }

    private static readonly (string, string)[] TopGroup = [("Rows[0].Depth", "0"), ("Rows[0].IsGroup", "true"), ("Rows[0].Join", "and")];

    private static (string, string)[] RuleLine(int line, string field, string op, params string[] values) =>
    [
        ($"Rows[{line}].Depth", "1"), ($"Rows[{line}].IsGroup", "false"), ($"Rows[{line}].Field", field), ($"Rows[{line}].Operator", op),
        .. values.Select(value => ($"Rows[{line}].Values", value)),
    ];

    [Fact]
    public async Task AMagicShelf_ShowsTheBooksItsRulesMatch_AndOffersNoTakingOff()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 2);
        await SeedBookAsync(fixture, "audio", "An Audiobook", 1, MediaType.Audiobook);
        var plain = await ShelfAsync(fixture, "Read next");
        var magic = await MagicShelfAsync(fixture, "Listening", AudiobookRule);
        var client = fixture.CreateClient();

        var view = await client.GetStringAsync("/books?View=shelves");
        Assert.Matches(@">Listening</a> <span class=""muted"">1 book, magic shelf</span>", view);
        Assert.Contains("id=\"new-magic-shelf\"", view);

        var html = await client.GetStringAsync($"/books?Shelf={magic}");
        Assert.Contains("<span class=\"book-title\">An Audiobook</span>", html);
        Assert.DoesNotContain("Ancillary Justice", html);
        Assert.DoesNotContain(">Take off this shelf</button>", html);
        Assert.Contains($"href=\"/Shelves/Edit/{magic}\"", html);
        Assert.Contains("Shelf order (recently added to the library)", WebUtility.HtmlDecode(html));
        // Books are put on the plain shelves only.
        Assert.Contains($"<option value=\"{plain}\">Read next</option>", html);
        Assert.DoesNotContain($"<option value=\"{magic}\">", html);
        var dialog = await client.GetStringAsync("/books/justice?handler=Partial");
        Assert.DoesNotContain($"name=\"shelfIds\" value=\"{magic}\"", dialog);
    }

    [Fact]
    public async Task AMagicShelfsRuleNamingAShelfThatIsGone_SaysSo()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 2);
        var magic = await MagicShelfAsync(fixture, "Not read next", new ShelfRule(ShelfRuleFields.Shelf, ShelfRuleFields.ExcludesAll, ["999"]));

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/books?Shelf={magic}"));

        Assert.Contains("A rule matches no book: A shelf it names was deleted, or is a magic shelf.", html);
        Assert.DoesNotContain("Ancillary Justice", html);
    }

    [Fact]
    public async Task TheEditor_TriesChangesOutUnsaved_AndSaveMakesTheShelf()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 2);
        await SeedBookAsync(fixture, "audio", "An Audiobook", 1, MediaType.Audiobook);
        var client = fixture.CreateClient();

        var empty = await client.GetStringAsync("/Shelves/Edit");
        Assert.Contains("name=\"Rows[1].Field\"", empty);
        Assert.Contains("0 books match.", empty);

        var added = await (await EditorPostAsync(client, "Change", [.. TopGroup, .. RuleLine(1, "title", "contains", "Ancillary"), ("Op", "add-rule:0")]))
            .Content.ReadAsStringAsync();
        Assert.StartsWith("<div id=\"shelf-editor\"", added.TrimStart());
        Assert.Contains("name=\"Rows[2].Field\"", added);
        // The new rule has no value yet, so it matches no book until it has.
        Assert.Contains("0 books match.", added);
        Assert.Contains("A rule isn&#x27;t complete", added);

        var changed = await (await EditorPostAsync(client, "Change", [.. TopGroup, .. RuleLine(1, "media_type", "contains", "Ancillary"), ("Op", "field:1")]))
            .Content.ReadAsStringAsync();
        Assert.Contains("<option value=\"equals\" selected=\"selected\">is</option>", changed);
        Assert.Contains("<option value=\"\">Choose…</option>", changed);

        var preview = await (await EditorPostAsync(client, "Preview", [.. TopGroup, .. RuleLine(1, "media_type", "equals", "Audiobook")])).Content.ReadAsStringAsync();
        Assert.StartsWith("<section id=\"shelf-preview\"", preview.TrimStart());
        Assert.Contains("1 book matches.", preview);
        Assert.Contains("An Audiobook", preview);

        var incomplete = await (await EditorPostAsync(client, "Change", [.. TopGroup, .. RuleLine(1, "title", "contains"), ("Name", "Listening"), ("Op", "save")]))
            .Content.ReadAsStringAsync();
        Assert.Contains("A rule isn&#x27;t complete; it is marked below.", incomplete);

        var saved = await EditorPostAsync(client, "Change", [.. TopGroup, .. RuleLine(1, "media_type", "equals", "Audiobook"), ("Name", "Listening"), ("Op", "save")]);
        using var scope = fixture.CreateScope();
        var shelf = (await scope.ServiceProvider.GetRequiredService<ShelfStore>().ReadAsync()).Shelves.Single();
        Assert.Equal($"/Books?Shelf={shelf.Id}", saved.Headers.GetValues("HX-Redirect").Single());
        Assert.True(shelf.IsMagic);
        Assert.Equal(("Listening", "Audiobook"), (shelf.Name, Assert.IsType<ShelfRule>(Assert.Single(shelf.Rules!.Rules)).Value));
    }

    [Fact]
    public async Task TheEditor_OpensAMagicShelfsRules_AndSendsAPlainShelfToItsPage()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var plain = await ShelfAsync(fixture, "Read next");
        var magic = await MagicShelfAsync(fixture, "Listening", AudiobookRule);
        var client = fixture.CreateNoRedirectClient();

        var html = await client.GetStringAsync($"/Shelves/Edit/{magic}");
        Assert.Contains($"<input type=\"hidden\" name=\"Id\" value=\"{magic}\" />", html);
        Assert.Contains("value=\"Listening\"", html);
        Assert.Contains("<option value=\"Audiobook\" selected=\"selected\">Audiobook</option>", html);

        var response = await client.GetAsync($"/Shelves/Edit/{plain}");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/Books?Shelf={plain}", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Opds_HasAMagicShelf_WithTheEbooksItMatches()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 1);
        await SeedBookAsync(fixture, "dune", "Dune", 1);
        var magic = await MagicShelfAsync(fixture, "Ancillary", new ShelfRule(ShelfRuleFields.Title, ShelfRuleFields.StartsWith, ["Ancillary"]));
        var client = fixture.CreateClient();

        Assert.Contains("<title>Ancillary</title>", await client.GetStringAsync("/opds/shelves"));
        var books = await client.GetStringAsync($"/opds/shelves/books?id={magic}");
        Assert.Contains("<title>Ancillary Justice</title>", books);
        Assert.DoesNotContain("<title>Dune</title>", books);
    }

    [Fact]
    public async Task TheEditor_OffersWhatGrabbedTheBooks_AndNoListFieldWithoutAList()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        await SeedBookAsync(fixture, "justice", "Ancillary Justice", 2);
        await SeedBookAsync(fixture, "sword", "Ancillary Sword", 1);
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            dbContext.Events.Add(new Data.Entities.EventEntity { Kind = Data.Entities.EventKind.Grabbed, TorrentId = "justice", GrabberName = "Manual search", OccurredAt = DateTimeOffset.UtcNow });
            await dbContext.SaveChangesAsync();
        }

        var client = fixture.CreateClient();
        var empty = await client.GetStringAsync("/Shelves/Edit");
        Assert.Contains("<option value=\"published\">First published</option>", empty);
        Assert.DoesNotContain("<option value=\"list\">", empty);

        var html = await (await EditorPostAsync(client, "Change", [.. TopGroup, .. RuleLine(1, "came_from", "includes_any"), ("Op", "field:1")]))
            .Content.ReadAsStringAsync();
        Assert.Contains("value=\"Manual search\" class=\"rule-value\" /> The Search page</label>", html);
        Assert.Contains("value=\"-\" class=\"rule-value\" /> Not grabbed by Fetchshelf</label>", html);

        var preview = await (await EditorPostAsync(client, "Preview", [.. TopGroup, .. RuleLine(1, "came_from", "includes_any", "-")])).Content.ReadAsStringAsync();
        Assert.Contains("1 book matches.", preview);
        Assert.Contains("Ancillary Sword", preview);
    }
}
