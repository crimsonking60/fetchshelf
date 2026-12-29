using System.Net;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>What book lookups found, on a torrent's page, and the first published year on the Books page.</summary>
public sealed class BookLookupPagesTests : IDisposable
{
    private const string Hash = "hash1";

    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-book-lookup-pages-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Library => Path.Combine(_root, "library");

    private string Config(int lookups = 10) => $"""
        mam_id = ""
        metadata_lookups = {lookups}

        [[library]]
        name = "Ebooks"
        category = "ebooks"
        library_dir = "{Library}"
        """;

    private static async Task AddLookupAsync(FetchshelfWebAppFixture fixture, BookLookupEntity lookup)
    {
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        dbContext.BookLookups.Add(lookup);
        await dbContext.SaveChangesAsync();
    }

    private static BookLookupEntity Found(string torrentId, int? year) => new()
    {
        TorrentId = torrentId,
        Source = "Hardcover",
        MatchedBy = "isbn",
        ExternalId = "386446",
        Url = "https://hardcover.app/books/the-hobbit",
        PublishedYear = year,
        PublishedYearSource = year is null ? null : "Open Library",
        Pages = 310,
        Isbn = "9780547928227",
        SeriesJson = """[{"name":"The Lord of the Rings","position":0,"details":"0"}]""",
        GenresJson = """["Fantasy","Classics"]""",
        Compilation = false,
        CheckedAt = DateTimeOffset.UtcNow,
    };

