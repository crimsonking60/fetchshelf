using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>The OPDS catalog under /opds, served from a real library folder.</summary>
public sealed class OpdsEndpointTests : IDisposable
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];

    private readonly string _library = Directory.CreateTempSubdirectory("fetchshelf-opds-library-").FullName;

    public void Dispose() => Directory.Delete(_library, recursive: true);

    private string Config(bool opds = true, string opdsSettings = "") => $"""
        mam_id = ""

        [[library]]
        name = "Ebooks"
        category = "ebooks"
        library_dir = "{_library}"
        {(opds ? "\n[opds]\n" + opdsSettings : string.Empty)}
        """;

    private static async Task<HttpResponseMessage> GetAsync(FetchshelfWebAppFixture fixture, string path, string? login = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (login is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(login)));
        }

        return await fixture.CreateClient().SendAsync(request);
    }

    [Fact]
    public async Task Login_Set_AsksForItOnEveryOpdsAddress()
    {
        using var fixture = new FetchshelfWebAppFixture(Config(opdsSettings: "username = \"reader\"\npassword = \"s3cret\"\n"));
        await SeedAsync(fixture, "hash1", "Ancillary Justice");

        using var none = await GetAsync(fixture, "/opds");
        using var wrong = await GetAsync(fixture, "/opds/libraries", "reader:wrong");
        using var otherUser = await GetAsync(fixture, "/opds", "someone:s3cret");
        using var right = await GetAsync(fixture, "/opds", "reader:s3cret");
        using var file = await GetAsync(fixture, "/opds/books/hash1/files/0");
        using var ui = await GetAsync(fixture, "/Jobs");

        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        Assert.Equal("Basic realm=\"Fetchshelf OPDS\", charset=\"UTF-8\"", none.Headers.WwwAuthenticate.ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, otherUser.StatusCode);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, file.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
    }

    [Fact]
    public async Task Login_NotSet_AnswersWithoutOne()
    {
        using var fixture = new FetchshelfWebAppFixture(Config());

        using var response = await GetAsync(fixture, "/opds");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ConfigPage_ShowsTheOpdsUsername_NeverThePassword()
    {
        using var fixture = new FetchshelfWebAppFixture(Config(opdsSettings: "username = \"reader\"\npassword = \"s3cret-password\"\n"));

        var html = await fixture.CreateClient().GetStringAsync("/config");

        Assert.Contains("username reader", html);
        Assert.DoesNotContain("s3cret-password", html);
    }

    /// <summary>Puts a book's file in the library folder and records the torrent the way the Link job would.</summary>
    private async Task SeedAsync(
        FetchshelfWebAppFixture fixture, string hash, string title, string author = "Ann Leckie", string extension = "epub",
        string? storedRelativePath = null, Series? series = null, DateTimeOffset? createdAt = null, string? libraryDir = null)
    {
        var folder = Path.Combine(libraryDir ?? _library, author, title);
        Directory.CreateDirectory(folder);
        var fileName = $"{title}.{extension}";
        if (extension == "epub")
        {
            WriteEpub(Path.Combine(folder, fileName));
        }
        else
        {
            await File.WriteAllTextAsync(Path.Combine(folder, fileName), "%PDF-1.4 test");
        }

        var metadata = OrganizerTestSupport.BuildMetadata(title, [author]) with
        {
            MediaType = MediaType.Ebook,
            Series = series is null ? [] : [series],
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
            ChosenEbookExtension = extension,
            LinkedFilesJson = JsonSerializer.Serialize(new List<LinkedFileRecord> { new(storedRelativePath ?? fileName, new FileInfo(Path.Combine(folder, fileName)).Length) }),
        });
        await dbContext.SaveChangesAsync();
    }

    private static void WriteEpub(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, byte[] bytes)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(bytes);
        }

        Add("META-INF/container.xml", Encoding.UTF8.GetBytes(
            """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="content.opf"/></rootfiles></container>"""));
        Add("content.opf", Encoding.UTF8.GetBytes(
            """<package xmlns="http://www.idpf.org/2007/opf"><manifest><item id="c" href="cover.jpg" media-type="image/jpeg" properties="cover-image"/></manifest></package>"""));
        Add("cover.jpg", Jpeg);
    }

    /// <summary>The feed, and its OPDS kind from the content type (navigation or acquisition).</summary>
    private static async Task<(XElement Feed, string Kind)> GetFeedAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var contentType = response.Content.Headers.ContentType!;
        Assert.Equal("application/atom+xml", contentType.MediaType);
        Assert.Equal("opds-catalog", contentType.Parameters.Single(p => p.Name == "profile").Value);
        var kind = contentType.Parameters.Single(p => p.Name == "kind").Value!;
        return (XDocument.Parse(await response.Content.ReadAsStringAsync()).Root!, kind);
    }

    private static List<string> Titles(XElement feed) => feed.Elements(Atom + "entry").Select(entry => (string)entry.Element(Atom + "title")!).ToList();

    private static string Link(XElement element, string rel) =>
        (string)element.Elements(Atom + "link").Single(link => (string?)link.Attribute("rel") == rel).Attribute("href")!;

    [Fact]
    public async Task Opds_WithoutTheSection_IsNotServed()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config(opds: false));
        using var client = fixture.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/opds")).StatusCode);
    }

    [Fact]
    public async Task Root_IsANavigationFeedLinkingTheViews()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        await SeedAsync(fixture, "aaa111", "Ancillary Justice");
        using var client = fixture.CreateClient();

        var (feed, kind) = await GetFeedAsync(client, "/opds");

        Assert.Equal("navigation", kind);
        Assert.Equal(["Recently added", "Authors", "Series"], Titles(feed));
        Assert.Equal("/opds/search.xml", Link(feed, "search"));
    }

    [Fact]
    public async Task Recent_ListsBooksWithDownloadAndCoverLinks()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        await SeedAsync(fixture, "aaa111", "Ancillary Justice", createdAt: DateTimeOffset.UtcNow.AddDays(-1));
        await SeedAsync(fixture, "bbb222", "Ancillary Sword");
        using var client = fixture.CreateClient();

        var (feed, kind) = await GetFeedAsync(client, "/opds/recent");

        Assert.Equal("acquisition", kind);
        Assert.Equal(["Ancillary Sword", "Ancillary Justice"], Titles(feed));
        var entry = feed.Elements(Atom + "entry").First();
        Assert.Equal("/opds/books/bbb222/files/0", Link(entry, "http://opds-spec.org/acquisition"));
        Assert.Equal("/opds/books/bbb222/cover", Link(entry, "http://opds-spec.org/image"));
    }

    [Fact]
    public async Task AuthorsAndSeries_LeadToTheirBooks()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        await SeedAsync(fixture, "aaa111", "Ancillary Sword", series: new Series { Name = "Imperial Radch", Entries = [SeriesEntry.ForNumber(2, "2")] });
        await SeedAsync(fixture, "bbb222", "Ancillary Justice", series: new Series { Name = "Imperial Radch", Entries = [SeriesEntry.ForNumber(1, "1")] });
        await SeedAsync(fixture, "ccc333", "Dune", "Frank Herbert");
        using var client = fixture.CreateClient();

        var (authors, _) = await GetFeedAsync(client, "/opds/authors");
        Assert.Equal(["Ann Leckie", "Frank Herbert"], Titles(authors));
        var authorHref = Link(authors.Elements(Atom + "entry").First(), "subsection");
        Assert.Equal(["Ancillary Justice", "Ancillary Sword"], Titles((await GetFeedAsync(client, authorHref)).Feed));

        var (series, _) = await GetFeedAsync(client, "/opds/series");
        Assert.Equal(["Imperial Radch"], Titles(series));
        Assert.Equal(["Ancillary Justice", "Ancillary Sword"], Titles((await GetFeedAsync(client, Link(series.Element(Atom + "entry")!, "subsection"))).Feed));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/opds/author?name=Nobody")).StatusCode);
    }

    [Fact]
    public async Task Series_LeavesOutThoseWithOneBook_UnlessAskedFor()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        await SeedAsync(fixture, "aaa111", "Ancillary Sword", series: new Series { Name = "Imperial Radch", Entries = [SeriesEntry.ForNumber(2, "2")] });
        await SeedAsync(fixture, "bbb222", "Ancillary Justice", series: new Series { Name = "Imperial Radch", Entries = [SeriesEntry.ForNumber(1, "1")] });
        await SeedAsync(fixture, "ccc333", "Children of Dune", "Frank Herbert", series: new Series { Name = "Dune", Entries = [SeriesEntry.ForNumber(3, "3")] });
        using var client = fixture.CreateClient();

        var (series, _) = await GetFeedAsync(client, "/opds/series");
        Assert.Equal(["Every series, with those of one book", "Imperial Radch"], Titles(series));
        var allHref = Link(series.Element(Atom + "entry")!, "subsection");
        Assert.Equal("/opds/series?singles=show", allHref);
        Assert.Equal(["Dune", "Imperial Radch"], Titles((await GetFeedAsync(client, allHref)).Feed));
    }

    [Fact]
    public async Task EachLibrary_HasItsOwnRecentAuthorsAndSeries()
    {
        var ebooks = Path.Combine(_library, "ebooks");
        var comics = Path.Combine(_library, "comics");
        using var fixture = new FetchshelfWebAppFixture(configToml: $"""
            mam_id = ""

            [[library]]
            name = "Ebooks"
            category = "ebooks"
            library_dir = "{ebooks}"

            [[library]]
            name = "Comics"
            category = "comics"
            library_dir = "{comics}"

            [opds]
            """);
        await SeedAsync(fixture, "aaa111", "Ancillary Justice", libraryDir: ebooks,
            series: new Series { Name = "Imperial Radch", Entries = [SeriesEntry.ForNumber(1, "1")] });
        await SeedAsync(fixture, "bbb222", "Saga Vol. 1", "Brian K. Vaughan", libraryDir: comics,
            series: new Series { Name = "Saga", Entries = [SeriesEntry.ForNumber(1, "1")] });
        using var client = fixture.CreateClient();

        var (libraries, _) = await GetFeedAsync(client, "/opds/libraries");
        Assert.Equal(["Ebooks", "Comics"], Titles(libraries));
        var comicsHref = Link(libraries.Elements(Atom + "entry").Last(), "subsection");
        Assert.Equal("/opds/libraries/1", comicsHref);

        var (start, kind) = await GetFeedAsync(client, comicsHref);
        Assert.Equal("navigation", kind);
        Assert.Equal("Comics", (string?)start.Element(Atom + "title"));
        Assert.Equal(["Recently added", "Authors", "Series"], Titles(start));

        var (recent, _) = await GetFeedAsync(client, Link(start.Elements(Atom + "entry").First(), "subsection"));
        Assert.Equal("Recently added in Comics", (string?)recent.Element(Atom + "title"));
        Assert.Equal(["Saga Vol. 1"], Titles(recent));

        var (authors, _) = await GetFeedAsync(client, "/opds/libraries/1/authors");
        Assert.Equal(["Brian K. Vaughan"], Titles(authors));
        var authorHref = Link(authors.Element(Atom + "entry")!, "subsection");
        Assert.StartsWith("/opds/libraries/1/author?name=", authorHref);
        Assert.Equal(["Saga Vol. 1"], Titles((await GetFeedAsync(client, authorHref)).Feed));

        // Its one series has one book: left out, with the way to it first.
        var (fewSeries, _) = await GetFeedAsync(client, "/opds/libraries/0/series");
        Assert.Equal(["Every series, with those of one book"], Titles(fewSeries));
        var (series, _) = await GetFeedAsync(client, Link(fewSeries.Element(Atom + "entry")!, "subsection"));
        Assert.Equal(["Imperial Radch"], Titles(series));
        Assert.Equal(["Ancillary Justice"], Titles((await GetFeedAsync(client, Link(series.Element(Atom + "entry")!, "subsection"))).Feed));

        // A book of another library isn't found through this one.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/opds/libraries/0/author?name=Brian%20K.%20Vaughan")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/opds/libraries/7")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/opds/libraries/7/recent")).StatusCode);
    }

    [Fact]
    public async Task Search_FindsByTitleOrAuthor_AndTheDescriptionHasAFullTemplate()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        await SeedAsync(fixture, "aaa111", "Ancillary Justice");
        await SeedAsync(fixture, "ccc333", "Dune", "Frank Herbert");
        using var client = fixture.CreateClient();

        Assert.Equal(["Dune"], Titles((await GetFeedAsync(client, "/opds/search?q=herbert")).Feed));

        var description = XDocument.Parse(await client.GetStringAsync("/opds/search.xml")).Root!;
        var template = (string)description.Descendants().Single(e => e.Name.LocalName == "Url").Attribute("template")!;
        Assert.Equal("http://localhost/opds/search?q={searchTerms}", template);
    }

    [Fact]
    public async Task Download_ServesTheFileWithItsTypeAndANiceName_AndSupportsRanges()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        await SeedAsync(fixture, "pdf111", "A Memory Called Empire", "Arkady Martine", "pdf");
        using var client = fixture.CreateClient();

        using var response = await client.GetAsync("/opds/books/pdf111/files/0");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("A Memory Called Empire - Arkady Martine.pdf", response.Content.Headers.ContentDisposition!.FileNameStar);
        Assert.Equal("%PDF-1.4 test", await response.Content.ReadAsStringAsync());

        using var request = new HttpRequestMessage(HttpMethod.Get, "/opds/books/pdf111/files/0");
        request.Headers.Range = new RangeHeaderValue(0, 3);
        using var partial = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal("%PDF", await partial.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/opds/books/unknown/files/0")]
    [InlineData("/opds/books/pdf111/files/1")]
    [InlineData("/opds/books/pdf111/files/-1")]
    [InlineData("/opds/books/pdf111/cover")]
    public async Task UnknownBookFileOrCover_IsNotFound(string url)
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        await SeedAsync(fixture, "pdf111", "A Memory Called Empire", "Arkady Martine", "pdf");
        using var client = fixture.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Download_StoredPathLeavingTheBookFolder_IsRefused()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        await File.WriteAllTextAsync(Path.Combine(_library, "secret.epub"), "not for readers");
        await SeedAsync(fixture, "evil11", "Book", storedRelativePath: "../../secret.epub");
        using var client = fixture.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/opds/books/evil11/files/0")).StatusCode);
    }

    [Fact]
    public async Task Cover_IsReadFromTheEpub()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        await SeedAsync(fixture, "aaa111", "Ancillary Justice");
        using var client = fixture.CreateClient();

        using var response = await client.GetAsync("/opds/books/aaa111/cover");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Jpeg, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Recent_PagesOfFifty()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        for (var i = 0; i < 51; i++)
        {
            await SeedAsync(fixture, $"h{i:D3}", $"Book {i:D2}", extension: "pdf", createdAt: DateTimeOffset.UtcNow.AddMinutes(-i));
        }

        using var client = fixture.CreateClient();

        var (first, _) = await GetFeedAsync(client, "/opds/recent");
        Assert.Equal(50, Titles(first).Count);
        Assert.Equal("/opds/recent?page=2", Link(first, "next"));
        var (second, _) = await GetFeedAsync(client, Link(first, "next"));
        Assert.Equal(["Book 50"], Titles(second));
        Assert.Equal("/opds/recent?page=1", Link(second, "previous"));
    }

    [Fact]
    public async Task ConfigPage_ShowsTheCatalogAddress()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config());
        using var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/config");

        Assert.Contains("<code id=\"opds-url\">http://localhost/opds</code>", html);
    }

    [Fact]
    public async Task Lists_AreInTheStartFeed_WithEachListsEbooksInTheListsOrder()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: Config() + """

            [[file_list]]
            name = "Awards"
            path = "awards.csv"

            [[file_list.grab]]

            [[file_list]]
            name = "Listening"
            path = "listening.csv"

            [[file_list.grab]]
            """);
        await SeedAsync(fixture, "aaa111", "Ancillary Justice");
        await SeedAsync(fixture, "bbb222", "Ancillary Sword");
        using (var scope = fixture.CreateScope())
        {
            ListItemEntity Item(string listId, string id, string title, int position, bool audio) => new()
            {
                ListId = listId,
                ExternalId = id,
                Position = position,
                BookTitle = title,
                AuthorsJson = "[\"Ann Leckie\"]",
                AllowAudio = true,
                AllowEbook = true,
                AudioStatus = audio ? ListItemSideStatus.Existing : null,
                EbookStatus = audio ? null : ListItemSideStatus.Existing,
                CreatedAt = DateTimeOffset.UtcNow,
            };

            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            dbContext.ListItems.AddRange(
                Item("file:Awards", "1", "Ancillary Sword", 0, audio: false),
                Item("file:Awards", "2", "Ancillary Justice", 1, audio: false),
                Item("file:Listening", "1", "Ancillary Justice", 0, audio: true));
            await dbContext.SaveChangesAsync();
        }

        using var client = fixture.CreateClient();

        var (root, _) = await GetFeedAsync(client, "/opds");
        var (lists, listsKind) = await GetFeedAsync(client, "/opds/lists");
        var (books, booksKind) = await GetFeedAsync(client, "/opds/lists/books?id=file%3AAwards");

        Assert.Equal(["Recently added", "Authors", "Series", "Lists"], Titles(root));
        Assert.Equal("navigation", listsKind);
        Assert.Equal(["Awards"], Titles(lists));
        Assert.Equal("/opds/lists/books?id=file%3AAwards", Link(lists.Elements(Atom + "entry").Single(), "subsection"));
        Assert.Equal("acquisition", booksKind);
        Assert.Equal(["Ancillary Sword", "Ancillary Justice"], Titles(books));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/opds/lists/books?id=file%3AListening")).StatusCode);
    }
}
