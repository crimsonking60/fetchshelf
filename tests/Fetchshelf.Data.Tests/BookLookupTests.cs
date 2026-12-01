using System.Net;
using Fetchshelf.Clients.Covers;
using Fetchshelf.Clients.Hardcover;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Tests;

/// <summary>Book lookups: the Hardcover and Open Library sources, their chain, and the Link job's lookup pass.</summary>
public sealed class BookLookupTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-book-lookup-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly CoverClientOptions Options = new() { UserAgent = "Fetchshelf/test", OpenLibrarySpacing = TimeSpan.Zero };

    private sealed class Handler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? string.Empty;
            Asked.Add(body.Contains("EditionLookup", StringComparison.Ordinal) ? "edition" : body.Contains("SearchBooks", StringComparison.Ordinal) ? "search" : request.RequestUri!.PathAndQuery);
            return Task.FromResult(respond(request, body));
        }
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static CoverQuery Book(string title = "The Hobbit", string author = "J.R.R. Tolkien", string? isbn = null, MediaType mediaType = MediaType.Ebook, string? asin = null) =>
        CoverQuery.For(1, OrganizerTestSupport.BuildMetadata(title, [author]) with { MediaType = mediaType, Isbn = isbn, Asin = asin });

    private static (HardcoverLookupSource Source, Handler Api) Hardcover(Func<string, string> graphql)
    {
        var api = new Handler((_, body) => Json(graphql(body)));
        var client = new HardcoverClient(new HttpClient(api), new HardcoverClientOptions { Token = "token", UserAgent = "Fetchshelf/test" }, (_, _) => Task.CompletedTask);
        return (new HardcoverLookupSource(client, new RequestSpacer(TimeSpan.Zero)), api);
    }

    private static (OpenLibraryLookupSource Source, Handler Api) OpenLibrary(Func<string, HttpResponseMessage> answer)
    {
        var api = new Handler((request, _) => answer(request.RequestUri!.PathAndQuery));
        return (new OpenLibraryLookupSource(new OpenLibraryBooksClient(new HttpClient(api), Options)), api);
    }

    private const string HobbitEdition = """
        {"data":{"editions":[{"pages":300,"isbn_13":"9780547928227","book":{"id":386446,"title":"The Hobbit","release_year":1937,"compilation":false,
          "book_series":[{"position":0,"details":"0","featured":true,"series":{"name":"The Lord of the Rings"}}]}}]}}
        """;

    private static string Hits(string title, string author, int? year = 1937) =>
        "{\"data\":{\"search\":{\"results\":{\"hits\":[{\"document\":{\"id\":386446,\"title\":\"" + title + "\",\"author_names\":[\"" + author + "\"]"
        + (year is { } y ? $",\"release_year\":{y}" : "") + "}}]}}}}";

    [Fact]
    public async Task Hardcover_ByIsbn_TakesTheEditionsBook()
    {
        var (source, api) = Hardcover(_ => HobbitEdition);

        var found = await source.FindAsync(Book(isbn: "9780547928227"));

        Assert.Equal(["edition"], api.Asked);
        Assert.Equal((BookLookup.Hardcover, BookLookup.ByIsbn, "386446", 1937, 300), (found!.Source, found.MatchedBy, found.ExternalId, found.PublishedYear!.Value, found.Pages!.Value));
        Assert.Equal([new LookupSeries("The Lord of the Rings", 0, "0")], found.Series);
    }

    [Fact]
    public async Task Hardcover_ByAsin_ForAnAudiobook()
    {
        var (source, _) = Hardcover(body => body.Contains("B00TEST123", StringComparison.Ordinal) ? HobbitEdition : """{"data":{"editions":[]}}""");

        var found = await source.FindAsync(Book(mediaType: MediaType.Audiobook, asin: "B00TEST123"));

        Assert.Equal(BookLookup.ByAsin, found!.MatchedBy);
    }

    [Fact]
    public async Task Hardcover_NoEditionByIsbn_SearchesByTitleAndAuthor()
    {
        var (source, api) = Hardcover(body => body.Contains("EditionLookup", StringComparison.Ordinal) ? """{"data":{"editions":[]}}""" : Hits("The Hobbit", "J. R. R. Tolkien"));

        var found = await source.FindAsync(Book(isbn: "9780547928227"));

        Assert.Equal(["edition", "search"], api.Asked);
        Assert.Equal((BookLookup.ByTitle, 1937), (found!.MatchedBy, found.PublishedYear!.Value));
    }

    [Theory]
    [InlineData("The Hobbit", "Someone Else")]
    [InlineData("The Hobbit & The Lord of the Rings", "J.R.R. Tolkien")]
    public async Task Hardcover_ATitleHitWithAnotherAuthorOrTitle_IsNotTheBook(string title, string author)
    {
        var (source, _) = Hardcover(_ => Hits(title, author));

        Assert.Null(await source.FindAsync(Book()));
    }

    [Fact]
    public async Task Hardcover_AnAnswerOfAnotherShape_RefusesForTheRun()
    {
        var (source, _) = Hardcover(_ => """{"data":{"editions":[{"book":{"title":"No id"}}]}}""");

        await Assert.ThrowsAsync<CoverSourceRefusedException>(() => source.FindAsync(Book(isbn: "9780547928227")));
    }

    [Fact]
    public async Task OpenLibrary_ByIsbn_TheWorksYear()
    {
        var (source, api) = OpenLibrary(path => path.StartsWith("/isbn/", StringComparison.Ordinal)
            ? Json("""{"works":[{"key":"/works/OL27482W"}],"number_of_pages":300,"isbn_13":["9780547928227"]}""")
            : Json("""{"first_publish_date":"1937"}"""));

        var found = await source.FindAsync(Book(isbn: "9780547928227"));

        Assert.Equal(["/isbn/9780547928227.json", "/works/OL27482W.json"], api.Asked);
        Assert.Equal((BookLookup.OpenLibrary, BookLookup.ByIsbn, "/works/OL27482W", 1937, 300), (found!.Source, found.MatchedBy, found.ExternalId, found.PublishedYear!.Value, found.Pages!.Value));
    }

    [Fact]
    public async Task OpenLibrary_ByTitle_TheFirstResultThatIsTheBook()
    {
        var (source, _) = OpenLibrary(_ => Json("""
            {"docs":[{"key":"/works/OL1W","title":"The Hobbit","author_name":["Someone Else"],"first_publish_year":2001},
                     {"key":"/works/OL27482W","title":"The Hobbit","author_name":["J.R.R. Tolkien"],"first_publish_year":1937}]}
            """));

        var found = await source.FindAsync(Book());

        Assert.Equal(("/works/OL27482W", 1937), (found!.ExternalId, found.PublishedYear!.Value));
    }

    [Fact]
    public async Task Chain_HardcoverWithoutAYear_AsksOpenLibraryForTheYearAlone()
    {
        var (hardcover, _) = Hardcover(_ => Hits("The Hobbit", "J.R.R. Tolkien", year: null));
        var (openLibrary, _) = OpenLibrary(_ => Json("""{"docs":[{"key":"/works/OL27482W","title":"The Hobbit","author_name":["J.R.R. Tolkien"],"first_publish_year":1937,"number_of_pages_median":999}]}"""));

        var found = await new ChainedBookLookupSource([hardcover, openLibrary]).FindAsync(Book());

        Assert.Equal((BookLookup.Hardcover, 1937, BookLookup.OpenLibrary), (found!.Source, found.PublishedYear!.Value, found.YearSource));
        Assert.Null(found.Pages); // only the year is taken from Open Library
    }

    [Fact]
    public async Task Chain_ARefusingSource_IsLeftOut_AndTheNextAsked_WhileEveryOneRefusingEndsTheRun()
    {
        var (hardcover, hardcoverApi) = Hardcover(_ => throw new HttpRequestException("unused"));
        var refusing = new Handler((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var refusingHardcover = new HardcoverLookupSource(
            new HardcoverClient(new HttpClient(refusing), new HardcoverClientOptions { Token = "t", UserAgent = "Fetchshelf/test" }), new RequestSpacer(TimeSpan.Zero));
        var (openLibrary, _) = OpenLibrary(_ => Json("""{"docs":[{"key":"/works/OL27482W","title":"The Hobbit","author_name":["J.R.R. Tolkien"],"first_publish_year":1937}]}"""));
        var chain = new ChainedBookLookupSource([refusingHardcover, openLibrary]);

        Assert.Equal(BookLookup.OpenLibrary, (await chain.FindAsync(Book()))!.Source);
        Assert.Equal(BookLookup.OpenLibrary, (await chain.FindAsync(Book()))!.Source);
        Assert.Single(refusing.Asked); // not asked again in the run
        Assert.Empty(hardcoverApi.Asked);

        var (refusingOpenLibrary, _) = OpenLibrary(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var allRefusing = new ChainedBookLookupSource([refusingOpenLibrary]);
        await Assert.ThrowsAsync<CoverSourceRefusedException>(() => allRefusing.FindAsync(Book()));
    }

    private static FakeSource YearFrom(string source, int? year) =>
        new(_ => new BookLookupResult(source, BookLookup.ByIsbn, "1") { PublishedYear = year });

    [Theory]
    // A year before printing that no other source backs: Hardcover's 19 for a novel of 1889.
    [InlineData(19, 1889, 1889, BookLookup.OpenLibrary)]
    [InlineData(19, null, null, null)]
    // An old text both find that old is kept.
    [InlineData(800, 1100, 800, null)]
    // An impossible year is replaced, or left out.
    [InlineData(2090, 1937, 1937, BookLookup.OpenLibrary)]
    [InlineData(0, null, null, null)]
    // A plausible year needs no other source; a missing one takes only a plausible one.
    [InlineData(1937, 1, 1937, null)]
    [InlineData(null, 19, null, null)]
    public async Task Chain_AYearThatFailsTheCheck_IsReplacedOrBackedByTheNextSource_OrLeftOut(
        int? hardcoverYear, int? openLibraryYear, int? expectedYear, string? expectedYearSource)
    {
        var openLibrary = YearFrom(BookLookup.OpenLibrary, openLibraryYear);
        var chain = new ChainedBookLookupSource(
            [YearFrom(BookLookup.Hardcover, hardcoverYear), openLibrary], timeProvider: new Clock(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)));

        var found = await chain.FindAsync(Book());

        Assert.Equal((BookLookup.Hardcover, expectedYear, expectedYearSource), (found!.Source, found.PublishedYear, found.YearSource));
        Assert.Equal(hardcoverYear is >= 1450 and <= 2027 ? 0 : 1, openLibrary.Asked.Count);
    }

    // ---- the lookup pass ----

    private sealed class FakeSource(Func<CoverQuery, BookLookupResult?> find) : IBookLookupSource
    {
        public List<string> Asked { get; } = [];

        public Func<CoverQuery, bool> CanFindBook { get; init; } = _ => true;

        public bool CanFind(CoverQuery book) => CanFindBook(book);

        public Task<BookLookupResult?> FindAsync(CoverQuery book, CancellationToken cancellationToken = default)
        {
            Asked.Add(book.Title);
            return Task.FromResult(find(book));
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static BookLookupResult Found(int year) => new(BookLookup.Hardcover, BookLookup.ByTitle, "1") { PublishedYear = year };

    private FetchshelfDbContext Context() => OrganizerTestSupport.CreateContext(Path.Combine(_root, "test.db"));

    private static async Task<TorrentEntity> LinkedAsync(
        FetchshelfDbContext context, string id, string title, int daysAgo, MediaType mediaType = MediaType.Ebook, Series? series = null)
    {
        var metadata = OrganizerTestSupport.BuildMetadata(title) with { MediaType = mediaType, Series = series is null ? [] : [series] };
        var entity = new TorrentEntity
        {
            Id = id,
            MamId = Math.Abs(id.GetHashCode()) % 100000 + 1,
            NormalizedTitleKey = TitleNormalizer.Normalize(title),
            Title = title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = Now.AddDays(-daysAgo),
            LibraryPath = $"/library/{id}",
        };
        context.Torrents.Add(entity);
        await context.SaveChangesAsync();
        return entity;
    }

    private static BookLookupWriter Writer(FetchshelfDbContext context, IBookLookupSource source, int max, Clock clock) =>
        new(context, new BookLookupOptions(max), source, clock);

    [Fact]
    public async Task Run_LooksUpTheNewestFirst_UpToTheBudget_AndStoresWhatWasFound()
    {
        using var context = Context();
        await LinkedAsync(context, "old", "Old Book", 10);
        await LinkedAsync(context, "new", "New Book", 1);
        await LinkedAsync(context, "middle", "Middle Book", 5);
        var source = new FakeSource(book => book.Title == "New Book" ? Found(1983) : null);

        var summary = await Writer(context, source, 2, new Clock(Now)).RunAsync();

        Assert.Equal(["New Book", "Middle Book"], source.Asked);
        Assert.Equal((1, 1, 1), (summary.Found, summary.NotFound, summary.Waiting));
        var found = await context.BookLookups.AsNoTracking().SingleAsync(l => l.TorrentId == "new");
        Assert.Equal((BookLookup.Hardcover, 1983, BookLookup.Hardcover, Now), (found.Source, found.PublishedYear!.Value, found.PublishedYearSource, found.CheckedAt));
        Assert.Null((await context.BookLookups.AsNoTracking().SingleAsync(l => l.TorrentId == "middle")).Source);
        Assert.False(await context.BookLookups.AnyAsync(l => l.TorrentId == "old"));
    }

    [Fact]
    public async Task Run_LeavesOutCollectionsPeriodicalsAndUnlinkedBooks_AndSettlesAnOmnibusWithoutAsking()
    {
        using var context = Context();
        (await LinkedAsync(context, "collection", "Collection", 1)).CollectionBookCount = 3;
        await LinkedAsync(context, "periodical", "Magazine", 1, MediaType.PeriodicalEbook);
        (await LinkedAsync(context, "unlinked", "Not Linked", 1)).LibraryPath = null;
        await LinkedAsync(context, "omnibus", "Trilogy", 1, series: new Series { Name = "Saga", Entries = [SeriesEntry.ForRange(1, 3)] });
        await LinkedAsync(context, "book", "A Book", 1);
        await context.SaveChangesAsync();
        var source = new FakeSource(_ => null);

        await Writer(context, source, 10, new Clock(Now)).RunAsync();

        Assert.Equal(["A Book"], source.Asked);
        Assert.Equal(["book", "omnibus"], await context.BookLookups.Select(l => l.TorrentId).OrderBy(id => id).ToListAsync());
    }

    [Fact]
    public async Task Run_AComicIsLookedUpByItsIsbnOnly_AndOneWithoutIsSettledWithoutAsking()
    {
        using var context = Context();
        await LinkedAsync(context, "issue", "Saga #12", 1, MediaType.ComicBook);
        var volume = await LinkedAsync(context, "volume", "Saga, Volume 1", 2, MediaType.ComicBook);
        volume.MetadataJson = TorrentMetadataSerializer.Serialize(
            TorrentMetadataSerializer.Deserialize(volume.MetadataJson) with { Isbn = "9781607066019" });
        await context.SaveChangesAsync();
        var queries = new List<CoverQuery>();
        var source = new FakeSource(book => { queries.Add(book); return null; });

        await Writer(context, source, 10, new Clock(Now)).RunAsync();

        var query = Assert.Single(queries);
        Assert.Equal(("9781607066019", "", 0), (query.Isbn, query.Title, query.Authors.Count));
        Assert.Equal(["issue", "volume"], await context.BookLookups.Select(l => l.TorrentId).OrderBy(id => id).ToListAsync());
    }

    [Fact]
    public async Task Run_ABookNotFound_IsLookedUpAgainAfter90Days_AndOneFoundAfterAYear()
    {
        using var context = Context();
        await LinkedAsync(context, "missing", "Missing Book", 1);
        await LinkedAsync(context, "found", "Found Book", 1);
        var source = new FakeSource(book => book.Title == "Found Book" ? Found(2001) : null);
        var clock = new Clock(Now);
        async Task<List<string>> RunAtAsync(int days)
        {
            clock.Now = Now.AddDays(days);
            source.Asked.Clear();
            context.ChangeTracker.Clear();
            await Writer(context, source, 10, clock).RunAsync();
            return source.Asked.Order().ToList();
        }

        Assert.Equal(["Found Book", "Missing Book"], await RunAtAsync(0));
        Assert.Empty(await RunAtAsync(89));
        Assert.Equal(["Missing Book"], await RunAtAsync(90));
        Assert.Empty(await RunAtAsync(179));
        // A year on, the book found is due again; so is the missing one, 275 days after its last lookup.
        Assert.Equal(["Found Book", "Missing Book"], await RunAtAsync(365));
    }

    [Fact]
    public async Task Run_ARefusingSource_EndsTheRunsLookups_AndTheRestWait()
    {
        using var context = Context();
        await LinkedAsync(context, "a", "Book A", 1);
        await LinkedAsync(context, "b", "Book B", 2);
        var asked = 0;
        var source = new FakeSourceThrowing(() => { asked++; throw new CoverSourceRefusedException("Hardcover: no."); });

        var summary = await Writer(context, source, 10, new Clock(Now)).RunAsync();

        Assert.Equal(1, asked);
        Assert.Equal((0, 0, 2), (summary.Found, summary.NotFound, summary.Waiting));
        Assert.Empty(context.BookLookups);
    }

    private sealed class FakeSourceThrowing(Func<BookLookupResult?> find) : IBookLookupSource
    {
        public bool CanFind(CoverQuery book) => true;

        public Task<BookLookupResult?> FindAsync(CoverQuery book, CancellationToken cancellationToken = default) => Task.FromResult(find());
    }

    [Fact]
    public async Task Run_WithoutABudget_AsksNothing()
    {
        using var context = Context();
        await LinkedAsync(context, "a", "Book A", 1);
        var source = new FakeSource(_ => null);

        await Writer(context, source, 0, new Clock(Now)).RunAsync();

        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task Forget_DeletesTheTorrentsLookup_AndThoseOfACollectionsBooks()
    {
        using var context = Context();
        await LinkedAsync(context, "hash", "Collection", 1);
        (await LinkedAsync(context, "hash-1", "Book One", 1)).CollectionTorrentId = "hash";
        await LinkedAsync(context, "other", "Other", 1);
        await context.SaveChangesAsync();
        foreach (var id in new[] { "hash", "hash-1", "other" })
        {
            context.BookLookups.Add(new BookLookupEntity { TorrentId = id, CheckedAt = Now });
        }

        await context.SaveChangesAsync();

        await BookLookupWriter.ForgetAsync(context, "hash");

        Assert.Equal(["other"], await context.BookLookups.Select(l => l.TorrentId).ToListAsync());
    }

    [Fact]
    public async Task Run_WhatIsFound_IsWrittenIntoTheMetadataFiles_AndAnIsbnFoundBringsTheCoverBack()
    {
        using var context = Context();
        var library = new Library { LibraryDir = Path.Combine(_root, "library"), Category = "ebooks", Method = LibraryLinkMethod.Hardlink, MetadataOpf = true };
        var torrent = await LinkedAsync(context, "hobbit", "The Hobbit", 1);
        torrent.LibraryPath = Path.Combine(library.LibraryDir, "Tolkien", "The Hobbit");
        torrent.CoverCheckedAt = Now;
        await context.SaveChangesAsync();
        Directory.CreateDirectory(torrent.LibraryPath);
        var source = new FakeSource(_ => Found(1937) with { Isbn = "9780261102217", Description = "In a hole in the ground.", Genres = ["Fantasy"] });

        await new BookLookupWriter(context, new BookLookupOptions(5, LookedUpDescription: true), source, new Clock(Now), libraries: [library]).RunAsync();

        using (var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(torrent.LibraryPath, "metadata.json"))))
        {
            Assert.Equal("1937", json.RootElement.GetProperty("publishedYear").GetString());
            Assert.Equal("In a hole in the ground.", json.RootElement.GetProperty("description").GetString());
        }

        Assert.Contains("<dc:date>1937</dc:date>", await File.ReadAllTextAsync(Path.Combine(torrent.LibraryPath, "metadata.opf")), StringComparison.Ordinal);
        // An ebook found by its title, without an ISBN on MAM: its cover is looked for again, by the ISBN found.
        Assert.Null((await context.Torrents.AsNoTracking().SingleAsync(t => t.Id == "hobbit")).CoverCheckedAt);
    }

    [Fact]
    public async Task Run_NothingTheFilesUseChanged_LeavesTheFolderAlone_AsForAYearSetByHand()
    {
        using var context = Context();
        var library = new Library { LibraryDir = Path.Combine(_root, "library"), Category = "ebooks", Method = LibraryLinkMethod.Hardlink };
        var notFound = await LinkedAsync(context, "missing", "Missing", 1);
        var edited = await LinkedAsync(context, "edited", "Edited", 2);
        foreach (var torrent in new[] { notFound, edited })
        {
            torrent.LibraryPath = Path.Combine(library.LibraryDir, torrent.Id);
            Directory.CreateDirectory(torrent.LibraryPath);
        }

        edited.EditedPublishedYear = 1950;
        await context.SaveChangesAsync();
        var source = new FakeSource(book => book.Title == "Edited" ? Found(1937) : null);

        await new BookLookupWriter(context, new BookLookupOptions(5), source, new Clock(Now), libraries: [library]).RunAsync();

        // Not found, or found with a year the one set by hand comes before: the files would be as they are.
        Assert.Empty(Directory.GetFiles(notFound.LibraryPath!));
        Assert.Empty(Directory.GetFiles(edited.LibraryPath!));
        Assert.Equal(1937, (await context.BookLookups.AsNoTracking().SingleAsync(l => l.TorrentId == "edited")).PublishedYear);
    }
}
