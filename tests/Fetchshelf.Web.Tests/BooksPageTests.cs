using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>The Books page, its book dialog, and its covers and downloads, served from real library folders.</summary>
public sealed class BooksPageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-books-page-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Ebooks => Path.Combine(_root, "ebooks");

    private string Audiobooks => Path.Combine(_root, "audiobooks");

    private string Config(string extra = "") => $"""
        mam_id = ""

        [[library]]
        name = "Ebooks"
        category = "ebooks"
        library_dir = "{Ebooks}"

        [[library]]
        name = "Audiobooks"
        category = "audiobooks"
        library_dir = "{Audiobooks}"
        {extra}
        """;

    private const string Opds = "\n[opds]\n";

    /// <summary>Puts a book's files in its library folder and records the torrent the way the Link job would.</summary>
    private async Task SeedAsync(
        FetchshelfWebAppFixture fixture, string hash, string title, MediaType mediaType, string[] files, string author = "Ann Leckie",
        Series? series = null, string? absId = null, DateTimeOffset? createdAt = null, string? description = null, string[]? narrators = null,
        string[]? authors = null, Language language = Language.English)
    {
        var library = mediaType == MediaType.Audiobook ? Audiobooks : Ebooks;
        var folder = Path.Combine(library, author, title);
        foreach (var file in files)
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, $"contents of {file}");
        }

        string? Chosen(params string[] extensions) =>
            files.Select(file => Path.GetExtension(file).TrimStart('.')).FirstOrDefault(extensions.Contains);
        var metadata = OrganizerTestSupport.BuildMetadata(title, authors ?? [author]) with
        {
            MediaType = mediaType,
            Series = series is null ? [] : [series],
            Description = description,
            Narrators = narrators ?? [],
            Language = language,
        };
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        dbContext.Torrents.Add(new TorrentEntity
        {
            Id = hash,
            MamId = 1,
            NormalizedTitleKey = TitleNormalizer.Normalize(title),
            Title = title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
            LibraryPath = folder,
            ChosenAudioExtension = Chosen("m4b", "mp3"),
            ChosenEbookExtension = Chosen("epub", "pdf", "cbr", "cbz"),
            AbsId = absId,
            LinkedFilesJson = JsonSerializer.Serialize(files.Select(file => new LinkedFileRecord(file, new FileInfo(Path.Combine(folder, file)).Length)).ToList()),
        });
        await dbContext.SaveChangesAsync();
    }

    private async Task<FetchshelfWebAppFixture> LibraryAsync(string extra = "")
    {
        var fixture = new FetchshelfWebAppFixture(Config(extra));
        var day = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        await SeedAsync(fixture, "justice", "Ancillary Justice", MediaType.Ebook, ["Ancillary Justice.epub"],
            series: new Series { Name = "Imperial Radch", Entries = [SeriesEntry.ForNumber(1, "1")] }, createdAt: day);
        await SeedAsync(fixture, "sword", "Ancillary Sword", MediaType.Audiobook, ["Ancillary Sword.m4b", "Ancillary Sword.pdf"],
            series: new Series { Name = "Imperial Radch", Entries = [SeriesEntry.ForNumber(2, "2")] }, absId: "li_sword", createdAt: day.AddDays(1),
            description: "<strong>Narrated by Adjoa Andoh</strong><br />The second book.", narrators: ["Adjoa Andoh", "Celeste Ciulla"]);
        await SeedAsync(fixture, "dune", "Dune", MediaType.Audiobook, ["Disc 2/02.mp3", "Disc 1/01.mp3"], author: "Frank Herbert", createdAt: day.AddDays(2));
        return fixture;
    }

    private static async Task<HttpResponseMessage> GetAsync(FetchshelfWebAppFixture fixture, string path, string? login = null, RangeHeaderValue? range = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (login is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(login)));
        }

        request.Headers.Range = range;
        return await fixture.CreateClient().SendAsync(request);
    }

    private static int IndexOf(string html, string text) =>
        html.IndexOf(text, StringComparison.Ordinal) is var index and >= 0 ? index : throw new Xunit.Sdk.XunitException($"'{text}' is not on the page");

    [Fact]
    public async Task BookAndTorrent_LinkToEachOther_AndTheCardsNamesToTheirBooks()
    {
        using var fixture = await LibraryAsync();
        await OrganizerTestSupport.SeedTorrentAsync(fixture, "unlinked", OrganizerTestSupport.BuildMetadata("Unlinked"));
        var client = fixture.CreateClient();

        // Before the catalog has been read, and after.
        var cold = await client.GetStringAsync("/torrents/justice");
        var gallery = WebUtility.HtmlDecode(await client.GetStringAsync("/books"));
        var warm = await client.GetStringAsync("/torrents/justice");
        var unlinked = await client.GetStringAsync("/torrents/unlinked");
        var book = await client.GetStringAsync("/books/justice");

        Assert.Matches("id=\"book-link\" href=\"/books/justice\"", cold);
        Assert.Matches("id=\"book-link\" href=\"/books/justice\"", warm);
        Assert.DoesNotContain("book-link", unlinked);
        Assert.Matches("id=\"mam-link\" href=\"[^\"]*/t/\\d+\"", book);
        Assert.Matches("<span class=\"book-author muted\">\\s*<a href=\"/[Bb]ooks\\?Author=Ann(%20|\\+)Leckie\">Ann Leckie</a>", gallery);
        Assert.Matches("<span class=\"book-series muted\"><a href=\"/[Bb]ooks\\?Series=Imperial(%20|\\+)Radch\">Imperial Radch #2</a>", gallery);
    }

    [Fact]
    public async Task RecentlyAdded_ListsEveryBook_NewestFirst_AndTheMediaTypeFilterNarrowsIt()
    {
        using var fixture = await LibraryAsync();
        await SeedAsync(fixture, "comic", "Lantern Comics 1", MediaType.ComicBook, ["Lantern Comics 1.pdf"], author: "Ann Artist");
        var client = fixture.CreateClient();

        var all = await client.GetStringAsync("/books");
        var audiobooks = await client.GetStringAsync("/books?MediaType=Audiobook");
        var ebooks = await client.GetStringAsync("/books?MediaType=Ebook");
        var comics = await client.GetStringAsync("/books?MediaType=ComicBook");

        Assert.True(IndexOf(all, "Dune") < IndexOf(all, "Ancillary Sword"));
        Assert.True(IndexOf(all, "Ancillary Sword") < IndexOf(all, "Ancillary Justice"));
        Assert.Contains("Imperial Radch #2", all);
        Assert.Contains("M4B", all);
        // Only the media types the library has, in MAM's order, with MAM's names.
        var filter = all[IndexOf(all, "name=\"MediaType\"")..];
        filter = filter[..IndexOf(filter, "</select>")];
        Assert.Equal(
            ["Any media type", "Audiobook", "Ebook", "Comic book"],
            System.Text.RegularExpressions.Regex.Matches(filter, "<option[^>]*>([^<]+)</option>").Select(m => m.Groups[1].Value));
        Assert.Contains("<option value=\"Audiobook\" selected=\"selected\">Audiobook</option>", audiobooks);
        Assert.Contains("Ancillary Sword", audiobooks);
        Assert.Contains("Dune", audiobooks);
        Assert.DoesNotContain("Ancillary Justice", audiobooks);
        // An audiobook with a companion PDF is an audiobook, not an ebook.
        Assert.Contains("Ancillary Justice", ebooks);
        Assert.DoesNotContain("Ancillary Sword", ebooks);
        Assert.DoesNotContain("Lantern Comics 1", ebooks);
        Assert.Contains("Lantern Comics 1", comics);
        Assert.DoesNotContain("Ancillary Justice", comics);
    }

    [Fact]
    public async Task NothingMatchingTheFilters_OffersToClearThem_AndEveryBook()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books?Author=Frank%20Herbert&MediaType=ComicBook"));
        var searched = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books?Q=nothing-like-this"));

        Assert.Contains("No books match the filters.", html);
        Assert.Matches("<a id=\"empty-clear-filters\" href=\"/Books\\?Author=Frank%20Herbert&PageSize=25\">Clear filters</a>", html);
        Assert.Matches("<a id=\"show-every-book\" href=\"/Books\\?PageSize=25\">Show every book</a>", html);
        Assert.Matches("<a id=\"empty-clear-filters\" href=\"/Books\\?PageSize=25\">Clear the search</a>", searched);
        // Beside the filters, which typing in the box swaps in anew, so its link has the text typed.
        var filters = html[IndexOf(html, "id=\"books-filters\"")..IndexOf(html, "id=\"books-filter-line\"")];
        Assert.Contains("id=\"clear-filters\"", filters);
    }

    [Fact]
    public async Task TheLanguageFilter_IsOfferedOnlyWhenTheBooksShownAreInMoreThanOneLanguage_AndNarrowsThem()
    {
        using var fixture = await LibraryAsync();
        await SeedAsync(fixture, "saga", "Lantern Saga", MediaType.Ebook, ["Lantern Saga.epub"], author: "Ada Quill", language: Language.Danish);
        var client = fixture.CreateClient();

        var all = await client.GetStringAsync("/books");
        var danish = await client.GetStringAsync("/books?Language=Danish");
        var audiobooks = await client.GetStringAsync("/books?MediaType=Audiobook");
        var herbert = await client.GetStringAsync("/books?Author=Frank%20Herbert");

        // The languages of the books shown, A-Z by name.
        var filter = all[IndexOf(all, "name=\"Language\"")..];
        filter = filter[..IndexOf(filter, "</select>")];
        Assert.Equal(
            ["Any language", "Danish", "English"],
            System.Text.RegularExpressions.Regex.Matches(filter, "<option[^>]*>([^<]+)</option>").Select(m => m.Groups[1].Value));
        Assert.Contains("<option value=\"Danish\" selected=\"selected\">Danish</option>", danish);
        Assert.Contains("Lantern Saga", danish);
        Assert.DoesNotContain("Dune", danish);
        Assert.DoesNotContain("Ancillary Justice", danish);
        // The Danish book is an ebook: the audiobooks are all English, and so is one author's shelf.
        Assert.DoesNotContain("name=\"Language\"", audiobooks);
        Assert.DoesNotContain("name=\"Language\"", herbert);
        // A chosen language stays offered, so it can be undone, even when only its books are left.
        var danishAudiobooks = await client.GetStringAsync("/books?Language=Danish&MediaType=Audiobook");
        Assert.Contains("<option value=\"Danish\" selected=\"selected\">Danish</option>", danishAudiobooks);
        Assert.Contains("Language=Danish", await client.GetStringAsync("/books?Language=Danish&PageSize=1"));
    }

    [Theory]
    [InlineData("audiobooks", "Dune", "Ancillary Justice")]
    [InlineData("ebooks", "Ancillary Justice", "Dune")]
    public async Task TheFormatFilterOfOldAddresses_ShowsTheirMediaType(string format, string shown, string notShown)
    {
        using var fixture = await LibraryAsync();

        var html = await fixture.CreateClient().GetStringAsync($"/books?Format={format}");

        Assert.Contains(shown, html);
        Assert.DoesNotContain(notShown, html);
    }

    [Fact]
    public async Task SeriesView_HidesSeriesWithOneBook_UntilShown_AndSortsByNameOrSize()
    {
        using var fixture = await LibraryAsync();
        await SeedAsync(fixture, "children", "Children of Dune", MediaType.Ebook, ["Children of Dune.epub"], author: "Frank Herbert",
            series: new Series { Name = "Dune", Entries = [SeriesEntry.ForNumber(3, "3")] });
        foreach (var number in new[] { 1, 2, 3 })
        {
            await SeedAsync(fixture, $"lantern{number}", $"A Lantern Book {number}", MediaType.Ebook, [$"A Lantern Book {number}.epub"], author: "Ann Artist",
                series: new Series { Name = "A Lantern", Entries = [SeriesEntry.ForNumber(number, $"{number}")] });
        }

        var client = fixture.CreateClient();

        var hidden = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books?View=series"));
        var shown = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books?View=series&Singles=show"));
        var bySize = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books?View=series&Sort=size"));

        Assert.DoesNotContain("Dune</a>", hidden);
        Assert.Contains("1 series with one book are hidden.", hidden);
        Assert.Matches(@"id=""series-singles"" href=""/Books\?View=series[^""]*&Singles=show""", hidden);
        Assert.Contains("Dune</a> <span class=\"muted\">1 book<", shown);
        Assert.Contains(">Hide series with one book</a>", shown);
        Assert.True(IndexOf(hidden, "A Lantern</a>") < IndexOf(hidden, "Imperial Radch</a>"));
        Assert.True(IndexOf(bySize, "A Lantern</a>") < IndexOf(bySize, "Imperial Radch</a>")); // 3 books before 2
        Assert.Contains("<strong>Most books</strong>", bySize);
        Assert.Contains("id=\"series-sort-size\"", hidden);
    }

    [Fact]
    public async Task AuthorsView_SortsByNameOrMostBooks()
    {
        using var fixture = await LibraryAsync();
        await SeedAsync(fixture, "chapterhouse", "Chapterhouse", MediaType.Ebook, ["Chapterhouse.epub"], author: "Aaron Alder");
        var client = fixture.CreateClient();

        var byName = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books?View=authors"));
        var bySize = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books?View=authors&Sort=size"));

        Assert.True(IndexOf(byName, "Aaron Alder</a>") < IndexOf(byName, "Ann Leckie</a>"));
        Assert.True(IndexOf(bySize, "Ann Leckie</a>") < IndexOf(bySize, "Aaron Alder</a>")); // 2 books before 1
        Assert.Contains("id=\"authors-sort-size\"", byName);
        Assert.Contains("<strong>Most books</strong>", bySize);
        Assert.Matches(@"id=""authors-sort-name"" href=""/Books\?View=authors[^""]*""", bySize);
    }

    [Fact]
    public async Task NarratorsView_SortsByNameOrMostBooks()
    {
        using var fixture = await LibraryAsync();
        await SeedAsync(fixture, "dusk1", "Dusk 1", MediaType.Audiobook, ["Dusk 1.m4b"], narrators: ["Zoe Reader"]);
        await SeedAsync(fixture, "dusk2", "Dusk 2", MediaType.Audiobook, ["Dusk 2.m4b"], narrators: ["Zoe Reader"]);
        await SeedAsync(fixture, "tide", "Tide Songs", MediaType.Audiobook, ["Tide Songs.m4b"], narrators: ["Adam Voice"]);
        var client = fixture.CreateClient();

        var byName = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books?View=narrators"));
        var bySize = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books?View=narrators&Sort=size"));

        Assert.True(IndexOf(byName, "Adam Voice</a>") < IndexOf(byName, "Zoe Reader</a>"));
        Assert.True(IndexOf(bySize, "Zoe Reader</a>") < IndexOf(bySize, "Adam Voice</a>")); // 2 books before 1
        Assert.Contains("id=\"narrators-sort-size\"", byName);
        Assert.Matches(@"id=""narrators-sort-name"" href=""/Books\?View=narrators[^""]*""", bySize);
    }

    [Fact]
    public async Task AuthorsAndSeries_ListTheirNames_AndLeadToTheirBooks()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();

        var authors = await client.GetStringAsync("/books?View=authors");
        var oneAuthor = await client.GetStringAsync("/books?Author=Frank%20Herbert");
        var series = await client.GetStringAsync("/books?View=series");
        var oneSeries = await client.GetStringAsync("/books?Series=Imperial%20Radch");

        Assert.Contains("Ann Leckie</a> <span class=\"muted\">2 books", authors);
        Assert.Contains("Frank Herbert</a> <span class=\"muted\">1 book<", authors);
        Assert.Contains("Dune", oneAuthor);
        Assert.DoesNotContain("Ancillary", oneAuthor);
        // An author's books are under Authors along the top.
        Assert.Contains("id=\"view-authors\" class=\"book-view current\"", oneAuthor);
        Assert.Contains("<h3 id=\"books-heading\">Frank Herbert</h3>", oneAuthor);
        Assert.Contains("Imperial Radch</a> <span class=\"muted\">2 books", series);
        Assert.True(IndexOf(oneSeries, "Ancillary Justice") < IndexOf(oneSeries, "Ancillary Sword"));
        Assert.Contains("id=\"series-page-link\" href=\"/Series?Q=Imperial%20Radch&amp;Show=all\"", oneSeries);
        Assert.Contains("id=\"view-series\" class=\"book-view current\"", oneSeries);
        Assert.DoesNotContain("single-column", authors);
    }

    [Fact]
    public async Task Narrators_ListTheirNames_AndLeadToTheirBooks_ShownOnlyWhenABookHasOne()
    {
        using var fixture = await LibraryAsync();
        using var withoutNarrators = new FetchshelfWebAppFixture(Config());
        await SeedAsync(withoutNarrators, "justice", "Ancillary Justice", MediaType.Ebook, ["Ancillary Justice.epub"]);
        var client = fixture.CreateClient();

        var narrators = await client.GetStringAsync("/books?View=narrators");
        var filtered = await client.GetStringAsync("/books?View=narrators&Q=celeste");
        var oneNarrator = await client.GetStringAsync("/books?Narrator=Adjoa%20Andoh");
        var none = await withoutNarrators.CreateClient().GetStringAsync("/books");

        Assert.Contains("href=\"/Books?PageSize=25&amp;Narrator=Adjoa%20Andoh\">Adjoa Andoh</a> <span class=\"muted\">1 book<", narrators);
        Assert.Contains("placeholder=\"Filter narrators\"", narrators);
        Assert.Contains(">Celeste Ciulla</a>", filtered);
        Assert.DoesNotContain(">Adjoa Andoh</a>", filtered);
        Assert.Contains("<span class=\"book-title\">Ancillary Sword</span>", oneNarrator);
        Assert.DoesNotContain("<span class=\"book-title\">Dune</span>", oneNarrator);
        Assert.Contains("<h3 id=\"books-heading\">Adjoa Andoh</h3>", oneNarrator);
        Assert.Contains("id=\"view-narrators\" class=\"book-view current\"", oneNarrator);
        Assert.Contains("<option value=\"\" data-dir=\"\" selected=\"selected\">Series order</option>", oneNarrator);
        Assert.Contains("<input type=\"hidden\" name=\"Narrator\" value=\"Adjoa Andoh\" />", oneNarrator);
        Assert.DoesNotContain("id=\"view-narrators\"", none);
    }

    [Fact]
    public async Task Libraries_ListTheLibrariesWithBooks_AndLeadToTheirBooks_ShownOnlyWithMoreThanOne()
    {
        using var fixture = await LibraryAsync();
        using var oneLibrary = new FetchshelfWebAppFixture(Config());
        await SeedAsync(oneLibrary, "justice", "Ancillary Justice", MediaType.Ebook, ["Ancillary Justice.epub"]);
        var client = fixture.CreateClient();

        var libraries = await client.GetStringAsync("/books?View=libraries");
        var filtered = await client.GetStringAsync("/books?View=libraries&Q=audio");
        var audiobooks = await client.GetStringAsync("/books?Library=1");
        var unknown = await client.GetStringAsync("/books?Library=nine");
        var single = await oneLibrary.CreateClient().GetStringAsync("/books");

        Assert.Contains("class=\"book-groups single-column\"", libraries);
        Assert.True(IndexOf(libraries, "Audiobooks</a>") < IndexOf(libraries, "Ebooks</a>"));
        Assert.Contains("href=\"/Books?PageSize=25&amp;Library=1\">Audiobooks</a> <span class=\"muted\">2 books", libraries);
        Assert.Contains("Ebooks</a> <span class=\"muted\">1 book<", libraries);
        Assert.Contains("placeholder=\"Filter libraries\"", libraries);
        Assert.DoesNotContain("Ebooks</a>", filtered);
        Assert.Contains("<h3 id=\"books-heading\">Audiobooks</h3>", audiobooks);
        Assert.Contains("id=\"view-libraries\" class=\"book-view current\"", audiobooks);
        Assert.Contains("<span class=\"book-title\">Dune</span>", audiobooks);
        Assert.DoesNotContain("<span class=\"book-title\">Ancillary Justice</span>", audiobooks);
        Assert.Contains("<input type=\"hidden\" name=\"Library\" value=\"1\" />", audiobooks);
        Assert.Contains("id=\"no-books-message\"", unknown);
        Assert.DoesNotContain("id=\"view-libraries\"", single);
    }

    [Fact]
    public async Task TheViewsAlongTheTop_AllBooksFirstAndCurrentByDefault()
    {
        using var fixture = await LibraryAsync();

        var html = await fixture.CreateClient().GetStringAsync("/books");

        var views = html[IndexOf(html, "class=\"book-views\"")..];
        views = views[..IndexOf(views, "</nav>")];
        Assert.Equal(
            ["All books", "Authors", "Narrators", "Series", "Libraries", "Shelves"],
            System.Text.RegularExpressions.Regex.Matches(views, "<a [^>]*>([^<]+)</a>").Select(m => m.Groups[1].Value));
        Assert.Contains("id=\"view-all\" class=\"book-view current\"", views);
        // A view starts afresh, keeping only the page size.
        Assert.Contains("id=\"view-authors\" class=\"book-view\" href=\"/Books?PageSize=25&amp;View=authors\"", views);
    }

    [Fact]
    public async Task ABookWithMoreThanThreeAuthors_ShowsThreeOnItsCard_AndMoreOpensTheBookLikeItsCover()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());
        string[] five = ["Ann Leckie", "Martha Wells", "Becky Chambers", "Yoon Ha Lee", "Aliette de Bodard"];
        await SeedAsync(fixture, "anthology", "Starships", MediaType.Ebook, ["Starships.epub"], authors: five);
        await SeedAsync(fixture, "trio", "Three Hands", MediaType.Ebook, ["Three Hands.epub"], authors: five[..3]);
        var client = fixture.CreateClient();

        var page = await client.GetStringAsync("/books");
        var dialog = await client.GetStringAsync("/books/anthology?handler=Partial");

        var start = IndexOf(page, "hx-get=\"/books/anthology?handler=Partial\"");
        var card = page[start..page.IndexOf("</li>", start, StringComparison.Ordinal)];
        Assert.Matches(">Ann Leckie</a>, <a [^>]*>Martha Wells</a>, <a [^>]*>Becky Chambers</a> <a class=\"authors-more\"", card);
        Assert.DoesNotContain("Yoon Ha Lee", card[..IndexOf(card, "authors-more")]);
        // "... more" asks for the same book dialog as the cover, and that lists every author.
        Assert.Equal(2, card.Split("hx-get=\"/books/anthology?handler=Partial\"").Length - 1);
        Assert.Contains(">... more</a>", card);
        Assert.All(five, author => Assert.Contains($">{author}</a>", dialog));
        // A comma straight after each author, with no space before it.
        Assert.Contains("Ann Leckie</a>, <a", dialog);
        Assert.Contains("Yoon Ha Lee</a>, <a", dialog);
        // Three authors fit on the card: no "... more".
        Assert.Equal(1, page.Split("class=\"authors-more\"").Length - 1);
        Assert.Matches(">Ann Leckie</a>, <a [^>]*>Martha Wells</a>, <a [^>]*>Becky Chambers</a></span>", page);
    }

    private const string Follow = "\n[follow]\ncategory = \"audiobooks\"\n\n[[follow.grab]]\ncost = \"free\"\n";

    [Fact]
    public async Task WithFollow_ABooksSeriesAndAuthors_CanBeFollowed_AndFollowingComesBackToThePageThatOpenedTheDialog()
    {
        using var fixture = new FetchshelfWebAppFixture(Config(Follow));
        await SeedAsync(fixture, "ancillary", "Ancillary Justice", MediaType.Ebook, ["Ancillary Justice.epub"],
            series: SeriesParser.Parse("Imperial Radch", "1"), authors: ["Ann Leckie", "Martha Wells"]);
        var client = fixture.CreateClient();

        var page = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books/ancillary"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/books/ancillary?handler=Partial");
        request.Headers.Add("HX-Request", "true");
        request.Headers.Add("HX-Current-URL", "http://localhost/books?Author=Ann%20Leckie&Page=2");
        var dialog = System.Net.WebUtility.HtmlDecode(await (await client.SendAsync(request)).Content.ReadAsStringAsync());

        // A browser ends a <p> where a <form> starts, which would spill the buttons out of the details' grid.
        Assert.Contains("<div id=\"follow-buttons\">", page);
        Assert.Contains(">Follow Imperial Radch</button>", page);
        Assert.Contains(">Follow Ann Leckie</button>", page);
        Assert.Contains(">Follow Martha Wells</button>", page);
        Assert.Contains("name=\"key\" value=\"annleckie\"", page);
        // On the book's own page, following comes back to it; in the dialog, to the Books page as it was.
        Assert.Contains("name=\"returnUrl\" value=\"/books/ancillary\"", page);
        Assert.Contains("name=\"returnUrl\" value=\"/books?Author=Ann%20Leckie&Page=2\"", dialog);

        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            dbContext.Follows.Add(new FollowEntity { Kind = FollowKind.Author, NameKey = "annleckie", DisplayName = "Ann Leckie", Mode = FollowMode.Watch, CreatedAt = DateTimeOffset.UtcNow });
            await dbContext.SaveChangesAsync();
        }

        var after = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books/ancillary"));
        Assert.Contains(">Following Ann Leckie</a>", after);
        Assert.DoesNotContain(">Follow Ann Leckie</button>", after);
        Assert.Contains(">Follow Martha Wells</button>", after);
    }

    [Fact]
    public async Task WithoutFollow_ABookHasNoFollowButtons()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());
        await SeedAsync(fixture, "ancillary", "Ancillary Justice", MediaType.Ebook, ["Ancillary Justice.epub"], series: SeriesParser.Parse("Imperial Radch", "1"));
        var client = fixture.CreateClient();

        Assert.DoesNotContain("follow-buttons", await client.GetStringAsync("/books/ancillary"));
    }

    [Fact]
    public async Task TheFilterBox_FindsBooksByTitleOrAuthor_InTheViewShown()
    {
        using var fixture = await LibraryAsync();
        await SeedAsync(fixture, "herbert-title", "The Herbert Papers", MediaType.Ebook, ["The Herbert Papers.epub"], author: "Ann Writer");
        var client = fixture.CreateClient();

        var byAuthor = await client.GetStringAsync("/books?Q=herbert");
        var byTitleAndAuthor = await client.GetStringAsync("/books?Q=sword%20leckie");
        var bySeriesName = await client.GetStringAsync("/books?Q=radch");
        var inAnAuthor = await client.GetStringAsync("/books?Author=Ann%20Leckie&Q=justice");

        // Frank Herbert's book by its author, and a title with the name.
        Assert.Contains("<span class=\"book-title\">Dune</span>", byAuthor);
        Assert.Contains("<span class=\"book-title\">The Herbert Papers</span>", byAuthor);
        Assert.DoesNotContain("<span class=\"book-title\">Ancillary Justice</span>", byAuthor);
        // The words may be split between the title and an author.
        Assert.Contains("<span class=\"book-title\">Ancillary Sword</span>", byTitleAndAuthor);
        Assert.DoesNotContain("<span class=\"book-title\">Ancillary Justice</span>", byTitleAndAuthor);
        // A series' name isn't looked in.
        Assert.Contains("id=\"no-books-message\"", bySeriesName);
        Assert.Contains("<span class=\"book-title\">Ancillary Justice</span>", inAnAuthor);
        Assert.DoesNotContain("<span class=\"book-title\">Ancillary Sword</span>", inAnAuthor);
        Assert.Contains("<input type=\"hidden\" name=\"Author\" value=\"Ann Leckie\" />", inAnAuthor);
        Assert.Contains("placeholder=\"Filter by title or author\"", byAuthor);
        Assert.Contains("hx-trigger=\"input changed delay:300ms\"", byAuthor);
    }

    [Fact]
    public async Task Sort_RecentByDefault_TitleOnChoice_AndAViewsOwnOrderFirst()
    {
        using var fixture = await LibraryAsync();
        var day = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        await SeedAsync(fixture, "mercy", "Ancillary Mercy", MediaType.Ebook, ["Ancillary Mercy.epub"],
            series: new Series { Name = "Imperial Radch", Entries = [SeriesEntry.ForNumber(3, "3")] }, createdAt: day.AddDays(-1));
        var client = fixture.CreateClient();

        var recent = await client.GetStringAsync("/books");
        var byTitle = await client.GetStringAsync("/books?Sort=title");
        var series = await client.GetStringAsync("/books?Series=Imperial%20Radch");
        var seriesRecent = await client.GetStringAsync("/books?Series=Imperial%20Radch&Sort=recent");

        static int At(string html, string title) => IndexOf(html, $"<span class=\"book-title\">{title}</span>");
        Assert.True(At(recent, "Dune") < At(recent, "Ancillary Sword"));
        Assert.True(At(recent, "Ancillary Justice") < At(recent, "Ancillary Mercy"));
        Assert.True(At(byTitle, "Ancillary Justice") < At(byTitle, "Ancillary Mercy"));
        Assert.True(At(byTitle, "Ancillary Mercy") < At(byTitle, "Ancillary Sword"));
        Assert.True(At(byTitle, "Ancillary Sword") < At(byTitle, "Dune"));
        Assert.True(At(series, "Ancillary Justice") < At(series, "Ancillary Sword"));
        Assert.True(At(series, "Ancillary Sword") < At(series, "Ancillary Mercy"));
        Assert.True(At(seriesRecent, "Ancillary Sword") < At(seriesRecent, "Ancillary Justice"));
        Assert.True(At(seriesRecent, "Ancillary Justice") < At(seriesRecent, "Ancillary Mercy"));

        static IEnumerable<string> Options(string html)
        {
            var select = html[IndexOf(html, "name=\"Sort\"")..];
            select = select[..IndexOf(select, "</select>")];
            return System.Text.RegularExpressions.Regex.Matches(select, "<option[^>]*>([^<]+)</option>").Select(m => m.Groups[1].Value);
        }

        Assert.Equal(["Recent", "Title", "Published, oldest first", "Published, newest first"], Options(recent));
        Assert.Equal(["Series order", "Recent", "Title", "Published, oldest first", "Published, newest first"], Options(series));
        Assert.Contains("<option value=\"title\" data-dir=\"\" selected=\"selected\">Title</option>", byTitle);
        // The pager keeps the sort, and page 2 goes on from page 1.
        var pageOne = await client.GetStringAsync("/books?Sort=title&PageSize=2");
        var pageTwo = await client.GetStringAsync("/books?Sort=title&PageSize=2&PageNumber=2");
        Assert.Matches("id=\"pager-next\"[^>]*href=\"[^\"]*Sort=title", pageOne);
        Assert.Contains("<span class=\"book-title\">Ancillary Mercy</span>", pageOne);
        Assert.Contains("<span class=\"book-title\">Ancillary Sword</span>", pageTwo);
        Assert.Contains("<span class=\"book-title\">Dune</span>", pageTwo);
    }

    [Fact]
    public async Task AuthorsAndSeriesViews_TheBoxFiltersTheList()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();

        var authors = await client.GetStringAsync("/books?View=authors&Q=herb");
        var noAuthor = await client.GetStringAsync("/books?View=authors&Q=nobody");
        var series = await client.GetStringAsync("/books?View=series&Q=radch");

        Assert.Contains("placeholder=\"Filter authors\"", authors);
        Assert.Contains("hx-trigger=\"input changed delay:300ms\"", authors);
        Assert.Contains(">Frank Herbert</a>", authors);
        Assert.DoesNotContain(">Ann Leckie</a>", authors);
        // The Authors view stays the current one.
        Assert.Contains("id=\"view-authors\" class=\"book-view current\"", authors);
        Assert.Contains("No author matches.", noAuthor);
        Assert.Contains("placeholder=\"Filter series\"", series);
        Assert.Contains(">Imperial Radch</a>", series);
        // The media type and genre filters are for books, not for the lists of names.
        Assert.DoesNotContain("id=\"books-filters\"", authors);
    }

    [Fact]
    public async Task EmptyLibrary_SaysSo()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());

        var html = await fixture.CreateClient().GetStringAsync("/books");

        Assert.Contains("No books yet.", html);
    }

    [Fact]
    public async Task Detail_LinksToAudiobookshelfOnlyForAMatchedBook_AndAlwaysToTheTorrent()
    {
        using var fixture = await LibraryAsync("\n[audiobookshelf]\nurl = \"http://abs.local:13378/\"\ntoken = \"t\"\ninterval = 0\n");
        var client = fixture.CreateClient();

        var matched = await client.GetStringAsync("/books/sword?handler=Partial");
        var notMatched = await client.GetStringAsync("/books/justice");

        Assert.Contains("href=\"http://abs.local:13378/audiobookshelf/item/li_sword\"", matched);
        Assert.Contains("id=\"torrent-link\" href=\"/torrents/sword\"", matched);
        Assert.Contains(">Torrent details</a>", matched);
        Assert.DoesNotContain("<html", matched);
        Assert.Contains("id=\"book-description\" class=\"hit-description\">Narrated by Adjoa Andoh", matched);
        Assert.DoesNotContain("&lt;strong&gt;", matched);
        Assert.Contains("id=\"book-narrators\"><a href=\"/Books?Narrator=Adjoa%20Andoh\">Adjoa Andoh</a>, <a href=\"/Books?Narrator=Celeste%20Ciulla\">Celeste Ciulla</a></span>", matched);
        Assert.DoesNotContain("id=\"book-narrators\"", notMatched);
        Assert.DoesNotContain("id=\"abs-link\"", notMatched);
        Assert.Contains("<html", notMatched);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(fixture, "/books/no-such-book")).StatusCode);
    }

    [Fact]
    public async Task Detail_LinksToHardcoverOnlyForABookFoundThere()
    {
        using var fixture = await LibraryAsync(string.Empty);
        var client = fixture.CreateClient();
        Assert.DoesNotContain("id=\"hardcover-link\"", await client.GetStringAsync("/books/sword"));

        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            dbContext.BookLookups.Add(new BookLookupEntity
            {
                TorrentId = "sword",
                Source = BookLookup.Hardcover,
                Url = "https://hardcover.app/books/ancillary-sword",
                CheckedAt = DateTimeOffset.UtcNow,
            });
            dbContext.BookLookups.Add(new BookLookupEntity
            {
                TorrentId = "justice",
                Source = BookLookup.OpenLibrary,
                Url = "https://openlibrary.org/works/OL1W",
                CheckedAt = DateTimeOffset.UtcNow,
            });
            await dbContext.SaveChangesAsync();
        }

        var found = await client.GetStringAsync("/books/sword?handler=Partial");
        Assert.Contains("id=\"hardcover-link\" href=\"https://hardcover.app/books/ancillary-sword\" target=\"_blank\" rel=\"noreferrer\">Open on Hardcover</a>", found);
        Assert.True(found.IndexOf("id=\"torrent-link\"", StringComparison.Ordinal) < found.IndexOf("id=\"hardcover-link\"", StringComparison.Ordinal));
        Assert.DoesNotContain("id=\"hardcover-link\"", await client.GetStringAsync("/books/justice"));
    }

    [Fact]
    public async Task EachFileDownloads_WithRangesAndAReadableName_WithoutAnOpdsSection()
    {
        using var fixture = await LibraryAsync();

        var detail = await fixture.CreateClient().GetStringAsync("/books/dune");
        using var part = await GetAsync(fixture, "/books/dune/audio/1");
        using var range = await GetAsync(fixture, "/books/sword/audio/0", range: new RangeHeaderValue(0, 7));
        using var pdf = await GetAsync(fixture, "/books/sword/ebook/0");
        using var pastTheEnd = await GetAsync(fixture, "/books/dune/audio/2");

        Assert.True(IndexOf(detail, "/books/dune/audio/0\" download>Disc 1/01.mp3") < IndexOf(detail, "/books/dune/audio/1\" download>Disc 2/02.mp3"));
        Assert.Equal("contents of Disc 2/02.mp3", await part.Content.ReadAsStringAsync());
        Assert.Equal("audio/mpeg", part.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Dune - Frank Herbert (2).mp3", part.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal("contents", await range.Content.ReadAsStringAsync());
        Assert.Equal("audio/mp4", range.Content.Headers.ContentType?.MediaType);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, pastTheEnd.StatusCode);
    }

    [Fact]
    public async Task Cbr_OffersACbzDownload_TurnedFromRarIntoAZip_WithItsLength()
    {
        using var fixture = await LibraryAsync(Opds);
        await SeedAsync(fixture, "saga", "Saga 001", MediaType.ComicBook, ["Saga 001.cbr"], author: "Ada Quill");
        await SeedAsync(fixture, "nightfall", "Nightfall 001", MediaType.ComicBook, ["Nightfall 001.cbz"], author: "Ada Quill");
        var folder = Path.Combine(Ebooks, "Ada Quill", "Saga 001");
        TestRar.Write(folder, "Saga 001.cbr", ("page001.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 1, 2]), ("page002.jpg", [0xFF, 0xD8, 0xFF, 0xE0, 3]));
        var client = fixture.CreateClient();

        var detail = await client.GetStringAsync("/books/saga");
        var cbzDetail = await client.GetStringAsync("/books/nightfall");
        using var original = await GetAsync(fixture, "/books/saga/ebook/0");
        using var cbz = await GetAsync(fixture, "/books/saga/ebook/0/cbz");
        using var opds = await GetAsync(fixture, "/opds/books/saga/files/0");
        using var notAComic = await GetAsync(fixture, "/books/sword/ebook/0/cbz");

        Assert.Contains("href=\"/books/saga/ebook/0/cbz\" download", detail);
        Assert.DoesNotContain("/cbz\"", cbzDetail);
        Assert.Equal("application/vnd.comicbook-rar", original.Content.Headers.ContentType?.MediaType);
        Assert.Equal("application/vnd.comicbook+zip", cbz.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Saga 001 - Ada Quill.cbz", cbz.Content.Headers.ContentDisposition?.FileNameStar);
        var bytes = await cbz.Content.ReadAsByteArrayAsync();
        Assert.Equal(bytes.Length, cbz.Content.Headers.ContentLength);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.Equal(["page001.jpg", "page002.jpg"], zip.Entries.Select(entry => entry.FullName));
        Assert.Equal(bytes, await opds.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, notAComic.StatusCode);
    }

    [Fact]
    public async Task CbrThatIsReallyAZip_IsSentAsItIs_AsACbz()
    {
        using var fixture = await LibraryAsync();
        await SeedAsync(fixture, "tide", "Tide Songs", MediaType.ComicBook, ["Tide Songs.cbr"], author: "Ada Quill");
        var path = Path.Combine(Ebooks, "Ada Quill", "Tide Songs", "Tide Songs.cbr");
        File.Delete(path);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry("page001.jpg");
        }

        using var cbz = await GetAsync(fixture, "/books/tide/ebook/0/cbz");

        Assert.Equal("application/vnd.comicbook+zip", cbz.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Tide Songs - Ada Quill.cbz", cbz.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(await File.ReadAllBytesAsync(path), await cbz.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task RarThatCantBeAZip_IsSentAsItIs()
    {
        using var fixture = await LibraryAsync();
        await SeedAsync(fixture, "dusk", "Dusk", MediaType.ComicBook, ["Dusk.cbr"], author: "Ada Quill");
        var path = Path.Combine(Ebooks, "Ada Quill", "Dusk", "Dusk.cbr");
        await File.WriteAllBytesAsync(path, [.. "Rar!\x1a\x07\x00"u8.ToArray(), 1, 2, 3]);

        using var response = await GetAsync(fixture, "/books/dusk/ebook/0/cbz");

        Assert.Equal("application/vnd.comicbook-rar", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Dusk - Ada Quill.cbr", response.Content.Headers.ContentDisposition?.FileNameStar);
    }

    [Fact]
    public async Task Download_StoredPathOutsideTheBookFolder_IsRefused()
    {
        using var fixture = await LibraryAsync();
        await File.WriteAllTextAsync(Path.Combine(_root, "secret.mp3"), "secret");
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            var dune = await dbContext.Torrents.FindAsync("dune");
            dune!.LinkedFilesJson = JsonSerializer.Serialize(new List<LinkedFileRecord> { new("../../../secret.mp3", 6) });
            await dbContext.SaveChangesAsync();
        }

        using var response = await GetAsync(fixture, "/books/dune/audio/0");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task OpdsLogin_IsTheCatalogsAlone_ThePagesDownloadsDontAskForIt()
    {
        using var fixture = await LibraryAsync(Opds + "username = \"reader\"\npassword = \"s3cret\"\n");

        using var download = await GetAsync(fixture, "/books/sword/audio/0");
        using var zip = await GetAsync(fixture, "/books/dune/audio.zip");
        using var catalog = await GetAsync(fixture, "/opds");

        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(HttpStatusCode.OK, zip.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, catalog.StatusCode);
    }

    [Fact]
    public async Task Menu_HasBooksFirstInTheLibraryMenu()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());

        var html = await fixture.CreateClient().GetStringAsync("/books");

        Assert.True(IndexOf(html, "href=\"/Books\"") < IndexOf(html, "href=\"/Series\""));
    }

    [Fact]
    public async Task AudioZip_HoldsExactlyThePlacedAudioFiles_InTheirDiscFolders_Uncompressed()
    {
        using var fixture = await LibraryAsync();
        await File.WriteAllTextAsync(Path.Combine(Audiobooks, "Frank Herbert", "Dune", "cover.jpg"), "not placed by the Link job");

        using var response = await GetAsync(fixture, "/books/dune/audio.zip");
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(), ZipArchiveMode.Read);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Dune - Frank Herbert.zip", response.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(["Disc 1/01.mp3", "Disc 2/02.mp3"], zip.Entries.Select(entry => entry.FullName));
        Assert.All(zip.Entries, entry => Assert.Equal(entry.Length, entry.CompressedLength));
        using var reader = new StreamReader(zip.Entries[1].Open());
        Assert.Equal("contents of Disc 2/02.mp3", await reader.ReadToEndAsync());
    }

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];

    private static async Task<HttpResponseMessage> UploadCoverAsync(HttpClient client, string id, byte[] image, string fileName)
    {
        var page = await client.GetStringAsync($"/books/{id}");
        var token = System.Text.RegularExpressions.Regex.Match(page, @"name=""__RequestVerificationToken""[^>]*value=""([^""]*)""").Groups[1].Value;
        using var form = new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { new ByteArrayContent(image), "cover", fileName },
        };
        return await client.PostAsync($"/books/{id}?handler=Cover", form);
    }

    [Fact]
    public async Task UploadCover_WritesItIntoTheBooksFolder_AndTheCoverShowsAtOnce()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(fixture, "/books/justice/cover")).StatusCode);

        using var upload = await UploadCoverAsync(client, "justice", Jpeg, "front.jpeg");

        // Back on the book's page, as the client follows the redirect.
        Assert.Equal("/books/justice", upload.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Contains("The cover was saved in the book&#x27;s folder.", await upload.Content.ReadAsStringAsync());
        Assert.Equal(Jpeg, await File.ReadAllBytesAsync(Path.Combine(Ebooks, "Ann Leckie", "Ancillary Justice", "cover.jpg")));
        using var cover = await GetAsync(fixture, "/books/justice/cover");
        Assert.Equal(Jpeg, await cover.Content.ReadAsByteArrayAsync());
        Assert.True(cover.Headers.CacheControl!.NoCache);

        // Unchanged, the browser's copy is kept.
        using var again = new HttpRequestMessage(HttpMethod.Get, "/books/justice/cover");
        again.Headers.IfNoneMatch.Add(cover.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(again)).StatusCode);
    }

    [Fact]
    public async Task UploadCover_RefusesAFileThatIsntAnImage()
    {
        using var fixture = await LibraryAsync();

        using var upload = await UploadCoverAsync(fixture.CreateClient(), "justice", "not an image"u8.ToArray(), "cover.jpg");

        Assert.Equal(HttpStatusCode.OK, upload.StatusCode);
        Assert.Contains("The file isn&#x27;t a JPEG, PNG or WebP image.", await upload.Content.ReadAsStringAsync());
        Assert.False(File.Exists(Path.Combine(Ebooks, "Ann Leckie", "Ancillary Justice", "cover.jpg")));
    }

    [Fact]
    public async Task ACoverThatIsntThere_IsABare404_NotTheStatusPage()
    {
        using var fixture = await LibraryAsync();

        using var response = await GetAsync(fixture, "/books/justice/cover");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("Nothing is at", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AudioZip_NotFoundForABookWithoutAudio()
    {
        using var fixture = await LibraryAsync();

        using var ebook = await GetAsync(fixture, "/books/justice/audio.zip");

        Assert.Equal(HttpStatusCode.NotFound, ebook.StatusCode);
    }

    [Fact]
    public async Task Detail_AnAudiobookGetsAPlayer_SeveralFilesAZipAndAPlayButtonEach()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();

        var single = await client.GetStringAsync("/books/sword");
        var several = await client.GetStringAsync("/books/dune");
        var ebook = await client.GetStringAsync("/books/justice");

        Assert.Contains("<audio id=\"book-player\" controls preload=\"none\" src=\"/books/sword/audio/0\">", single);
        Assert.Contains("data-player-speed", single);
        Assert.DoesNotContain("id=\"audio-zip\"", single);
        Assert.DoesNotContain("data-player-track", single); // one file: the player's own controls are enough
        Assert.DoesNotContain("data-player-step", single);

        Assert.Contains("<audio id=\"book-player\" controls preload=\"none\" src=\"/books/dune/audio/0\">", several);
        Assert.Contains("id=\"audio-zip\" href=\"/books/dune/audio.zip\"", several);
        Assert.Contains("data-player-track=\"0\" data-src=\"/books/dune/audio/0\"", several);
        Assert.Contains("data-player-track=\"1\" data-src=\"/books/dune/audio/1\"", several);
        Assert.Contains("data-player-step=\"1\"", several);
        Assert.Matches("data-player-now>File 1 of \\d+: ", several);

        Assert.DoesNotContain("<audio", ebook);
        Assert.DoesNotContain("id=\"audio-zip\"", ebook);
    }

    [Fact]
    public async Task Detail_AnAudiobooksQuality_IsReadFromItsFilesOnceThePageShows()
    {
        using var fixture = await LibraryAsync();
        // Disc 1 becomes 600 frames of 64 kb/s mono MP3 at 44.1 kHz; Disc 2 stays text, which can't be read.
        var frame = new byte[208];
        (frame[0], frame[1], frame[2], frame[3]) = (0xFF, 0xFB, 0x50, 0xC0);
        await File.WriteAllBytesAsync(
            Path.Combine(Audiobooks, "Frank Herbert", "Dune", "Disc 1", "01.mp3"), Enumerable.Repeat(frame, 600).SelectMany(f => f).ToArray());
        var client = fixture.CreateClient();

        var page = await client.GetStringAsync("/books/dune");
        var quality = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/books/dune?handler=Quality"));
        var unreadable = await client.GetStringAsync("/books/sword?handler=Quality");
        var ebook = await client.GetStringAsync("/books/justice");

        Assert.Contains("hx-get=\"/books/dune?handler=Quality\" hx-trigger=\"load\"", page);
        Assert.Contains("<span id=\"audio-quality-0\" class=\"book-file-quality muted\"></span>", page);
        Assert.Contains("MP3 · 64 kb/s CBR · 44.1 kHz mono · 16 s, from 1 of 2 files (the others couldn't be read)", quality);
        Assert.Contains("<span id=\"audio-quality-0\" class=\"book-file-quality muted\" hx-swap-oob=\"true\">64 kb/s CBR · 44.1 kHz mono · 16 s</span>", quality);
        Assert.Contains("hx-swap-oob=\"true\">quality not known</span>", quality);
        Assert.Contains("Not known: the audio files", unreadable);
        Assert.DoesNotContain("audio-quality", ebook);
    }

    private const string AwardsList = """

        [[file_list]]
        name = "Awards"
        path = "awards.csv"

        [[file_list.grab]]
        """;

    /// <summary>The Awards list: Dune and Ancillary Justice found in the library (by title), one book not in it, one removed.</summary>
    private static async Task SeedAwardsAsync(FetchshelfWebAppFixture fixture)
    {
        ListItemEntity Item(string id, string title, string author, int position, string? audio = null, string? ebook = null) => new()
        {
            ListId = "file:Awards",
            ExternalId = id,
            Position = position,
            BookTitle = title,
            AuthorsJson = JsonSerializer.Serialize(new[] { author }),
            AllowAudio = true,
            AllowEbook = true,
            AudioStatus = audio,
            EbookStatus = ebook,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        var removed = Item("4", "Ancillary Sword", "Ann Leckie", 3, audio: ListItemSideStatus.Existing);
        removed.RemovedAt = DateTimeOffset.UtcNow;
        dbContext.ListItems.AddRange(
            Item("2", "Ancillary Justice", "Ann Leckie", 1, ebook: ListItemSideStatus.Existing),
            Item("1", "Dune", "Frank Herbert", 0, audio: ListItemSideStatus.Existing),
            Item("3", "The Left Hand of Darkness", "Ursula K. Le Guin", 2, ebook: ListItemSideStatus.NotFound),
            removed);
        await dbContext.SaveChangesAsync();
    }

    [Fact]
    public async Task ListsView_ListsTheListsWithBooksInTheLibrary_AndAListShowsThemInTheListsOrder()
    {
        using var fixture = await LibraryAsync(AwardsList);
        using var withoutLists = await LibraryAsync();
        await SeedAwardsAsync(fixture);
        var client = fixture.CreateClient();

        var lists = WebUtility.HtmlDecode(await client.GetStringAsync("/Books?View=lists"));
        var list = WebUtility.HtmlDecode(await client.GetStringAsync("/Books?List=file:Awards"));
        var ebooks = WebUtility.HtmlDecode(await client.GetStringAsync("/Books?List=file:Awards&MediaType=Ebook"));
        var filtered = WebUtility.HtmlDecode(await client.GetStringAsync("/Books?View=lists&Q=prizes"));
        var noLists = await withoutLists.CreateClient().GetStringAsync("/Books");

        Assert.Contains("id=\"view-lists\"", lists);
        Assert.Matches(@">Awards</a> <span class=""muted"">2 of 3 books in the library</span>", lists);
        Assert.Contains("placeholder=\"Filter lists\"", lists);
        Assert.Contains("No list matches.", filtered);
        Assert.True(IndexOf(list, "<span class=\"book-title\">Dune</span>") < IndexOf(list, "<span class=\"book-title\">Ancillary Justice</span>"));
        Assert.DoesNotContain("<span class=\"book-title\">Ancillary Sword</span>", list);
        Assert.Contains("<h3 id=\"books-heading\">Awards</h3>", list);
        Assert.Contains("id=\"list-page-link\" href=\"/Lists/Detail/file%3AAwards\"", list);
        Assert.Contains("<span class=\"book-title\">Ancillary Justice</span>", ebooks);
        Assert.DoesNotContain("<span class=\"book-title\">Dune</span>", ebooks);
        Assert.DoesNotContain("id=\"view-lists\"", noLists);
    }

    [Fact]
    public async Task ListsView_SortsAToZ_NewestOrMostBooks()
    {
        // Best of comes first in the configuration, has every book, and was read after Awards.
        using var fixture = await LibraryAsync("""

            [[file_list]]
            name = "Best of"
            path = "best.csv"

            [[file_list.grab]]
            """ + AwardsList);
        await SeedAwardsAsync(fixture);
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            var day = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
            dbContext.Lists.AddRange(
                new ListEntity { Id = "file:Best of", Name = "Best of", ListType = "File", CreatedAt = day.AddDays(1) },
                new ListEntity { Id = "file:Awards", Name = "Awards", ListType = "File", CreatedAt = day });
            var position = 0;
            foreach (var (id, title, author) in new[] { ("dune", "Dune", "Frank Herbert"), ("justice", "Ancillary Justice", "Ann Leckie"), ("sword", "Ancillary Sword", "Ann Leckie") })
            {
                dbContext.ListItems.Add(new ListItemEntity
                {
                    ListId = "file:Best of",
                    ExternalId = id,
                    Position = position++,
                    BookTitle = title,
                    AuthorsJson = JsonSerializer.Serialize(new[] { author }),
                    AllowAudio = true,
                    AllowEbook = true,
                    AudioStatus = ListItemSideStatus.Existing,
                    EbookStatus = ListItemSideStatus.Existing,
                    CreatedAt = day,
                });
            }

            await dbContext.SaveChangesAsync();
        }

        var client = fixture.CreateClient();

        var byName = WebUtility.HtmlDecode(await client.GetStringAsync("/Books?View=lists"));
        var newest = WebUtility.HtmlDecode(await client.GetStringAsync("/Books?View=lists&Sort=newest"));
        var bySize = WebUtility.HtmlDecode(await client.GetStringAsync("/Books?View=lists&Sort=size"));

        Assert.True(IndexOf(byName, ">Awards</a>") < IndexOf(byName, ">Best of</a>"));
        Assert.True(IndexOf(newest, ">Best of</a>") < IndexOf(newest, ">Awards</a>"));
        Assert.True(IndexOf(bySize, ">Best of</a>") < IndexOf(bySize, ">Awards</a>")); // 3 books before 2
        Assert.Contains("<strong>A-Z</strong>", byName);
        Assert.Contains("id=\"lists-sort-newest\"", byName);
        Assert.Contains("<strong>Newest</strong>", newest);
        Assert.Matches(@"id=""lists-sort-name"" href=""/Books\?View=lists[^""]*""", bySize);
    }

    [Fact]
    public async Task ListPage_LinksAFormatInTheLibrary_ToTheBooksPage()
    {
        using var fixture = await LibraryAsync(AwardsList);
        await SeedAwardsAsync(fixture);

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/Lists/Detail/file:Awards"));

        Assert.Contains("<a href=\"/books/dune\">In the library</a>", html);
        Assert.Contains("<a href=\"/books/justice\">In the library</a>", html);
    }

    [Fact]
    public async Task BookPage_NamesTheListsTheBookIsOn_AndNoneForABookRemovedFromIt()
    {
        using var fixture = await LibraryAsync(AwardsList);
        await SeedAwardsAsync(fixture);
        var client = fixture.CreateClient();

        var onList = WebUtility.HtmlDecode(await client.GetStringAsync("/books/dune"));
        var removed = await client.GetStringAsync("/books/sword");

        Assert.Matches(@"<p id=""book-lists""><span class=""label"">Lists</span><span class=""value""><a href=""/Books\?List=file%3AAwards"">Awards</a></span></p>", onList);
        Assert.DoesNotContain("id=\"book-lists\"", removed);
    }

    private static string Table(string html) =>
        html[IndexOf(html, "<table id=\"books-table\"")..IndexOf(html, "</table>")];

    private static int RowAt(string html, string title) => IndexOf(html, $">{title}</a></td>");

    [Fact]
    public async Task Layout_TheGalleryByDefault_TheListRemembered_UntilTheGalleryIsChosen()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();

        var first = await client.GetStringAsync("/books");
        Assert.Contains("id=\"books\" class=\"book-grid\"", first);
        Assert.DoesNotContain("id=\"books-table\"", first);

        var list = await client.GetAsync("/books?Layout=list");
        Assert.Contains("fs-books-layout=list", string.Join(";", list.Headers.GetValues("Set-Cookie")));
        Assert.Contains("id=\"books-table\"", await list.Content.ReadAsStringAsync());
        // The cookie alone keeps the list, and an unknown layout changes nothing.
        Assert.Contains("id=\"books-table\"", await client.GetStringAsync("/books?MediaType=Audiobook"));
        Assert.Contains("id=\"books-table\"", await client.GetStringAsync("/books?Layout=cards"));

        await client.GetStringAsync("/books?Layout=gallery");
        Assert.DoesNotContain("id=\"books-table\"", await client.GetStringAsync("/books"));
    }

    [Fact]
    public async Task LayoutSwitch_OnBookViewsOnly_KeepsWhatIsShownAndItsSort_ButNotThePageSize()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/books?Author=Ann%20Leckie&Q=ancillary&Sort=title&Dir=desc&PageSize=50"));
        var authors = await client.GetStringAsync("/books?View=authors");

        var link = html[IndexOf(html, "id=\"layout-list\"")..];
        link = link[..IndexOf(link, ">")];
        Assert.Contains("Layout=list", link);
        Assert.Contains("Author=Ann%20Leckie", link);
        Assert.Contains("Q=ancillary", link);
        Assert.Contains("Sort=title", link);
        Assert.Contains("Dir=desc", link);
        Assert.DoesNotContain("PageSize", link);
        Assert.Contains("id=\"layout-gallery\" class=\"layout-option current\"", html);
        Assert.DoesNotContain("id=\"books-layout\"", authors);
    }

    [Fact]
    public async Task List_HasARowPerBook_WithItsColumns_AndLinks()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/books?Layout=list"));
        var table = Table(html);

        foreach (var heading in new[] { "Title", "Authors", "Series", "Published", "Pages", "Type", "Formats", "Language", "Library", "Size", "Added" })
        {
            Assert.Contains($">{heading}", table);
        }

        Assert.Contains("hx-get=\"/books/sword?handler=Partial\"", table);
        Assert.Contains("<a href=\"/Books?Author=Ann%20Leckie\">Ann Leckie</a>", table);
        Assert.Contains("<a href=\"/Books?Series=Imperial%20Radch\">Imperial Radch #2</a>", table);
        // The narrators are under the authors, not in a column of their own.
        Assert.DoesNotContain(">Narrators<", table);
        Assert.Contains("<div class=\"sub book-row-narrators\">Narrators: ", table);
        Assert.Contains("<a href=\"/Books?Narrator=Adjoa%20Andoh\">Adjoa Andoh</a>", table);
        Assert.Contains("<a href=\"/Books?Narrator=Celeste%20Ciulla\">Celeste Ciulla</a>", table);
        Assert.Contains("<td class=\"col-wide book-row-library\">Audiobooks</td>", table);
        Assert.Contains("class=\"books-table phone-cards phone-labels\"", html);
        // One library's books have no Library column.
        Assert.DoesNotContain(">Library", Table(WebUtility.HtmlDecode(await client.GetStringAsync("/books?Library=0"))));
    }

    [Fact]
    public async Task List_ColumnHeadings_SortBothWays_AndTheSortDropdownSaysSo()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();
        await client.GetStringAsync("/books?Layout=list");

        var byTitle = WebUtility.HtmlDecode(await client.GetStringAsync("/books?Sort=title&Dir=asc"));
        var byTitleReversed = WebUtility.HtmlDecode(await client.GetStringAsync("/books?Sort=title&Dir=desc"));
        var bySize = WebUtility.HtmlDecode(await client.GetStringAsync("/books?Sort=size"));
        var byAuthor = WebUtility.HtmlDecode(await client.GetStringAsync("/books?Sort=author"));

        Assert.True(RowAt(byTitle, "Ancillary Justice") < RowAt(byTitle, "Dune"));
        Assert.True(RowAt(byTitleReversed, "Dune") < RowAt(byTitleReversed, "Ancillary Justice"));
        // Sword has two files, so it is the largest.
        Assert.True(RowAt(bySize, "Ancillary Sword") < RowAt(bySize, "Dune"));
        Assert.True(RowAt(byAuthor, "Ancillary Sword") < RowAt(byAuthor, "Dune"));

        Assert.Contains("<option value=\"title\" data-dir=\"\" selected=\"selected\">Title</option>", byTitle);
        Assert.Contains("<option value=\"title\" data-dir=\"desc\" selected=\"selected\">Title, reversed</option>", byTitleReversed);
        Assert.Contains("<option value=\"size\" data-dir=\"\" selected=\"selected\">Size</option>", bySize);
        Assert.Contains("<input type=\"hidden\" name=\"Dir\" value=\"desc\" />", byTitleReversed);
        Assert.Contains("onchange=\"this.form.elements.Dir.value = this.selectedOptions[0].dataset.dir || ''; this.form.requestSubmit()\"", byTitle);
        // The heading sorted by is marked, and leads to the other direction; with no sort, Added is newest first.
        Assert.Contains("aria-sort=\"descending\"><a class=\"sort\" href=\"/Books?Sort=title&Dir=asc", byTitleReversed);
        var unsorted = WebUtility.HtmlDecode(await client.GetStringAsync("/books"));
        Assert.Matches("aria-sort=\"descending\"><a class=\"sort\" href=\"/Books\\?[^\"]*Sort=recent&Dir=asc", unsorted);
        Assert.Contains("<option value=\"\" data-dir=\"\" selected=\"selected\">Recent</option>", unsorted);
    }

    [Fact]
    public async Task List_AndGallery_RememberTheirPageSizesApart()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();

        await client.GetStringAsync("/books?Layout=list&PageSize=500");
        await client.GetStringAsync("/books?Layout=gallery&PageSize=50");

        Assert.Contains("<input type=\"hidden\" name=\"PageSize\" value=\"50\" />", await client.GetStringAsync("/books"));
        Assert.Contains("<input type=\"hidden\" name=\"PageSize\" value=\"500\" />", await client.GetStringAsync("/books?Layout=list"));
        // Without a choice, the list shows 100.
        using var fresh = await LibraryAsync();
        Assert.Contains("<input type=\"hidden\" name=\"PageSize\" value=\"100\" />", await fresh.CreateClient().GetStringAsync("/books?Layout=list"));
    }

    [Fact]
    public async Task TheFilterBoxsRequest_AnswersWithTheList_WhenTheCookieSaysSo()
    {
        using var fixture = await LibraryAsync();
        var client = fixture.CreateClient();
        await client.GetStringAsync("/books?Layout=list");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/books?Q=dune");
        request.Headers.Add("HX-Request", "true");

        var html = await (await client.SendAsync(request)).Content.ReadAsStringAsync();

        Assert.Contains("id=\"books-table\"", html);
        Assert.Contains(">Dune</a></td>", html);
        Assert.DoesNotContain(">Ancillary Sword</a></td>", html);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5, 1)]
    [InlineData(39, 1)]
    [InlineData(40, 2)]
    [InlineData(100, 5)]
    public void NameLists_TakeAnotherColumnOnlyPastHalfAScreen(int names, int columns) =>
        Assert.Equal(columns, Fetchshelf.Web.Pages.Books.IndexModel.GroupColumns(names));

    [Fact]
    public async Task AShortNameList_RunsDownOneColumn()
    {
        using var fixture = await LibraryAsync();

        var html = await fixture.CreateClient().GetStringAsync("/books?View=authors");

        Assert.Contains("style=\"--group-columns: 1\"", html);
    }
}
