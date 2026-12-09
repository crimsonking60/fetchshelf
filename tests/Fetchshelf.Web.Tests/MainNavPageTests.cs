using System.Text.RegularExpressions;

namespace Fetchshelf.Web.Tests;

public class MainNavPageTests
{
    private static string Nav(string html)
    {
        var start = html.IndexOf("<nav id=\"site-nav\" class=\"site-nav\"", StringComparison.Ordinal);
        return html[start..html.IndexOf("</nav>", start, StringComparison.Ordinal)];
    }

    private static string Top(string nav) => Regex.Match(nav, "<div class=\"nav-top\">.*?<details", RegexOptions.Singleline).Value;

    private static string? Sub(string nav) =>
        Regex.Match(nav, "<div class=\"nav-sub\"[^>]*>.*?</div>", RegexOptions.Singleline) is { Success: true } m ? m.Value : null;

    private static string[] Links(string bar) =>
        Regex.Matches(bar, "<a [^>]*>([^<]+)").Select(m => m.Groups[1].Value.Trim()).ToArray();

    [Fact]
    public async Task EveryPage_HasTheFourSectionsOnTheTopBar_ThenTheThemeMenu()
    {
        using var fixture = new FetchshelfWebAppFixture();

        var nav = Nav(await fixture.CreateClient().GetStringAsync("/Jobs"));

        Assert.Equal(["Library", "Search MAM", "Manage", "Insight"], Links(Top(nav)).Where(l => l.Length > 0).ToArray());
        Assert.Contains("href=\"/Books\" class=\"nav-section\">Library", nav);
        Assert.Contains("href=\"/Torrents\" class=\"nav-section\" aria-current=\"true\">Manage", nav);
        Assert.True(nav.IndexOf(">Insight", StringComparison.Ordinal) < nav.IndexOf("theme-menu", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APageOfASection_ShowsTheSectionsPagesUnderTheTopBar_WithItselfLit()
    {
        using var fixture = new FetchshelfWebAppFixture();

        var nav = Nav(await fixture.CreateClient().GetStringAsync("/Jobs"));

        var sub = Sub(nav);
        Assert.NotNull(sub);
        Assert.Contains("aria-label=\"Manage\"", sub);
        Assert.Equal(["Torrents", "Queue", "Jobs", "Errors", "Duplicates", "Config"], Links(sub));
        Assert.Matches("<a [^>]*aria-current=\"page\"[^>]*>Jobs</a>", sub);
    }

    [Fact]
    public async Task TheSearchPage_HasNoSecondBar()
    {
        using var fixture = new FetchshelfWebAppFixture();

        var nav = Nav(await fixture.CreateClient().GetStringAsync("/search"));

        Assert.Null(Sub(nav));
        Assert.Contains("class=\"nav-section\" aria-current=\"page\">Search MAM", nav);
    }

    [Fact]
    public async Task AnInsightPage_LightsInsight_AndListsItsPages()
    {
        using var fixture = new FetchshelfWebAppFixture();

        var nav = Nav(await fixture.CreateClient().GetStringAsync("/Statistics"));

        Assert.Contains("aria-current=\"true\">Insight", nav);
        Assert.Equal(["Events", "Statistics"], Links(Sub(nav)!));
        Assert.Matches("<a [^>]*aria-current=\"page\"[^>]*>Statistics</a>", nav);
    }

    [Fact]
    public async Task WithAFollowSection_FollowingIsAmongTheLibraryPages()
    {
        using var fixture = new FetchshelfWebAppFixture("""
            mam_id = ""

            [follow]
            category = "audiobooks"

            [[follow.grab]]
            cost = "free"
            """);

        var nav = Nav(await fixture.CreateClient().GetStringAsync("/Books"));

        Assert.Equal(["Books", "Following", "Series", "Library check"], Links(Sub(nav)!));
    }

    [Theory]
    [InlineData("/", "/books")]
    [InlineData("/?Q=leviathan&Lang=1", "/search?Q=leviathan&Lang=1")]
    public async Task TheHomePage_IsTheBooksPage_AndAnOldLinkToASearchStillReachesIt(string url, string expected)
    {
        using var fixture = new FetchshelfWebAppFixture();

        var response = await fixture.CreateNoRedirectClient().GetAsync(url);

        Assert.Equal(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task TheBrand_LinksHome_AndSearchMamToTheSearchPage()
    {
        using var fixture = new FetchshelfWebAppFixture();

        var html = await fixture.CreateClient().GetStringAsync("/Books");

        Assert.Contains("<h1 class=\"brand\">\n            <a href=\"/\">", html.Replace("\r\n", "\n"));
        Assert.Contains("href=\"/search\" class=\"nav-section\">Search MAM", html);
    }

    private const string CustomMenu = """
        mam_id = ""
        menu = [
          { page = "search", label = "Search" },
          { section = "Shelf", pages = ["books", { page = "series", label = "All series" }] },
          "jobs",
        ]
        """;

    [Fact]
    public async Task ACustomMenu_IsShownInItsOrder_WithOthersLast()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: CustomMenu);

        var nav = Nav(await fixture.CreateClient().GetStringAsync("/Series"));

        Assert.Equal(["Search", "Shelf", "Jobs", "Others"], Links(Top(nav)).Where(l => l.Length > 0).ToArray());
        Assert.Equal(["Books", "All series"], Links(Sub(nav)!));
        Assert.Matches("<a [^>]*aria-current=\"page\"[^>]*>All series</a>", Sub(nav)!);
        Assert.Contains("href=\"/LibraryCheck\" class=\"nav-section\">Others", nav);
    }

    [Fact]
    public async Task APageInOthers_ShowsOthersSecondBar()
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: CustomMenu);

        var nav = Nav(await fixture.CreateClient().GetStringAsync("/Config"));

        Assert.Contains("aria-label=\"Others\"", Sub(nav)!);
        Assert.Equal(["Library check", "Torrents", "Queue", "Errors", "Duplicates", "Config", "Events", "Statistics"], Links(Sub(nav)!));
    }

    [Theory]
    [InlineData("mam_id = \"\"\n", "/", "/books")]
    [InlineData(CustomMenu, "/", "/search")]
    [InlineData(CustomMenu + "\nhome_page = \"jobs\"\n", "/", "/jobs")]
    [InlineData("mam_id = \"\"\nhome_page = \"duplicates\"\n", "/", "/duplicates")]
    [InlineData("mam_id = \"\"\nhome_page = \"following\"\n", "/", "/books")]
    [InlineData("mam_id = \"\"\nhome_page = \"jobs\"\n", "/?Q=tide", "/search?Q=tide")]
    public async Task TheHomePage_IsHomePage_ElseTheMenusFirstPage_AndAnOldSearchLinkStillSearches(string toml, string path, string expected)
    {
        using var fixture = new FetchshelfWebAppFixture(configToml: toml);

        var response = await fixture.CreateNoRedirectClient().GetAsync(path);

        Assert.Equal(System.Net.HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expected, response.Headers.Location!.OriginalString);
    }
}
