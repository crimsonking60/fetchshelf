using System.Net;
using System.Text.Json;

namespace Fetchshelf.Clients.Covers.Tests;

/// <summary>Open Library's book API for book lookups, against a fake server.</summary>
public sealed class OpenLibraryBooksClientTests
{
    private static readonly CoverClientOptions Options = new() { UserAgent = "Fetchshelf/test", OpenLibrarySpacing = TimeSpan.Zero };

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static OpenLibraryBooksClient Client(Func<HttpRequestMessage, HttpResponseMessage> handler) =>
        new(new HttpClient(new FakeHttpMessageHandler(handler)), Options);

    [Fact]
    public async Task EditionByIsbn_ReadsItsWorkPagesAndIsbns_FromTheBookApi()
    {
        HttpRequestMessage? sent = null;
        var edition = await Client(request =>
        {
            sent = request;
            return Json("""{"works":[{"key":"/works/OL27482W"}],"number_of_pages":300,"isbn_13":["9780547928227"],"isbn_10":["054792822X"],"publish_date":"2012"}""");
        }).GetEditionByIsbnAsync("9780547928227");

        Assert.Equal("https://openlibrary.org/isbn/9780547928227.json", sent!.RequestUri!.ToString());
        Assert.Equal("Fetchshelf/test", sent.Headers.UserAgent.ToString());
        Assert.Equal(new OpenLibraryEdition("/works/OL27482W", 300, "9780547928227", "054792822X"), edition);
    }

    [Fact]
    public async Task EditionByIsbn_NotThere_IsNull()
    {
        Assert.Null(await Client(_ => new HttpResponseMessage(HttpStatusCode.NotFound)).GetEditionByIsbnAsync("9780000000000"));
    }

    [Fact]
    public async Task WorkYear_IsItsFirstPublishDatesYear_NotAnEditions()
    {
        HttpRequestMessage? sent = null;
        var year = await Client(request => { sent = request; return Json("""{"first_publish_date":"September 21, 1937"}"""); })
            .GetWorkFirstPublishYearAsync("/works/OL27482W");

        Assert.Equal("https://openlibrary.org/works/OL27482W.json", sent!.RequestUri!.ToString());
        Assert.Equal(1937, year);
    }

    [Fact]
    public async Task WorkYear_AKeyThatIsntAWorks_IsNotAskedFor()
    {
        var asked = false;
        var year = await Client(_ => { asked = true; return Json("{}"); }).GetWorkFirstPublishYearAsync("/authors/OL1A");

        Assert.Null(year);
        Assert.False(asked);
    }

    [Fact]
    public async Task Search_SendsTitleAndAuthorOnly_AndReadsEachResult()
    {
        HttpRequestMessage? sent = null;
        var results = await Client(request =>
        {
            sent = request;
            return Json("""{"docs":[{"key":"/works/OL27482W","title":"The Hobbit","author_name":["J.R.R. Tolkien"],"first_publish_year":1937,"number_of_pages_median":310,"isbn":["9780547928227"]},{"title":"No key"}]}""");
        }).SearchAsync("The Hobbit", "J.R.R. Tolkien");

        Assert.StartsWith("https://openlibrary.org/search.json?title=The%20Hobbit&author=J.R.R.%20Tolkien&fields=", sent!.RequestUri!.AbsoluteUri);
        var result = Assert.Single(results);
        Assert.Equal(("/works/OL27482W", "The Hobbit", 1937, 310), (result.Key, result.Title, result.FirstPublishYear!.Value, result.Pages!.Value));
        Assert.Equal(["J.R.R. Tolkien"], result.Authors);
        Assert.Equal(["9780547928227"], result.Isbns);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ARefusal_Throws(HttpStatusCode status)
    {
        await Assert.ThrowsAsync<CoverServiceRefusedException>(() => Client(_ => new HttpResponseMessage(status)).SearchAsync("Dune", "Frank Herbert"));
    }

    [Fact]
    public async Task AnAnswerThatIsntJson_Throws()
    {
        await Assert.ThrowsAnyAsync<JsonException>(() => Client(_ => Json("<html>")).GetEditionByIsbnAsync("9780547928227"));
    }

    [Theory]
    [InlineData("1937", 1937)]
    [InlineData("1937-09-21", 1937)]
    [InlineData("Sept. 1937", 1937)]
    [InlineData("unknown", null)]
    [InlineData(null, null)]
    public void YearIn_FindsTheFourDigitYear(string? date, int? year) => Assert.Equal(year, OpenLibraryBooksClient.YearIn(date));
}
