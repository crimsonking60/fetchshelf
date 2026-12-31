using System.Text.RegularExpressions;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Fetchshelf.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

public partial class QueuePageTests
{
    private static async Task<SelectedTorrentEntity> SeedSelectedAsync(
        FetchshelfWebAppFixture fixture, string title = "The Way of Kings", long mamId = 1, DateTimeOffset? startedAt = null,
        string? clientName = null, string? savePath = null, DateTimeOffset? createdAt = null, string cost = "Ratio",
        Fetchshelf.Core.Metadata.MediaType mediaType = Fetchshelf.Core.Metadata.MediaType.Audiobook, long sizeBytes = 0,
        string? grabberName = null, double position = 0, DateTimeOffset? pausedAt = null, string author = "Brandon Sanderson")
    {
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        var entity = new SelectedTorrentEntity
        {
            MamId = mamId,
            DownloadLink = $"dl{mamId}",
            CostDecision = cost,
            Category = "audiobooks",
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(
                OrganizerTestSupport.BuildMetadata(title, [author]) with { MediaType = mediaType, TotalSizeBytes = sizeBytes }),
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(title),
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
            StartedAt = startedAt,
            ClientName = clientName,
            SavePath = savePath,
            GrabberName = grabberName,
            Position = position,
            PausedAt = pausedAt,
        };
        dbContext.SelectedTorrents.Add(entity);
        await dbContext.SaveChangesAsync();
        return entity;
    }

    [Fact]
    public async Task Get_AListsSelection_IsNamedAfterList_AsAFollowsIsAfterFollow()
    {
        using var fixture = new FetchshelfWebAppFixture(
            "mam_id = \"\"\n\n[[file_list]]\nname = \"Nightfall\"\npath = \"nightfall.csv\"\n\n[[file_list.grab]]\ncost = \"free\"\n");
        var fromList = await SeedSelectedAsync(fixture, "Lantern", mamId: 1, grabberName: "Nightfall");
        await SeedSelectedAsync(fixture, "Dusk", mamId: 2, grabberName: "Follow: Saga");
        await SeedSelectedAsync(fixture, "Tide Songs", mamId: 3, grabberName: "Gone");
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue");
        var details = await client.GetStringAsync($"/queue?handler=Details&id={fromList.Id}");

        Assert.Contains("<div class=\"sub unclamped\">List: Nightfall ·", html);
        Assert.Contains("<div class=\"sub unclamped\">Follow: Saga ·", html);
        Assert.Contains("<div class=\"sub unclamped\">Gone ·", html);
        Assert.Contains("<span class=\"value\">List: Nightfall,", details);
    }

