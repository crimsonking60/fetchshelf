using System.Net;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fetchshelf.Data.AutoDownloader.Tests;

public sealed class UpgradeRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-upgrade-runner-tests-").FullName;

    private string DbPath => Path.Combine(_root, "test.db");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly DateTimeOffset Now = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

    private static string AccountStateJson(int unsatLimit) => $$"""
        {
            "ratio": 5.0, "uploaded_bytes": 1000, "downloaded_bytes": 100, "wedges": 10, "uid": 1,
            "snatch_summary": { "unsat": { "count": 0, "limit": {{unsatLimit}} } }
        }
        """;

    private static string Record(long mamId, string title = "Dune", string author = "Frank Herbert", string filetype = "m4b", bool free = true) => $$"""
        {
            "id": {{mamId}}, "title": "{{title}}", "author_info": "{\"1\":\"{{author}}\"}",
            "narrator_info": "{}", "series_info": "{}", "isbn": null, "description": null,
            "mediatype": 1, "main_cat": 13, "maincat": 1, "category": 39, "categories": "[]",
            "language": 1, "browseflags": 0, "filetype": "{{filetype}}", "numfiles": 1, "size": "100 MiB",
            "tags": "", "owner": 1, "owner_name": "uploader", "added": "2026-01-01 00:00:00",
            "seeders": 5, "leechers": 1, "times_completed": 1,
            "free": {{(free ? "true" : "false")}}, "personal_freeleech": false, "fl_vip": false, "vip": false,
            "vip_expire": 0, "dl": "dl{{mamId}}"
        }
        """;

    private static string Results(params string[] records) =>
        $$"""{"perpage":100,"start":0,"total":{{records.Length}},"found":{{records.Length}},"data":[{{string.Join(",", records)}}]}""";

    private static readonly IReadOnlyList<Library> Libraries =
    [
        new Library { Name = "Audiobooks", Category = "audiobooks", LibraryDir = "/library/audiobooks" },
        new Library { Name = "Other", Category = "other", LibraryDir = "/library/other" },
    ];

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Harness(FetchshelfDbContext context, List<string> searches, Func<UpgradeSettings, UpgradeRunner> create)
    {
        public FetchshelfDbContext Context => context;

        public List<string> Searches => searches;

        public Task<UpgradeRunSummary> RunAsync(UpgradeSettings? settings = null, IReadOnlyList<long>? ignoreTorrents = null) =>
            create(settings ?? Settings()).RunAsync(ignoreTorrents: ignoreTorrents ?? []);
    }

    private Harness CreateHarness(Func<string, HttpResponseMessage> searchResponse, int unsatLimit = 20, ListLogger<UpgradeRunner>? logger = null)
    {
        var context = SelectionTestSupport.CreateContext(DbPath);
        var searches = new List<string>();
        var handler = new FakeHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("jsonLoad.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AccountStateJson(unsatLimit)) };
            }

            if (path.Contains("loadSearchJSONbasic.php"))
            {
                var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
                searches.Add(body);
                return searchResponse(body);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        });
        var mamClient = new MamClient(new HttpClient(handler), new MamClientOptions { MamId = "cookie" }, delay: (_, _) => Task.CompletedTask);
        return new Harness(context, searches, settings => new UpgradeRunner(
            context, mamClient, new MamAccessGate(),
            new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists),
            settings, Libraries, SelectionTestSupport.PreferenceLists, new Clock(Now), delay: (_, _) => Task.CompletedTask, logger: logger));
    }

    private Harness CreateHarness(string results, int unsatLimit = 20, ListLogger<UpgradeRunner>? logger = null) =>
        CreateHarness(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(results) }, unsatLimit, logger);

    private static UpgradeSettings Settings(bool dryRun = false, int searchesPerRun = 20, params string[] libraries) => new()
    {
        Grab = [new GrabEntry { Cost = ConfiguredCost.Free }],
        DryRun = dryRun,
        SearchesPerRun = searchesPerRun,
        Libraries = [.. libraries],
    };

    /// <summary>A linked mp3 copy in the Audiobooks library, which an m4b would beat.</summary>
    private static TorrentEntity Copy(
        string id, string title = "Dune", string format = "mp3", string library = "Audiobooks", string category = "audiobooks",
        DateTimeOffset? searchedAt = null, string[]? listedFileTypes = null)
    {
        var metadata = new TorrentMetadata
        {
            MamId = 100 + id.Length,
            VipStatus = VipStatus.NotVip,
            MediaType = MediaType.Audiobook,
            LegacyCategory = LegacyCategory.AudiobookActionAdventure,
            Language = Language.English,
            Title = title,
            Authors = ["Frank Herbert"],
            FileTypes = listedFileTypes ?? [format],
            MetadataSource = MetadataSource.Mam,
            UploadTime = DateTimeOffset.UnixEpoch,
        };
        return new TorrentEntity
        {
            Id = id,
            MamId = metadata.MamId,
            Title = title,
            NormalizedTitleKey = TitleNormalizer.Normalize(title),
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UnixEpoch,
            LibraryPath = $"/library/{title}",
            LinkerName = library,
            QBittorrentCategory = category,
            ChosenAudioExtension = format,
            UpgradeSearchedAt = searchedAt,
        };
    }

    private static void Add(Harness harness, params TorrentEntity[] copies)
    {
        harness.Context.Torrents.AddRange(copies);
        harness.Context.SaveChanges();
    }

    private TorrentEntity Stored(Harness harness, string id) => harness.Context.Torrents.AsNoTracking().Single(t => t.Id == id);

    [Fact]
    public async Task ABetterCopy_IsSelected_IntoTheOldCopysLibraryCategory()
    {
        var harness = CreateHarness(Results(Record(1, filetype: "mp3"), Record(2, filetype: "m4b")));
        Add(harness, Copy("hash1"));

        var summary = await harness.RunAsync();

        Assert.Equal((1, 1), (summary.Searched, summary.Selected));
        var selected = Assert.Single(harness.Context.SelectedTorrents.AsNoTracking());
        Assert.Equal((2L, "audiobooks", "Upgrade"), (selected.MamId, selected.Category, selected.GrabberName));
        Assert.Equal(Now, Stored(harness, "hash1").UpgradeSearchedAt);
        var search = Assert.Single(harness.Searches);
        // The title and authors as a Hardcover list searches them, field by field.
        Assert.Contains("\"text\":\"@title Dune @author (", search);
        Assert.Contains("Frank Herbert", search);
        Assert.Contains("\"srchIn\":[\"title\",\"author\"]", search);
        Assert.Contains("\"browse_lang\":[1]", search);
    }

    [Fact]
    public async Task ABookOfASplitCollection_IsNotSearchedFor()
    {
        var harness = CreateHarness(Results(Record(2, filetype: "m4b")));
        var book = Copy("939c95997a312c59cd9a2e2a89fb47aab0db5848-1");
        book.CollectionTorrentId = "939c95997a312c59cd9a2e2a89fb47aab0db5848";
        Add(harness, book);

        var summary = await harness.RunAsync();

        Assert.Equal(0, summary.Searched);
        Assert.Empty(harness.Searches);
        Assert.False(Fetchshelf.Data.Organizer.LibraryCopyRank.CouldBeUpgraded(Stored(harness, book.Id), new FormatPreferenceLists
        {
            AudioTypes = ["m4b", "mp3"],
            EbookTypes = ["epub"],
            MusicTypes = [],
            RadioTypes = [],
        }));
    }

    [Fact]
    public async Task TheFreeSlots_DontLimitWhatItSelects_TheDownloadJobWeighsThem()
    {
        var harness = CreateHarness(Results(Record(2, filetype: "m4b")), unsatLimit: 1);
        Add(harness, Copy("hash1"));
        var settings = Settings();
        settings.UnsatBuffer = 20; // more than the account's one slot

        var summary = await harness.RunAsync(settings);

        Assert.Equal((1, 1), (summary.Searched, summary.Selected));
    }

    [Fact]
    public async Task ItsMaxActiveDownloads_StopsSelectingOnceThatManyWait()
    {
        var harness = CreateHarness(Results(Record(2, filetype: "m4b")));
        Add(harness, Copy("hash1"));
        harness.Context.SelectedTorrents.Add(new SelectedTorrentEntity
        {
            MamId = 99,
            DownloadLink = "dl99",
            CostDecision = "GlobalFreeleech",
            MetadataJson = Stored(harness, "hash1").MetadataJson,
            NormalizedTitleKey = "other",
            GrabberName = "Upgrade",
            CreatedAt = Now,
        });
        harness.Context.SaveChanges();
        var settings = Settings();
        settings.MaxActiveDownloads = 1;

        var summary = await harness.RunAsync(settings);

        Assert.Equal(0, summary.Selected);
        Assert.Empty(harness.Searches);
    }

    [Fact]
    public async Task NoBetterCopy_SameFormatWorseOrAnotherBook_SelectsNothing_ButCountsAsSearched()
    {
        var harness = CreateHarness(Results(
            Record(1, filetype: "mp3"),
            Record(2, filetype: "m4b", author: "Brian Herbert"),
            Record(3, title: "Dune Messiah", filetype: "m4b")));
        Add(harness, Copy("hash1"));

        var summary = await harness.RunAsync();

        Assert.Equal((1, 0), (summary.Searched, summary.Selected));
        Assert.Empty(harness.Context.SelectedTorrents.AsNoTracking());
        Assert.Equal(Now, Stored(harness, "hash1").UpgradeSearchedAt);
    }

    [Fact]
    public async Task EachSearchedBook_IsLoggedWithItsSearchAndWhatTheResultsWere()
    {
        var logger = new ListLogger<UpgradeRunner>();
        var harness = CreateHarness(
            Results(
                Record(1, filetype: "mp3"),
                Record(2, filetype: "m4b", author: "Brian Herbert"),
                Record(3, title: "Dune Messiah", filetype: "m4b"),
                Record(4, filetype: "m4b")),
            logger: logger);
        var known = Copy("hash2", title: "Other");
        (known.MamId, known.LibraryPath) = (4, null);
        Add(harness, Copy("hash1"), known);

        var summary = await harness.RunAsync();

        Assert.Equal(["Dune"], summary.SearchedTitles);
        var line = Assert.Single(logger.Messages(LogLevel.Information), m => m.StartsWith("Upgrade \"Dune\":", StringComparison.Ordinal));
        Assert.Contains("searched for @title Dune @author (", line);
        Assert.Contains("in English, linked as mp3: 4 results, 3 not known yet, 1 the same book, 0 in a better format; no better copy", line);
        var debug = logger.Messages(LogLevel.Debug);
        Assert.Contains(debug, m => m.Contains("MAM torrent 1 \"Dune\" by Frank Herbert (mp3): not in a better format", StringComparison.Ordinal));
        Assert.Contains(debug, m => m.Contains("MAM torrent 2 \"Dune\" by Brian Herbert (m4b): not the same book", StringComparison.Ordinal));
        Assert.Contains(debug, m => m.Contains("MAM torrent 3 \"Dune Messiah\" by Frank Herbert (m4b): not the same book", StringComparison.Ordinal));
        Assert.Contains(debug, m => m.Contains("MAM torrent 4 \"Dune\" by Frank Herbert (m4b): already known", StringComparison.Ordinal));
        Assert.Contains(logger.Messages(LogLevel.Information), m => m.StartsWith("1 book searched on MAM (\"Dune\"), 0 better copies selected", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASelectedCopy_IsLoggedWithTheTorrentChosen()
    {
        var logger = new ListLogger<UpgradeRunner>();
        var harness = CreateHarness(Results(Record(2, filetype: "m4b")), logger: logger);
        Add(harness, Copy("hash1"));

        await harness.RunAsync();

        Assert.Contains(logger.Messages(LogLevel.Information), m => m.StartsWith("Upgrade \"Dune\":", StringComparison.Ordinal)
            && m.Contains("1 result, 1 not known yet, 1 the same book, 1 in a better format; MAM torrent 2 (m4b): ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NothingDue_SaysWhyInTheSummary_AndWhenTheNextAreDue()
    {
        var harness = CreateHarness(Results());
        Add(harness, Copy("hash1", searchedAt: Now.AddDays(-1)));
        Add(harness, Copy("hash2", searchedAt: Now.AddDays(-1).AddHours(3)));
        Add(harness, Copy("hash3", searchedAt: Now.AddDays(-2)));

        var summary = await harness.RunAsync();

        Assert.Equal(0, summary.Searched);
        Assert.Equal(
            "3 books could be in a better format, but none is due a search: each is searched again 30 days after its last search; "
            + "the next is due 2026-12-09 12:00 UTC, 1 book that day", summary.Note);
        Assert.Empty(harness.Searches);
    }

    [Fact]
    public async Task ACopyWhoseListingNamesTheBetterFormatToo_IsRankedByTheFormatItWasLinkedIn()
    {
        // MAM lists "m4b mp3", but the copy was linked as mp3: selection must agree with the Upgrade job that an m4b is better.
        var harness = CreateHarness(Results(Record(2, filetype: "m4b")));
        Add(harness, Copy("hash1", listedFileTypes: ["m4b", "mp3"]));

        var summary = await harness.RunAsync();

        Assert.Equal(1, summary.Selected);
        Assert.Empty(harness.Context.DuplicateTorrents.AsNoTracking());
    }

    [Fact]
    public async Task ABetterCopyThatCantBeSelected_LeavesTheNextOneToTry()
    {
        var harness = CreateHarness(Results(Record(2, filetype: "m4b"), Record(3, filetype: "m4b")));
        Add(harness, Copy("hash1"));

        await harness.RunAsync(ignoreTorrents: [2]);

        Assert.Equal(3L, Assert.Single(harness.Context.SelectedTorrents.AsNoTracking()).MamId);
    }

    [Fact]
    public async Task ACopyWhoseLibraryPrefersItsFormat_IsNotSearched()
    {
        var harness = CreateHarness(Results(Record(2, filetype: "m4b")));
        Add(harness, Copy("hash1", library: "Mp3 First"));
        var lists = SelectionTestSupport.PreferenceLists with
        {
            Libraries = new Dictionary<string, LibraryFormatLists> { ["Mp3 First"] = new(["mp3", "m4b"], null) },
        };

        var summary = await new UpgradeRunner(
            harness.Context, new MamClient(new HttpClient(new FakeHttpMessageHandler(_ => throw new InvalidOperationException("no MAM call expected"))), new MamClientOptions { MamId = "cookie" }),
            new MamAccessGate(), new SelectionRunner(harness.Context, new EventStore(harness.Context), [], lists),
            Settings(), Libraries, lists, new Clock(Now), delay: (_, _) => Task.CompletedTask).RunAsync([]);

        Assert.Equal(0, summary.Searched);
    }

    [Fact]
    public async Task TheErrorOfACopyNoLongerSearched_IsCleared()
    {
        var harness = CreateHarness(Results());
        var copy = Copy("hash1");
        copy.ReplacedWithTorrentId = "hash0";
        Add(harness, copy);
        await ErrorLog.RecordAsync(harness.Context, ErrorStage.Upgrade, "hash1", "Dune", "boom");
        await harness.Context.SaveChangesAsync();

        await harness.RunAsync();

        Assert.Empty(harness.Context.ErroredTorrents.AsNoTracking());
    }

    [Fact]
    public async Task ABetterCopyThatIsNotFree_IsNotTaken_WithTheDefaultFreeBlock()
    {
        var harness = CreateHarness(Results(Record(2, filetype: "m4b", free: false)));
        Add(harness, Copy("hash1"));

        await harness.RunAsync();

        Assert.Empty(harness.Context.SelectedTorrents.AsNoTracking());
    }

    [Fact]
    public async Task OnlyCopiesThatCouldBeBetter_AreSearched_AndOnlyWhenDue()
    {
        var harness = CreateHarness(Results());
        Add(
            harness,
            Copy("best", format: "m4b"),
            Copy("recent", title: "Searched Last Week", searchedAt: Now.AddDays(-7)),
            Copy("old", title: "Searched Long Ago", searchedAt: Now.AddDays(-40)),
            Copy("never", title: "Never Searched"));

        await harness.RunAsync(Settings(searchesPerRun: 2));

        Assert.Equal(2, harness.Searches.Count);
        Assert.Contains("Never Searched", harness.Searches[0]);
        Assert.Contains("Searched Long Ago", harness.Searches[1]);
    }

    [Fact]
    public async Task Libraries_LimitTheCopiesSearched()
    {
        var harness = CreateHarness(Results());
        Add(harness, Copy("a", title: "In Audiobooks"), Copy("b", title: "In Other", library: "Other", category: "other"));

        await harness.RunAsync(Settings(libraries: "Other"));

        Assert.Contains("In Other", Assert.Single(harness.Searches));
    }

    [Fact]
    public async Task TheSelectionLimit_StopsTheRun()
    {
        var harness = CreateHarness(body => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body.Contains("Messiah", StringComparison.Ordinal)
                ? Results(Record(4, title: "Dune Messiah", filetype: "m4b"))
                : Results(Record(2, filetype: "m4b"))),
        });
        Add(harness, Copy("hash1"), Copy("hash2", title: "Dune Messiah"));
        var settings = Settings();
        settings.MaxActiveDownloads = 1;

        var summary = await harness.RunAsync(settings);

        Assert.Equal((1, 1), (summary.Searched, summary.Selected));
        Assert.Null(Stored(harness, "hash2").UpgradeSearchedAt);
    }

    [Fact]
    public async Task OneCopyFailing_IsRecordedOnTheErrorsPage_AndMamRefusingTheSessionFailsTheRun()
    {
        var harness = CreateHarness(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json") });
        Add(harness, Copy("hash1"));

        var summary = await harness.RunAsync();

        Assert.Equal(1, summary.Failed);
        var error = Assert.Single(harness.Context.ErroredTorrents.AsNoTracking());
        Assert.Equal((ErrorStage.Upgrade, "hash1", "Dune"), (error.Stage, error.Key, error.Title));
        Assert.Equal(Now, Stored(harness, "hash1").UpgradeSearchedAt);

        var refused = CreateHarness(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        refused.Context.Torrents.Single().UpgradeSearchedAt = null;
        refused.Context.SaveChanges();
        await Assert.ThrowsAsync<MamForbiddenException>(() => refused.RunAsync());
    }

    [Fact]
    public async Task ADryRun_WritesNothing()
    {
        var harness = CreateHarness(Results(Record(2, filetype: "m4b")));
        Add(harness, Copy("hash1"));

        var summary = await harness.RunAsync(Settings(dryRun: true));

        Assert.Equal((1, true), (summary.Selected, summary.DryRun));
        Assert.Empty(harness.Context.SelectedTorrents.AsNoTracking());
        Assert.Null(Stored(harness, "hash1").UpgradeSearchedAt);
    }
}