    /// <summary>A linked ebook with a file, as the Books page lists it.</summary>
    private async Task SeedBookAsync(FetchshelfWebAppFixture fixture, string id, string title, int daysAgo)
    {
        var folder = Path.Combine(Library, "Author", title);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, $"{title}.epub"), "epub");
        var metadata = OrganizerTestSupport.BuildMetadata(title) with { MediaType = Core.Metadata.MediaType.Ebook };
        await OrganizerTestSupport.SeedTorrentAsync(fixture, id, metadata, libraryPath: folder, createdAt: DateTimeOffset.UtcNow.AddDays(-daysAgo));
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        var torrent = await dbContext.Torrents.SingleAsync(t => t.Id == id);
        (torrent.ChosenEbookExtension, torrent.LinkedFilesJson) = ("epub", $$"""[{"RelativePath":"{{title}}.epub","SizeBytes":4}]""");
        await dbContext.SaveChangesAsync();
    }

    [Fact]
    public async Task TorrentPage_ShowsWhatWasFound_WithALinkToIt()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash);
        await AddLookupAsync(fixture, Found(Hash, 1937));

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}"));

        var section = html[html.IndexOf("id=\"book-lookup\"", StringComparison.Ordinal)..];
        Assert.Contains("<a href=\"https://hardcover.app/books/the-hobbit\" target=\"_blank\" rel=\"noreferrer\">Hardcover</a> by its ISBN", section);
        Assert.Contains("First published 1937 (from Open Library)", section);
        Assert.Contains("Series: The Lord of the Rings #0", section);
        Assert.Contains("310 pages", section);
        Assert.Contains("Genres: Fantasy, Classics", section);
        Assert.Contains("ISBN 9780547928227", section);
        Assert.Contains(">Look up again</button>", section);
    }

    [Fact]
    public async Task TorrentPage_ShowsBothDescriptions_SayingWhichIsUsed()
    {
        using var fixture = new FetchshelfWebAppFixture(Config().Replace("metadata_lookups = 10", "metadata_lookups = 10\ndescription = \"lookup\"", StringComparison.Ordinal));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, OrganizerTestSupport.BuildMetadata() with { Description = "<p>The uploader's notes.</p>" });
        var found = Found(Hash, 1937);
        found.Description = "In a hole in the ground there lived a hobbit.";
        await AddLookupAsync(fixture, found);

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}"));

        Assert.Contains("Hardcover's description, used in place of MAM's", html);
        Assert.Contains("In a hole in the ground there lived a hobbit.", html);
        Assert.Contains("MAM's description", html);
        Assert.Contains("The uploader's notes.", html);
    }

    [Fact]
    public async Task TorrentPage_NotLookedUpYet_OrNotFound_SaysSo()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash);
        var client = fixture.CreateClient();

        Assert.Contains("Not looked up yet", await client.GetStringAsync($"/torrents/{Hash}"));

        await AddLookupAsync(fixture, new BookLookupEntity { TorrentId = Hash, CheckedAt = DateTimeOffset.UtcNow });
        Assert.Contains("found at neither Hardcover nor Open Library", await client.GetStringAsync($"/torrents/{Hash}"));
    }

    [Fact]
    public async Task TorrentPage_WithoutLookups_HasNoSection()
    {
        using var fixture = new FetchshelfWebAppFixture(Config(lookups: 0));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash);

        Assert.DoesNotContain("id=\"book-lookup\"", await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}"));
    }

    [Fact]
    public async Task LookUpAgain_ForgetsWhatWasFound()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash);
        await AddLookupAsync(fixture, Found(Hash, 1937));
        var client = fixture.CreateClient();
        var page = await client.GetStringAsync($"/torrents/{Hash}");
        var token = System.Text.RegularExpressions.Regex.Match(page, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;

        var response = await client.PostAsync($"/torrents/{Hash}?handler=LookUpAgain",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.Contains("The book is looked up again on the Link job's next run.", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        using var scope = fixture.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().BookLookups);
    }

    [Fact]
    public async Task BooksPage_SortsByThePublishedYear_ShowsItInTheList_AndTheBookSaysIt()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());
        await SeedBookAsync(fixture, "dune", "Dune", 1);
        await SeedBookAsync(fixture, "hobbit", "The Hobbit", 2);
        await SeedBookAsync(fixture, "unknown", "Unknown", 3);
        await AddLookupAsync(fixture, Found("dune", 1965));
        await AddLookupAsync(fixture, Found("hobbit", 1937));
        var client = fixture.CreateClient();

        var oldest = await client.GetStringAsync("/books?Sort=published");
        var newest = await client.GetStringAsync("/books?Sort=published&Dir=desc");
        static int At(string html, string title) => html.IndexOf($"<span class=\"book-title\">{title}</span>", StringComparison.Ordinal);

        Assert.True(At(oldest, "The Hobbit") < At(oldest, "Dune") && At(oldest, "Dune") < At(oldest, "Unknown"));
        Assert.True(At(newest, "Dune") < At(newest, "The Hobbit") && At(newest, "The Hobbit") < At(newest, "Unknown"));
        Assert.Contains("<option value=\"published\" data-dir=\"\" selected=\"selected\">Published, oldest first</option>", oldest);
        Assert.Contains("<option value=\"published\" data-dir=\"desc\" selected=\"selected\">Published, newest first</option>", newest);

        var list = await client.GetStringAsync("/books?Layout=list");
        Assert.Contains("<td class=\"book-row-published\">1937</td>", list);
        Assert.Contains("<span class=\"label\">First published</span><span class=\"value\">1937</span>", await client.GetStringAsync("/books/hobbit"));
        Assert.DoesNotContain("First published", await client.GetStringAsync("/books/unknown"));
    }

    [Fact]
    public async Task BooksPage_ShowsThePagesInTheList_SortsByThem_AndTheBookSaysThem()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());
        await SeedBookAsync(fixture, "dune", "Dune", 1);
        await SeedBookAsync(fixture, "hobbit", "The Hobbit", 2);
        await SeedBookAsync(fixture, "unknown", "Unknown", 3);
        var dune = Found("dune", 1965);
        dune.Pages = 1412;
        dune.MatchedBy = "title"; // An ebook found by its title gets the looked-up ISBN, as MAM gives none.
        var hobbit = Found("hobbit", 1937);
        hobbit.Pages = 310;
        await AddLookupAsync(fixture, dune);
        await AddLookupAsync(fixture, hobbit);
        var client = fixture.CreateClient();

        var list = await client.GetStringAsync("/books?Layout=list&Sort=pages");
        static int At(string html, string title) => html.IndexOf($">{title}</a></td>", StringComparison.Ordinal);

        Assert.Contains(">Pages<span class=\"sort-arrow\"", list);
        Assert.Contains("<td class=\"col-wide book-row-pages\">310</td>", list);
        Assert.True(At(list, "The Hobbit") < At(list, "Dune") && At(list, "Dune") < At(list, "Unknown"));
        var duneDetails = await client.GetStringAsync("/books/dune");
        Assert.Contains("<span class=\"label\">Pages</span><span class=\"value\">1,412</span>", duneDetails);
        Assert.Contains("<span class=\"label\">ISBN</span><span class=\"value\">9780547928227</span>", duneDetails);
        var unknownDetails = await client.GetStringAsync("/books/unknown");
        Assert.DoesNotContain("book-pages", unknownDetails);
        Assert.DoesNotContain("book-isbn", unknownDetails);
    }

    [Fact]
    public async Task TorrentPage_OffersASeriesMamLacks_AndTheEditPageFillsItIn()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());
        await SeedBookAsync(fixture, Hash, "The Hobbit", 1);
        var lookup = Found(Hash, 1937);
        lookup.MatchedBy = "title";
        await AddLookupAsync(fixture, lookup);
        var client = fixture.CreateClient();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync($"/torrents/{Hash}"));
        Assert.Contains("Series suggestion: <strong>The Lord of the Rings #0</strong>, a series MAM's metadata doesn't have.", page);
        Assert.Contains($"href=\"/torrents/{Hash}/edit?useSeries=0\"", page);
        Assert.Contains("Found by its title and author, so check it is this book.", page);

        var edit = WebUtility.HtmlDecode(await client.GetStringAsync($"/torrents/{Hash}/edit"));
        Assert.Contains("Use Hardcover's series: The Lord of the Rings #0", edit);

        var filled = WebUtility.HtmlDecode(await client.GetStringAsync($"/torrents/{Hash}/edit?useSeries=0"));
        Assert.Contains("The series field has Hardcover's <strong>The Lord of the Rings #0</strong> filled in.", filled);
        Assert.Matches(@"<textarea[^>]*name=""Input.Series""[^>]*>\s*The Lord of the Rings #0</textarea>", filled);
    }

    [Fact]
    public async Task TorrentsPage_SeriesSuggestions_ListsTheLinkedBooksWithOne()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());
        await SeedBookAsync(fixture, "suggested", "The Hobbit", 1);
        await SeedBookAsync(fixture, "agrees", "The Fellowship of the Ring", 2);
        await SeedBookAsync(fixture, "unknown", "Farmer Giles of Ham", 3);
        await AddLookupAsync(fixture, Found("suggested", 1937));
        var agreeing = Found("agrees", 1954);
        agreeing.SeriesJson = """[{"name":"The Lord of the Rings","position":1,"details":"1"}]""";
        await AddLookupAsync(fixture, agreeing);
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            var agrees = await dbContext.Torrents.SingleAsync(t => t.Id == "agrees");
            agrees.MetadataJson = Core.Organizer.TorrentMetadataSerializer.Serialize(
                Core.Organizer.TorrentMetadataSerializer.Deserialize(agrees.MetadataJson) with { Series = [Core.Metadata.SeriesParser.ParseLine("The Lord of the Rings #1")] });
            await dbContext.SaveChangesAsync();
        }

        var html = await fixture.CreateClient().GetStringAsync("/torrents?Problem=series-suggestion");

        Assert.Contains("The Hobbit", html);
        Assert.DoesNotContain("The Fellowship of the Ring", html);
        Assert.DoesNotContain("Farmer Giles of Ham", html);
    }
}
