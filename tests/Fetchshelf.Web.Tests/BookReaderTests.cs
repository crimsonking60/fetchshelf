using System.Net;
using System.Text.Json;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>The Books page's epub reader: its page, its check, and the files it serves from inside the epub.</summary>
public sealed class BookReaderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-book-reader-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Ebooks => Path.Combine(_root, "ebooks");

    private string Config(string extra = "") => $"""
        mam_id = ""

        [[library]]
        name = "Ebooks"
        category = "ebooks"
        library_dir = "{Ebooks}"
        {extra}
        """;

    /// <summary>Puts a book's files in its library folder and records the torrent the way the Link job would.</summary>
    private async Task SeedAsync(FetchshelfWebAppFixture fixture, string hash, string title, params (string Name, byte[] Bytes)[] files)
    {
        var folder = Path.Combine(Ebooks, "Ada Quill", title);
        Directory.CreateDirectory(folder);
        foreach (var (name, bytes) in files)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, name), bytes);
        }

        var metadata = OrganizerTestSupport.BuildMetadata(title, ["Ada Quill"]) with { MediaType = MediaType.Ebook };
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        dbContext.Torrents.Add(new TorrentEntity
        {
            Id = hash,
            MamId = 1,
            NormalizedTitleKey = TitleNormalizer.Normalize(title),
            Title = title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = folder,
            ChosenEbookExtension = Path.GetExtension(files[0].Name).TrimStart('.'),
            LinkedFilesJson = JsonSerializer.Serialize(files.Select(file => new LinkedFileRecord(file.Name, file.Bytes.Length)).ToList()),
        });
        await dbContext.SaveChangesAsync();
    }

    private async Task<FetchshelfWebAppFixture> LanternAsync(TestEpub? epub = null, string extra = "")
    {
        var fixture = new FetchshelfWebAppFixture(Config(extra));
        await SeedAsync(fixture, "lantern", "Lantern", ("Lantern.epub", (epub ?? TestEpub.Clean3()).Bytes()), ("Lantern.pdf", "%PDF-1.4"u8.ToArray()));
        return fixture;
    }

    [Fact]
    public async Task BookDetail_OffersRead_ForEpubFilesOnly()
    {
        using var fixture = await LanternAsync();

        var detail = await fixture.CreateClient().GetStringAsync("/books/lantern");

        Assert.Contains("href=\"/books/lantern/ebook/0/read\"", detail);
        Assert.DoesNotContain("/ebook/1/read", detail);
    }

    [Fact]
    public async Task ReadPage_ListsTheChapters_AndShowsTheChosenOneInASandboxedFrame()
    {
        using var fixture = await LanternAsync();

        var page = await fixture.CreateClient().GetStringAsync("/books/lantern/ebook/0/read?chapter=2");

        Assert.Contains(">1. The Beginning</option>", page);
        Assert.Contains("<option value=\"2\" selected=\"selected\">2. The End</option>", page);
        Assert.Contains("<iframe id=\"epub-chapter\" class=\"epub-chapter\" sandbox=\"allow-same-origin\" title=\"The End\" src=\"/books/lantern/ebook/0/content/OEBPS/text/ch%202.xhtml\">", page);
        Assert.Contains("href=\"/books/lantern/ebook/0/read?chapter=1\"", page);
        // A clean book: the check stays closed.
        Assert.Contains("<details id=\"book-check\" class=\"book-check\">", page);
        Assert.Contains("Dusk Press", page);
    }

    [Fact]
    public async Task ReadPage_AWarning_OpensTheCheck()
    {
        using var fixture = await LanternAsync(TestEpub.Clean3().Set("OEBPS/text/ch1.xhtml", TestEpub.Chapter("<p>Hi</p><script>alert(1)</script>")));

        var page = await fixture.CreateClient().GetStringAsync("/books/lantern/ebook/0/read");

        Assert.Contains("<details id=\"book-check\" class=\"book-check\" open=\"open\">", page);
        Assert.Contains("book-check-severity-warning", page);
        Assert.Contains("<code>OEBPS/text/ch1.xhtml</code>", page);
    }

    [Fact]
    public async Task ReadPage_DamagedFile_ShowsTheErrorAndNoReader()
    {
        var fixture = new FetchshelfWebAppFixture(Config());
        using var _ = fixture;
        await SeedAsync(fixture, "broken", "Broken", ("Broken.epub", "not a zip"u8.ToArray()));

        var page = await fixture.CreateClient().GetStringAsync("/books/broken/ebook/0/read");

        Assert.Contains("book-check-severity-error", page);
        Assert.Contains("or is a damaged one", page);
        Assert.DoesNotContain("<iframe", page);
    }

    [Fact]
    public async Task ReadPage_NotAnEpub_IsNotFound()
    {
        using var fixture = await LanternAsync();

        var response = await fixture.CreateClient().GetAsync("/books/lantern/ebook/1/read");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Content_AChapter_WithItsTypeThePolicyAndNosniff()
    {
        using var fixture = await LanternAsync();

        using var response = await fixture.CreateClient().GetAsync("/books/lantern/ebook/0/content/OEBPS/text/ch%202.xhtml");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xhtml+xml", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("It was light.", await response.Content.ReadAsStringAsync());
        Assert.Equal(Catalog.EpubContent.ContentSecurityPolicy, response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("script-src 'none'", Catalog.EpubContent.ContentSecurityPolicy);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.NotNull(response.Headers.ETag);
    }

    [Fact]
    public async Task Content_AnImageInASubfolder_AndAStylesheet()
    {
        using var fixture = await LanternAsync();
        var client = fixture.CreateClient();

        using var image = await client.GetAsync("/books/lantern/ebook/0/content/OEBPS/images/cover.jpg");
        using var css = await client.GetAsync("/books/lantern/ebook/0/content/OEBPS/styles/book.css");

        Assert.Equal("image/jpeg", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TestEpub.Jpeg, await image.Content.ReadAsByteArrayAsync());
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Content_AChapterThatIsNotWellFormed_IsServedAsHtml()
    {
        using var fixture = await LanternAsync(TestEpub.Clean3().Set("OEBPS/text/ch1.xhtml", TestEpub.Chapter("<p>Open<br></p>")));

        using var response = await fixture.CreateClient().GetAsync("/books/lantern/ebook/0/content/OEBPS/text/ch1.xhtml");

        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">", "application/xhtml+xml")]
    [InlineData("", "text/html")]
    public async Task Content_HtmlEntities_StayXhtml_OnlyUnderAnXhtmlDoctype(string doctype, string expected)
    {
        var chapter = TestEpub.Chapter("<p>Dark&nbsp;night</p>").Replace(
            "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">", doctype, StringComparison.Ordinal);
        using var fixture = await LanternAsync(TestEpub.Clean3().Set("OEBPS/text/ch1.xhtml", chapter));

        using var response = await fixture.CreateClient().GetAsync("/books/lantern/ebook/0/content/OEBPS/text/ch1.xhtml");

        Assert.Equal(expected, response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("OEBPS/js/app.js")]
    [InlineData("OEBPS/data.bin")]
    [InlineData("OEBPS/text/gone.xhtml")]
    [InlineData("OEBPS/../META-INF/container.xml")]
    [InlineData("OEBPS/%2E%2E/META-INF/container.xml")]
    [InlineData("META-INF/container.xml")]
    public async Task Content_ScriptsUnknownTypesMissingEntriesAndDotDot_AreNotFound(string path)
    {
        using var fixture = await LanternAsync(TestEpub.Clean3().Set("OEBPS/js/app.js", "alert(1)").Set("OEBPS/data.bin", "x"));

        using var response = await fixture.CreateClient().GetAsync($"/books/lantern/ebook/0/content/{path}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Content_AnOversizedEntry_IsRefused()
    {
        var big = new byte[(int)Core.Metadata.EpubInspector.LargeEntry + 1];
        using var fixture = await LanternAsync(TestEpub.Clean3().Set("OEBPS/images/huge.png", big));

        using var response = await fixture.CreateClient().GetAsync("/books/lantern/ebook/0/content/OEBPS/images/huge.png");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Content_ChangesNothing_ForEveryMethodButGet()
    {
        using var fixture = await LanternAsync();

        using var response = await fixture.CreateClient().PostAsync("/books/lantern/ebook/0/content/OEBPS/text/ch1.xhtml", new StringContent(""));

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }
}
