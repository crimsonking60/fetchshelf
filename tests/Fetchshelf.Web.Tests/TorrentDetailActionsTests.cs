using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>The Torrent detail page's actions that reach qBittorrent, against a fake qBittorrent server.</summary>
public partial class TorrentDetailActionsTests
{
    private const string Hash = "hash1";

    private static string ConfigWithQBittorrent(string libraryDir) => $"""
        mam_id = ""

        [[qbittorrent]]
        url = "http://qbittorrent.test"
        username = "admin"
        password = "adminadmin"

        [[library]]
        library_dir = "{libraryDir.Replace("\\", "\\\\")}"
        category = "audiobooks"
        """;

    [Fact]
    public async Task Post_RefreshAndRelink_DownloadMissing_ShowsWhyOnceItHasRun_AndKeepsTheBook()
    {
        var tempDir = Directory.CreateTempSubdirectory("fetchshelf-detail-action-tests-").FullName;
        try
        {
            var libraryDir = Path.Combine(tempDir, "library");
            var bookFolder = Path.Combine(libraryDir, "Brandon Sanderson", "Old Title");
            Directory.CreateDirectory(bookFolder);
            File.WriteAllText(Path.Combine(bookFolder, "book.m4b"), "data");

            var originalMetadata = OrganizerTestSupport.BuildMetadata("Old Title");
            var missingDownloads = Path.Combine(tempDir, "downloads");
            using var fixture = new FetchshelfWebAppFixture(
                ConfigWithQBittorrent(libraryDir),
                metadataLookup: new FakeMetadataLookup(originalMetadata with { Title = "New Title" }),
                qbittorrentHandler: OrganizerTestSupport.FakeQBittorrentServer(Hash, missingDownloads, ["book.m4b"]));
            await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, originalMetadata, libraryPath: bookFolder);
            var client = fixture.CreateClient();

            var detailHtml = await (await client.GetAsync($"/torrents/{Hash}")).Content.ReadAsStringAsync();
            var token = ExtractAntiforgeryToken(detailHtml);

            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
            var response = await client.PostAsync($"/torrents/{Hash}?handler=RefreshAndRelink", form);
            response.EnsureSuccessStatusCode();
            await OrganizerTestSupport.BulkOperationsEndedAsync(fixture);
            var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync($"/torrents/{Hash}"));

            Assert.Contains("Refreshed and relinked 0 of 1 torrent.", html);
            Assert.Contains($"Old Title: Not relinked: 1 of its files are not in {missingDownloads}; check path_mapping. Nothing was changed.", html);
            Assert.Contains("Reload the page", html);
            Assert.True(File.Exists(Path.Combine(bookFolder, "book.m4b")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Post_RefreshAndRelink_WhileOneIsWaiting_QueuesNothing_AndTheButtonIsDisabled()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigWithQBittorrent("/library"));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, OrganizerTestSupport.BuildMetadata());
        var client = fixture.CreateClient();
        using var scope = fixture.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<Jobs.BulkOperationQueue>();
        // Held by a bulk action ahead of it, so the torrent page's waits.
        var gate = await scope.ServiceProvider.GetRequiredService<Data.Organizer.LibraryWriteGate>().AcquireAsync(CancellationToken.None);
        try
        {
            await PostAsync(client, "RefreshAndRelink");
            var html = System.Net.WebUtility.HtmlDecode(await PostAsync(client, "RefreshAndRelink"));

            Assert.Single(queue.ShownForTorrent(Hash));
            Assert.Contains("Refresh and relink is already waiting or running; its progress is shown above.", html);
            Assert.Contains("Refreshing and relinking 1 of 1", html);
            Assert.Contains("hx-trigger=\"every 2s\"", html);
            Assert.Matches(@"<button type=""submit"" class=""primary"" disabled=""disabled""[^>]*>Refresh and relink</button>", html);
            var jobs = await client.GetStringAsync("/Jobs");
            Assert.Contains($"<a href=\"/torrents/{Hash}\">Torrent page</a>", jobs);
            Assert.Contains($"action=\"/torrents/{Hash}?handler=CancelBulk\"", jobs);
        }
        finally
        {
            gate.Dispose();
        }

