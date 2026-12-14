using System.Net;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader.Tests;

public sealed class ListServiceTests : IDisposable
{
    private const string ListId = "hardcover:status:want_to_read";

    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-list-service-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string AccountStateJson = """
        {
            "ratio": 5.0,
            "uploaded_bytes": 1000,
            "downloaded_bytes": 100,
            "wedges": 10,
            "uid": 1,
            "snatch_summary": { "unsat": { "count": 0, "limit": 20 } }
        }
        """;

    private static string Record(long mamId, string title, bool ebook = false) => $$"""
        {
            "id": {{mamId}}, "title": "{{title}}", "author_info": "{\"1\":\"Frank Herbert\"}",
            "narrator_info": "{}", "series_info": "{}", "isbn": null, "description": null,
            "mediatype": {{(ebook ? 2 : 1)}}, "main_cat": {{(ebook ? 14 : 13)}}, "maincat": 1, "category": {{(ebook ? 60 : 39)}}, "categories": "[]",
            "language": 1, "browseflags": 0, "filetype": "{{(ebook ? "epub" : "m4b")}}", "numfiles": 1, "size": "100 MiB",
            "tags": "", "owner": 1, "owner_name": "uploader", "added": "2026-01-01 00:00:00",
            "seeders": 5, "leechers": 1, "times_completed": 1,
            "free": false, "personal_freeleech": false, "fl_vip": false, "vip": false,
            "vip_expire": 0, "dl": "dl{{mamId}}"
        }
        """;

    private sealed record Harness(FetchshelfDbContext Context, ListService Service, List<string> Searches);

