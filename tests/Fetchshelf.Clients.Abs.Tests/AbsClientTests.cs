using System.Net;
using System.Net.Http.Json;
using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Clients.Abs.Tests;

public sealed class AbsClientTests
{
    private const string Token = "secret-token";

    private static AbsClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> handler) =>
        new(new HttpClient(new FakeHttpMessageHandler(handler)), new AbsClientOptions { BaseUrl = "http://abs.local", Token = Token });

    private static TorrentMetadata BuildMetadata() => new()
    {
        MamId = 1,
        VipStatus = VipStatus.NotVip,
        MediaType = MediaType.Audiobook,
        LegacyCategory = LegacyCategory.AudiobookGeneralFiction,
        Language = Language.English,
        Title = "The Way of Kings: Book One",
        Authors = ["Brandon Sanderson"],
        Narrators = ["Michael Kramer"],
        Series = [new Series { Name = "The Stormlight Archive", Entries = [SeriesEntry.ForNumber(1, "1")] }],
        MetadataSource = MetadataSource.Mam,
        UploadTime = DateTimeOffset.UtcNow,
        Description = "A great book.",
        Isbn = "1234567890",
    };

    [Fact]
    public async Task ListLibrariesAsync_ParsesLibrariesAndFolders_AndSendsBearerToken()
    {
        HttpRequestMessage? capturedRequest = null;
        var client = CreateClient(request =>
        {
            capturedRequest = request;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    libraries = new[]
                    {
                        new { id = "lib1", name = "Audiobooks", folders = new[] { new { id = "f1", fullPath = "/data/audiobooks" } } },
                    },
                }),
            };
        });

        var libraries = await client.ListLibrariesAsync();

        var library = Assert.Single(libraries);
        Assert.Equal("lib1", library.Id);
        Assert.Equal("Audiobooks", library.Name);
        var folder = Assert.Single(library.Folders);
        Assert.Equal("/data/audiobooks", folder.FullPath);
        Assert.Equal("Bearer", capturedRequest!.Headers.Authorization!.Scheme);
        Assert.Equal(Token, capturedRequest.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task SearchLibraryAsync_SendsLibraryIdAndQueryParam_AndParsesAuthors()
    {
        HttpRequestMessage? capturedRequest = null;
        var client = CreateClient(request =>
        {
            capturedRequest = request;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { authors = new[] { new { id = "a1", name = "Brandon Sanderson" } } }),
            };
        });

        var authors = await client.SearchLibraryAsync("lib1", "Brandon Sanderson");

        var author = Assert.Single(authors);
        Assert.Equal("a1", author.Id);
        Assert.Equal("Brandon Sanderson", author.Name);
        Assert.Equal("/api/libraries/lib1/search", capturedRequest!.RequestUri!.AbsolutePath);
        Assert.Equal("?q=Brandon%20Sanderson", capturedRequest.RequestUri.Query);
    }

    [Fact]
    public async Task GetAuthorItemsAsync_SendsIncludeItems_AndParsesLibraryItems()
    {
        HttpRequestMessage? capturedRequest = null;
        var client = CreateClient(request =>
        {
            capturedRequest = request;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    id = "a1",
                    libraryItems = new[] { new { id = "item1", path = "/data/audiobooks/Sanderson/Book" } },
                }),
            };
        });

        var items = await client.GetAuthorItemsAsync("a1");

        var item = Assert.Single(items);
        Assert.Equal("item1", item.Id);
        Assert.Equal("/data/audiobooks/Sanderson/Book", item.Path);
        Assert.Equal("/api/authors/a1", capturedRequest!.RequestUri!.AbsolutePath);
        Assert.Equal("?include=items", capturedRequest.RequestUri.Query);
    }

    [Fact]
    public async Task UpdateItemMetadataAsync_FullMetadata_SendsPatchWithSplitTitleAuthorsSeriesGenres()
    {
        HttpRequestMessage? capturedRequest = null;
        string? capturedBody = null;
        var client = CreateClient(request =>
        {
            capturedRequest = request;
            capturedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await client.UpdateItemMetadataAsync("item1", BuildMetadata());

        Assert.Equal(HttpMethod.Patch, capturedRequest!.Method);
        Assert.Equal("/api/items/item1/media", capturedRequest.RequestUri!.AbsolutePath);
        var payload = System.Text.Json.JsonDocument.Parse(capturedBody!).RootElement.GetProperty("metadata");
        Assert.Equal("The Way of Kings", payload.GetProperty("title").GetString());
        Assert.Equal("Book One", payload.GetProperty("subtitle").GetString());
        Assert.Equal("Brandon Sanderson", payload.GetProperty("authors")[0].GetProperty("name").GetString());
        Assert.Equal("Michael Kramer", payload.GetProperty("narrators")[0].GetString());
        Assert.Equal("The Stormlight Archive", payload.GetProperty("series")[0].GetProperty("name").GetString());
        Assert.Equal("1", payload.GetProperty("series")[0].GetProperty("sequence").GetString());
        Assert.Equal("A great book.", payload.GetProperty("description").GetString());
        Assert.Equal("1234567890", payload.GetProperty("isbn").GetString());
        Assert.Contains("General Fiction", payload.GetProperty("genres").EnumerateArray().Select(g => g.GetString()));
    }

    [Fact]
    public async Task UpdateItemMetadataAsync_WithMamGenreNames_SendsMamsNames_AndTheMainCategory()
    {
        string? body = null;
        var client = new AbsClient(
            new HttpClient(new FakeHttpMessageHandler(request =>
            {
                body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return new HttpResponseMessage(HttpStatusCode.OK);
            })),
            new AbsClientOptions { BaseUrl = "http://abs.local", Token = Token, MamGenreNames = true });

        await client.UpdateItemMetadataAsync("item1", BuildMetadata() with
        {
            FictionCategory = FictionCategory.Nonfiction,
            GenreCategories = new HashSet<GenreCategory> { GenreCategory.Politics },
        });

        var genres = System.Text.Json.JsonDocument.Parse(body!).RootElement.GetProperty("metadata").GetProperty("genres").EnumerateArray().Select(g => g.GetString());
        Assert.Contains("Nonfiction", genres);
        Assert.Contains("Politics/Sociology", genres);
    }

    [Fact]
    public async Task UpdateItemMetadataAsync_LookedUp_SendsTheYearAndDescription_AndNoYearWhenThereIsNone()
    {
        var bodies = new List<string>();
        var client = CreateClient(request =>
        {
            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await client.UpdateItemMetadataAsync("item1", BuildMetadata(), new LookedUpDetails { PublishedYear = 2010, Description = "Looked up." });
        await client.UpdateItemMetadataAsync("item1", BuildMetadata());

        var found = System.Text.Json.JsonDocument.Parse(bodies[0]).RootElement.GetProperty("metadata");
        Assert.Equal("2010", found.GetProperty("publishedYear").GetString());
        Assert.Equal("Looked up.", found.GetProperty("description").GetString());
        // No year: the one Audiobookshelf has is left as it is.
        Assert.False(System.Text.Json.JsonDocument.Parse(bodies[1]).RootElement.GetProperty("metadata").TryGetProperty("publishedYear", out _));
    }

    [Fact]
    public async Task Collections_AreMadeChangedAndDeleted_AndOneGoneIsNullOrAlreadyDeleted()
    {
        var requests = new List<(HttpMethod Method, string Path, string? Body)>();
        var client = CreateClient(request =>
        {
            requests.Add((request.Method, request.RequestUri!.AbsolutePath, request.Content?.ReadAsStringAsync().GetAwaiter().GetResult()));
            if (request.RequestUri.AbsolutePath.EndsWith("/gone", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return request.Method == HttpMethod.Delete
                ? new HttpResponseMessage(HttpStatusCode.OK)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"col1","libraryId":"lib1","name":"Read next","books":[{"id":"li1","media":{}},{"id":"li2"}]}"""),
                };
        });

        var made = await client.CreateCollectionAsync("lib1", "Read next", ["li1", "li2"]);
        Assert.Equal(("col1", "lib1", "Read next"), (made.Id, made.LibraryId, made.Name));
        Assert.Equal(["li1", "li2"], made.BookIds);
        Assert.Equal((HttpMethod.Post, "/api/collections"), (requests[0].Method, requests[0].Path));
        Assert.Equal("""{"libraryId":"lib1","name":"Read next","books":["li1","li2"]}""", requests[0].Body);

        await client.AddToCollectionAsync("col1", ["li3"]);
        await client.RemoveFromCollectionAsync("col1", ["li1"]);
        await client.UpdateCollectionAsync("col1", "Holiday", ["li2", "li3"]);
        Assert.Equal(
            [(HttpMethod.Post, "/api/collections/col1/batch/add"), (HttpMethod.Post, "/api/collections/col1/batch/remove"), (HttpMethod.Patch, "/api/collections/col1")],
            requests.Skip(1).Select(r => (r.Method, r.Path)));
        Assert.Equal("""{"name":"Holiday","books":["li2","li3"]}""", requests[3].Body);

        Assert.Null(await client.GetCollectionAsync("gone"));
        await client.DeleteCollectionAsync("gone");
        await client.DeleteCollectionAsync("col1");
    }

    [Fact]
    public async Task DeleteItemAsync_ItemId_TargetsThatItem()
    {
        HttpRequestMessage? capturedRequest = null;
        var client = CreateClient(request =>
        {
            capturedRequest = request;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await client.DeleteItemAsync("item1");

        Assert.Equal(HttpMethod.Delete, capturedRequest!.Method);
        Assert.Equal("/api/items/item1", capturedRequest.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task ScanLibraryAsync_PostsToTheLibrarysScan()
    {
        HttpRequestMessage? capturedRequest = null;
        var client = CreateClient(request =>
        {
            capturedRequest = request;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await client.ScanLibraryAsync("lib 1");

        Assert.Equal(HttpMethod.Post, capturedRequest!.Method);
        Assert.Equal("/api/libraries/lib%201/scan", capturedRequest.RequestUri!.AbsolutePath);
        Assert.Equal(string.Empty, capturedRequest.RequestUri.Query); // no force rescan
    }

    [Fact]
    public async Task ScanLibraryAsync_Refused_Throws()
    {
        var client = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.ScanLibraryAsync("lib1"));

        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }
}
