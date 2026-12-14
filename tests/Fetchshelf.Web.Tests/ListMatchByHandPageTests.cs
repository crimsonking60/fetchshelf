using System.Net;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>Matching a list's book to a MAM torrent by hand, on the list's page.</summary>
public class ListMatchByHandPageTests
{
    private const string ListId = "hardcover:status:want_to_read";

    private const string ConfigToml = """
        mam_id = "cookie"

        [hardcover]
        token = "hc-token"

        [[hardcover_list]]
        name = "Wishlist"
        status = "want_to_read"

        [[hardcover_list.grab]]
        """;

    private const string HitJson = """
        {
            "perpage": 100, "start": 0, "total": 1, "found": 1,
            "data": [
                {
                    "id": 4242, "title": "The Collected Tide Songs of the Northern Coast", "author_info": "{\"1\":\"Anonymous\"}",
                    "narrator_info": "{\"2\":\"Dusk Reader\"}", "series_info": "{}",
                    "isbn": null, "description": null,
                    "mediatype": 1, "main_cat": 13, "maincat": 1, "category": 39, "categories": "[13]",
                    "language": 1, "browseflags": 0, "filetype": "m4b", "numfiles": 1, "size": "1.2 GiB",
                    "tags": "", "owner": 1, "owner_name": "uploader", "added": "2026-01-01 00:00:00",
                    "seeders": 5, "leechers": 1, "times_completed": 42,
                    "free": true, "personal_freeleech": false, "fl_vip": false, "vip": false, "vip_expire": 0, "dl": "dlhash1"
                }
            ]
        }
        """;

    private static string DetailUrl => $"/Lists/Detail/{Uri.EscapeDataString(ListId)}";

