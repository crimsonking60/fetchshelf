using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>The torrent pages of a collection linked as its books, and of one of its books.</summary>
public class CollectionPagesTests
{
    private const string Hash = "939c95997a312c59cd9a2e2a89fb47aab0db5848";

    private static async Task<FetchshelfWebAppFixture> FixtureWithCollectionAsync()
    {
        var fixture = new FetchshelfWebAppFixture();
        await fixture.CreateClient().GetAsync("/Jobs"); // starts the host, which creates the database
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, OrganizerTestSupport.BuildMetadata("Discworld"));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, CollectionBookId.For(Hash, 1), OrganizerTestSupport.BuildMetadata("Mort"), libraryPath: "/library/Mort");
        await OrganizerTestSupport.SeedTorrentAsync(fixture, CollectionBookId.For(Hash, 2), OrganizerTestSupport.BuildMetadata("Thud!"), libraryPath: "/library/Thud");
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        foreach (var torrent in dbContext.Torrents)
        {
            if (torrent.Id == Hash)
            {
                torrent.CollectionBookCount = 2;
            }
            else
            {
                torrent.CollectionTorrentId = Hash;
            }
        }

        await dbContext.SaveChangesAsync();
        return fixture;
    }

    [Fact]
    public async Task CollectionPage_ListsItsBooks_WithoutCleanOrUnlink()
    {
        using var fixture = await FixtureWithCollectionAsync();

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}"));

        Assert.Contains("A collection, linked as its 2 books", html);
        Assert.Contains($"<a href=\"/torrents/{Hash}-1\">Mort</a>", html);
        Assert.Contains($"<a href=\"/torrents/{Hash}-2\">Thud!</a>", html);
        Assert.DoesNotContain(">Unlink</button>", html);
        Assert.DoesNotContain(">Clean</button>", html);
        Assert.Contains(">Start</button>", html);
    }

    [Fact]
    public async Task BookPage_LinksItsCollection_AndLeavesTheTorrentsActionsToIt()
    {
        using var fixture = await FixtureWithCollectionAsync();

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}-1"));

        Assert.Contains($"A book of the collection <a href=\"/torrents/{Hash}\">Discworld</a>", html);
        Assert.Contains(">Unlink</button>", html);
        Assert.DoesNotContain(">Start</button>", html);
        Assert.DoesNotContain("Remove from qBittorrent with data", html);
    }

    private static FetchshelfWebAppFixture SplittingFixture(bool librarySplits) => new($"""
        mam_id = ""

        [[library]]
        name = "Ebooks"
        category = "ebooks"
        library_dir = "/library/ebooks"
        split_collections = {(librarySplits ? "true" : "false")}
        """);

    private static async Task SeedEbookAsync(FetchshelfWebAppFixture fixture)
    {
        await fixture.CreateClient().GetAsync("/Jobs"); // starts the host, which creates the database
        var metadata = OrganizerTestSupport.BuildMetadata("Discworld") with { MediaType = Fetchshelf.Core.Metadata.MediaType.Ebook };
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, metadata, libraryPath: "/library/ebooks/Discworld");
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        dbContext.Torrents.Single().LinkerName = "Ebooks";
        await dbContext.SaveChangesAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentPage_OffersSplitting_StartingAsItsLibrary(bool librarySplits)
    {
        using var fixture = SplittingFixture(librarySplits);
        await SeedEbookAsync(fixture);

        var html = await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}");

        Assert.Contains("name=\"splitShown\"", html);
        Assert.Equal(librarySplits, html.Contains("name=\"split\" value=\"true\" checked=\"checked\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TorrentPage_PutsTheSplitCheckboxRightOfRefreshAndRelink()
    {
        using var fixture = SplittingFixture(librarySplits: false);
        await SeedEbookAsync(fixture);

        var html = await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}");

        // The button, then its note, which starts with the checkbox, then says what the button does.
        Assert.Matches(
            @"<button type=""submit"" class=""primary"">Refresh and relink</button>\s*<div class=""action-note"">\s*<input type=""hidden"" name=""splitShown"" value=""true"" />\s*<label class=""action-option""[^>]*><input type=""checkbox"" name=""split""[^>]*/> Split into its books <span class=""action-option-hint"">links each book of a collection on its own</span></label>\s*<label class=""action-option split-series-name""[^>]*>Series for its books <input type=""text"" name=""seriesName""[^>]*/></label>\s*Updates the details from MAM",
            html);
    }

    [Fact]
    public async Task TorrentPage_OffersSplitting_WithoutAnySetting_Unticked()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedEbookAsync(fixture);

        var html = await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}");

        Assert.Contains("name=\"splitShown\"", html);
        Assert.DoesNotContain("name=\"split\" value=\"true\" checked", html);
    }

    [Fact]
    public async Task TorrentPage_OfAnAudiobook_OffersNoSplitting()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await fixture.CreateClient().GetAsync("/Jobs");
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, OrganizerTestSupport.BuildMetadata("An audiobook"));

        Assert.DoesNotContain("splitShown", await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}"));
    }

    [Theory]
    [InlineData(false, false)] // unticked in a library that splits: kept as this torrent's own choice
    [InlineData(true, null)] // ticked, as its library does: follows the library
    public async Task RefreshAndRelink_StoresTheChoice_OnlyWhenItDiffersFromTheLibrary(bool ticked, bool? stored)
    {
        using var fixture = SplittingFixture(librarySplits: true);
        await SeedEbookAsync(fixture);
        var client = fixture.CreateClient();
        var html = await client.GetStringAsync($"/torrents/{Hash}");
        var token = System.Text.RegularExpressions.Regex.Match(html, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;
        var form = new List<KeyValuePair<string, string>> { new("splitShown", "true"), new("__RequestVerificationToken", token) };
        if (ticked)
        {
            form.Add(new("split", "true"));
        }

        await client.PostAsync($"/torrents/{Hash}?handler=RefreshAndRelink", new FormUrlEncodedContent(form));

        using var scope = fixture.CreateScope();
        Assert.Equal(stored, scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().Torrents.Single().SplitCollection);
    }

    [Theory]
    [InlineData("  Discworld Collected ", "Discworld Collected")]
    [InlineData("", null)]
    public async Task RefreshAndRelink_StoresTheSeriesForItsBooks_TrimmedAndEmptyClearingIt(string entered, string? stored)
    {
        using var fixture = SplittingFixture(librarySplits: true);
        await SeedEbookAsync(fixture);
        using (var seed = fixture.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            db.Torrents.Single().SplitSeriesName = "Earlier name";
            await db.SaveChangesAsync();
        }

        var client = fixture.CreateClient();
        var html = await client.GetStringAsync($"/torrents/{Hash}");
        var token = System.Text.RegularExpressions.Regex.Match(html, @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;
        await client.PostAsync($"/torrents/{Hash}?handler=RefreshAndRelink", new FormUrlEncodedContent(
            [new("splitShown", "true"), new("split", "true"), new("seriesName", entered), new("__RequestVerificationToken", token)]));

        using var scope = fixture.CreateScope();
        Assert.Equal(stored, scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().Torrents.Single().SplitSeriesName);
    }

    [Fact]
    public async Task TorrentPage_ShowsTheSeriesChosenForItsBooks()
    {
        using var fixture = SplittingFixture(librarySplits: true);
        await SeedEbookAsync(fixture);
        using (var seed = fixture.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            db.Torrents.Single().SplitSeriesName = "Discworld Collected";
            await db.SaveChangesAsync();
        }

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}"));

        Assert.Contains("name=\"seriesName\" value=\"Discworld Collected\"", html);
        Assert.Contains("Books split to the series “Discworld Collected”, chosen for this torrent.", html);
    }

    [Fact]
    public async Task TorrentsList_ShowsACollectionAsOneRow_ItsBooksOnlyWhenTicked_AlsoWhenSearching()
    {
        using var fixture = await FixtureWithCollectionAsync();
        var client = fixture.CreateClient();

        var plain = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Torrents"));
        var all = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Torrents?CollectionBooks=show"));
        var searched = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Torrents?Q=Mort"));
        var searchedWithBooks = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Torrents?Q=Mort&CollectionBooks=show"));

        Assert.Contains("(collection of 2 books)", plain);
        Assert.DoesNotContain(">Mort</a>", plain);
        Assert.Matches("<input type=\"checkbox\" name=\"CollectionBooks\" value=\"show\"\\s+onchange", plain); // off by default
        Assert.Matches("<input type=\"checkbox\" name=\"CollectionBooks\" value=\"show\" checked=\"checked\"", all);
        Assert.Contains("Show books from collections", plain);
        Assert.DoesNotContain("Clear filters", all); // a choice of what to show, not a filter
        Assert.DoesNotContain("Filters in use", all);
        var filtered = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/Torrents?CollectionBooks=show&Status=seeding"));
        Assert.Contains("CollectionBooks=show", System.Text.RegularExpressions.Regex.Match(filtered, "href=\"([^\"]*)\"[^>]*>Clear filters").Groups[1].Value);
        Assert.Contains($"(from <a href=\"/torrents/{Hash}\">a collection</a>)", all);
        Assert.Contains(">Thud!</a>", all);
        Assert.DoesNotContain(">Mort</a>", searched); // unticked, also when searching
        Assert.Contains(">Mort</a>", searchedWithBooks);
        Assert.DoesNotContain(">Thud!</a>", searchedWithBooks);
    }

    [Fact]
    public async Task ABooksPage_LinksItsAuthorsToTheListWithTheBooksOfCollectionsShown()
    {
        using var fixture = await FixtureWithCollectionAsync();

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/torrents/{CollectionBookId.For(Hash, 1)}"));

        Assert.Contains("href=\"/Torrents?Author=brandonsanderson&CollectionBooks=show\"", html);
    }

    [Fact]
    public async Task TorrentsList_WithoutCollections_OffersNoCollectionFilter()
    {
        using var fixture = new FetchshelfWebAppFixture();

        Assert.DoesNotContain("CollectionBooks", await fixture.CreateClient().GetStringAsync("/Torrents"));
    }

    private static async Task<string> TokenAsync(HttpClient client) =>
        System.Text.RegularExpressions.Regex.Match(
            await client.GetStringAsync("/torrents"), @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;

    private static async Task SetChoiceAsync(FetchshelfWebAppFixture fixture, string id, bool? choice, int? bookCount = null)
    {
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        var torrent = dbContext.Torrents.Single(t => t.Id == id);
        (torrent.SplitCollection, torrent.CollectionBookCount) = (choice, bookCount);
        await dbContext.SaveChangesAsync();
    }

    [Fact]
    public async Task TorrentsList_OfAnEbook_OffersTheSplitFilterAndSplitCollections()
    {
        using var fixture = SplittingFixture(librarySplits: false);
        await SeedEbookAsync(fixture);

        var html = await fixture.CreateClient().GetStringAsync("/Torrents");

        Assert.Contains("name=\"Split\" aria-label=\"Split choice\"", html);
        Assert.Contains("name=\"splitChoice\"", html);
        Assert.Contains("value=\"setSplitChoice\"", html);
    }

    [Fact]
    public async Task TorrentsList_OfAudiobooksOnly_OffersNoSplitting()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await fixture.CreateClient().GetAsync("/Jobs");
        await OrganizerTestSupport.SeedTorrentAsync(fixture, Hash, OrganizerTestSupport.BuildMetadata("An audiobook"));

        var html = await fixture.CreateClient().GetStringAsync("/Torrents");

        Assert.DoesNotContain("name=\"Split\"", html);
        Assert.DoesNotContain("setSplitChoice", html);
    }

    [Theory]
    [InlineData("own", new[] { "Chosen split", "Chosen whole" })]
    [InlineData("split", new[] { "Chosen split" })]
    [InlineData("whole", new[] { "Chosen whole" })]
    [InlineData("books", new[] { "As its books" })]
    public async Task TorrentsList_SplitFilter_LetsThroughWhatItNames(string value, string[] shown)
    {
        using var fixture = SplittingFixture(librarySplits: false);
        await fixture.CreateClient().GetAsync("/Jobs");
        string[] titles = ["Chosen split", "Chosen whole", "As its books", "Following the library"];
        for (var i = 0; i < titles.Length; i++)
        {
            var metadata = OrganizerTestSupport.BuildMetadata(titles[i]) with { MediaType = Fetchshelf.Core.Metadata.MediaType.ComicBook };
            await OrganizerTestSupport.SeedTorrentAsync(fixture, $"hash{i}", metadata);
        }

        await SetChoiceAsync(fixture, "hash0", true);
        await SetChoiceAsync(fixture, "hash1", false);
        await SetChoiceAsync(fixture, "hash2", null, bookCount: 3);

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/Torrents?Split={value}"));

        foreach (var title in titles)
        {
            Assert.Equal(shown.Contains(title), html.Contains($">{title}</a>", StringComparison.Ordinal));
        }

        Assert.Contains("Split choice", html); // its chip
    }

    [Fact]
    public async Task BulkSplitCollections_StoresTheChoiceOnEachTorrent()
    {
        using var fixture = SplittingFixture(librarySplits: true);
        await SeedEbookAsync(fixture);
        var client = fixture.CreateClient();

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["selectedIds"] = Hash,
            ["action"] = "setSplitChoice",
            ["splitChoice"] = "noSplit",
            ["__RequestVerificationToken"] = await TokenAsync(client),
        });
        (await client.PostAsync("/torrents?handler=Bulk", form)).EnsureSuccessStatusCode();

        using var scope = fixture.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<Fetchshelf.Web.Jobs.BulkOperationQueue>();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (queue.Active().Count > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/torrents"));
        Assert.Contains("Set “Don't split” for", html);
        Assert.False(scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().Torrents.Single().SplitCollection);
    }

    [Fact]
    public async Task BulkSplitCollections_WithoutAChoice_IsRefused()
    {
        using var fixture = SplittingFixture(librarySplits: true);
        await SeedEbookAsync(fixture);
        var client = fixture.CreateClient();

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["selectedIds"] = Hash,
            ["action"] = "setSplitChoice",
            ["splitChoice"] = "sideways",
            ["__RequestVerificationToken"] = await TokenAsync(client),
        });
        var html = await (await client.PostAsync("/torrents?handler=Bulk", form)).Content.ReadAsStringAsync();

        Assert.Contains("Choose how to split first.", html);
        using var scope = fixture.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<Fetchshelf.Web.Jobs.BulkOperationQueue>().Shown(Fetchshelf.Web.Jobs.BulkOperationPage.Torrents));
    }

    [Theory]
    [InlineData(true, false, "Chosen for this torrent; the library splits.")]
    [InlineData(false, true, "Chosen for this torrent; the library doesn't split.")]
    public async Task TorrentPage_SaysWhenTheChoiceIsItsOwn(bool librarySplits, bool choice, string note)
    {
        using var fixture = SplittingFixture(librarySplits);
        await SeedEbookAsync(fixture);
        await SetChoiceAsync(fixture, Hash, choice);

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}"));

        Assert.Contains(note, html);
    }

    [Fact]
    public async Task TorrentPage_FollowingTheLibrary_SaysNothingOfAChoice()
    {
        using var fixture = SplittingFixture(librarySplits: true);
        await SeedEbookAsync(fixture);

        Assert.DoesNotContain("Chosen for this torrent", await fixture.CreateClient().GetStringAsync($"/torrents/{Hash}"));
    }
}