    [Fact]
    public async Task Get_ActiveSelections_AreListed()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture);
        var client = fixture.CreateClient();

        var html = await (await client.GetAsync("/queue")).Content.ReadAsStringAsync();

        Assert.Contains("The Way of Kings", html);
        Assert.Contains("<h2>Queue</h2>", html);
    }

    [Fact]
    public async Task Get_EachRow_HasItsMediaTypeAndSize_AndTheQueueIsSummedUpAboveTheTable()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, sizeBytes: 3L * 1024 * 1024 * 1024, cost: "TryWedge");
        await SeedSelectedAsync(fixture, "Dusk", mamId: 2, mediaType: Fetchshelf.Core.Metadata.MediaType.Ebook, sizeBytes: 2 * 1024 * 1024,
            startedAt: DateTimeOffset.UtcNow, cost: "GlobalFreeleech");

        var html = System.Net.WebUtility.HtmlDecode(await (await fixture.CreateClient().GetAsync("/queue")).Content.ReadAsStringAsync());

        Assert.Contains("<td class=\"nowrap selection-media-type\">Audiobook</td>", html);
        Assert.Contains("<td class=\"nowrap selection-size\">3.0 GiB</td>", html);
        Assert.Contains("<td class=\"nowrap selection-media-type\">Ebook</td>", html);
        Assert.Contains("<td class=\"nowrap selection-size\">2.0 MiB</td>", html);
        Assert.Matches(@"id=""queue-all""><span class=""queue-figure-value"">2</span> <span class=""queue-figure-label"">torrents, 3.0 GiB</span>", html);
        Assert.Matches(@"id=""queue-waiting""><span class=""queue-figure-value"">1</span> <span class=""queue-figure-label"">waiting, 3.0 GiB</span>", html);
        Assert.Matches(@"id=""queue-started""><span class=""queue-figure-value"">1</span> <span class=""queue-figure-label"">downloading, 2.0 MiB</span>", html);
        var byCost = html[html.IndexOf("id=\"queue-by-cost\"", StringComparison.Ordinal)..];
        Assert.Matches(@"<td>Free</td><td class=""num"">1</td>", byCost);
        Assert.Matches(@"<td>Wedge if one is left</td><td class=""num"">1</td>", byCost);
        // Without MAM there is no account to forecast from.
        Assert.DoesNotContain("id=\"queue-forecast\"", html);
        Assert.DoesNotContain("id=\"account-strip\"", html);
    }

    [Fact]
    public async Task Get_AnEmptyQueue_HasNoSummary()
    {
        using var fixture = new FetchshelfWebAppFixture();

        var html = await (await fixture.CreateClient().GetAsync("/queue")).Content.ReadAsStringAsync();

        Assert.DoesNotContain("id=\"queue-summary\"", html);
        Assert.Contains("id=\"no-selections-message\"", html);
    }

    [Fact]
    public async Task Get_SortedBySize_PutsTheLargestFirst()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Small Lantern", mamId: 1, sizeBytes: 1024);
        await SeedSelectedAsync(fixture, "Large Saga", mamId: 2, sizeBytes: 1024 * 1024);

        var html = await (await fixture.CreateClient().GetAsync("/queue?Sort=Size&Dir=desc")).Content.ReadAsStringAsync();

        Assert.True(html.IndexOf("Large Saga", StringComparison.Ordinal) < html.IndexOf("Small Lantern", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/selected", "/queue")]
    [InlineData("/Selected?Sort=Title&Dir=desc", "/queue?Sort=Title&Dir=desc")]
    public async Task TheOldAddress_RedirectsToTheQueue(string oldUrl, string newUrl)
    {
        using var fixture = new FetchshelfWebAppFixture();

        var response = await fixture.CreateNoRedirectClient().GetAsync(oldUrl);

        Assert.Equal(System.Net.HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal(newUrl, response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Get_ListsTheOldestFirst_TheOrderTheDownloadJobStartsThemIn()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var day = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        await SeedSelectedAsync(fixture, "Newer Book", mamId: 1, createdAt: day.AddDays(1));
        await SeedSelectedAsync(fixture, "Older Book", mamId: 2, createdAt: day);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue");
        var byTitleDescending = await client.GetStringAsync("/queue?Sort=Title&Dir=desc");

        Assert.True(html.IndexOf("Older Book", StringComparison.Ordinal) < html.IndexOf("Newer Book", StringComparison.Ordinal));
        Assert.True(byTitleDescending.IndexOf("Older Book", StringComparison.Ordinal) < byTitleDescending.IndexOf("Newer Book", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Title_OpensTheStoredDetails_WithALinkToMam()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var selection = await SeedSelectedAsync(fixture, "Nightfall", mamId: 4242);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue");
        var details = await client.GetStringAsync($"/queue?handler=Details&id={selection.Id}");
        var missing = await client.GetAsync("/queue?handler=Details&id=999999");

        Assert.Matches($"hx-get=\"[^\"]*handler=Details[^\"]*\"", html);
        Assert.Matches($"hx-get=\"[^\"]*id={selection.Id}[^\"]*\"", html);
        Assert.Contains("id=\"hit-dialog\"", html);
        Assert.Contains("<h2>Nightfall</h2>", details);
        Assert.Matches("class=\"more-like\" href=\"[^\"]*In=author[^\"]*\">Brandon Sanderson</a>", details);
        Assert.Matches("id=\"open-on-mam\" href=\"[^\"]*/t/4242\"", details);
        Assert.DoesNotContain("<html", details);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Get_EachRowHasACheckbox_AndOneRemoveSelectedButtonSitsBelowTheTable()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "First Book", mamId: 1);
        await SeedSelectedAsync(fixture, "Second Book", mamId: 2);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue");

        Assert.Equal(2, Regex.Matches(html, "class=\"selection-select\" type=\"checkbox\" name=\"selectedIds\"").Count);
        Assert.Single(Regex.Matches(html, ">Remove selected</button>"));
        Assert.True(html.IndexOf(">Remove selected</button>", StringComparison.Ordinal) > html.IndexOf("</table>", StringComparison.Ordinal));
        Assert.DoesNotContain("handler=Remove\"", html); // the old per-row Remove is gone
    }

    [Fact]
    public async Task Get_SeveralSelections_EachRowKeepsItsOwnUpdateButton()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var first = await SeedSelectedAsync(fixture, "First Book", mamId: 1);
        var second = await SeedSelectedAsync(fixture, "Second Book", mamId: 2);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue");

        Assert.Equal(2, Regex.Matches(html, "<button form=\"update-\\d+\" type=\"submit\">Update</button>").Count);
        Assert.Contains($"id=\"update-{first.Id}\"", html);
        Assert.Contains($"id=\"update-{second.Id}\"", html);
    }

    [Fact]
    public async Task Post_RemoveSelected_RemovesOnlyTheTickedSelectionsFromTheQueue()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var first = await SeedSelectedAsync(fixture, "First Book", mamId: 1);
        var second = await SeedSelectedAsync(fixture, "Second Book", mamId: 2);
        var third = await SeedSelectedAsync(fixture, "Third Book", mamId: 3);
        var client = fixture.CreateClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue"));

        using var form = new FormUrlEncodedContent(new List<KeyValuePair<string, string>>
        {
            new("selectedIds", first.Id.ToString()),
            new("selectedIds", third.Id.ToString()),
            new("__RequestVerificationToken", token),
        });
        await client.PostAsync("/queue?handler=RemoveSelected", form);

        var afterHtml = await client.GetStringAsync("/queue");
        Assert.Contains("Second Book", afterHtml);
        Assert.DoesNotContain("First Book", afterHtml);
        Assert.DoesNotContain("Third Book", afterHtml);

        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        Assert.NotNull((await dbContext.SelectedTorrents.FindAsync(first.Id))!.RemovedAt);
        Assert.Null((await dbContext.SelectedTorrents.FindAsync(second.Id))!.RemovedAt);
        Assert.NotNull((await dbContext.SelectedTorrents.FindAsync(third.Id))!.RemovedAt);
    }

    [Fact]
    public async Task Post_RemoveSelected_NothingTicked_ChangesNothing()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture);
        var client = fixture.CreateClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue"));

        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
        await client.PostAsync("/queue?handler=RemoveSelected", form);

        Assert.Contains("The Way of Kings", await client.GetStringAsync("/queue"));
    }

    [Fact]
    public async Task Post_RemoveSelected_AlreadyRemovedSelection_KeepsItsOriginalRemovalTime()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var entity = await SeedSelectedAsync(fixture);
        var removedAt = DateTimeOffset.UtcNow.AddDays(-3);
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            (await dbContext.SelectedTorrents.FindAsync(entity.Id))!.RemovedAt = removedAt;
            await dbContext.SaveChangesAsync();
        }

        var client = fixture.CreateClient();
        var tokenSource = await client.GetStringAsync("/torrents"); // /queue has no form to take a token from while its list is empty
        using var form = new FormUrlEncodedContent(new List<KeyValuePair<string, string>>
        {
            new("selectedIds", entity.Id.ToString()),
            new("__RequestVerificationToken", ExtractAntiforgeryToken(tokenSource)),
        });
        await client.PostAsync("/queue?handler=RemoveSelected", form);

        using var verifyScope = fixture.CreateScope();
        var stored = await verifyScope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().SelectedTorrents.FindAsync(entity.Id);
        Assert.Equal(removedAt.ToUnixTimeSeconds(), stored!.RemovedAt!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task Get_StartedSelection_ShowsCategoryAndTagsAsTextWithoutAnUpdateButton()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var waiting = await SeedSelectedAsync(fixture, "Waiting Book", mamId: 1);
        var started = await SeedSelectedAsync(fixture, "Started Book", mamId: 2, startedAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue");

        // Only the waiting row can be edited and saved.
        Assert.Contains($"id=\"update-{waiting.Id}\"", html);
        Assert.DoesNotContain($"id=\"update-{started.Id}\"", html);
        Assert.Single(Regex.Matches(html, ">Update</button>"));
        Assert.Single(Regex.Matches(html, "name=\"category\""));
        Assert.Single(Regex.Matches(html, "name=\"tags\""));
        // The started row still shows what was applied to the torrent.
        Assert.Contains("<td>audiobooks</td>", html);
    }

    [Fact]
    public async Task Get_SelectionWithAClientAndSavePath_ShowsThem()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Waiting Book", mamId: 1, clientName: "vpn", savePath: "/data/audiobooks");
        await SeedSelectedAsync(fixture, "Started Book", mamId: 2, startedAt: DateTimeOffset.UtcNow, clientName: "home");

        var html = await fixture.CreateClient().GetStringAsync("/queue");

        Assert.Contains("qBittorrent: vpn", html);
        Assert.Contains("Save path: /data/audiobooks", html);
        Assert.Contains("qBittorrent: home", html);
        Assert.Single(Regex.Matches(html, "Save path:"));
    }

    [Fact]
    public async Task Post_Update_OnAStartedSelection_ChangesNothing()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Waiting Book", mamId: 1);
        var started = await SeedSelectedAsync(fixture, "Started Book", mamId: 2, startedAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        var client = fixture.CreateClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue"));

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = started.Id.ToString(),
            ["category"] = "ebooks",
            ["tags"] = "a,b",
            ["cost"] = "Free",
            ["__RequestVerificationToken"] = token,
        });
        await client.PostAsync("/queue?handler=Update", form);

        using var scope = fixture.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().SelectedTorrents.FindAsync(started.Id);
        Assert.Equal("audiobooks", saved!.Category);
        Assert.Null(saved.TagsJson);
        Assert.Equal("Ratio", saved.CostDecision);
    }

    [Fact]
    public async Task Post_UpdateCategory_PersistsNewCategory()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var entity = await SeedSelectedAsync(fixture);
        var client = fixture.CreateClient();
        var html = await (await client.GetAsync("/queue")).Content.ReadAsStringAsync();
        var token = ExtractAntiforgeryToken(html);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = entity.Id.ToString(),
            ["category"] = "ebooks",
            ["tags"] = "a,b",
            ["__RequestVerificationToken"] = token,
        });
        await client.PostAsync("/queue?handler=Update", form);

        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        var updated = await dbContext.SelectedTorrents.FindAsync(entity.Id);
        Assert.Equal("ebooks", updated!.Category);
    }

    [Fact]
    public async Task Get_WaitingSelection_OffersOnlyTheChangeableCosts()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue");

        var costSelect = Regex.Match(html, "<select form=\"update-\\d+\" name=\"cost\".*?</select>", RegexOptions.Singleline).Value;
        var options = Regex.Matches(costSelect, "<option value=\"([A-Za-z]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(["Ratio", "TryWedge", "UseWedge"], options);
    }

    [Fact]
    public async Task Post_UpdateCost_ToAChangeableCost_IsSaved()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var entity = await SeedSelectedAsync(fixture);
        var client = fixture.CreateClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue"));

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = entity.Id.ToString(),
            ["category"] = "audiobooks",
            ["cost"] = "UseWedge",
            ["__RequestVerificationToken"] = token,
        });
        await client.PostAsync("/queue?handler=Update", form);

        using var scope = fixture.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().SelectedTorrents.FindAsync(entity.Id);
        Assert.Equal("UseWedge", saved!.CostDecision);
    }

    [Fact]
    public async Task Post_UpdateCost_ToAFreeCost_IsRejected()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var entity = await SeedSelectedAsync(fixture);
        var client = fixture.CreateClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue"));

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = entity.Id.ToString(),
            ["category"] = "ebooks",
            ["cost"] = "Vip",
            ["__RequestVerificationToken"] = token,
        });
        var response = await client.PostAsync("/queue?handler=Update", form);

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        using var scope = fixture.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().SelectedTorrents.FindAsync(entity.Id);
        Assert.Equal("Ratio", saved!.CostDecision);
        Assert.Equal("audiobooks", saved.Category);
    }

    [Fact]
    public async Task Get_EachWaitingRow_IsUpdatedInPlace_ByHtmx()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var entity = await SeedSelectedAsync(fixture);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue?Sort=Size&Dir=desc");

        Assert.Contains($"<tr id=\"selection-{entity.Id}\">", html);
        Assert.Matches(
            $"<form id=\"update-{entity.Id}\" method=\"post\" action=\"/Queue\\?Sort=Size&amp;Dir=desc&amp;handler=Update\" " +
            $"hx-post=\"/Queue\\?Sort=Size&amp;Dir=desc&amp;handler=Update\"\\s+hx-target=\"#selection-{entity.Id}\" " +
            $"hx-select=\"#selection-{entity.Id}\" hx-swap=\"outerHTML\"\\s+hx-select-oob=\"#queue-summary\"",
            html);
    }

    [Fact]
    public async Task Post_Update_FromHtmx_ReturnsThePage_WithTheRowSavedAndTheSummary()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var entity = await SeedSelectedAsync(fixture);
        var client = fixture.CreateClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue"));

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = entity.Id.ToString(),
            ["category"] = "ebooks",
            ["cost"] = "UseWedge",
            ["__RequestVerificationToken"] = token,
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/queue?handler=Update") { Content = form };
        request.Headers.Add("HX-Request", "true");
        var response = await client.SendAsync(request);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains($"<tr id=\"selection-{entity.Id}\">", html);
        Assert.Contains("name=\"category\" value=\"ebooks\"", html);
        Assert.Contains("<option value=\"UseWedge\" selected=\"selected\">", html);
        Assert.Contains("class=\"sub selection-saved\" role=\"status\">Saved</span>", html);
        Assert.Contains("id=\"queue-summary\"", html);
    }

    [Fact]
    public async Task Post_Update_WithoutHtmx_GoesBackSortedAsItWas_AtTheRow()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var entity = await SeedSelectedAsync(fixture);
        var client = fixture.CreateNoRedirectClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue"));

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = entity.Id.ToString(),
            ["category"] = "ebooks",
            ["__RequestVerificationToken"] = token,
        });
        var response = await client.PostAsync("/queue?Sort=Size&Dir=desc&handler=Update", form);

        Assert.Equal(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/Queue?Sort=Size&Dir=desc#selection-{entity.Id}", response.Headers.Location!.OriginalString);
    }

    // A MAM account, so the page has the account to say why rows wait; no timers, so no job reaches MAM on its own.
    private const string MamConfigToml = """
        mam_id = "test-mam-id"
        search_interval = 0
        link_interval = 0
        unsat_buffer = 4
        min_ratio = 1
        """;

    private static FetchshelfWebAppFixture FixtureWithAccount() =>
        new(MamConfigToml, mamHandler: request => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new System.Net.Http.StringContent(request.RequestUri!.AbsolutePath.Contains("jsonLoad.php") ? MamAccountFixture.Json : "{}"),
        });

    [Fact]
    public async Task Get_WithoutAnAccountRead_SaysTheReasonsFollowTheNextDownloadRun()
    {
        using var fixture = FixtureWithAccount();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 1);

        var html = await fixture.CreateClient().GetStringAsync("/queue");

        Assert.Contains(">Why it waits<", html);
        Assert.Contains("No account read yet: the reasons follow the next Download run", html);
    }

    [Fact]
    public async Task Get_SaysWhyEachRowWaits_AndWhatTheLastRunFoundThatOnlyMamCouldSay()
    {
        using var fixture = FixtureWithAccount();
        var client = fixture.CreateClient();
        await client.GetAsync("/jobs");
        // 14 of 20 slots in use and unsat_buffer 4: two start, the third waits behind them.
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 1);
        await SeedSelectedAsync(fixture, "Dusk", mamId: 2, position: 2);
        var third = await SeedSelectedAsync(fixture, "Tide Songs", mamId: 3, position: 3);
        await SeedSelectedAsync(fixture, "Saga", mamId: 4, position: 4, pausedAt: DateTimeOffset.UtcNow);
        using (var scope = fixture.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<MamClient>().GetAccountStateAsync();
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            var entity = await dbContext.SelectedTorrents.FindAsync(third.Id);
            (entity!.LastOutcome, entity.LastOutcomeDetail, entity.LastOutcomeAt) = (SelectedTorrentEntity.FailedOutcome, "qBittorrent didn't answer", DateTimeOffset.UtcNow);
            await dbContext.SaveChangesAsync();
        }

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/queue"));

        Assert.Equal(2, Regex.Matches(html, "Starts at the next Download run").Count);
        Assert.Contains("Behind the 2 above it; then no unsat slot (16/20, unsat_buffer 4)", html);
        Assert.Contains("Paused: the Download job leaves it until it is resumed", html);
        Assert.Matches("Last Download run, <time class=\"local-time\"[^>]*>[^<]*</time>: failed: qBittorrent didn't answer \\(<a href=\"/Errors\">Errors</a>\\)", html);
    }

    private static List<long> PositionsInOrder(FetchshelfWebAppFixture fixture)
    {
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        return dbContext.SelectedTorrents.AsEnumerable().OrderBy(s => s.Position).Select(s => s.MamId).ToList();
    }

    [Fact]
    public async Task Get_ListsTheQueueInItsOrder_Numbered_WithPausedRowsMarked()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 2);
        await SeedSelectedAsync(fixture, "Dusk", mamId: 2, position: 1, pausedAt: DateTimeOffset.UtcNow);
        await SeedSelectedAsync(fixture, "Tide Songs", mamId: 3, position: 3);
        await SeedSelectedAsync(fixture, "Saga", mamId: 4, startedAt: DateTimeOffset.UtcNow);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue");

        var titles = Regex.Matches(html, "class=\"selection-title\"[^>]*>([^<]+)</a>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(["Saga", "Dusk", "Lantern", "Tide Songs"], titles);
        var numbers = Regex.Matches(html, "<td class=\"col-fit num selection-number\">(\\d*)</td>").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(["", "1", "2", "3"], numbers);
        Assert.Contains("class=\"selection-paused\"", html);
        Assert.Contains("<span class=\"selection-paused-note\">paused", html);
        Assert.Contains("id=\"queue-paused\"", html);
        Assert.Contains("value=\"resume\"", html);
    }

    [Fact]
    public async Task Post_RowMove_FromHtmx_MovesItInTheQueue_AndReturnsTheList()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 1);
        var second = await SeedSelectedAsync(fixture, "Dusk", mamId: 2, position: 2);
        await SeedSelectedAsync(fixture, "Tide Songs", mamId: 3, position: 3);
        var client = fixture.CreateClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue"));

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["rowAction"] = "down",
            ["__RequestVerificationToken"] = token,
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/queue?handler=Row&id={second.Id}") { Content = form };
        request.Headers.Add("HX-Request", "true");
        var response = await client.SendAsync(request);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"queue-list\"", await response.Content.ReadAsStringAsync());
        Assert.Equal([1, 3, 2], PositionsInOrder(fixture));
    }

    [Fact]
    public async Task Post_BulkPause_AllMatching_PausesEveryRowTheFilterMatches_AndKeepsTheFilter()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, grabberName: "Nightfall", position: 1);
        await SeedSelectedAsync(fixture, "Dusk", mamId: 2, grabberName: "Nightfall", position: 2);
        await SeedSelectedAsync(fixture, "Tide Songs", mamId: 3, grabberName: "Follow: Saga", position: 3);
        var client = fixture.CreateNoRedirectClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue?Source=Nightfall"));

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["bulkAction"] = "pause",
            ["allMatching"] = "true",
            ["__RequestVerificationToken"] = token,
        });
        var response = await client.PostAsync("/queue?Source=Nightfall&handler=Bulk", form);

        Assert.Equal(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Queue?Source=Nightfall", response.Headers.Location!.OriginalString);
        using var scope = fixture.CreateScope();
        var paused = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().SelectedTorrents
            .Where(s => s.PausedAt != null).Select(s => s.MamId).OrderBy(id => id).ToList();
        Assert.Equal([1, 2], paused);
    }

    [Theory]
    [InlineData(true, new long[] { 1, 2 })]
    [InlineData(false, new long[] { 1 })]
    public async Task Post_RemoveSelected_AllMatching_TakesOtherPages_ButNotOtherFilters(bool allMatching, long[] expected)
    {
        using var fixture = new FetchshelfWebAppFixture();
        var ticked = await SeedSelectedAsync(fixture, "Lantern", mamId: 1, grabberName: "Nightfall", position: 1);
        await SeedSelectedAsync(fixture, "Dusk", mamId: 2, grabberName: "Nightfall", position: 2);
        await SeedSelectedAsync(fixture, "Tide Songs", mamId: 3, grabberName: "Follow: Saga", position: 3);
        var client = fixture.CreateNoRedirectClient();
        var html = await client.GetStringAsync("/queue?Source=Nightfall");
        Assert.Contains("data-confirm-all=\"Remove all 2 torrents matching the filters from the download queue?\"", html);

        var fields = new List<KeyValuePair<string, string>>
        {
            new("selectedIds", ticked.Id.ToString()),
            new("__RequestVerificationToken", ExtractAntiforgeryToken(html)),
        };
        if (allMatching)
        {
            fields.Add(new("allMatching", "true"));
        }

        await client.PostAsync("/queue?Source=Nightfall&handler=RemoveSelected", new FormUrlEncodedContent(fields));

        using var scope = fixture.CreateScope();
        Assert.Equal(expected, scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().SelectedTorrents
            .Where(s => s.RemovedAt != null).Select(s => s.MamId).OrderBy(id => id).ToArray());
    }

    [Fact]
    public async Task Post_BulkMoveToTop_MovesTheTickedRows_InTheirOrder()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 1);
        var second = await SeedSelectedAsync(fixture, "Dusk", mamId: 2, position: 2);
        var third = await SeedSelectedAsync(fixture, "Tide Songs", mamId: 3, position: 3);
        var client = fixture.CreateNoRedirectClient();
        var token = ExtractAntiforgeryToken(await client.GetStringAsync("/queue"));

        using var form = new FormUrlEncodedContent(
        [
            new("bulkAction", "top"),
            new("selectedIds", third.Id.ToString()),
            new("selectedIds", second.Id.ToString()),
            new("__RequestVerificationToken", token),
        ]);
        await client.PostAsync("/queue?handler=Bulk", form);

        Assert.Equal([2, 3, 1], PositionsInOrder(fixture));
    }

    [Fact]
    public async Task Get_StateFilter_ShowsOnlyThePausedOnes()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 1);
        await SeedSelectedAsync(fixture, "Dusk", mamId: 2, position: 2, pausedAt: DateTimeOffset.UtcNow);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/queue?State=paused");

        Assert.Contains(">Dusk</a>", html);
        Assert.DoesNotContain(">Lantern</a>", html);
        Assert.Contains("All 1 matching the filters", html);
    }

    [Fact]
    public async Task Get_CostFilter_ShowsOnlyThatCost_WithAClearFiltersLinkKeepingTheSort()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 1, cost: "UseWedge");
        await SeedSelectedAsync(fixture, "Dusk", mamId: 2, position: 2, cost: "Ratio");
        var client = fixture.CreateClient();

        // The filter form alone: each waiting row has a cost dropdown of its own.
        static string Filters(string html)
        {
            var start = html.IndexOf("id=\"queue-filters\"", StringComparison.Ordinal);
            return html[start..html.IndexOf("</form>", start, StringComparison.Ordinal)];
        }

        var unfiltered = Filters(await client.GetStringAsync("/queue"));
        Assert.DoesNotContain("id=\"clear-filters\"", unfiltered);
        var costSelect = unfiltered[unfiltered.IndexOf("name=\"Cost\"", StringComparison.Ordinal)..];
        Assert.Equal(
            ["", "UseWedge", "Ratio"],
            ValueAttributePattern().Matches(costSelect[..costSelect.IndexOf("</select>", StringComparison.Ordinal)]).Select(m => m.Groups[1].Value));

        var html = await client.GetStringAsync("/queue?Cost=UseWedge&Sort=Title");

        Assert.Contains(">Lantern</a>", html);
        Assert.DoesNotContain(">Dusk</a>", html);
        Assert.Contains("<option value=\"UseWedge\" selected=\"selected\">Wedge</option>", Filters(html));
        Assert.Contains("<a id=\"clear-filters\" href=\"/Queue?Sort=Title\">Clear filters</a>", Filters(html));
    }

    [Fact]
    public async Task Get_MediaTypeFilter_OffersWhatTheQueueHolds_AndPausesOnlyThatType()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 1);
        await SeedSelectedAsync(fixture, "Dusk", mamId: 2, position: 2, mediaType: Fetchshelf.Core.Metadata.MediaType.ComicBook);
        await SeedSelectedAsync(fixture, "Tide Songs", mamId: 3, position: 3, mediaType: Fetchshelf.Core.Metadata.MediaType.ComicBook);
        var client = fixture.CreateNoRedirectClient();

        static string[] Options(string html)
        {
            var select = html[html.IndexOf("<select name=\"MediaType\"", StringComparison.Ordinal)..];
            return ValueAttributePattern().Matches(select[..select.IndexOf("</select>", StringComparison.Ordinal)]).Select(m => m.Groups[1].Value).ToArray();
        }

        Assert.Equal(["", "Audiobook", "ComicBook"], Options(await client.GetStringAsync("/queue")));

        var html = await client.GetStringAsync("/queue?MediaType=ComicBook&Sort=Title&PageSize=1");

        Assert.DoesNotContain(">Lantern</a>", html);
        Assert.Contains("All 2 matching the filters", html);
        Assert.Contains("<option value=\"ComicBook\" selected=\"selected\">Comic book</option>", html);
        Assert.Contains("<a id=\"clear-filters\" href=\"/Queue?Sort=Title&amp;PageSize=1\">Clear filters</a>", html);

        // The page's own form address, so the filter goes along with the button.
        var action = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(html, "action=\"([^\"]*handler=Bulk[^\"]*)\"").Groups[1].Value);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["allMatching"] = "true",
            ["bulkAction"] = "pause",
            ["__RequestVerificationToken"] = ExtractAntiforgeryToken(html),
        });
        var response = await client.PostAsync(action, form);

        Assert.Contains("MediaType=ComicBook", response.Headers.Location!.OriginalString);
        using (var scope = fixture.CreateScope())
        {
            Assert.Equal([2L, 3L], scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().SelectedTorrents
                .Where(s => s.PausedAt != null).Select(s => s.MamId).OrderBy(id => id).ToArray());
        }

        // A type nothing in the queue has any more stays the one chosen, so the dropdown says why the list is empty.
        var none = await client.GetStringAsync("/queue?MediaType=Manga");
        Assert.Equal(["", "Audiobook", "ComicBook", "Manga"], Options(none));
        Assert.Contains("No torrents in the queue match the filters.", none);
    }

    [Theory]
    [InlineData("lantern", new[] { "Lantern", "Lantern Tales" })]
    [InlineData("emile", new[] { "Dusk" })]
    [InlineData("lantern&Cost=UseWedge", new[] { "Lantern Tales" })]
    [InlineData("tales quill", new[] { "Lantern Tales" })]
    public async Task Get_Search_FindsTitlesAndAuthors_TogetherWithTheFilters(string query, string[] expected)
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 1, author: "Ada Quill");
        await SeedSelectedAsync(fixture, "Lantern Tales", mamId: 2, position: 2, cost: "UseWedge", author: "Ada Quill");
        await SeedSelectedAsync(fixture, "Dusk", mamId: 3, position: 3, author: "Émile Vane");

        var html = await fixture.CreateClient().GetStringAsync($"/queue?Q={query}");

        Assert.Equal(expected, new[] { "Lantern", "Lantern Tales", "Dusk" }.Where(title => html.Contains($">{title}</a>")));
        Assert.Contains($"All {expected.Length} matching the filters", html);
    }

    [Fact]
    public async Task Get_SearchWithoutAMatch_OffersToClearIt()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1);

        var html = await fixture.CreateClient().GetStringAsync("/queue?Q=nothing-like-this&Sort=Title");

        Assert.Contains("No torrents in the queue match the filters.", html);
        Assert.Contains("<a id=\"empty-clear-filters\" href=\"/Queue?Sort=Title\">Clear the search</a>", html);
    }

    [Fact]
    public async Task Post_RemoveSelected_AllMatching_TakesOnlyWhatTheSearchFinds()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectedAsync(fixture, "Lantern", mamId: 1, position: 1);
        await SeedSelectedAsync(fixture, "Lantern Tales", mamId: 2, position: 2);
        await SeedSelectedAsync(fixture, "Dusk", mamId: 3, position: 3);
        var client = fixture.CreateNoRedirectClient();
        var html = await client.GetStringAsync("/queue?Q=lantern&PageSize=1");
        var action = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(html, "action=\"([^\"]*RemoveSelected[^\"]*)\"").Groups[1].Value);

        // The page's own form address, so the search goes along with the button.
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["allMatching"] = "true",
            ["__RequestVerificationToken"] = ExtractAntiforgeryToken(html),
        });
        var response = await client.PostAsync(action, form);

        Assert.Contains("Q=lantern", response.Headers.Location!.OriginalString);
        using var scope = fixture.CreateScope();
        Assert.Equal([1L, 2L], scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().SelectedTorrents
            .Where(s => s.RemovedAt != null).Select(s => s.MamId).OrderBy(id => id).ToArray());
    }

    [GeneratedRegex(@"<input[^>]*name=""__RequestVerificationToken""[^>]*>")]
    private static partial Regex AntiforgeryInputPattern();

    [GeneratedRegex(@"value=""([^""]*)""")]
    private static partial Regex ValueAttributePattern();

    private static string ExtractAntiforgeryToken(string html)
    {
        var inputMatch = AntiforgeryInputPattern().Match(html);
        var valueMatch = ValueAttributePattern().Match(inputMatch.Value);
        return valueMatch.Groups[1].Value;
    }
}
