using System.Net;
using System.Text.RegularExpressions;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>The buttons in a MAM torrent's details: a result's row's own, or a follow's find's.</summary>
public partial class DetailsActionsTests
{
    private const string ConfigWithFollow = """
        mam_id = ""

        [follow]
        category = "audiobooks"

        [[follow.grab]]
        cost = "free"
        """;

    private static async Task<int> SeedFindAsync(FetchshelfWebAppFixture fixture, FollowFindStatus status)
    {
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        var follow = new FollowEntity
        {
            Kind = FollowKind.Author,
            NameKey = "brandonsanderson",
            DisplayName = "Brandon Sanderson",
            Mode = FollowMode.Watch,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        dbContext.Follows.Add(follow);
        await dbContext.SaveChangesAsync();
        var find = new FollowFindEntity
        {
            FollowId = follow.Id,
            MamId = 1,
            Title = "The Way of Kings",
            MediaSide = "Audio",
            Status = status,
            FoundAt = DateTimeOffset.UtcNow,
            StatusAt = DateTimeOffset.UtcNow,
        };
        dbContext.FollowFinds.Add(find);
        await dbContext.SaveChangesAsync();
        return find.Id;
    }

    /// <summary>The buttons' part of the details, in the dialog over <paramref name="opener"/> or, without one, on their own page.</summary>
    private static async Task<string> ActionsAsync(HttpClient client, string? opener = null, int? findId = null)
    {
        var url = "/search/1?" + (opener is null ? "Q=kings" : "handler=Partial") + (findId is null ? "" : $"&FindId={findId}");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (opener is not null)
        {
            request.Headers.Add("HX-Request", "true");
            request.Headers.Add("HX-Current-URL", new Uri(client.BaseAddress!, opener).ToString());
        }

        var html = WebUtility.HtmlDecode(await (await client.SendAsync(request)).Content.ReadAsStringAsync());
        return ActionsPattern().Match(html).Value;
    }

    private static List<string> Buttons(string html) => ButtonPattern().Matches(html).Select(m => m.Groups[1].Value.Replace('\u00a0', ' ')).ToList();

    [Fact]
    public async Task DialogOverTheSearchPage_HasTheRowsButtons_AndClosesOnTheAnswer()
    {
        using var fixture = new FetchshelfWebAppFixture(mamHandler: SearchHitPageTests.Mam(SearchHitPageTests.HitJson));

        var actions = await ActionsAsync(fixture.CreateClient(), "/search?Q=kings&Lang=English");

        Assert.Equal(["Download", "Wedge download"], Buttons(actions));
        Assert.Contains("hx-target=\"#download-message-area\"", actions);
        Assert.Contains("hx-include=\"#download-category, #download-client\"", actions);
        Assert.Contains("data-closes-dialog=\"true\"", actions);
        // The search the dialog is over, so the answer's row keeps it.
        Assert.Contains("name=\"Q\" value=\"kings\"", actions);
        Assert.Contains("name=\"Lang\" value=\"English\"", actions);
    }

    [Fact]
    public async Task DialogOverAnotherPage_ShowsTheAnswerInTheDialog()
    {
        using var fixture = new FetchshelfWebAppFixture(mamHandler: SearchHitPageTests.Mam(SearchHitPageTests.HitJson));

        var actions = await ActionsAsync(fixture.CreateClient(), "/Duplicates");

        Assert.Equal(["Download", "Wedge download"], Buttons(actions));
        Assert.Contains("hx-target=\"#hit-message\"", actions);
        Assert.DoesNotContain("data-closes-dialog=\"true\"", actions);
    }

    [Fact]
    public async Task Download_AnsweredInTheDialog_BringsNoRow()
    {
        using var fixture = new FetchshelfWebAppFixture(mamHandler: SearchHitPageTests.Mam(SearchHitPageTests.HitJson));
        using var client = fixture.CreateClient();
        var token = TokenPattern().Match(await client.GetStringAsync("/search/1")).Groups[1].Value;

        async Task<string> PostAsync(string target)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/search?handler=Download")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["mamId"] = "1", ["__RequestVerificationToken"] = token }),
            };
            request.Headers.Add("HX-Request", "true");
            request.Headers.Add("HX-Target", target);
            return await (await client.SendAsync(request)).Content.ReadAsStringAsync();
        }

