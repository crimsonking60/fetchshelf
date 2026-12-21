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

/// <summary>The Books page's comic reader: its page, its check, and the pages it serves from inside the comic.</summary>
public sealed class ComicReaderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-comic-reader-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Comics => Path.Combine(_root, "comics");

    private string Config() => $"""
        mam_id = ""

        [[library]]
        name = "Comics"
        category = "comics"
        library_dir = "{Comics}"
        """;

    /// <summary>Four pages of the same size, not in their order, then ComicInfo.xml.</summary>
    private static (string Name, byte[] Bytes)[] Clean(params (string Element, string Value)[] comicInfo) =>
    [
        ("001.jpg", TestImages.Jpeg(1988, 3056)),
        ("002.png", TestImages.Png(1988, 3056)),
        ("004.jpg", TestImages.Jpeg(1988, 3056)),
        ("003.jpg", TestImages.Jpeg(1988, 3056)),
        ("ComicInfo.xml", TestImages.ComicInfo([("Series", "Nightfall"), ("Writer", "Ada Quill"), .. comicInfo])),
    ];

    /// <summary>Puts a book's files in its library folder and records the torrent the way the Link job would.</summary>
    private async Task<FetchshelfWebAppFixture> SeedAsync(params (string Name, byte[] Bytes)[] files)
    {
        var fixture = new FetchshelfWebAppFixture(Config());
        var folder = Path.Combine(Comics, "Ada Quill", "Nightfall");
        Directory.CreateDirectory(folder);
        foreach (var (name, bytes) in files)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, name), bytes);
        }

        var metadata = OrganizerTestSupport.BuildMetadata("Nightfall", ["Ada Quill"]) with { MediaType = MediaType.ComicBook };
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        dbContext.Torrents.Add(new TorrentEntity
        {
            Id = "nightfall",
            MamId = 1,
            NormalizedTitleKey = TitleNormalizer.Normalize("Nightfall"),
            Title = "Nightfall",
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = folder,
            ChosenEbookExtension = Path.GetExtension(files[0].Name).TrimStart('.'),
            LinkedFilesJson = JsonSerializer.Serialize(files.Select(file => new LinkedFileRecord(file.Name, file.Bytes.Length)).ToList()),
        });
        await dbContext.SaveChangesAsync();
        return fixture;
    }

    private Task<FetchshelfWebAppFixture> NightfallAsync(params (string Element, string Value)[] comicInfo) =>
        SeedAsync(("Nightfall.cbz", TestImages.Zip(Clean(comicInfo))));

    [Theory]
    [InlineData("cbz")]
    [InlineData("cbr")]
    public async Task BookDetail_OffersRead_ForCbzAndCbr(string extension)
    {
        var bytes = extension == "cbz" ? TestImages.Zip(Clean()) : await File.ReadAllBytesAsync(TestRar.Write(_root, "x.cbr", Clean()));
        using var fixture = await SeedAsync(($"Nightfall.{extension}", bytes));

        var detail = await fixture.CreateClient().GetStringAsync("/books/nightfall");

        Assert.Contains("href=\"/books/nightfall/ebook/0/comic\"", detail);
        // Beside Read, the CBZ download says what it does, so the two don't read as one "Read as CBZ".
        Assert.Equal(extension == "cbr", detail.Contains(">Download as CBZ</a>", StringComparison.Ordinal));
        Assert.DoesNotContain(">as CBZ</a>", detail);
        // The downloads come first, then Read.
        if (extension == "cbr")
        {
            Assert.True(detail.IndexOf(">Download as CBZ</a>", StringComparison.Ordinal) < detail.IndexOf("/ebook/0/comic", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task BookDetail_NoRead_ForAPdf()
    {
        using var fixture = await SeedAsync(("Nightfall.pdf", "%PDF-1.4"u8.ToArray()));

        var detail = await fixture.CreateClient().GetStringAsync("/books/nightfall");

        Assert.DoesNotContain("/comic\"", detail);
    }

    [Fact]
    public async Task ComicPage_ListsThePagesInOrder_AndShowsTheChosenOne()
    {
        using var fixture = await NightfallAsync();

        var page = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/books/nightfall/ebook/0/comic?p=2"));

        Assert.Contains("<option value=\"1\">1 of 4, 001.jpg</option>", page);
        Assert.Contains("<option value=\"2\" selected=\"selected\">2 of 4, 002.png</option>", page);
        Assert.Contains("<option value=\"4\">4 of 4, 004.jpg</option>", page);
        Assert.Contains("<img id=\"comic-page\" src=\"/books/nightfall/ebook/0/page/2\" alt=\"Page 2 of 4\" />", page);
        Assert.Contains("id=\"comic-previous\" class=\"button-link book-reader-step\" href=\"/books/nightfall/ebook/0/comic?p=1\"", page);
        Assert.Contains("id=\"comic-next\" class=\"button-link book-reader-step\" href=\"/books/nightfall/ebook/0/comic?p=3\"", page);
        Assert.True(page.IndexOf("id=\"comic-previous\"", StringComparison.Ordinal) < page.IndexOf("id=\"comic-next\"", StringComparison.Ordinal));
        // A clean comic: the check stays closed.
        Assert.Contains("<details id=\"book-check\" class=\"book-check\">", page);
        Assert.Contains("Nightfall", page);
    }

    [Fact]
    public async Task ComicPage_RightToLeft_PutsNextOnTheLeft_AndSaysSo()
    {
        using var fixture = await NightfallAsync(("Manga", "YesAndRightToLeft"));

        var page = await fixture.CreateClient().GetStringAsync("/books/nightfall/ebook/0/comic");

        Assert.Contains("data-rtl=\"true\"", page);
        Assert.True(page.IndexOf("id=\"comic-next\"", StringComparison.Ordinal) < page.IndexOf("id=\"comic-previous\"", StringComparison.Ordinal));
        Assert.Contains("reads right to left", page);
    }

    [Fact]
    public async Task ComicPage_AWarning_OpensTheCheck()
    {
        using var fixture = await NightfallAsync(("PageCount", "9"));

        var page = await fixture.CreateClient().GetStringAsync("/books/nightfall/ebook/0/comic");

        Assert.Contains("<details id=\"book-check\" class=\"book-check\" open=\"open\">", page);
        Assert.Contains("book-check-severity-warning", page);
        Assert.Contains("says 9 pages", page);
    }

    [Fact]
    public async Task ComicPage_DamagedFile_ShowsTheErrorAndNoReader()
    {
        using var fixture = await SeedAsync(("Nightfall.cbz", "not a zip"u8.ToArray()));

        var page = await fixture.CreateClient().GetStringAsync("/books/nightfall/ebook/0/comic");

        Assert.Contains("book-check-severity-error", page);
        Assert.Contains("neither a zip nor a RAR", page);
        Assert.DoesNotContain("<img id=\"comic-page\"", page);
    }

    [Fact]
    public async Task ComicPage_NotAComic_IsNotFound()
    {
        using var fixture = await SeedAsync(("Nightfall.pdf", "%PDF-1.4"u8.ToArray()));

        var response = await fixture.CreateClient().GetAsync("/books/nightfall/ebook/0/comic");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Page_ServedWithItsSniffedType_AndNosniff()
    {
        using var fixture = await NightfallAsync();

        using var response = await fixture.CreateClient().GetAsync("/books/nightfall/ebook/0/page/2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TestImages.Png(1988, 3056), await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.NotNull(response.Headers.ETag);
    }

    [Fact]
    public async Task Page_OfACbr()
    {
        var rar = TestRar.Write(_root, "x.cbr", Clean());
        using var fixture = await SeedAsync(("Nightfall.cbr", await File.ReadAllBytesAsync(rar)));

        using var response = await fixture.CreateClient().GetAsync("/books/nightfall/ebook/0/page/4");

        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Page_PastTheEnd_NotAnImage_OrTooLarge_IsNotFound(int number)
    {
        byte[] large = [.. TestImages.Jpeg(100, 100), .. new byte[51 * 1024 * 1024]];
        using var fixture = await SeedAsync(("Nightfall.cbz", TestImages.Zip(
            ("01.jpg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray()),
            ("02.jpg", large),
            ("03.jpg", TestImages.Jpeg(100, 100)),
            ("04.jpg", TestImages.Jpeg(100, 100)))));

        using var response = await fixture.CreateClient().GetAsync($"/books/nightfall/ebook/0/page/{number}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }
}
