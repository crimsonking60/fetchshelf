using Fetchshelf.Web.Navigation;

namespace Fetchshelf.Web.Tests;

public class NavModelTests
{
    private static NavInputs Inputs(
        bool account = false, bool follow = false, bool lists = false, int errors = 0, int followCount = 0, int findings = 0, bool seeding = false) =>
        new(account, follow, lists, errors, errors == 0 ? "" : $"{errors} new errors", followCount, findings, seeding);

    private static string[] Labels(IEnumerable<NavEntry> entries) => entries.Select(e => e.Label).ToArray();

    private static NavSection Section(NavModel model, string label) => model.Sections.Single(s => s.Label == label);

    [Fact]
    public void Build_NothingOptionalConfigured_HasTheFourSectionsAndTheirPages()
    {
        var model = NavModel.Build(Inputs());

        Assert.Equal(["Library", "Search MAM", "Manage", "Insight"], model.Sections.Select(s => s.Label).ToArray());
        Assert.Equal(["Books", "Series", "Library check"], Labels(Section(model, "Library").Entries));
        Assert.Equal(["Search MAM"], Labels(Section(model, "Search MAM").Entries));
        Assert.Equal(["Torrents", "Queue", "Jobs", "Errors", "Duplicates", "Config"], Labels(Section(model, "Manage").Entries));
        Assert.Equal(["Events", "Statistics"], Labels(Section(model, "Insight").Entries));
    }

    [Fact]
    public void Build_Everything_AddsTheConfiguredEntriesInTheirPlaces()
    {
        var model = NavModel.Build(Inputs(account: true, follow: true, lists: true, findings: 4, seeding: true));

        Assert.Equal(["Books", "Following", "Series", "Lists", "Library check"], Labels(Section(model, "Library").Entries));
        Assert.Equal(["Account", "Events", "Statistics", "Unsats burndown", "MAM API stats"], Labels(Section(model, "Insight").Entries));
    }

    [Theory]
    [InlineData(false, "/Events/Index")]
    [InlineData(true, "/Account/Index")]
    public void ASectionsLink_OpensItsFirstPage(bool account, string expected) =>
        Assert.Equal(expected, Section(NavModel.Build(Inputs(account: account)), "Insight").Page);

    [Fact]
    public void Build_BadgesAppearOnlyWithSomethingToCount_AndASectionCarriesTheirSum()
    {
        var quiet = NavModel.Build(Inputs(follow: true));
        var busy = NavModel.Build(Inputs(follow: true, errors: 3, followCount: 2, findings: 5));

        Assert.All(quiet.Sections.SelectMany(s => s.Entries), e => Assert.Null(e.Badge));
        Assert.Equal("error-badge", Section(busy, "Manage").Entries.Single(e => e.Label == "Errors").Badge!.Id);
        Assert.Equal("2 finds to look at", Section(busy, "Library").Entries.Single(e => e.Label == "Following").Badge!.Title);
        Assert.Equal(7, Section(busy, "Library").BadgeTotal);
        Assert.Equal("Following: 2, Library check: 5", Section(busy, "Library").BadgeTitle);
        Assert.Equal(3, Section(busy, "Manage").BadgeTotal);
        Assert.Equal(0, Section(busy, "Insight").BadgeTotal);
    }

    [Theory]
    [InlineData("/Torrents/Detail", "Manage")]
    [InlineData("/Config/Index", "Manage")]
    [InlineData("/Index", "Search MAM")]
    [InlineData("/Search/Detail", "Search MAM")]
    [InlineData("/Shelves/Edit", "Library")]
    [InlineData("/Following/Detail", "Library")]
    [InlineData("/Statistics/Index", "Insight")]
    [InlineData("/Login/Index", null)]
    public void CurrentSection_IsTheSectionOwningThePage(string page, string? expected) =>
        Assert.Equal(expected, NavModel.Build(Inputs(follow: true)).CurrentSection(page)?.Label);

    [Theory]
    [InlineData("/Torrents/Detail", "/Torrents/Index", true)]
    [InlineData("/Torrents/Index", "/Torrents/Index", true)]
    [InlineData("/Index", "/Index", true)]
    [InlineData("/Search/Detail", "/Index", false)]
    [InlineData("/Series/Index", "/Torrents/Index", false)]
    public void IsCurrent_AnEntryOwnsItsFolder_AndSearchOnlyItself(string current, string entry, bool expected) =>
        Assert.Equal(expected, NavModel.IsCurrent(current, entry));
}
