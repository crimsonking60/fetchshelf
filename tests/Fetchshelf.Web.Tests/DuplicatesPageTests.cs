using System.Text.RegularExpressions;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>The Duplicates page: torrents skipped because an equal or better copy exists.</summary>
public partial class DuplicatesPageTests
{
    private static async Task<DuplicateTorrentEntity> SeedDuplicateAsync(
        FetchshelfWebAppFixture fixture, string title, long mamId, string duplicateOf, string author = "Brandon Sanderson")
    {
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        var entity = new DuplicateTorrentEntity
        {
            MamId = mamId,
            MetadataJson = TorrentMetadataSerializer.Serialize(OrganizerTestSupport.BuildMetadata(title, [author])),
            DuplicateOfTorrentId = duplicateOf,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        dbContext.DuplicateTorrents.Add(entity);
        await dbContext.SaveChangesAsync();
        return entity;
    }

    private static async Task SeedSelectionAsync(FetchshelfWebAppFixture fixture, string title, long mamId)
    {
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        dbContext.SelectedTorrents.Add(new SelectedTorrentEntity
        {
            MamId = mamId,
            DownloadLink = "dl",
            CostDecision = "Ratio",
            MetadataJson = TorrentMetadataSerializer.Serialize(OrganizerTestSupport.BuildMetadata(title)),
            NormalizedTitleKey = TitleNormalizer.Normalize(title),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync();
    }

    [Fact]
    public async Task Get_NoDuplicates_SaysSo()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/duplicates");

        Assert.Contains("No duplicates.", html);
    }

    [Fact]
    public async Task Get_AManagePage_HasDuplicatesInTheNavigation()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/Torrents");

        Assert.Contains("href=\"/Duplicates\">Duplicates</a>", html);
    }

    [Fact]
    public async Task Get_DuplicateOfALibraryTorrent_LinksToThatTorrent()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedTorrentAsync(fixture, "hash1", OrganizerTestSupport.BuildMetadata("Kept Book"));
        await SeedDuplicateAsync(fixture, "Skipped Book", mamId: 7, duplicateOf: "hash1");
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/duplicates");

        Assert.Contains("Skipped Book", html);
        Assert.Matches("hx-get=\"/search/7\\?handler=Partial\"[^>]*href=\"/search/7\"[^>]*>Skipped Book</a>", html);
        Assert.Contains("id=\"hit-dialog\"", html);
        Assert.Contains("<a href=\"/torrents/hash1\">Kept Book</a>", html);
    }

    [Fact]
    public async Task Get_DuplicateOfASelection_NamesTheSelection()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedSelectionAsync(fixture, "Queued Book", mamId: 42);
        await SeedDuplicateAsync(fixture, "Skipped Book", mamId: 7, duplicateOf: "42");
        var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/duplicates");

        Assert.Contains("Queued Book (selected)", html);
        Assert.Contains("href=\"https://www.myanonamouse.net/t/42\"", html);
    }

    [Fact]
    public async Task Post_RemoveSelected_DeletesOnlyTheTickedRows()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var removed = await SeedDuplicateAsync(fixture, "First Book", mamId: 1, duplicateOf: "11");
        await SeedDuplicateAsync(fixture, "Second Book", mamId: 2, duplicateOf: "12");
        var client = fixture.CreateClient();
        var token = AntiforgeryToken().Match(await client.GetStringAsync("/duplicates")).Groups[1].Value;

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["selectedIds"] = removed.Id.ToString(),
            ["__RequestVerificationToken"] = token,
        });
        var response = await client.PostAsync("/duplicates?handler=RemoveSelected", form);

        response.EnsureSuccessStatusCode();
        using var scope = fixture.CreateScope();
        var remaining = await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().DuplicateTorrents.ToListAsync();
        Assert.Equal(2, Assert.Single(remaining).MamId);
    }

    private static async Task<FetchshelfWebAppFixture> ThreeDuplicatesAsync()
    {
        var fixture = new FetchshelfWebAppFixture();
        await SeedDuplicateAsync(fixture, "Moth", mamId: 1, duplicateOf: "11", author: "Ada Quill");
        await SeedDuplicateAsync(fixture, "Zephyr", mamId: 2, duplicateOf: "12", author: "Émile Vane");
        await SeedDuplicateAsync(fixture, "Amber", mamId: 3, duplicateOf: "13", author: "Ada Quill");
        return fixture;
    }

    private static string[] Titles(string html) => TitleLink().Matches(html).Select(m => m.Groups[1].Value).ToArray();

    [Theory]
    [InlineData("", new[] { "Amber", "Zephyr", "Moth" })]
    [InlineData("?Sort=Skipped&Dir=asc", new[] { "Moth", "Zephyr", "Amber" })]
    [InlineData("?Sort=Title", new[] { "Amber", "Moth", "Zephyr" })]
    [InlineData("?Sort=Title&Dir=desc", new[] { "Zephyr", "Moth", "Amber" })]
    [InlineData("?Q=zeph", new[] { "Zephyr" })]
    [InlineData("?Q=emile", new[] { "Zephyr" })]
    [InlineData("?Q=quill&Sort=Title", new[] { "Amber", "Moth" })]
    [InlineData("?Sort=Title&PageSize=1&PageNumber=2", new[] { "Moth" })]
    public async Task Get_SearchesSortsAndPages(string query, string[] expected)
    {
        using var fixture = await ThreeDuplicatesAsync();

        Assert.Equal(expected, Titles(await fixture.CreateClient().GetStringAsync("/duplicates" + query)));
    }

    [Fact]
    public async Task Get_SearchWithoutAMatch_OffersToClearIt()
    {
        using var fixture = await ThreeDuplicatesAsync();

        var html = await fixture.CreateClient().GetStringAsync("/duplicates?Q=nothing-like-this");

        Assert.Contains("No duplicates match the search.", html);
        Assert.Contains(">Clear the search</a>", html);
        Assert.Contains("name=\"Q\"", html);
    }

    [Fact]
    public async Task Post_RemoveSelected_OnALaterPage_ComesBackToIt()
    {
        using var fixture = await ThreeDuplicatesAsync();
        var client = fixture.CreateNoRedirectClient();
        var html = await client.GetStringAsync("/duplicates?Sort=Title&PageSize=1&PageNumber=2");
        var action = System.Net.WebUtility.HtmlDecode(Regex.Match(html, "action=\"([^\"]*RemoveSelected[^\"]*)\"").Groups[1].Value);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["selectedIds"] = Regex.Match(html, "name=\"selectedIds\" value=\"(\\d+)\"").Groups[1].Value,
            ["__RequestVerificationToken"] = AntiforgeryToken().Match(html).Groups[1].Value,
        });
        var response = await client.PostAsync(action, form);

        var location = response.Headers.Location!.OriginalString;
        Assert.Contains("Sort=Title", location);
        Assert.Contains("PageNumber=2", location);
        Assert.Equal(["Zephyr"], Titles(await client.GetStringAsync(location)));
    }

    [GeneratedRegex(@"hx-get=""/search/[^>]*>([^<]*)</a>")]
    private static partial Regex TitleLink();

    [GeneratedRegex(@"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]*)""")]
    private static partial Regex AntiforgeryToken();
}
