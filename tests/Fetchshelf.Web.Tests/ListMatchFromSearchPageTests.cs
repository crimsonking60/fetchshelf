using System.Net;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>Searching MAM from a list's book, and matching it by hand to a result with <b>This is the one</b>.</summary>
public class ListMatchFromSearchPageTests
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

    private static string Hit(long id, string title, int mediaType) => $$"""
        {
            "id": {{id}}, "title": "{{title}}", "author_info": "{\"1\":\"Lantern Saga\"}",
            "narrator_info": "{}", "series_info": "{}", "isbn": null, "description": null,
            "mediatype": {{mediaType}}, "main_cat": 13, "maincat": 1, "category": 39, "categories": "[13]",
            "language": 1, "browseflags": 0, "filetype": "{{(mediaType == 1 ? "m4b" : "epub")}}", "numfiles": 1, "size": "1.2 GiB",
            "tags": "", "owner": 1, "owner_name": "uploader", "added": "2026-01-01 00:00:00",
            "seeders": 5, "leechers": 1, "times_completed": 42,
            "free": true, "personal_freeleech": false, "fl_vip": false, "vip": false, "vip_expire": 0, "dl": "dlhash{{id}}"
        }
        """;

    private static readonly string AudioHit = Hit(4242, "Tide Songs (audio)", 1);

    private static readonly string EbookHit = Hit(4343, "Tide Songs (ebook)", 2);

    private static string Hits(params string[] hits) =>
        $$"""{ "perpage": 100, "start": 0, "total": {{hits.Length}}, "found": {{hits.Length}}, "data": [{{string.Join(",", hits)}}] }""";

    private static string Along => $"ForList={Uri.EscapeDataString(ListId)}&ForBook=1";

    /// <summary>A search by id gets that torrent; any other gets both.</summary>
    private static FetchshelfWebAppFixture Fixture() =>
        new(configToml: ConfigToml, mamHandler: request =>
        {
            if (!request.RequestUri!.AbsolutePath.Contains("loadSearchJSONbasic.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            }

            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
            var json = body.Contains("\"id\":4242", StringComparison.Ordinal) ? Hits(AudioHit)
                : body.Contains("\"id\":4343", StringComparison.Ordinal) ? Hits(EbookHit)
                : Hits(AudioHit, EbookHit);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        });

    private static async Task SeedAsync(FetchshelfWebAppFixture fixture, string? audioStatus, string? ebookStatus, bool removed = false)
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
            EbookStatus = ebookStatus,
            LastSearchedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
            RemovedAt = removed ? DateTimeOffset.UtcNow : null,
        });
        await dbContext.SaveChangesAsync();
    }

    private static string Row(string html, long mamId)
    {
        var start = html.IndexOf($"<tr id=\"result-{mamId}\"", StringComparison.Ordinal);
        return html[start..html.IndexOf("</tr>", start, StringComparison.Ordinal)];
    }

    [Fact]
    public async Task ListPage_SearchMamLink_CarriesTheBookAlong()
    {
        using var fixture = Fixture();
        await SeedAsync(fixture, ListItemSideStatus.NotFound, ListItemSideStatus.NotFound);

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/Lists/Detail/{Uri.EscapeDataString(ListId)}"));

        var link = System.Text.RegularExpressions.Regex.Match(html, @"<a href=""(/search\?Q=[^""]+)"">search MAM</a>").Groups[1].Value;
        Assert.EndsWith($"&{Along}", link);
        Assert.Contains("Tide%20Songs", link);
    }

    [Fact]
    public async Task SearchPage_WithTheBook_ShowsTheBanner_AndKeepsTheBookInTheForm()
    {
        using var fixture = Fixture();
        await SeedAsync(fixture, ListItemSideStatus.NotFound, ListItemSideStatus.Selected);

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/search?Q=tide&{Along}"));

        Assert.Contains("id=\"match-banner\"", html);
        Assert.Contains("<strong>Tide Songs</strong>", html);
        Assert.Contains(">Wishlist</a>", html);
        Assert.Contains("as the audiobook.", html);
        Assert.Contains($"<input type=\"hidden\" name=\"ForList\" value=\"{ListId}\" />", html);
        Assert.Contains($"ForList={Uri.EscapeDataString(ListId)}", html[html.IndexOf("id=\"search-results-panel\"", StringComparison.Ordinal)..]);
    }

    [Fact]
    public async Task SearchResults_WithTheBook_OfferThisIsTheOne_OnlyForAFormatItStillMisses()
    {
        using var fixture = Fixture();
        await SeedAsync(fixture, ListItemSideStatus.NotFound, ListItemSideStatus.Selected);

        var html = WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/search?handler=Results&Q=tide&{Along}"));

        var audio = Row(html, 4242);
        Assert.Contains(">This is the one</button>", audio);
        // It opens the dialog that confirms the match, as Match by hand does.
        Assert.Contains("handler=MatchPreview", audio);
        Assert.Contains("hx-target=\"#hit-dialog-body\"", audio);
        Assert.Contains("name=\"mam\" value=\"4242\"", audio);
        Assert.Contains("name=\"externalId\" value=\"1\"", audio);
        Assert.DoesNotContain("This is the one", Row(html, 4343));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SearchPage_WithoutABookToMatch_IsUnchanged(bool alongButNothingOpen, bool alongButRemoved)
    {
        using var fixture = Fixture();
        await SeedAsync(
            fixture, alongButNothingOpen ? ListItemSideStatus.Existing : ListItemSideStatus.NotFound,
            alongButNothingOpen ? ListItemSideStatus.NotWanted : ListItemSideStatus.NotFound, alongButRemoved);
        var query = alongButNothingOpen || alongButRemoved ? $"Q=tide&{Along}" : "Q=tide";
        var client = fixture.CreateClient();

        var page = WebUtility.HtmlDecode(await client.GetStringAsync($"/search?{query}"));
        var results = WebUtility.HtmlDecode(await client.GetStringAsync($"/search?handler=Results&{query}"));

        Assert.DoesNotContain("match-banner", page);
        Assert.DoesNotContain("name=\"ForList\"", page);
        Assert.DoesNotContain("This is the one", results);
        Assert.Contains("<tr id=\"result-4242\"", results);
    }

    [Fact]
    public async Task HitDialog_WithTheBook_OffersThisIsTheOne_ForAFormatItStillMisses()
    {
        using var fixture = Fixture();
        await SeedAsync(fixture, ListItemSideStatus.Selected, ListItemSideStatus.NotFound);
        var client = fixture.CreateClient();

        var ebook = WebUtility.HtmlDecode(await client.GetStringAsync($"/search/4343?handler=Partial&{Along}"));
        var audio = WebUtility.HtmlDecode(await client.GetStringAsync($"/search/4242?handler=Partial&{Along}"));
        var withoutBook = WebUtility.HtmlDecode(await client.GetStringAsync("/search/4343?handler=Partial"));

        Assert.Contains("id=\"match-this\"", ebook);
        Assert.Contains("handler=MatchPreview", ebook);
        Assert.Contains("name=\"mam\" value=\"4343\"", ebook);
        Assert.Contains(">Wishlist</a>", ebook);
        Assert.DoesNotContain("match-this", audio);
        Assert.DoesNotContain("match-this", withoutBook);
    }

    [Fact]
    public async Task ThisIsTheOne_FromTheSearch_AsksToConfirm_ThenMatchesTheBook_AndShowsTheList()
    {
        using var fixture = Fixture();
        await SeedAsync(fixture, ListItemSideStatus.NotFound, ListItemSideStatus.Selected);
        var client = fixture.CreateClient();
        var results = WebUtility.HtmlDecode(await client.GetStringAsync($"/search?handler=Results&Q=tide&{Along}"));
        var preview = System.Text.RegularExpressions.Regex.Match(Row(results, 4242), @"action=""([^""]+handler=MatchPreview)""").Groups[1].Value;

        var dialog = WebUtility.HtmlDecode(await client.GetStringAsync($"{preview}&externalId=1&mam=4242"));

        Assert.Contains("id=\"match-confirm\"", dialog);
        using (var scope = fixture.CreateScope())
        {
            Assert.Null(scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().ListItems.Single().AudioMatchedByHandAt);
        }

        var token = System.Text.RegularExpressions.Regex.Match(results, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;
        var confirm = System.Text.RegularExpressions.Regex.Match(dialog, @"action=""([^""]+handler=Match)""").Groups[1].Value;
        var response = await client.PostAsync(confirm, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["externalId"] = "1",
            ["mamId"] = "4242",
            ["__RequestVerificationToken"] = token,
        }));
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("is matched by hand to MAM torrent 4242", html);
        using var after = fixture.CreateScope();
        var item = after.ServiceProvider.GetRequiredService<FetchshelfDbContext>().ListItems.Single();
        Assert.Equal((ListItemSideStatus.Found, 4242L), (item.AudioStatus, item.AudioMamId!.Value));
        Assert.NotNull(item.AudioMatchedByHandAt);
    }
}
