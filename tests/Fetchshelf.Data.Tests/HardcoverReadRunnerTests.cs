using System.Net;
using System.Text.Json;
using Fetchshelf.Clients.Hardcover;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.Tests;

public sealed class HardcoverReadRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-hardcover-read-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly List<Library> Libraries = [new() { Category = "books", LibraryDir = "/library" }];

    private FetchshelfDbContext Context() => OrganizerTestSupport.CreateContext(Path.Combine(_root, "test.db"));

    /// <summary>Hardcover's answers: the token's user, and one page of the Read status with these books.</summary>
    private sealed class Hardcover(params object[] books) : HttpMessageHandler
    {
        public object[] Books { get; set; } = books;

        public List<int> StatusesAsked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var query = JsonDocument.Parse(body);
            object data;
            if (body.Contains("query Me", StringComparison.Ordinal))
            {
                data = new { me = new[] { new { id = 42, username = "reader" } } };
            }
            else
            {
                var variables = query.RootElement.GetProperty("variables");
                StatusesAsked.Add(variables.GetProperty("statusId").GetInt32());
                data = new { user_books = variables.GetProperty("offset").GetInt32() == 0 ? Books.Select(book => new { book }).ToArray() : [] };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data })) };
        }
    }

    private static object HardcoverBook(long id, string title, string author, params string[] isbns) => new
    {
        id,
        title,
        contributions = new[] { new { contribution = (string?)null, author = new { name = author } } },
        editions = isbns.Select(isbn => new { isbn_13 = isbn }).ToArray(),
    };

    private static async Task SeedAsync(
        FetchshelfDbContext context, string id, string title, string author, MediaType mediaType = MediaType.Ebook, string? isbn = null)
    {
        var metadata = OrganizerTestSupport.BuildMetadata(title, [author]) with { MediaType = mediaType, Isbn = isbn };
        var audio = mediaType == MediaType.Audiobook;
        context.Torrents.Add(new TorrentEntity
        {
            Id = id,
            MamId = Math.Abs(id.GetHashCode(StringComparison.Ordinal)),
            NormalizedTitleKey = TitleNormalizer.Normalize(title),
            Title = title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = $"/library/{author}/{title} {id}",
            ChosenAudioExtension = audio ? "m4b" : null,
            ChosenEbookExtension = audio ? null : "epub",
            LinkedFilesJson = JsonSerializer.Serialize(new[] { new LinkedFileRecord(audio ? $"{title}.m4b" : $"{title}.epub", 10) }),
        });
        await context.SaveChangesAsync();
    }

    private static HardcoverReadRunner Runner(FetchshelfDbContext context, Hardcover api) => new(
        context,
        new HardcoverClient(new HttpClient(api), new HardcoverClientOptions { Token = "token", UserAgent = "Fetchshelf/test" }, (_, _) => Task.CompletedTask),
        new ReadStatusStore(context), Libraries, TimeProvider.System, NullLogger<HardcoverReadRunner>.Instance);

    [Fact]
    public async Task Run_MarksTheBooksReadOnHardcover_InEveryFormat_AndCountsThoseNotInTheLibrary()
    {
        using var context = Context();
        await SeedAsync(context, "hobbit-ebook", "The Hobbit", "J. R. R. Tolkien");
        await SeedAsync(context, "hobbit-audio", "The Hobbit", "J. R. R. Tolkien", MediaType.Audiobook);
        await SeedAsync(context, "dune", "Dune (Deluxe)", "Frank Herbert", isbn: "978-0-441-17271-9");
        await SeedAsync(context, "unread", "Emma", "Jane Austen");
        var api = new Hardcover(
            HardcoverBook(1, "The Hobbit", "J.R.R. Tolkien"),
            HardcoverBook(2, "Dune", "Frank Herbert", "9780441172719"),
            HardcoverBook(3, "Persuasion", "Jane Austen"));

        var summary = await Runner(context, api).RunAsync();

        Assert.Equal(new HardcoverReadRunSummary(ReadOnHardcover: 3, NotInLibrary: 1, Marked: 3), summary);
        Assert.Equal(["dune", "hobbit-audio", "hobbit-ebook"], (await new ReadStatusStore(context).ReadAsync()).Order());
        Assert.Equal([(int)HardcoverReadingStatus.Read], api.StatusesAsked);
    }

    [Fact]
    public async Task Run_AMarkTakenOffByHand_StaysOff_AndACopyRecordedLaterIsMarked()
    {
        using var context = Context();
        await SeedAsync(context, "first", "The Hobbit", "J. R. R. Tolkien");
        var api = new Hardcover(HardcoverBook(1, "The Hobbit", "J.R.R. Tolkien"));
        await Runner(context, api).RunAsync();
        await new ReadStatusStore(context).SetAsync("first", read: false);
        await SeedAsync(context, "second", "The Hobbit", "J. R. R. Tolkien", MediaType.Audiobook);

        var summary = await Runner(context, api).RunAsync();

        Assert.Equal(1, summary.Marked);
        Assert.Equal(["second"], await new ReadStatusStore(context).ReadAsync());
    }

    [Fact]
    public async Task Run_ABookTakenOffTheReadStatus_IsNotUnmarked()
    {
        using var context = Context();
        await SeedAsync(context, "a", "The Hobbit", "J. R. R. Tolkien");
        var api = new Hardcover(HardcoverBook(1, "The Hobbit", "J.R.R. Tolkien"));
        await Runner(context, api).RunAsync();
        api.Books = [];

        var summary = await Runner(context, api).RunAsync();

        Assert.Equal(new HardcoverReadRunSummary(0, 0, 0), summary);
        Assert.Equal(["a"], await new ReadStatusStore(context).ReadAsync());
    }

    [Fact]
    public async Task Run_ABookReadAlready_IsRememberedButNotCountedAsMarked()
    {
        using var context = Context();
        await SeedAsync(context, "a", "The Hobbit", "J. R. R. Tolkien");
        await new ReadStatusStore(context).SetAsync("a", read: true);

        var summary = await Runner(context, new Hardcover(HardcoverBook(1, "The Hobbit", "J.R.R. Tolkien"))).RunAsync();

        Assert.Equal(0, summary.Marked);
        Assert.Equal(1, await context.HardcoverReadMarks.CountAsync());
    }

    [Fact]
    public async Task Run_ABookTheLookupFoundAsAnotherHardcoverBook_IsNotMarked()
    {
        using var context = Context();
        await SeedAsync(context, "a", "The Hobbit", "J. R. R. Tolkien");
        context.BookLookups.Add(new BookLookupEntity { TorrentId = "a", Source = BookLookup.Hardcover, MatchedBy = BookLookup.ByIsbn, ExternalId = "99", CheckedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync();

        var summary = await Runner(context, new Hardcover(HardcoverBook(1, "The Hobbit", "J.R.R. Tolkien"))).RunAsync();

        Assert.Equal(new HardcoverReadRunSummary(1, 1, 0), summary);
    }
}
