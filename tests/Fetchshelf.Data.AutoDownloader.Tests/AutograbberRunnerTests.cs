using System.Net;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Microsoft.Extensions.Logging;

namespace Fetchshelf.Data.AutoDownloader.Tests;

public sealed class AutograbberRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-autograbber-runner-tests-").FullName;

    private string DbPath => Path.Combine(_root, "test.db");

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

    private static string SearchResponseWithTwoTorrents() => """
        {
            "perpage": 100,
            "start": 0,
            "total": 2,
            "found": 2,
            "data": [
                {
                    "id": 1, "title": "High Seeders", "author_info": "{\"1\":\"Author A\"}",
                    "narrator_info": "{}", "series_info": "{}", "isbn": null, "description": null,
                    "mediatype": 1, "main_cat": 13, "maincat": 1, "category": 39, "categories": "[13]",
                    "language": 1, "browseflags": 0, "filetype": "m4b", "numfiles": 1, "size": "100 MiB",
                    "tags": "", "owner": 1, "owner_name": "uploader", "added": "2026-01-01 00:00:00",
                    "seeders": 10, "leechers": 1, "times_completed": 1,
                    "free": true, "personal_freeleech": false, "fl_vip": false, "vip": false,
                    "vip_expire": 0, "dl": "dl1"
                },
                {
                    "id": 2, "title": "Low Seeders", "author_info": "{\"1\":\"Author B\"}",
                    "narrator_info": "{}", "series_info": "{}", "isbn": null, "description": null,
                    "mediatype": 1, "main_cat": 13, "maincat": 1, "category": 39, "categories": "[13]",
                    "language": 1, "browseflags": 0, "filetype": "m4b", "numfiles": 1, "size": "100 MiB",
                    "tags": "", "owner": 1, "owner_name": "uploader", "added": "2026-01-01 00:00:00",
                    "seeders": 2, "leechers": 1, "times_completed": 1,
                    "free": true, "personal_freeleech": false, "fl_vip": false, "vip": false,
                    "vip_expire": 0, "dl": "dl2"
                }
            ]
        }
        """;

    private const string EmptyResultJson = """{"perpage":100,"start":0,"total":0,"found":0,"data":[]}""";

    private (MamClient Client, List<string> SearchRequestPaths) CreateFakeClient(string searchResponseJson)
    {
        var searchRequestPaths = new List<string>();
        var firstSearchServed = false;
        var handler = new FakeHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("jsonLoad.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AccountStateJson) };
            }

            if (path.Contains("loadSearchJSONbasic.php"))
            {
                searchRequestPaths.Add(path);
                var body = firstSearchServed ? EmptyResultJson : searchResponseJson;
                firstSearchServed = true;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        });

        var client = new MamClient(
            new HttpClient(handler), new MamClientOptions { MamId = "cookie" });
        return (client, searchRequestPaths);
    }

    private static AutograbEntry Entry(long? minSeeders = null) => new()
    {
        Type = AutograbType.Bookmarks,
        Cost = ConfiguredCost.Ratio,
        MinSeeders = minSeeders,
        MaxPages = 1,
    };

    [Fact]
    public async Task RunAsync_ServerMatchFailingLocalFilter_IsExcluded()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var (client, _) = CreateFakeClient(SearchResponseWithTwoTorrents());
        var runner = new AutograbberRunner(
            client, new MamAccessGate(), new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists), context);

        var summary = await runner.RunAsync(Entry(minSeeders: 8), ignoreTorrents: []);

        Assert.Equal(1, summary.SelectedForDownload);
        var selected = Assert.Single(context.SelectedTorrents);
        Assert.Equal(1, selected.MamId);
    }

    [Fact]
    public async Task RunAsync_AnUnnamedAutograbsDefaultCapReached_PerformsNoSearch()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        // The autograbs without a name share the default cap of 20 waiting selections, which carry no grabber name.
        context.SelectedTorrents.AddRange(Enumerable.Range(1000, SelectionBudget.DefaultAutograbCap).Select(id => new Fetchshelf.Data.Entities.SelectedTorrentEntity
        {
            MamId = id,
            DownloadLink = $"dl{id}",
            CostDecision = "Ratio",
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: id))),
            NormalizedTitleKey = $"book {id}",
            CreatedAt = DateTimeOffset.UtcNow,
        }));
        await context.SaveChangesAsync();
        var (client, searchRequestPaths) = CreateFakeClient(SearchResponseWithTwoTorrents());
        var runner = new AutograbberRunner(
            client, new MamAccessGate(), new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists), context);

        var summary = await runner.RunAsync(Entry(), ignoreTorrents: []);

        Assert.Equal(0, summary.SelectedForDownload);
        Assert.Empty(searchRequestPaths);
        Assert.Equal("this run's limit is 0 selections (max_active_downloads 20 (an autograb's default) - 20 already queued)", summary.Note);
    }

    [Fact]
    public async Task RunAsync_LimitReached_LogsTheLimitAndWhereItComesFrom()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var (client, _) = CreateFakeClient(SearchResponseWithTwoTorrents());
        var logger = new ListLogger<AutograbberRunner>();
        var runner = new AutograbberRunner(
            client, new MamAccessGate(), new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists), context,
            logger);
        var entry = Entry();
        (entry.Name, entry.MaxActiveDownloads) = ("Careful", 1);

        var summary = await runner.RunAsync(entry, ignoreTorrents: []);

        Assert.Equal(1, summary.SelectedForDownload);
        Assert.Contains(
            logger.Messages(LogLevel.Information),
            m => m.EndsWith(
                "2 search results, 1 selected; stopped at this run's limit of 1 selections (max_active_downloads 1 - 0 already queued)",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_DryRun_SelectsNothingReturnsZeroAndLogsWhatItWouldSelect()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var (client, _) = CreateFakeClient(SearchResponseWithTwoTorrents());
        var logger = new ListLogger<AutograbberRunner>();
        var runner = new AutograbberRunner(
            client, new MamAccessGate(), new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists), context,
            logger);
        var entry = Entry();
        entry.Name = "Bookmarks";
        entry.DryRun = true;

        var summary = await runner.RunAsync(entry, ignoreTorrents: []);

        Assert.Equal(0, summary.SelectedForDownload);
        Assert.Equal((2, 2, true), (summary.ResultCount, summary.Selected, summary.DryRun));
        Assert.Empty(context.SelectedTorrents);
        var messages = logger.Messages(LogLevel.Information);
        Assert.Contains(messages, m => m.Contains("Dry run, nothing will be selected"));
        Assert.Contains(messages, m => m.Contains("MAM torrent 1 \"High Seeders\": would be selected"));
        Assert.Contains(messages, m => m.Contains("MAM torrent 2 \"Low Seeders\": would be selected"));
        Assert.Contains(messages, m => m.Contains("2 search results, 2 would have been selected (dry run)"));
    }

    [Fact]
    public async Task RunAsync_DryRunAsked_OverridesTheConfiguredRealRun_AndListsWhatItWouldSelect()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var (client, _) = CreateFakeClient(SearchResponseWithTwoTorrents());
        var selection = new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists);
        var runner = new AutograbberRunner(client, new MamAccessGate(), selection, context, new ListLogger<AutograbberRunner>());
        var entry = Entry();
        entry.Name = "Bookmarks";

        var summary = await runner.RunAsync(entry, ignoreTorrents: [], dryRun: true);

        Assert.Equal((0, 2, true), (summary.SelectedForDownload, summary.Selected, summary.DryRun));
        Assert.Empty(context.SelectedTorrents);
        Assert.False(entry.DryRun);
        Assert.Equal(2, selection.Details.Count);
        Assert.All(selection.Details, line => Assert.StartsWith("Would select: ", line));
    }

    [Fact]
    public async Task RunAsync_NotADryRun_LogsASummaryAndKeepsPerTorrentDetailsAtDebugLevel()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var (client, _) = CreateFakeClient(SearchResponseWithTwoTorrents());
        var logger = new ListLogger<AutograbberRunner>();
        var runner = new AutograbberRunner(
            client, new MamAccessGate(), new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists), context,
            logger);

        var summary = await runner.RunAsync(Entry(minSeeders: 8), ignoreTorrents: []);

        Assert.Equal(1, summary.SelectedForDownload);
        Assert.Contains(logger.Messages(LogLevel.Information), m => m.Contains("2 search results, 1 selected"));
        Assert.Contains(logger.Messages(LogLevel.Debug), m => m.Contains("MAM torrent 1 \"High Seeders\": selected"));
        Assert.Contains(logger.Messages(LogLevel.Debug), m => m.Contains("MAM torrent 2 \"Low Seeders\" does not pass the filter (2 seeders)"));
    }

    [Fact]
    public async Task RunAsync_DetailsAccountForEverySearchResult()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var (client, _) = CreateFakeClient(SearchResponseWithTwoTorrents());
        var first = new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists);
        await new AutograbberRunner(client, new MamAccessGate(), first, context, new ListLogger<AutograbberRunner>())
            .RunAsync(Entry(minSeeders: 8), ignoreTorrents: []);

        Assert.Equal(
            [
                "Selected: High Seeders by Author A (m4b, 100.0 MiB) - MAM 1",
                "Skipped, does not pass the filter (2 seeders): Low Seeders by Author B (m4b, 100.0 MiB) - MAM 2",
            ],
            first.Details);

        var (again, _) = CreateFakeClient(SearchResponseWithTwoTorrents());
        var second = new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists);
        await new AutograbberRunner(again, new MamAccessGate(), second, context, new ListLogger<AutograbberRunner>())
            .RunAsync(Entry(minSeeders: 8), ignoreTorrents: []);

        Assert.Equal("Skipped, already selected: High Seeders by Author A (m4b, 100.0 MiB) - MAM 1", second.Details[0]);
    }

    /// <summary>A MAM with <paramref name="count"/> bookmarks, answering each search with the slice it asks for; the request bodies.</summary>
    private static (MamClient Client, List<string> Searches) CreatePagedClient(int count)
    {
        var searches = new List<string>();
        var handler = new FakeHttpMessageHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("jsonLoad.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AccountStateJson) };
            }

            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
            searches.Add(body);
            using var json = System.Text.Json.JsonDocument.Parse(body);
            var start = json.RootElement.GetProperty("tor").TryGetProperty("startNumber", out var number) ? number.GetInt32() : 0;
            var perPage = json.RootElement.GetProperty("perpage").GetInt32();
            var records = Enumerable.Range(start + 1, Math.Clamp(count - start, 0, perPage)).Select(id => $$"""
                {
                    "id": {{id}}, "title": "Book {{id}}", "author_info": "{\"1\":\"Author A\"}",
                    "narrator_info": "{}", "series_info": "{}", "isbn": null, "description": null,
                    "mediatype": 1, "main_cat": 13, "maincat": 1, "category": 39, "categories": "[13]",
                    "language": 1, "browseflags": 0, "filetype": "m4b", "numfiles": 1, "size": "100 MiB",
                    "tags": "", "owner": 1, "owner_name": "uploader", "added": "2026-01-01 00:00:00",
                    "seeders": 1, "leechers": 1, "times_completed": 1,
                    "free": true, "personal_freeleech": false, "fl_vip": false, "vip": false,
                    "vip_expire": 0, "dl": "dl{{id}}"
                }
                """);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"perpage":{{perPage}},"start":{{start}},"total":{{count}},"found":{{count}},"data":[{{string.Join(",", records)}}]}"""),
            };
        });
        return (new MamClient(new HttpClient(handler), new MamClientOptions { MamId = "cookie" }, delay: (_, _) => Task.CompletedTask), searches);
    }

    [Theory]
    [InlineData(50, 2345, new[] { 1000, 1000, 1000 }, 2345)]
    [InlineData(1, 2345, new[] { 100 }, 100)]
    [InlineData(3, 2345, new[] { 300 }, 300)]
    public async Task RunAsync_MaxPagesCountsHundreds_ReadUpTo1000ARequest(int maxPages, int bookmarks, int[] perPages, int results)
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var (client, searches) = CreatePagedClient(bookmarks);
        var runner = new AutograbberRunner(
            client, new MamAccessGate(), new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists), context);
        // None passes the filter, so the budget never stops the reading.
        var entry = new AutograbEntry { Type = AutograbType.Bookmarks, Cost = ConfiguredCost.Ratio, MinSeeders = 1000, MaxPages = maxPages };

        var summary = await runner.RunAsync(entry, ignoreTorrents: []);

        Assert.Equal(
            perPages,
            searches.Select(body => System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("perpage").GetInt32()));
        Assert.Equal(results, summary.ResultCount);
    }
}