        Assert.DoesNotContain("id=\"result-1\"", await PostAsync("hit-message"));
        Assert.Contains("id=\"result-1\"", await PostAsync("download-message-area"));
    }

    [Fact]
    public async Task OwnPage_HasPlainForms_ThatKeepTheSearch()
    {
        using var fixture = new FetchshelfWebAppFixture(mamHandler: SearchHitPageTests.Mam(SearchHitPageTests.HitJson));

        var actions = await ActionsAsync(fixture.CreateClient());

        Assert.Equal(["Download", "Wedge download"], Buttons(actions));
        Assert.DoesNotContain("hx-", actions);
        Assert.Contains("name=\"Q\" value=\"kings\"", actions);
    }

    [Fact]
    public async Task InQBittorrent_OffersImport_AndNothingOnceFetchshelfHasIt()
    {
        using var fixture = new FetchshelfWebAppFixture(
            IndexPageTests.ConfigWithQBittorrent, mamHandler: SearchHitPageTests.Mam(SearchHitPageTests.HitJson),
            qbittorrentHandler: IndexPageTests.QBittorrentWith(IndexPageTests.InClient("hash1", "MID=1", "audiobooks")));
        using var client = fixture.CreateClient();

        Assert.Equal(["Import"], Buttons(await ActionsAsync(client, "/search?Q=kings")));

        await OrganizerTestSupport.SeedTorrentAsync(fixture, "hash1", libraryPath: "/library/x");
        Assert.Equal(string.Empty, await ActionsAsync(client, "/search?Q=kings"));
    }

    [Fact]
    public async Task NoWantedFormat_SaysWhyInsteadOfOffering()
    {
        var json = SearchHitPageTests.HitJson.Replace("\"filetype\": \"m4b\"", "\"filetype\": \"wma\"", StringComparison.Ordinal);
        using var fixture = new FetchshelfWebAppFixture(mamHandler: SearchHitPageTests.Mam(json));

        var actions = await ActionsAsync(fixture.CreateClient(), "/search?Q=kings");

        Assert.Contains("Can't download", actions);
        Assert.Empty(Buttons(actions));
    }

    [Theory]
    [InlineData(FollowFindStatus.New, "Download|Wedge download|Dismiss")]
    [InlineData(FollowFindStatus.Wanted, "Download|Wedge download|Dismiss")]
    [InlineData(FollowFindStatus.Dismissed, "Undo dismiss")]
    [InlineData(FollowFindStatus.Owned, "")]
    public async Task Find_HasItsRowsButtons(FollowFindStatus status, string expected)
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigWithFollow, mamHandler: SearchHitPageTests.Mam(SearchHitPageTests.HitJson));
        var findId = await SeedFindAsync(fixture, status);

        var actions = await ActionsAsync(fixture.CreateClient(), "/Following/ToLookAt?Sort=Title", findId);

        Assert.Equal(expected, string.Join('|', Buttons(actions)));
        if (expected.Length > 0)
        {
            Assert.Contains($"name=\"findId\" value=\"{findId}\"", actions);
            Assert.Contains("name=\"returnUrl\" value=\"/Following/ToLookAt?Sort=Title\"", actions);
            Assert.Contains("hx-target=\"#in-place\"", actions);
            Assert.Contains("data-closes-dialog=\"true\"", actions);
        }
    }

    [Fact]
    public async Task Find_DownloadedFromItsOwnPage_IsSelected_AndComesBackToTheFollow()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigWithFollow, mamHandler: SearchHitPageTests.Mam(SearchHitPageTests.HitJson));
        var findId = await SeedFindAsync(fixture, FollowFindStatus.New);
        using var client = fixture.CreateNoRedirectClient();
        var html = WebUtility.HtmlDecode(await client.GetStringAsync($"/search/1?FindId={findId}"));
        var returnUrl = Regex.Match(html, "name=\"returnUrl\" value=\"([^\"]*)\"").Groups[1].Value;
        Assert.Contains("Back to Brandon Sanderson", html);
        Assert.DoesNotContain("hx-boost", ActionsPattern().Match(html).Value);

        var response = await client.PostAsync("/Following?handler=Download", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["findId"] = findId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["returnUrl"] = returnUrl,
            ["__RequestVerificationToken"] = TokenPattern().Match(html).Groups[1].Value,
        }));

        Assert.Equal(returnUrl, response.Headers.Location!.OriginalString);
        Assert.Contains("ollowing", returnUrl);
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        Assert.Equal(FollowFindStatus.Selected, dbContext.FollowFinds.Single().Status);
        Assert.Equal("audiobooks", dbContext.SelectedTorrents.Single().Category);
    }

    [Fact]
    public async Task FindOfAnotherTorrent_IsIgnored()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigWithFollow, mamHandler: SearchHitPageTests.Mam(SearchHitPageTests.HitJson));

        var actions = await ActionsAsync(fixture.CreateClient(), "/search?Q=kings", findId: 999);

        Assert.DoesNotContain("findId", actions);
    }

    [GeneratedRegex("<div id=\"hit-actions\".*?</div>", RegexOptions.Singleline)]
    private static partial Regex ActionsPattern();

    [GeneratedRegex("<button[^>]*>([^<]*)</button>")]
    private static partial Regex ButtonPattern();

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]*)\"")]
    private static partial Regex TokenPattern();
}