        await OrganizerTestSupport.BulkOperationsEndedAsync(fixture);
        Assert.DoesNotContain("disabled=\"disabled\"", await client.GetStringAsync($"/torrents/{Hash}"));
    }

    [Fact]
    public async Task Panel_ThePollThatFindsRefreshAndRelinkEnded_ReloadsThePage()
    {
        // The details and files above the panel are those from before it ran, so the page reloads to show what changed.
        using var fixture = new FetchshelfWebAppFixture(ConfigWithQBittorrent("/library"));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, OrganizerTestSupport.BuildMetadata());
        var client = fixture.CreateClient();
        using var scope = fixture.CreateScope();
        async Task<HttpResponseMessage> PollAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/torrents/{Hash}?handler=BulkOperations");
            request.Headers.Add("HX-Request", "true");
            return await client.SendAsync(request);
        }

        using (await scope.ServiceProvider.GetRequiredService<Data.Organizer.LibraryWriteGate>().AcquireAsync(CancellationToken.None))
        {
            await PostAsync(client, "RefreshAndRelink");
            using var waiting = await PollAsync();
            Assert.False(waiting.Headers.Contains("HX-Refresh"));
        }

        await OrganizerTestSupport.BulkOperationsEndedAsync(fixture);
        using var ended = await PollAsync();
        var html = await client.GetStringAsync($"/torrents/{Hash}");

        Assert.Equal("true", Assert.Single(ended.Headers.GetValues("HX-Refresh")));
        Assert.Contains("<a href=\"\" data-bulk-reload>Reload the page</a>", html);
        Assert.DoesNotContain("hx-trigger=\"every 2s\"", html);
    }

    [Fact]
    public async Task ABooksPage_ShowsItsCollectionsRefreshAndRelink()
    {
        var collection = new string('c', 40);
        var book = Core.Organizer.CollectionBookId.For(collection, 2);
        using var fixture = new FetchshelfWebAppFixture(ConfigWithQBittorrent("/library"));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, collection, OrganizerTestSupport.BuildMetadata("Lantern Collection"));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, book, OrganizerTestSupport.BuildMetadata("Lantern"));
        using var scope = fixture.CreateScope();
        var operation = scope.ServiceProvider.GetRequiredService<Jobs.BulkOperationQueue>().Enqueue(Jobs.BulkAction.RefreshAndRelink, [collection]);
        await OrganizerTestSupport.BulkOperationsEndedAsync(fixture);

        var html = await fixture.CreateClient().GetStringAsync($"/torrents/{book}");

        Assert.Contains(System.Net.WebUtility.HtmlEncode(operation.Summary!), html);
        Assert.Contains($"/torrents/{book}?handler=DismissBulk", html);
    }

    [Fact]
    public async Task Post_Refresh_MamDoesNotFindTheTorrent_SaysNothingWasRefreshed()
    {
        using var fixture = new FetchshelfWebAppFixture(metadataLookup: new FakeMetadataLookup(null));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, OrganizerTestSupport.BuildMetadata());
        var client = fixture.CreateClient();

        var html = await PostAsync(client, "Refresh");

        Assert.Contains("MAM did not find this torrent, so nothing was refreshed.", html);
        Assert.DoesNotContain("Refreshed from MAM", html);
    }

    [Fact]
    public async Task Post_Refresh_MamRateLimits_ShowsAPlainMessageOnTheTorrentPage()
    {
        using var fixture = new FetchshelfWebAppFixture(mamHandler: _ => new HttpResponseMessage((HttpStatusCode)429));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, OrganizerTestSupport.BuildMetadata());
        var client = fixture.CreateClient();

        var html = await PostAsync(client, "Refresh");

        Assert.Contains("Refresh failed: MAM is limiting requests from this account. Wait a few minutes and try again.", html);
    }

    private static async Task<string> PostAsync(HttpClient client, string handler)
    {
        var detailHtml = await (await client.GetAsync($"/torrents/{Hash}")).Content.ReadAsStringAsync();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = ExtractAntiforgeryToken(detailHtml) });
        var response = await client.PostAsync($"/torrents/{Hash}?handler={handler}", form);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Post_RemoveWithData_CallsQBittorrentDeleteAndRedirectsToList()
    {
        var requestedPaths = new List<string>();
        using var fixture = new FetchshelfWebAppFixture(
            ConfigWithQBittorrent("/library"),
            qbittorrentHandler: request =>
            {
                requestedPaths.Add(request.RequestUri!.AbsolutePath);
                return OrganizerTestSupport.FakeQBittorrentServer(Hash)(request);
            });
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, libraryPath: "/library/Brandon Sanderson/The Way of Kings");
        var client = fixture.CreateClient();

        var detailHtml = await (await client.GetAsync($"/torrents/{Hash}")).Content.ReadAsStringAsync();
        var token = ExtractAntiforgeryToken(detailHtml);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
        var response = await client.PostAsync($"/torrents/{Hash}?handler=RemoveWithData", form);

        response.EnsureSuccessStatusCode();
        Assert.Contains(requestedPaths, p => p.Contains("torrents/delete"));
    }

    [Fact]
    public async Task Get_RemoveWithDataForm_AsksForConfirmationBeforeSubmitting()
    {
        using var fixture = new FetchshelfWebAppFixture(
            ConfigWithQBittorrent("/library"), qbittorrentHandler: OrganizerTestSupport.FakeQBittorrentServer(Hash));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync($"/torrents/{Hash}");

        var form = Assert.Single(RemoveWithDataFormPattern().Matches(html)).Value;
        Assert.Contains("data-confirm=\"", form);
        Assert.Contains("delete its downloaded files", form);
    }

    [Fact]
    public async Task Post_SetCategoryAndTags_AddsMissingAndRemovesUnticked()
    {
        var addedTags = new List<string>();
        var removedTags = new List<string>();
        using var fixture = new FetchshelfWebAppFixture(
            ConfigWithQBittorrent("/library"),
            qbittorrentHandler: request =>
            {
                if (request.RequestUri!.AbsolutePath.Contains("addTags"))
                {
                    addedTags.Add(request.Content!.ReadAsStringAsync().Result);
                }

                if (request.RequestUri.AbsolutePath.Contains("removeTags"))
                {
                    removedTags.Add(request.Content!.ReadAsStringAsync().Result);
                }

                return OrganizerTestSupport.FakeQBittorrentServer(Hash)(request);
            });
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, libraryPath: "/library/Brandon Sanderson/The Way of Kings");
        var client = fixture.CreateClient();

        var detailHtml = await (await client.GetAsync($"/torrents/{Hash}")).Content.ReadAsStringAsync();
        var token = ExtractAntiforgeryToken(detailHtml);

        // FakeQBittorrentServer reports the torrent with tags "a,b"; request tags "b,c" => add c, remove a.
        using var form = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("category", "audiobooks"),
            new KeyValuePair<string, string>("tags", "b"),
            new KeyValuePair<string, string>("tags", "c"),
            new KeyValuePair<string, string>("__RequestVerificationToken", token),
        ]);
        var response = await client.PostAsync($"/torrents/{Hash}?handler=SetCategoryAndTags", form);

        response.EnsureSuccessStatusCode();
        Assert.Contains(addedTags, t => t.Contains('c'));
        Assert.Contains(removedTags, t => t.Contains('a'));
    }

    [Fact]
    public async Task Get_TorrentInQBittorrent_ShowsCategoryAndTagsFormWithCurrentValues()
    {
        using var fixture = new FetchshelfWebAppFixture(
            ConfigWithQBittorrent("/library"), qbittorrentHandler: OrganizerTestSupport.FakeQBittorrentServer(Hash));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync($"/torrents/{Hash}");

        Assert.Contains("id=\"category-tags-form\"", html);
        Assert.Contains("<option value=\"audiobooks\" selected=\"selected\">audiobooks</option>", html);
        Assert.Matches("type=\"checkbox\" name=\"tags\" value=\"a\" checked", html);
        Assert.Matches("type=\"checkbox\" name=\"tags\" value=\"b\" checked", html);
    }

    [Fact]
    public async Task Post_SetCategoryAndTags_ACategoryNoLibraryUses_IsRefused()
    {
        var categoriesSet = new List<string>();
        using var fixture = new FetchshelfWebAppFixture(
            ConfigWithQBittorrent("/library"),
            qbittorrentHandler: request =>
            {
                if (request.RequestUri!.AbsolutePath.Contains("setCategory"))
                {
                    categoriesSet.Add(request.Content!.ReadAsStringAsync().Result);
                }

                return OrganizerTestSupport.FakeQBittorrentServer(Hash)(request);
            });
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash);
        var client = fixture.CreateClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync($"/torrents/{Hash}"));

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["category"] = "somewhere-else",
            ["__RequestVerificationToken"] = token,
        });
        var response = await client.PostAsync($"/torrents/{Hash}?handler=SetCategoryAndTags", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(categoriesSet);
    }

    [Fact]
    public async Task Post_SetCategoryAndTags_AnExtraCategory_IsSet()
    {
        var categoriesSet = new List<string>();
        using var fixture = new FetchshelfWebAppFixture(
            "extra_categories = [\"seed-only\"]\n" + ConfigWithQBittorrent("/library"),
            qbittorrentHandler: request =>
            {
                if (request.RequestUri!.AbsolutePath.Contains("setCategory"))
                {
                    categoriesSet.Add(Uri.UnescapeDataString(request.Content!.ReadAsStringAsync().Result));
                }

                return OrganizerTestSupport.FakeQBittorrentServer(Hash)(request);
            });
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash);
        var client = fixture.CreateClient();
        var html = await client.GetStringAsync($"/torrents/{Hash}");
        var token = ExtractAntiforgeryToken(html);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["category"] = "seed-only",
            ["__RequestVerificationToken"] = token,
        });
        var response = await client.PostAsync($"/torrents/{Hash}?handler=SetCategoryAndTags", form);

        Assert.Contains("<option value=\"seed-only\">seed-only (no library)</option>", html);
        response.EnsureSuccessStatusCode();
        Assert.Contains(categoriesSet, c => c.Contains("category=seed-only", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Post_SetCategoryAndTags_AddsCommaSeparatedNewTags()
    {
        var addedTags = new List<string>();
        using var fixture = new FetchshelfWebAppFixture(
            ConfigWithQBittorrent("/library"),
            qbittorrentHandler: request =>
            {
                if (request.RequestUri!.AbsolutePath.Contains("addTags"))
                {
                    addedTags.Add(Uri.UnescapeDataString(request.Content!.ReadAsStringAsync().Result));
                }

                return OrganizerTestSupport.FakeQBittorrentServer(Hash)(request);
            });
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash);
        var client = fixture.CreateClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync($"/torrents/{Hash}"));

        using var form = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("category", "audiobooks"),
            new KeyValuePair<string, string>("tags", "a"),
            new KeyValuePair<string, string>("tags", "b"),
            new KeyValuePair<string, string>("newTags", "c, d ,"),
            new KeyValuePair<string, string>("__RequestVerificationToken", token),
        ]);
        var response = await client.PostAsync($"/torrents/{Hash}?handler=SetCategoryAndTags", form);

        response.EnsureSuccessStatusCode();
        Assert.Contains(addedTags, t => t.Contains("tags=c,d", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Post_Unlink_RemovesTheBookFromTheLibraryAndMarksItUnlinked()
    {
        var tempDir = Directory.CreateTempSubdirectory("fetchshelf-detail-unlink-tests-").FullName;
        try
        {
            var bookFolder = Path.Combine(tempDir, "library", "Brandon Sanderson", "The Way of Kings");
            Directory.CreateDirectory(bookFolder);
            File.WriteAllText(Path.Combine(bookFolder, "metadata.json"), "{}");
            using var fixture = new FetchshelfWebAppFixture(
                ConfigWithQBittorrent(Path.Combine(tempDir, "library")), qbittorrentHandler: OrganizerTestSupport.FakeQBittorrentServer(Hash));
            await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, libraryPath: bookFolder);
            var client = fixture.CreateClient();
            var before = await client.GetStringAsync($"/torrents/{Hash}");
            Assert.Contains("data-confirm=\"", System.Text.RegularExpressions.Regex.Match(before, @"<form[^>]*handler=Unlink[^>]*>").Value);

            var html = System.Net.WebUtility.HtmlDecode(await PostAsync(client, "Unlink"));

            Assert.Contains($"Unlinked: removed 0 files from {bookFolder}.", html);
            Assert.Contains("id=\"unlinked-marker\"", html);
            Assert.DoesNotContain("handler=Unlink", html);
            Assert.False(Directory.Exists(bookFolder));
            Assert.Contains("(unlinked)", await client.GetStringAsync("/torrents"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [GeneratedRegex(@"<form[^>]*handler=RemoveWithData[^>]*>")]
    private static partial Regex RemoveWithDataFormPattern();

    [GeneratedRegex(@"name=""__RequestVerificationToken""[^>]*value=""([^""]*)""|value=""([^""]*)""[^>]*name=""__RequestVerificationToken""")]
    private static partial Regex AntiforgeryTokenPattern();

    private static string ExtractAntiforgeryToken(string html)
    {
        var match = AntiforgeryTokenPattern().Match(html);
        return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
    }
}
