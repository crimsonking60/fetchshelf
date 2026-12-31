using System.Net;
using System.Text.RegularExpressions;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>
/// Every list's filters work alike: Clear filters is beside them only while one is in use and keeps the search, the sort
/// and the page size, and an empty list says that nothing matches and offers the way out.
/// </summary>
public class ListFiltersTests
{
    private const string ListId = "hardcover:status:want_to_read";

    private const string Config = """
        mam_id = ""

        [hardcover]
        token = "hc-token"

        [[hardcover_list]]
        name = "Wishlist"
        status = "want_to_read"

        [[hardcover_list.grab]]
        """;

    private static async Task<FetchshelfWebAppFixture> FixtureAsync()
    {
        var fixture = new FetchshelfWebAppFixture(Config);
        await OrganizerTestSupport.SeedTorrentAsync(
            fixture, "hash1", OrganizerTestSupport.BuildMetadata("Lantern", ["Ada Quill"]) with { Series = [SeriesParser.Parse("Lantern Saga", "1")] });
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        dbContext.ErroredTorrents.Add(new ErroredTorrentEntity { Stage = ErrorStage.Linker, Key = "hash1", ErrorText = "boom", OccurredAt = DateTimeOffset.UtcNow });
        dbContext.Lists.Add(new ListEntity { Id = ListId, Name = "Wishlist", ListType = "Hardcover", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        dbContext.ListItems.Add(new ListItemEntity
        {
            ListId = ListId,
            ExternalId = "1",
            BookTitle = "Dune",
            AuthorsJson = "[\"Frank Herbert\"]",
            AllowAudio = true,
            AllowEbook = true,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync();
        return fixture;
    }

    private static async Task<string> GetAsync(FetchshelfWebAppFixture fixture, string url) =>
        WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync(url));

    private static (string Href, string Text) Link(string html, string id)
    {
        var match = Regex.Match(html, $"<a id=\"{id}\" href=\"([^\"]*)\">([^<]*)</a>");
        Assert.True(match.Success, $"no link {id}");
        return (match.Groups[1].Value, match.Groups[2].Value);
    }

    [Theory]
    [InlineData("/torrents?Sort=Title&Dir=asc&PageSize=50", "&Status=linked", "/Torrents?Sort=Title&Dir=asc&PageSize=50")]
    [InlineData("/torrents?Q=lantern&Sort=Title&Dir=asc&PageSize=50", "&Status=linked", "/Torrents?Q=lantern&Sort=Title&Dir=asc&PageSize=50")]
    [InlineData("/series?Q=lantern&PageSize=50&Sort=Books&Dir=desc", "&Show=ignored", "/Series?Q=lantern&PageSize=50&Sort=Books&Dir=desc")]
    [InlineData("/events?PageSize=50&Sort=Type&Dir=desc", "&Type=Linked", "/Events?PageSize=50&Sort=Type&Dir=desc")]
    [InlineData("/errors?Sort=LastFailed&Dir=desc", "&Stage=Cleaner", "/Errors?Sort=LastFailed&Dir=desc")]
    [InlineData("/lists/detail/hardcover:status:want_to_read?PageSize=50", "&Show=found", null)]
    [InlineData("/books?Author=Ada%20Quill&Q=lantern&Sort=title&PageSize=50", "&MediaType=Ebook", "/Books?Q=lantern&Author=Ada%20Quill&Sort=title&PageSize=50")]
    public async Task ClearFilters_IsShownOnlyWhileAFilterIsInUse_AndKeepsTheRest(string plain, string filter, string? expected)
    {
        using var fixture = await FixtureAsync();

        var unfiltered = await GetAsync(fixture, plain);
        var filtered = await GetAsync(fixture, plain + filter);

        Assert.DoesNotContain("id=\"clear-filters\"", unfiltered);
        var (href, text) = Link(filtered, "clear-filters");
        Assert.Equal("Clear filters", text);
        if (expected is not null)
        {
            Assert.Equal(expected, href);
        }

        Assert.DoesNotContain(filter[1..], href);
        Assert.Contains(plain.Contains("PageSize=50") ? "PageSize=50" : "Sort=", href);
        Assert.Equal(HttpStatusCode.OK, (await fixture.CreateClient().GetAsync(href)).StatusCode);
    }

    [Theory]
    [InlineData("/torrents?Q=lantern&Status=replaced", "No torrents match the filters.")]
    [InlineData("/series?Q=lantern&Show=ignored", "No series match the filters.")]
    [InlineData("/events?Type=RemovedFromMam", "No events match the filters.")]
    [InlineData("/errors?Stage=Cleaner", "No errors match the filters.")]
    [InlineData("/lists/detail/hardcover:status:want_to_read?Show=found", "No books match the filters.")]
    public async Task AnEmptyList_WithAFilter_SaysNothingMatches_AndClearsTheFilterOnly(string url, string message)
    {
        using var fixture = await FixtureAsync();

        var html = await GetAsync(fixture, url);

        Assert.Contains(message, html);
        var (href, text) = Link(html, "empty-clear-filters");
        Assert.Equal("Clear filters", text);
        Assert.Equal(url.Contains("Q=lantern"), href.Contains("Q=lantern"));
        Assert.Equal(href, Link(html, "clear-filters").Href);
    }

    [Theory]
    [InlineData("/torrents?Q=nothing-like-this&PageSize=50", "No torrents match the filters.")]
    [InlineData("/series?Q=nothing-like-this&PageSize=50", "No series match the filters.")]
    public async Task AnEmptyList_WithOnlyASearch_OffersToClearTheSearch(string url, string message)
    {
        using var fixture = await FixtureAsync();

        var html = await GetAsync(fixture, url);

        Assert.Contains(message, html);
        var (href, text) = Link(html, "empty-clear-filters");
        Assert.Equal("Clear the search", text);
        Assert.DoesNotContain("Q=", href);
        Assert.Contains("PageSize=50", href);
        Assert.DoesNotContain("id=\"clear-filters\"", html);
    }

    [Theory]
    [InlineData("/events", "Any type")]
    [InlineData("/errors", "Any job")]
    public async Task AnEmptyChoice_ReadsAny(string url, string choice)
    {
        using var fixture = await FixtureAsync();

        Assert.Contains($"<option value=\"\">{choice}</option>", await GetAsync(fixture, url));
    }

    [Fact]
    public async Task Errors_WithNoneAtAll_SaysNoErrors_WhateverTheFilter()
    {
        using var fixture = new FetchshelfWebAppFixture();

        var html = await GetAsync(fixture, "/errors?Stage=Cleaner");

        Assert.Contains("No errors. A job", html);
        Assert.DoesNotContain("clear-filters", html);
    }

    [Fact]
    public async Task Series_HasTheBoxThenSearchThenTheFilter()
    {
        using var fixture = await FixtureAsync();

        var html = await GetAsync(fixture, "/series");

        Assert.Matches("(?s)name=\"Q\".*?>Search</button>.*?name=\"Show\"", html);
    }
}
