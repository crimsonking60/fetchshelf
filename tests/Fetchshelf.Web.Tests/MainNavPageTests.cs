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

        var nav = Nav(await fixture.CreateClient().GetStringAsync("/"));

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

        Assert.Equal(["Books", "Series", "Following", "Library check"], Links(Sub(nav)!));
    }
}