    /// <param name="preferFormat">The list's `prefer_format`.</param>
    /// <param name="configured">Whether the list is in the configuration.</param>
    /// <param name="catalog">The lists, when not those of the configuration.</param>
    /// <param name="listId">The list the book is on.</param>
    private Harness CreateHarness(FilterMainType? preferFormat = null, bool configured = true, ListCatalog? catalog = null, string listId = ListId)
    {
        var context = SelectionTestSupport.CreateContext(Path.Combine(_root, "test.db"));
        var searches = new List<string>();
        var handler = new FakeHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("jsonLoad.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AccountStateJson) };
            }

            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
            searches.Add(body);
            if (body.Contains("\"id\":99", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"perpage":100,"start":0,"total":0,"found":0,"data":[]}""") };
            }

            var record = body.Contains("\"id\":12", StringComparison.Ordinal) ? Record(12, "Dune", ebook: true)
                : body.Contains("\"id\":13", StringComparison.Ordinal) ? Record(13, "The Collected Desert Songs of the Northern Coast")
                : Record(11, "Dune");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"perpage":100,"start":0,"total":1,"found":1,"data":[{{record}}]}"""),
            };
        });
        var mamClient = new MamClient(new HttpClient(handler), new MamClientOptions { MamId = "cookie" }, delay: (_, _) => Task.CompletedTask);
        var settings = new FetchshelfSettings
        {
            HardcoverList = configured
                ? [new HardcoverListEntry { Name = "Award winners", Status = HardcoverListStatus.WantToRead, Mode = ListMode.Follow, PreferFormat = preferFormat, Category = "awards", Grab = [new GrabEntry { Cost = ConfiguredCost.Free }] }]
                : [],
        };
        var service = new ListService(
            context, mamClient, new MamAccessGate(),
            new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists), catalog ?? new ListCatalog(settings));
        context.ListItems.Add(new ListItemEntity
        {
            ListId = listId,
            ExternalId = "1",
            BookTitle = "Dune",
            AuthorsJson = "[\"Frank Herbert\"]",
            AllowAudio = true,
            AllowEbook = true,
            AudioStatus = ListItemSideStatus.Found,
            AudioMamId = 11,
            EbookStatus = ListItemSideStatus.Wanted,
            EbookMamId = 12,
            LastSearchedAt = DateTimeOffset.UnixEpoch,
            CreatedAt = DateTimeOffset.UnixEpoch,
        });
        context.SaveChanges();
        return new Harness(context, service, searches);
    }

    private static ListItemEntity Item(Harness harness) => harness.Context.ListItems.AsNoTracking().Single();

    [Fact]
    public async Task Download_AFoundFormat_SelectsItWithTheListsPlacementAndName()
    {
        var harness = CreateHarness();

        var result = await harness.Service.DownloadAsync(ListId, "1", FilterMainType.Audio, wedge: false);

        Assert.True(result.Outcome?.IsSelected());
        var selected = Assert.Single(harness.Context.SelectedTorrents.AsNoTracking());
        Assert.Equal((11L, "awards", "Award winners"), (selected.MamId, selected.Category, selected.GrabberName));
        Assert.Equal((ListItemSideStatus.Selected, ListItemSideStatus.Wanted), (Item(harness).AudioStatus, Item(harness).EbookStatus));
        Assert.Contains("\"id\":11", Assert.Single(harness.Searches));
    }

    [Fact]
    public async Task Download_AWantedFormat_WithAWedge_SelectsItAtThatCost()
    {
        var harness = CreateHarness();

        var result = await harness.Service.DownloadAsync(ListId, "1", FilterMainType.Ebook, wedge: true);

        Assert.True(result.Outcome?.IsSelected());
        var selected = Assert.Single(harness.Context.SelectedTorrents.AsNoTracking());
        Assert.Equal((12L, "UseWedge"), (selected.MamId, selected.CostDecision));
        Assert.Equal(ListItemSideStatus.Selected, Item(harness).EbookStatus);
    }

    [Fact]
    public async Task Download_ThePreferredFormat_LeavesTheOtherOneNotWanted()
    {
        var harness = CreateHarness(preferFormat: FilterMainType.Audio);

        await harness.Service.DownloadAsync(ListId, "1", FilterMainType.Audio, wedge: false);

        Assert.Equal((ListItemSideStatus.Selected, ListItemSideStatus.NotWanted), (Item(harness).AudioStatus, Item(harness).EbookStatus));
    }

    [Fact]
    public async Task Download_ThePreferredFormat_MarksTheBookDone_AndTheOtherFormatDoesNot()
    {
        var harness = CreateHarness(preferFormat: FilterMainType.Ebook);
        harness.Context.ListItems.Single().PreferFormat = "Ebook";
        harness.Context.SaveChanges();

        await harness.Service.DownloadAsync(ListId, "1", FilterMainType.Audio, wedge: false);
        Assert.Null(Item(harness).MarkedDoneAt);

        await harness.Service.DownloadAsync(ListId, "1", FilterMainType.Ebook, wedge: true);
        Assert.NotNull(Item(harness).MarkedDoneAt);
    }

    [Fact]
    public async Task Download_AFormatWithNothingToDownload_AsksMamNothing()
    {
        var harness = CreateHarness();
        var item = harness.Context.ListItems.Single();
        item.AudioStatus = ListItemSideStatus.NotFound;
        harness.Context.SaveChanges();

        var result = await harness.Service.DownloadAsync(ListId, "1", FilterMainType.Audio, wedge: false);

        Assert.Equal("There is no audiobook to download for it.", result.Problem);
        Assert.Empty(harness.Searches);
    }

    [Fact]
    public async Task Download_AListNoLongerConfigured_SaysSo()
    {
        var harness = CreateHarness(configured: false);

        var result = await harness.Service.DownloadAsync(ListId, "1", FilterMainType.Audio, wedge: false);

        Assert.Equal("The list is no longer configured.", result.Problem);
        Assert.Empty(harness.Searches);
    }

    [Fact]
    public async Task Download_FromAListSetOnTheListsPage_SelectsItWithThatListsPlacementAndName()
    {
        var configPath = Path.Combine(_root, "config.toml");
        File.WriteAllText(configPath, """
            mam_id = ""

            [hardcover]
            token = "t"
            """);
        var catalog = ListCatalog.Of(ConfigLoader.Load(configPath), [new PageListEntity
        {
            ListId = "hardcover:list:lantern-books",
            Kind = PageListBlock.HardcoverList,
            Toml = """
                [[hardcover_list]]
                name = "Lantern"
                list = "lantern-books"
                mode = "follow"
                category = "lantern"

                [[hardcover_list.grab]]
                cost = "free"
                """,
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedAt = DateTimeOffset.UnixEpoch,
        }]);
        var harness = CreateHarness(configured: false, catalog: catalog, listId: "hardcover:list:lantern-books");

        var result = await harness.Service.DownloadAsync("hardcover:list:lantern-books", "1", FilterMainType.Ebook, wedge: false);

        Assert.Null(result.Problem);
        Assert.True(result.Outcome?.IsSelected());
        var selected = Assert.Single(harness.Context.SelectedTorrents.AsNoTracking());
        Assert.Equal((12L, "lantern", "Lantern"), (selected.MamId, selected.Category, selected.GrabberName));
        Assert.Equal(ListItemSideStatus.Selected, Item(harness).EbookStatus);
    }

    [Fact]
    public async Task Dismiss_AFoundFormat_AndUndo_PutsItBackAsFound()
    {
        var harness = CreateHarness();

        Assert.True(await harness.Service.DismissAsync(ListId, "1", FilterMainType.Audio));
        Assert.Equal(ListItemSideStatus.Dismissed, Item(harness).AudioStatus);

        Assert.True(await harness.Service.UndoDismissAsync(ListId, "1", FilterMainType.Audio));
        Assert.Equal((ListItemSideStatus.Found, 11L), (Item(harness).AudioStatus, Item(harness).AudioMamId!.Value));
    }

    [Fact]
    public async Task Dismiss_IsOnlyForAFoundFormat()
    {
        var harness = CreateHarness();

        Assert.False(await harness.Service.DismissAsync(ListId, "1", FilterMainType.Ebook)); // wanted
        Assert.False(await harness.Service.UndoDismissAsync(ListId, "1", FilterMainType.Audio)); // found, not dismissed
        Assert.Equal((ListItemSideStatus.Found, ListItemSideStatus.Wanted), (Item(harness).AudioStatus, Item(harness).EbookStatus));
    }

    [Fact]
    public async Task UndoDismiss_WithoutATorrent_HasTheNextRunSearchForIt()
    {
        var harness = CreateHarness();
        var item = harness.Context.ListItems.Single();
        (item.AudioStatus, item.AudioMamId) = (ListItemSideStatus.Dismissed, null);
        harness.Context.SaveChanges();

        Assert.True(await harness.Service.UndoDismissAsync(ListId, "1", FilterMainType.Audio));

        Assert.Equal(((string?)null, (DateTimeOffset?)null), (Item(harness).AudioStatus, Item(harness).LastSearchedAt));
    }

    [Fact]
    public async Task MatchByHand_AnAudiobook_IsFoundWithThatTorrent_AndMarkedAsMatchedByHand()
    {
        var harness = CreateHarness();

        var result = await harness.Service.MatchByHandAsync(ListId, "1", 13);

        Assert.Null(result.Problem);
        Assert.Equal((FilterMainType.Audio, ListItemSideStatus.Found), (result.Side, result.Status));
        Assert.NotNull(result.Note);
        var item = Item(harness);
        Assert.Equal((ListItemSideStatus.Found, 13L, 100L * 1024 * 1024), (item.AudioStatus, item.AudioMamId, item.AudioSizeBytes!.Value));
        Assert.NotNull(item.AudioMatchedByHandAt);
        Assert.Null(item.EbookMatchedByHandAt);
        Assert.Empty(harness.Context.SelectedTorrents.AsNoTracking());
    }

    [Fact]
    public async Task MatchByHand_AnEbook_TooDearBefore_IsFound_WithoutANote_AsItsTitleAndAuthorMatch()
    {
        var harness = CreateHarness();

        var result = await harness.Service.MatchByHandAsync(ListId, "1", 12);

        Assert.Null(result.Note);
        Assert.Equal(ListItemSideStatus.Found, Item(harness).EbookStatus);
        Assert.NotNull(Item(harness).EbookMatchedByHandAt);
        Assert.Equal(ListItemSideStatus.Found, Item(harness).AudioStatus);
        Assert.Null(Item(harness).AudioMatchedByHandAt);
    }

    [Fact]
    public async Task MatchByHand_AFormatTheListDoesntTakeForTheBook_IsRefused()
    {
        var harness = CreateHarness();
        harness.Context.ListItems.Single().AllowEbook = false;
        harness.Context.SaveChanges();

        var result = await harness.Service.MatchByHandAsync(ListId, "1", 12);

        Assert.Contains("doesn't take", result.Problem);
        Assert.Equal((ListItemSideStatus.Wanted, 12L), (Item(harness).EbookStatus, Item(harness).EbookMamId!.Value));
        Assert.Null(Item(harness).EbookMatchedByHandAt);
    }

    [Theory]
    [InlineData(ListItemSideStatus.Selected, "already downloading")]
    [InlineData(ListItemSideStatus.Existing, "already in the library")]
    [InlineData(ListItemSideStatus.NotWanted, "not wanted")]
    public async Task MatchByHand_AFormatAlreadyHadOrNotWanted_IsRefused(string status, string why)
    {
        var harness = CreateHarness();
        harness.Context.ListItems.Single().AudioStatus = status;
        harness.Context.SaveChanges();

        var result = await harness.Service.MatchByHandAsync(ListId, "1", 13);

        Assert.Contains(why, result.Problem);
        Assert.Equal((status, 11L), (Item(harness).AudioStatus, Item(harness).AudioMamId!.Value));
    }

    [Fact]
    public async Task MatchByHand_AFormatWhoseTorrentStillWaitsInTheQueue_SwapsIt_TakingTheOldOneOffTheQueue()
    {
        var harness = CreateHarness();
        harness.Context.ListItems.Single().AudioStatus = ListItemSideStatus.Selected;
        harness.Context.SelectedTorrents.Add(new SelectedTorrentEntity
        {
            MamId = 11,
            DownloadLink = "dl11",
            CostDecision = "Ratio",
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: 11))),
            NormalizedTitleKey = "dune",
            CreatedAt = DateTimeOffset.UtcNow,
        });
        harness.Context.SaveChanges();

        var result = await harness.Service.MatchByHandAsync(ListId, "1", 13);

        Assert.Null(result.Problem);
        Assert.Equal((ListItemSideStatus.Found, 13L), (Item(harness).AudioStatus, Item(harness).AudioMamId!.Value));
        Assert.NotNull(harness.Context.SelectedTorrents.AsNoTracking().Single(s => s.MamId == 11).RemovedAt);
    }

    [Fact]
    public async Task MatchByHand_ADismissedFormat_IsFoundAgain_WithTheNewTorrent()
    {
        var harness = CreateHarness();
        await harness.Service.DismissAsync(ListId, "1", FilterMainType.Audio);

        await harness.Service.MatchByHandAsync(ListId, "1", 13);

        Assert.Equal((ListItemSideStatus.Found, 13L), (Item(harness).AudioStatus, Item(harness).AudioMamId!.Value));
    }

    [Fact]
    public async Task MatchByHand_ATorrentInTheLibrary_IsExisting()
    {
        var harness = CreateHarness();
        harness.Context.Torrents.Add(new TorrentEntity
        {
            Id = "hash13",
            MamId = 13,
            NormalizedTitleKey = "collected",
            Title = "The Collected Desert Songs of the Northern Coast",
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(
                MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: 13, title: "The Collected Desert Songs of the Northern Coast", authorName: "Frank Herbert"))),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        harness.Context.SaveChanges();

        var result = await harness.Service.MatchByHandAsync(ListId, "1", 13);

        Assert.Equal(ListItemSideStatus.Existing, result.Status);
        Assert.Equal((ListItemSideStatus.Existing, 13L), (Item(harness).AudioStatus, Item(harness).AudioMamId!.Value));
    }

    [Fact]
    public async Task MatchByHand_ATorrentMamDoesntHave_IsRefused()
    {
        var harness = CreateHarness();

        var result = await harness.Service.MatchByHandAsync(ListId, "1", 99);

        Assert.Equal("MAM returned no torrent with id 99.", result.Problem);
        Assert.Equal(11L, Item(harness).AudioMamId);
    }

    [Fact]
    public async Task MatchByHand_ThePreferredFormat_MarksTheBookDone_AndLeavesTheOtherOneNotWanted_AndClearingUndoesBoth()
    {
        var harness = CreateHarness(preferFormat: FilterMainType.Ebook);
        var stored = harness.Context.ListItems.Single();
        (stored.PreferFormat, stored.AudioStatus, stored.AudioMamId) = ("Ebook", ListItemSideStatus.NotFound, null);
        harness.Context.SaveChanges();

        await harness.Service.MatchByHandAsync(ListId, "1", 12);
        Assert.NotNull(Item(harness).MarkedDoneAt);
        Assert.Equal(ListItemSideStatus.NotWanted, Item(harness).AudioStatus);

        Assert.True(await harness.Service.ClearMatchAsync(ListId, "1", FilterMainType.Ebook));
        var item = Item(harness);
        Assert.Null(item.MarkedDoneAt);
        Assert.Null(item.AudioStatus);
        Assert.Equal((null, null, null), (item.EbookStatus, item.EbookMamId, item.EbookMatchedByHandAt));
    }

    [Fact]
    public async Task PreviewMatch_LooksTheTorrentUp_AndSavesNothing()
    {
        var harness = CreateHarness();

        var result = await harness.Service.PreviewMatchAsync(ListId, "1", 13);

        Assert.Equal("The Collected Desert Songs of the Northern Coast", result.Record?.Title);
        Assert.Equal(ListItemSideStatus.Found, result.Status);
        Assert.Equal(11L, Item(harness).AudioMamId);
        Assert.Null(Item(harness).AudioMatchedByHandAt);
        Assert.Contains("\"id\":13", Assert.Single(harness.Searches));
    }

    [Fact]
    public async Task ClearMatch_HasTheNextRunSearchForTheFormatAgain_AndIsOnlyForAMatchByHand()
    {
        var harness = CreateHarness();
        Assert.False(await harness.Service.ClearMatchAsync(ListId, "1", FilterMainType.Audio));
        await harness.Service.MatchByHandAsync(ListId, "1", 13);

        Assert.True(await harness.Service.ClearMatchAsync(ListId, "1", FilterMainType.Audio));

        var item = Item(harness);
        Assert.Equal((null, null, null, null), (item.AudioStatus, item.AudioMamId, item.AudioMatchedByHandAt, item.LastSearchedAt));
        Assert.Equal(ListItemSideStatus.Wanted, item.EbookStatus);
    }

    [Theory]
    [InlineData("123456", 123456L)]
    [InlineData(" 123456 ", 123456L)]
    [InlineData("https://www.myanonamouse.net/t/123456", 123456L)]
    [InlineData("https://www.myanonamouse.net/t/123456/", 123456L)]
    [InlineData("www.myanonamouse.net/t/42?x=1", 42L)]
    [InlineData("", null)]
    [InlineData("abc", null)]
    [InlineData("0", null)]
    [InlineData("-5", null)]
    [InlineData("https://www.myanonamouse.net/u/123", null)]
    public void ParseMamId_TakesAnIdOrATorrentLink(string text, long? expected) =>
        Assert.Equal(expected, ListService.ParseMamId(text));
}