    private static FetchshelfWebAppFixture Fixture(List<string>? searches = null) =>
        new(configToml: ConfigToml, mamHandler: request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("loadSearchJSONbasic.php"))
            {
                searches?.Add(request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(HitJson) };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        });

    private static async Task SeedAsync(FetchshelfWebAppFixture fixture, string? audioStatus, string? ebookStatus = null)
    {
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        dbContext.Lists.Add(new ListEntity { Id = ListId, Name = "Wishlist", ListType = "Hardcover", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        dbContext.ListItems.Add(new ListItemEntity
        {
            ListId = ListId,
            ExternalId = "1",
            BookTitle = "Tide Songs",
            AuthorsJson = "[\"Lantern Saga\"]",
            AllowAudio = true,
            AllowEbook = true,
            AudioStatus = audioStatus,
            AudioMamId = audioStatus is ListItemSideStatus.Found or ListItemSideStatus.Selected or ListItemSideStatus.Existing ? 11 : null,
            EbookStatus = ebookStatus,
            LastSearchedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync();
    }

    private static async Task<ListItemEntity> ReadItemAsync(FetchshelfWebAppFixture fixture)
    {
        using var scope = fixture.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().ListItems.AsNoTracking().SingleAsync();
    }

    private static string Token(string html) =>
        System.Text.RegularExpressions.Regex.Match(html, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;

    private static (string Audio, string Ebook) Sides(string html)
    {
        var audio = html.IndexOf("data-side=\"audio\"", StringComparison.Ordinal);
        var ebook = html.IndexOf("data-side=\"ebook\"", StringComparison.Ordinal);
        return (html[audio..ebook], html[ebook..html.IndexOf("</div>", ebook, StringComparison.Ordinal)]);
    }

    [Theory]
    [InlineData(ListItemSideStatus.NotFound, true)]
    [InlineData(ListItemSideStatus.Found, true)]
    [InlineData(ListItemSideStatus.Wanted, true)]
    [InlineData(ListItemSideStatus.Dismissed, true)]
    [InlineData(null, true)]
    [InlineData(ListItemSideStatus.Selected, false)]
    [InlineData(ListItemSideStatus.Existing, false)]
    [InlineData(ListItemSideStatus.NotWanted, false)]
    public async Task Detail_OffersMatchByHand_OnlyOnAFormatStillOpen(string? status, bool offered)
    {
        using var fixture = Fixture();
        await SeedAsync(fixture, status, ListItemSideStatus.Selected);

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync(DetailUrl));

        var (audio, ebook) = Sides(html);
        Assert.Equal(offered, audio.Contains("<summary>Match by hand</summary>", StringComparison.Ordinal));
        Assert.DoesNotContain("Match by hand", ebook);
        Assert.Contains("id=\"hit-dialog\"", html);
    }

    [Theory]
    [InlineData(false, false, "Queued (number 2 of 2)", true)]
    [InlineData(true, false, "Queued, paused (number 2 of 2)", true)]
    [InlineData(false, true, "Downloading", false)]
    public async Task Detail_ASelectedFormat_SaysWhereItsTorrentStandsInTheQueue_AndOffersASwapWhileItWaits(
        bool paused, bool started, string expected, bool matchOffered)
    {
        using var fixture = Fixture();
        await SeedAsync(fixture, ListItemSideStatus.Selected);
        int selectionId;
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            SelectedTorrentEntity Selection(long mamId, double position) => new()
            {
                MamId = mamId,
                DownloadLink = $"dl{mamId}",
                CostDecision = "Ratio",
                MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(OrganizerTestSupport.BuildMetadata($"Book {mamId}")),
                NormalizedTitleKey = $"book {mamId}",
                GrabberName = "Wishlist",
                CreatedAt = DateTimeOffset.UtcNow,
                Position = position,
            };
            var mine = Selection(11, 2);
            (mine.PausedAt, mine.StartedAt) = (paused ? DateTimeOffset.UtcNow : null, started ? DateTimeOffset.UtcNow : null);
            dbContext.SelectedTorrents.AddRange(Selection(99, 1), mine);
            if (started)
            {
                dbContext.SelectedTorrents.Add(Selection(98, 3));
            }

            await dbContext.SaveChangesAsync();
            selectionId = mine.Id;
        }

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync(DetailUrl));

        var (audio, _) = Sides(html);
        Assert.Contains($">{expected}</a>", audio);
        if (!started)
        {
            Assert.Contains($"href=\"/Queue?Source=Wishlist#selection-{selectionId}\"", audio);
        }

        Assert.Equal(matchOffered, audio.Contains("<summary>Match by hand</summary>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MatchPreview_ShowsTheTorrentToConfirm_WithANoteForAFarTitle_AndSavesNothing()
    {
        var searches = new List<string>();
        using var fixture = Fixture(searches);
        await SeedAsync(fixture, ListItemSideStatus.NotFound);

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync(
            $"{DetailUrl}?handler=MatchPreview&externalId=1&mam={Uri.EscapeDataString("https://www.myanonamouse.net/t/4242")}"));

        Assert.Contains("The Collected Tide Songs of the Northern Coast", html);
        Assert.Contains("Dusk Reader", html);
        Assert.Contains("for the book's audiobook", html);
        Assert.Contains("1: m4b, 1.2 GiB", html);
        Assert.Contains("Freeleech", html);
        Assert.Contains("id=\"match-note\"", html);
        Assert.Contains("id=\"match-confirm\"", html);
        Assert.Contains("name=\"mamId\" value=\"4242\"", html);
        Assert.Contains("\"id\":4242", Assert.Single(searches));
        Assert.Null((await ReadItemAsync(fixture)).AudioMatchedByHandAt);
    }

    [Fact]
    public async Task MatchPreview_WithoutAnId_SaysWhatToEnter_AndAsksMamNothing()
    {
        var searches = new List<string>();
        using var fixture = Fixture(searches);
        await SeedAsync(fixture, ListItemSideStatus.NotFound);

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"{DetailUrl}?handler=MatchPreview&externalId=1&mam=tide"));

        Assert.Contains("id=\"match-problem\"", html);
        Assert.DoesNotContain("id=\"match-confirm\"", html);
        Assert.Empty(searches);
    }

    [Fact]
    public async Task Match_ThenClearMatch_SetsTheFormatFoundByHand_AndPutsItBackToBeSearched()
    {
        using var fixture = Fixture();
        await SeedAsync(fixture, ListItemSideStatus.NotFound, ListItemSideStatus.NotWanted);
        var client = fixture.CreateClient();
        var token = Token(await client.GetStringAsync(DetailUrl));

        var matched = WebUtility.HtmlDecode(await (await client.PostAsync($"{DetailUrl}?handler=Match", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["externalId"] = "1",
            ["mamId"] = "4242",
            ["__RequestVerificationToken"] = token,
        }))).Content.ReadAsStringAsync());

        var item = await ReadItemAsync(fixture);
        Assert.Equal((ListItemSideStatus.Found, 4242L), (item.AudioStatus, item.AudioMamId!.Value));
        Assert.NotNull(item.AudioMatchedByHandAt);
        Assert.Contains("is matched by hand to MAM torrent 4242", matched);
        var (audio, _) = Sides(matched);
        Assert.Contains("matched by hand", audio);
        Assert.Contains(">Download</button>", audio);
        Assert.Contains(">Clear match</button>", audio);
        // Its only missing format is matched by hand, which no run searches for.
        Assert.DoesNotContain("Next search", matched);

        var cleared = WebUtility.HtmlDecode(await (await client.PostAsync($"{DetailUrl}?handler=ClearMatch", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["externalId"] = "1",
            ["side"] = "audio",
            ["__RequestVerificationToken"] = token,
        }))).Content.ReadAsStringAsync());

        item = await ReadItemAsync(fixture);
        Assert.Equal((null, null, null, null), (item.AudioStatus, item.AudioMamId, item.AudioMatchedByHandAt, item.LastSearchedAt));
        Assert.Contains("The match by hand is cleared", cleared);
        Assert.DoesNotContain(">Clear match</button>", cleared);
    }
}
