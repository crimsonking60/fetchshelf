using System.Net;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

public class ListsPagesTests
{
    private const string ListId = "hardcover:status:want_to_read";

    private const string ConfigToml = """
        mam_id = ""

        [hardcover]
        token = "hc-token"

        [[hardcover_list]]
        name = "Wishlist"
        status = "want_to_read"

        [[hardcover_list.grab]]
        """;

    private static async Task SeedAsync(FetchshelfWebAppFixture fixture, params ListItemEntity[] items)
    {
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        foreach (var listId in items.Select(i => i.ListId).Append(ListId).Distinct())
        {
            dbContext.Lists.Add(new ListEntity
            {
                Id = listId,
                Name = listId == ListId ? "Wishlist" : "Old list",
                ListType = "Hardcover",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
        }

        dbContext.ListItems.AddRange(items);
        await dbContext.SaveChangesAsync();
    }

    private static ListItemEntity Item(string externalId, string title, int position = 0, string listId = ListId) => new()
    {
        ListId = listId,
        ExternalId = externalId,
        Position = position,
        BookTitle = title,
        AuthorsJson = "[\"Frank Herbert\"]",
        AllowAudio = true,
        AllowEbook = true,
        CreatedAt = DateTimeOffset.UtcNow,
    };

    private static async Task<ListItemEntity> ReadItemAsync(FetchshelfWebAppFixture fixture, string externalId)
    {
        using var scope = fixture.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().ListItems.AsNoTracking().SingleAsync(i => i.ExternalId == externalId);
    }

    [Fact]
    public async Task Menu_ShowsListsOnlyWhenAHardcoverListIsConfigured()
    {
        // One host at a time: a fixture hands its config to the host when the host starts.
        string withHtml;
        using (var with = new FetchshelfWebAppFixture(ConfigToml))
        {
            withHtml = await with.CreateClient().GetStringAsync("/Books");
        }

        using var without = new FetchshelfWebAppFixture();
        var withoutHtml = await without.CreateClient().GetStringAsync("/Books");

        Assert.Contains(">Lists</a>", withHtml);
        Assert.DoesNotContain(">Lists</a>", withoutHtml);
    }

    [Fact]
    public async Task Index_CountsBooksAndThoseMissingAFormat_AndListsOldListsSeparately()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);
        var complete = Item("1", "Dune");
        complete.AudioStatus = ListItemSideStatus.Selected;
        complete.EbookStatus = ListItemSideStatus.Existing;
        var removed = Item("3", "Gone");
        removed.RemovedAt = DateTimeOffset.UtcNow;
        await SeedAsync(fixture, complete, Item("2", "Dune Messiah"), removed, Item("9", "Old Book", listId: "hardcover:list:old"));

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/Lists"));

        var configured = html[html.IndexOf("id=\"configured-lists\"", StringComparison.Ordinal)..html.IndexOf("id=\"inactive-lists\"", StringComparison.Ordinal)];
        Assert.Matches(@"Wishlist</a></td>\s*<td>Hardcover</td>\s*<td class=""list-mode"">Auto</td>\s*<td>2</td>\s*<td>1</td>", configured);
        Assert.Contains("Old list", html[html.IndexOf("id=\"inactive-lists\"", StringComparison.Ordinal)..]);
    }

