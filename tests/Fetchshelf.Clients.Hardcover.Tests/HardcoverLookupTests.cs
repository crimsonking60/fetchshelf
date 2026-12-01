using System.Net;
using System.Text;
using System.Text.Json;

namespace Fetchshelf.Clients.Hardcover.Tests;

/// <summary>A book lookup at Hardcover: by an edition's ISBN or ASIN, and from a title search's hits.</summary>
public sealed class HardcoverLookupTests
{
    private static HardcoverClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> handler) =>
        new(
            new HttpClient(new FakeHttpMessageHandler(handler)),
            new HardcoverClientOptions { Token = "secret-token", UserAgent = "Fetchshelf/test", Endpoint = "https://hardcover.test/v1/graphql" },
            (_, _) => Task.CompletedTask);

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    // A 2012 paperback of a 1937 book: the year is the book's, not the edition's.
    private const string HobbitEdition = """
        {"data":{"editions":[{
          "pages": 300, "isbn_13": "9780547928227", "isbn_10": "054792822X", "asin": null,
          "book": {
            "id": 386446, "title": "The Hobbit", "slug": "the-hobbit", "release_year": 1937, "pages": 310,
            "description": "  A great modern classic.  ", "compilation": false,
            "cached_tags": {
              "Genre": [{"tag": "Classics", "count": 40}, {"tag": "Fantasy", "count": 90}, {"tag": "Fiction", "count": 70}],
              "Mood": [{"tag": "Adventurous", "count": 200}]
            },
            "contributions": [{"contribution": null, "author": {"name": "J.R.R. Tolkien"}}, {"contribution": "Illustrator", "author": {"name": "Alan Lee"}}],
            "book_series": [
              {"position": 3, "details": "3", "featured": false, "series": {"id": 1, "name": "Middle-earth Universe"}},
              {"position": 0, "details": "0", "featured": true, "series": {"id": 2, "name": "The Lord of the Rings"}}
            ]
          }
        }]}}
        """;

    [Fact]
    public async Task LookUpEdition_ReadsTheBooksYearSeriesAndGenres_AndTheEditionsPagesAndIsbn()
    {
        JsonElement variables = default;
        var client = CreateClient(request =>
        {
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            variables = body.RootElement.GetProperty("variables").Clone();
            return Json(HobbitEdition);
        });

        var book = await client.LookUpEditionAsync("9780547928227", null, null);

        Assert.Equal("9780547928227", variables.GetProperty("where").GetProperty("_or")[0].GetProperty("isbn_13").GetProperty("_eq").GetString());
        Assert.NotNull(book);
        Assert.Equal((386446L, "The Hobbit", 1937, 300, "9780547928227"), (book.Id, book.Title, book.ReleaseYear!.Value, book.Pages!.Value, book.Isbn));
        Assert.Equal("A great modern classic.", book.Description);
        Assert.False(book.Compilation);
        Assert.Equal(["J.R.R. Tolkien"], book.Authors);
        // Only the featured series; only the Genre tags, the most used first.
        Assert.Equal([new HardcoverLookupSeries("The Lord of the Rings", 0, "0")], book.Series);
        Assert.Equal(["Fantasy", "Fiction", "Classics"], book.Genres);
        Assert.Equal("https://hardcover.app/books/the-hobbit", book.Url);
    }

    [Fact]
    public async Task LookUpEdition_AnEditionWithoutPages_TakesTheBooks_AndNoFeaturedSeriesTheFirst()
    {
        var client = CreateClient(_ => Json("""
            {"data":{"editions":[{"pages": null, "isbn_13": null, "isbn_10": "0441013597",
              "book": {"id": 1, "title": "Dune", "release_year": 1965, "pages": 412, "cached_tags": "{\"Genre\":[{\"tag\":\"Science Fiction\",\"count\":5}]}",
                "book_series": [{"position": 1, "details": "1", "featured": false, "series": {"name": "Dune"}}]}}]}}
            """));

        var book = await client.LookUpEditionAsync(null, "0441013597", null);

        Assert.Equal((412, "0441013597"), (book!.Pages!.Value, book.Isbn));
        Assert.Equal([new HardcoverLookupSeries("Dune", 1, "1")], book.Series);
        Assert.Equal(["Science Fiction"], book.Genres);
    }

    [Fact]
    public async Task LookUpEdition_NoEdition_IsNull()
    {
        var client = CreateClient(_ => Json("""{"data":{"editions":[]}}"""));

        Assert.Null(await client.LookUpEditionAsync(null, null, "B00ABCDEFG"));
    }

    [Fact]
    public async Task LookUpEdition_AnAnswerWithoutTheBooksId_Throws()
    {
        var client = CreateClient(_ => Json("""{"data":{"editions":[{"pages": 1, "book": {"title": "Dune"}}]}}"""));

        await Assert.ThrowsAsync<HardcoverException>(() => client.LookUpEditionAsync("9780441013593", null, null));
    }

    [Fact]
    public async Task SearchBooks_EachHitCarriesWhatALookupReads()
    {
        var client = CreateClient(_ => Json("""
            {"data":{"search":{"results":{"hits":[
              {"document":{"id":"386446","slug":"the-hobbit","title":"The Hobbit","author_names":["J.R.R. Tolkien"],"release_year":1937,"pages":310,
                "isbns":["054792822X","9780547928227"],"description":"A classic.","genres":["Fantasy","Classics"],
                "featured_series":{"position":0,"details":"0","series":{"name":"The Lord of the Rings"}}}},
              {"document":{"title":"No Id","author_names":[]}}
            ]}}}}
            """));

        var hits = await client.SearchBooksAsync("The Hobbit J.R.R. Tolkien");

        var lookup = hits[0].Lookup!;
        Assert.Equal((386446L, 1937, 310, "9780547928227"), (lookup.Id, lookup.ReleaseYear!.Value, lookup.Pages!.Value, lookup.Isbn));
        Assert.Equal(["Fantasy", "Classics"], lookup.Genres);
        Assert.Equal([new HardcoverLookupSeries("The Lord of the Rings", 0, "0")], lookup.Series);
        Assert.Null(hits[1].Lookup);
    }

    [Fact]
    public async Task SearchBooks_ACollectionHit_IsMarkedSo()
    {
        var client = CreateClient(_ => Json("""
            {"data":{"search":{"results":{"hits":[
              {"document":{"id":5,"title":"The Hobbit & The Lord of the Rings","author_names":["J.R.R. Tolkien"],
                "featured_series":{"position":0,"details":"0-3","collection":true,"series":{"name":"The Lord of the Rings"}}}}
            ]}}}}
            """));

        var hits = await client.SearchBooksAsync("The Hobbit J.R.R. Tolkien");

        Assert.True(hits[0].Lookup!.Compilation);
    }
}