    [Fact]
    public async Task Detail_ShowsBooksInTheListsOrder_WithWhatWasFound()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);
        var first = Item("2", "Dune Messiah", position: 1);
        first.AudioStatus = ListItemSideStatus.NotFound;
        first.EbookStatus = ListItemSideStatus.Wanted;
        var second = Item("1", "Dune", position: 0);
        second.AudioStatus = ListItemSideStatus.Existing;
        second.AudioMamId = 5;
        await SeedAsync(fixture, first, second);
        await OrganizerTestSupport.SeedTorrentAsync(fixture, "hash5", OrganizerTestSupport.BuildMetadata("Dune") with { MamId = 5 });
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            (await dbContext.Torrents.SingleAsync()).MamId = 5;
            await dbContext.SaveChangesAsync();
        }

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/Lists/Detail/{Uri.EscapeDataString(ListId)}"));

        Assert.True(html.IndexOf(">\n                    Dune\n", StringComparison.Ordinal) < html.IndexOf("Dune Messiah", StringComparison.Ordinal));
        Assert.Contains("<a href=\"/torrents/hash5\">In the library</a>", html);
        Assert.Contains("Not found on MAM", html);
        Assert.Contains("costs more than the list's grab blocks allow", html);
        Assert.Contains("Not searched for yet", html);
    }

    [Fact]
    public async Task Detail_Filters_HideFoundAndRemovedBooks()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);
        var found = Item("1", "Found Book");
        found.AudioStatus = ListItemSideStatus.Selected;
        found.EbookStatus = ListItemSideStatus.NotFound;
        var removed = Item("2", "Removed Book");
        removed.RemovedAt = DateTimeOffset.UtcNow;
        await SeedAsync(fixture, found, removed, Item("3", "Waiting Book"));
        var client = fixture.CreateClient();
        var url = $"/Lists/Detail/{Uri.EscapeDataString(ListId)}";

        var audioMissing = await client.GetStringAsync($"{url}?Show=audio");
        var withRemoved = await client.GetStringAsync($"{url}?Removed=true");

        Assert.DoesNotContain("Found Book", audioMissing);
        Assert.DoesNotContain("Removed Book", audioMissing);
        Assert.Contains("Waiting Book", audioMissing);
        Assert.Contains("Removed Book", withRemoved);
        Assert.Contains("(no longer on the list)", withRemoved);
    }

    [Fact]
    public async Task Detail_ConfiguredListNotReadYet_SaysSo()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);

        var response = await fixture.CreateClient().GetAsync($"/Lists/Detail/{Uri.EscapeDataString(ListId)}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Wishlist", html);
        Assert.Contains("has not read this list from Hardcover yet", html);
    }

    [Fact]
    public async Task Detail_AnotherUsersList_OpensFromTheListsPage_AndFromAnEscapedAddress()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml + """


            [[hardcover_list]]
            name = "Award winners"
            list = "@someone/award-winners"

            [[hardcover_list.grab]]
            """);
        var client = fixture.CreateClient();

        var lists = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Lists"));
        var link = System.Text.RegularExpressions.Regex.Match(lists, "<a href=\"([^\"]+)\">Award winners</a>").Groups[1].Value;
        var fromLink = await client.GetAsync(link);
        var escaped = await client.GetAsync($"/Lists/Detail/{Uri.EscapeDataString("hardcover:list:@someone/award-winners")}");

        Assert.Equal(HttpStatusCode.OK, fromLink.StatusCode);
        Assert.Contains("Award winners", await fromLink.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, escaped.StatusCode);
    }

    [Fact]
    public async Task Detail_UnknownList_IsNotFound()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);

        var client = fixture.CreateClient();
        var response = await client.GetAsync("/Lists/Detail/nope");
        using var htmx = new HttpRequestMessage(HttpMethod.Get, "/Lists/Detail/nope");
        htmx.Headers.Add("HX-Request", "true");
        var htmxResponse = await client.SendAsync(htmx);

        // A page says so, rather than coming back blank; htmx's requests get the bare status.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("Nothing is at this address (/Lists/Detail/nope).", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, htmxResponse.StatusCode);
        Assert.Empty(await htmxResponse.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task MarkDone_AndUndo_KeepTheFilter()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);
        await SeedAsync(fixture, Item("1", "Dune"));
        var client = fixture.CreateNoRedirectClient();
        var url = $"/Lists/Detail/{Uri.EscapeDataString(ListId)}";
        var html = await client.GetStringAsync($"{url}?Show=any");
        Assert.DoesNotContain(">Filter</button>", html); // Show and the box filter at once
        var token = System.Text.RegularExpressions.Regex.Match(html, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;
        var form = new Dictionary<string, string> { ["externalId"] = "1", ["__RequestVerificationToken"] = token };

        using var done = await client.PostAsync($"{url}?handler=MarkDone&Show=any", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        Assert.Contains("Show=any", done.Headers.Location!.ToString());
        Assert.NotNull((await ReadItemAsync(fixture, "1")).MarkedDoneAt);

        using var undone = await client.PostAsync($"{url}?handler=UndoDone&Show=any", new FormUrlEncodedContent(form));
        Assert.Null((await ReadItemAsync(fixture, "1")).MarkedDoneAt);
    }

    [Fact]
    public async Task Detail_BookMissingFromMam_SaysSince_WhenItIsNextSearched_AndOffersSearchAgain()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);
        var searched = DateTimeOffset.UtcNow.AddDays(-2);
        var missing = Item("1", "Dune");
        (missing.AudioStatus, missing.EbookStatus, missing.LastSearchedAt, missing.MissingSince) =
            (ListItemSideStatus.NotFound, ListItemSideStatus.NotFound, searched, searched.AddDays(-10));
        var found = Item("2", "Dune Messiah", position: 1);
        (found.AudioStatus, found.EbookStatus, found.LastSearchedAt) = (ListItemSideStatus.Selected, ListItemSideStatus.Existing, searched);
        await SeedAsync(fixture, missing, found);
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync($"/Lists/Detail/{Uri.EscapeDataString(ListId)}");

        Assert.Contains("Not on MAM since", html);
        Assert.Contains("Next search:", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, ">Schedule search</button>"));
    }

    [Fact]
    public async Task SearchAgain_ClearsTheLastSearch_SoTheNextRunSearches()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);
        var item = Item("1", "Dune");
        (item.AudioStatus, item.LastSearchedAt, item.MissingSince) = (ListItemSideStatus.NotFound, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(-10));
        await SeedAsync(fixture, item);
        var client = fixture.CreateNoRedirectClient();
        var url = $"/Lists/Detail/{Uri.EscapeDataString(ListId)}";
        var html = await client.GetStringAsync(url);
        var token = System.Text.RegularExpressions.Regex.Match(html, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;

        using var response = await client.PostAsync($"{url}?handler=SearchAgain",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["externalId"] = "1", ["__RequestVerificationToken"] = token }));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var stored = await ReadItemAsync(fixture, "1");
        Assert.Null(stored.LastSearchedAt);
        Assert.NotNull(stored.MissingSince);
    }

    [Fact]
    public async Task MarkDone_ClearsTheBackOff()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);
        var item = Item("1", "Dune");
        (item.LastSearchedAt, item.MissingSince) = (DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(-10));
        await SeedAsync(fixture, item);
        var client = fixture.CreateNoRedirectClient();
        var url = $"/Lists/Detail/{Uri.EscapeDataString(ListId)}";
        var html = await client.GetStringAsync(url);
        var token = System.Text.RegularExpressions.Regex.Match(html, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;

        using var _ = await client.PostAsync($"{url}?handler=MarkDone",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["externalId"] = "1", ["__RequestVerificationToken"] = token }));

        Assert.Null((await ReadItemAsync(fixture, "1")).MissingSince);
    }

    private const string FileListToml = """
        mam_id = ""

        [[file_list]]
        name = "Goodreads"
        path = "lists/export.csv"

        [[file_list.grab]]
        """;

    [Fact]
    public async Task FileList_ShowsInTheMenu_AndOnTheListsPageWithItsFile()
    {
        using var fixture = new FetchshelfWebAppFixture(FileListToml);
        var client = fixture.CreateClient();

        var home = await client.GetStringAsync("/Books");
        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Lists"));

        Assert.Contains(">Lists</a>", home);
        Assert.Matches(@"Goodreads</a></td>\s*<td>File lists/export.csv</td>\s*<td class=""list-mode"">Auto</td>\s*<td>0</td>", html);
    }

    [Fact]
    public async Task FileList_Detail_ShowsItsBooksWithTheirStatuses()
    {
        using var fixture = new FetchshelfWebAppFixture(FileListToml);
        const string fileListId = "file:Goodreads";
        var found = Item("isbn:9780441172719", "Dune", listId: fileListId);
        found.AudioStatus = ListItemSideStatus.NotFound;
        found.EbookStatus = ListItemSideStatus.Wanted;
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            dbContext.Lists.Add(new ListEntity
            {
                Id = fileListId,
                Name = "Goodreads",
                ListType = "File",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            dbContext.ListItems.Add(found);
            await dbContext.SaveChangesAsync();
        }

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/Lists/Detail/{Uri.EscapeDataString(fileListId)}"));

        Assert.Contains("the books in this list file", html);
        Assert.Contains("File: <code>lists/export.csv</code>", html);
        Assert.Contains("Last read from the file", html);
        Assert.Contains("Not found on MAM", html);
        Assert.Contains("costs more than the list's grab blocks allow", html);
        Assert.DoesNotContain("On Hardcover", html);
    }

    [Fact]
    public async Task FileList_NotReadYet_SaysSo()
    {
        using var fixture = new FetchshelfWebAppFixture(FileListToml);

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/Lists/Detail/{Uri.EscapeDataString("file:Goodreads")}"));

        Assert.Contains("Fetchshelf has not read this list from its file yet.", html);
    }

    private const string BookmarksToml = """
        mam_id = ""

        [[bookmarks_list]]
        name = "Bookmarks"

        [[bookmarks_list.grab]]
        """;

    [Fact]
    public async Task BookmarksList_ShowsOnTheListsPage_AndItsRowsLinkToTheTorrentsDetails()
    {
        using var fixture = new FetchshelfWebAppFixture(BookmarksToml);
        var wanted = Item("11", "Dune", listId: "mam:bookmarks");
        wanted.AllowEbook = false;
        wanted.AudioStatus = ListItemSideStatus.NoGrabBlock;
        wanted.AudioMamId = 11;
        wanted.LastSearchedAt = DateTimeOffset.UtcNow;
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            dbContext.Lists.Add(new ListEntity
            {
                Id = "mam:bookmarks",
                Name = "Bookmarks",
                ListType = "MAM bookmarks",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            dbContext.ListItems.Add(wanted);
            await dbContext.SaveChangesAsync();
        }

        var client = fixture.CreateClient();
        var index = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Lists"));
        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync($"/Lists/Detail/{Uri.EscapeDataString("mam:bookmarks")}"));

        Assert.Matches(@"Bookmarks</a></td>\s*<td>MAM bookmarks</td>\s*<td class=""list-mode"">Auto</td>\s*<td>1</td>", index);
        Assert.Contains("the torrents bookmarked on MAM", html);
        Assert.Contains("Last read from MAM", html);
        Assert.Contains("<a href=\"/search/11\">Torrent details</a>", html);
        Assert.DoesNotContain(">Search MAM</a>", html[html.IndexOf("<main>", StringComparison.Ordinal)..html.IndexOf("</main>", StringComparison.Ordinal)]);
        Assert.DoesNotContain("Next search", html);
        Assert.DoesNotContain("Schedule search", html);
        Assert.Contains("none of the list's grab blocks' filters takes it", html);
        Assert.DoesNotContain("Ebook:", html);
    }

    private const string FollowedConfigToml = """
        mam_id = ""

        [hardcover]
        token = "hc-token"

        [[hardcover_list]]
        name = "Wishlist"
        status = "want_to_read"
        mode = "follow"

        [[hardcover_list.grab]]
        """;

    private static string DetailUrl => $"/Lists/Detail/{Uri.EscapeDataString(ListId)}";

    /// <summary>A book with its audiobook found (MAM id 11) and its ebook dismissed (MAM id 12).</summary>
    private static ListItemEntity FoundItem(string externalId, string title, int position = 0)
    {
        var item = Item(externalId, title, position);
        (item.AudioStatus, item.AudioMamId, item.AudioSizeBytes) = (ListItemSideStatus.Found, 11, 1_288_490_189);
        (item.EbookStatus, item.EbookMamId) = (ListItemSideStatus.Dismissed, 12);
        return item;
    }

    private static string Token(string html) =>
        System.Text.RegularExpressions.Regex.Match(html, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;

    [Fact]
    public async Task Index_ShowsAFollowedListsMode_AndItsBooksToLookAt()
    {
        using var fixture = new FetchshelfWebAppFixture(FollowedConfigToml);
        await SeedAsync(fixture, FoundItem("1", "Dune"), Item("2", "Dune Messiah"));

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/Lists"));

        Assert.Contains("<td class=\"list-mode\">Followed</td>", html);
        Assert.Matches(@"<td class=""list-to-look-at"">\s*<a href=""[^""]*Show=found"">1</a>", html);
    }

    [Fact]
    public async Task Detail_AFoundFormat_HasItsButtonsAndTickBox_AndADismissedOneUndo()
    {
        using var fixture = new FetchshelfWebAppFixture(FollowedConfigToml);
        await SeedAsync(fixture, FoundItem("1", "Dune"));

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync(DetailUrl));

        Assert.Contains("id=\"list-followed\"", html);
        var audio = html[html.IndexOf("data-side=\"audio\"", StringComparison.Ordinal)..html.IndexOf("data-side=\"ebook\"", StringComparison.Ordinal)];
        Assert.Contains("Found on MAM, 1.2 GiB", audio);
        Assert.Contains("href=\"/search/11\"", audio);
        Assert.Contains("form=\"bulk-list\" name=\"selectedIds\" value=\"audio:1\"", audio);
        Assert.Contains(">Download</button>", audio);
        Assert.Contains(">Wedge\u00a0download</button>", audio);
        Assert.Contains(">Dismiss</button>", audio);
        var ebook = html[html.IndexOf("data-side=\"ebook\"", StringComparison.Ordinal)..];
        Assert.Contains("Dismissed", ebook);
        Assert.DoesNotContain("Dismissed,", ebook); // its size isn't known
        Assert.Contains("value=\"ebook:1\"", ebook);
        Assert.Contains(">Undo dismiss</button>", ebook);
        Assert.DoesNotContain(">Download</button>", ebook[..ebook.IndexOf("</div>", StringComparison.Ordinal)]);
        Assert.Contains("<form id=\"bulk-list\"", html);
    }

    [Fact]
    public async Task Detail_ABookDoneAsItWasFoundInItsPreferredFormat_StillHasDownload_AndIsToLookAt()
    {
        using var fixture = new FetchshelfWebAppFixture(FollowedConfigToml);
        var item = FoundItem("1", "Dune");
        (item.PreferFormat, item.MarkedDoneAt) = ("Audio", DateTimeOffset.UtcNow);
        await SeedAsync(fixture, item);
        var client = fixture.CreateClient();

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync($"{DetailUrl}?Show=found"));
        var lists = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Lists"));

        Assert.Contains("(not searched for)", html);
        var audio = html[html.IndexOf("data-side=\"audio\"", StringComparison.Ordinal)..html.IndexOf("data-side=\"ebook\"", StringComparison.Ordinal)];
        Assert.Contains(">Download</button>", audio);
        Assert.Matches(@"<td class=""list-to-look-at"">\s*<a href=""[^""]*Show=found"">1</a>", lists);
    }

    [Fact]
    public async Task Detail_ToLookAt_ShowsOnlyBooksWithAFoundFormat()
    {
        using var fixture = new FetchshelfWebAppFixture(FollowedConfigToml);
        await SeedAsync(fixture, FoundItem("1", "Dune"), Item("2", "Dune Messiah", position: 1));

        var html = await fixture.CreateClient().GetStringAsync($"{DetailUrl}?Show=found");

        Assert.Contains("Dune", html);
        Assert.DoesNotContain("Dune Messiah", html);
    }

    [Fact]
    public async Task Dismiss_AndUndoDismiss_ChangeTheFormat_AndComeBack()
    {
        using var fixture = new FetchshelfWebAppFixture(FollowedConfigToml);
        await SeedAsync(fixture, FoundItem("1", "Dune"));
        var client = fixture.CreateNoRedirectClient();
        var token = Token(await client.GetStringAsync($"{DetailUrl}?Show=found"));
        var form = new Dictionary<string, string> { ["externalId"] = "1", ["side"] = "audio", ["__RequestVerificationToken"] = token };

        using var dismissed = await client.PostAsync($"{DetailUrl}?handler=Dismiss&Show=found", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Redirect, dismissed.StatusCode);
        Assert.Contains("Show=found", dismissed.Headers.Location!.ToString());
        Assert.Equal(ListItemSideStatus.Dismissed, (await ReadItemAsync(fixture, "1")).AudioStatus);

        using var undone = await client.PostAsync($"{DetailUrl}?handler=UndoDismiss", new FormUrlEncodedContent(form));
        Assert.Equal(ListItemSideStatus.Found, (await ReadItemAsync(fixture, "1")).AudioStatus);
    }

    [Fact]
    public async Task Bulk_DismissesTheTickedFormats_InTheBackground()
    {
        using var fixture = new FetchshelfWebAppFixture(FollowedConfigToml);
        await SeedAsync(fixture, FoundItem("1", "Dune"), FoundItem("2", "Dune Messiah", position: 1));
        using var client = fixture.CreateClient();
        var token = Token(await client.GetStringAsync(DetailUrl));
        using var content = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", token),
            new("bulkAction", "dismiss"),
            new("selectedIds", "audio:1"),
            new("selectedIds", "audio:2"),
        ]);

        var response = await client.PostAsync($"{DetailUrl}?handler=Bulk", content);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await WhenBulkEndedAsync(client, DetailUrl);

        Assert.Contains("Dismissed 2 books.", after);
        Assert.Equal(ListItemSideStatus.Dismissed, (await ReadItemAsync(fixture, "1")).AudioStatus);
        Assert.Equal(ListItemSideStatus.Dismissed, (await ReadItemAsync(fixture, "2")).AudioStatus);
    }

    [Fact]
    public async Task Bulk_UndoDismiss_CountsOnlyTheFormatsThatWereDismissed()
    {
        using var fixture = new FetchshelfWebAppFixture(FollowedConfigToml);
        await SeedAsync(fixture, FoundItem("1", "Dune"));
        using var client = fixture.CreateClient();
        var token = Token(await client.GetStringAsync(DetailUrl));
        using var content = new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", token),
            new("bulkAction", "undo-dismiss"),
            new("selectedIds", "audio:1"),
            new("selectedIds", "ebook:1"),
        ]);

        await client.PostAsync($"{DetailUrl}?handler=Bulk", content);
        var after = await WhenBulkEndedAsync(client, DetailUrl);

        Assert.Contains("Put back 1 of 2 books.", after);
        Assert.Contains("Dune (audiobook): it was not dismissed.", after);
        Assert.Equal(ListItemSideStatus.Found, (await ReadItemAsync(fixture, "1")).EbookStatus);
    }

    [Theory]
    [InlineData(false, "Searches MAM for the books on a Hardcover shelf or list and queues them for download.")]
    [InlineData(true, "Searches MAM for the books on a Hardcover shelf or list and lists them on the list's page, to download by hand.")]
    public async Task TheListsJob_IsDescribedByItsMode(bool followed, string description)
    {
        // Jobs are registered only with a MAM id; none runs on its own with search_interval = 0.
        var config = (followed ? FollowedConfigToml : ConfigToml).Replace("mam_id = \"\"", "mam_id = \"test-mam-id\"\nsearch_interval = 0", StringComparison.Ordinal);
        using var fixture = new FetchshelfWebAppFixture(config);
        await fixture.CreateClient().GetStringAsync("/Jobs");

        Assert.Equal(description, fixture.JobRegistry.Get("Wishlist")!.Description);
    }

    [Fact]
    public async Task Bulk_WithNothingTicked_SaysSo()
    {
        using var fixture = new FetchshelfWebAppFixture(FollowedConfigToml);
        await SeedAsync(fixture, FoundItem("1", "Dune"));
        using var client = fixture.CreateClient();
        var token = Token(await client.GetStringAsync(DetailUrl));

        var response = await client.PostAsync($"{DetailUrl}?handler=Bulk",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["bulkAction"] = "download" }));

        Assert.Contains("Tick one or more books first.", System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    private static async Task<string> WhenBulkEndedAsync(HttpClient client, string page)
    {
        var html = await client.GetStringAsync(page);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while ((html.Contains("data-state=\"waiting\"", StringComparison.Ordinal) || html.Contains("data-state=\"running\"", StringComparison.Ordinal))
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
            html = await client.GetStringAsync(page);
        }

        return System.Net.WebUtility.HtmlDecode(html);
    }
}
