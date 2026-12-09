using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Web.Navigation;

/// <summary>A count on a navigation entry: what needs a look. <paramref name="Id"/> is the element id the tests and scripts know it by.</summary>
public sealed record NavBadge(string Id, int Count, string Title);

/// <summary>One link in the navigation: a page (as its Razor Pages path), its label and, when something needs attention, a badge.</summary>
public sealed record NavEntry(string Page, string Label, NavBadge? Badge = null)
{
    /// <summary>The page's key in `menu` and `home_page` (<see cref="MenuPageKeys"/>).</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>The page's address, which `/` redirects to when it is the home page.</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>
    /// Folders of pages that belong to the entry without an entry of their own, such as a search result's page under
    /// Search MAM; they go where the entry goes.
    /// </summary>
    public IReadOnlyList<string> AlsoOwns { get; init; } = [];

    /// <summary>Whether <paramref name="currentPage"/> belongs to the entry: its own folder, or one it also owns.</summary>
    public bool Owns(string currentPage) =>
        NavModel.IsCurrent(currentPage, Page) || AlsoOwns.Any(folder => currentPage.StartsWith(folder, StringComparison.Ordinal));
}

/// <summary>
/// A section on the top bar: its pages, shown on a second bar while one of them is open. The section's own link opens
/// its first page and carries the sum of its entries' badges.
/// </summary>
public sealed record NavSection(string Label, IReadOnlyList<NavEntry> Entries)
{
    public string Page => Entries[0].Page;

    /// <summary>Whether the section has a second bar: more than one page.</summary>
    public bool HasSubmenu => Entries.Count > 1;

    public int BadgeTotal => Entries.Sum(e => e.Badge?.Count ?? 0);

    /// <summary>"Errors: 3", for the tooltip of the section's count.</summary>
    public string BadgeTitle => string.Join(", ", Entries.Where(e => e.Badge is not null).Select(e => $"{e.Label}: {e.Badge!.Count}"));

    /// <summary>Whether <paramref name="currentPage"/> belongs to the section: to one of its entries.</summary>
    public bool Owns(string currentPage) => Entries.Any(e => e.Owns(currentPage));
}

/// <summary>What the navigation needs to know to decide on its entries and badges; every value is already read.</summary>
/// <param name="HasAccount">There is a MAM account to read, so the Account page has something to show.</param>
/// <param name="FollowConfigured">There is a <c>[follow]</c> section.</param>
/// <param name="ListsConfigured">
/// At least one list (Hardcover, file or bookmarks) is in config.toml or set on the Lists page, or MAM is set up, so one
/// can be added there.
/// </param>
/// <param name="ErrorCount">Failing jobs and new errors; the Errors badge.</param>
/// <param name="ErrorDescription">The Errors badge's tooltip.</param>
/// <param name="FollowCount">Finds waiting to be looked at; the Following badge.</param>
/// <param name="LibraryFindings">Findings of the last Library check; the Library check badge.</param>
/// <param name="SeedingConfigured">There is a <c>[seeding]</c> section.</param>
public sealed record NavInputs(
    bool HasAccount, bool FollowConfigured, bool ListsConfigured, int ErrorCount, string ErrorDescription, int FollowCount, int LibraryFindings,
    bool SeedingConfigured = false);

/// <summary>
/// The main navigation: the sections on the top bar, and the open section's pages on a second bar under it, as `menu`
/// sets them (<see cref="DefaultMenu"/> without it), with the pages it leaves out in a last section, Others. Entries that
/// depend on the configuration are shown when it has them. <see cref="HomeUrl"/> is where `/` leads.
/// </summary>
public sealed record NavModel(IReadOnlyList<NavSection> Sections, string HomeUrl)
{
    public const string SearchPage = "/Index";

    /// <summary>The menu without `menu`: Library, Search MAM, Manage and Insight.</summary>
    public static IReadOnlyList<MenuItem> DefaultMenu { get; } =
    [
        new MenuSection("Library", Pages(MenuPageKeys.Books, MenuPageKeys.Following, MenuPageKeys.Series, MenuPageKeys.Lists, MenuPageKeys.LibraryCheck)),
        new MenuPage(MenuPageKeys.Search),
        new MenuSection("Manage", Pages(MenuPageKeys.Torrents, MenuPageKeys.Queue, MenuPageKeys.Jobs, MenuPageKeys.Errors, MenuPageKeys.Duplicates, MenuPageKeys.Config)),
        new MenuSection("Insight", Pages(MenuPageKeys.Account, MenuPageKeys.Events, MenuPageKeys.Statistics, MenuPageKeys.Unsatisfied, MenuPageKeys.MamApi)),
    ];

    /// <param name="inputs">What is configured, and the badges' counts.</param>
    /// <param name="menu">`menu`; null for <see cref="DefaultMenu"/>.</param>
    /// <param name="homePage">`home_page`; null, or a page not shown, for the menu's first page.</param>
    public static NavModel Build(NavInputs inputs, IReadOnlyList<MenuItem>? menu = null, string? homePage = null)
    {
        var shown = ShownPages(inputs).ToDictionary(e => e.Key, StringComparer.Ordinal);
        NavEntry? Entry(MenuPage page) =>
            shown.TryGetValue(page.Key, out var entry) ? entry with { Label = page.Label ?? entry.Label } : null;

        var sections = new List<NavSection>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in menu ?? DefaultMenu)
        {
            switch (item)
            {
                case MenuPage page:
                    listed.Add(page.Key);
                    if (Entry(page) is { } alone)
                    {
                        sections.Add(new NavSection(alone.Label, [alone]));
                    }

                    break;
                case MenuSection section:
                    listed.UnionWith(section.Pages.Select(p => p.Key));
                    var entries = section.Pages.Select(Entry).OfType<NavEntry>().ToList();
                    if (entries.Count > 0)
                    {
                        sections.Add(new NavSection(section.Name, entries));
                    }

                    break;
            }
        }

        // Every page stays reachable: what menu leaves out goes last, in the pages' own order.
        var others = shown.Values.Where(e => !listed.Contains(e.Key)).ToList();
        if (others.Count > 0)
        {
            sections.Add(new NavSection(MenuPageKeys.OthersSection, others));
        }

        var home = homePage is not null && shown.TryGetValue(homePage, out var chosen)
            ? chosen
            : sections.SelectMany(s => s.Entries).First();
        return new NavModel(sections, home.Url);
    }

    /// <summary>The section <paramref name="currentPage"/> belongs to; null for a page in none, such as the login page.</summary>
    public NavSection? CurrentSection(string currentPage) => Sections.FirstOrDefault(s => s.Owns(currentPage));

    /// <summary>
    /// Whether <paramref name="currentPage"/> (a Razor Pages path such as "/Torrents/Detail") belongs to the entry for
    /// <paramref name="navPage"/>. Search lives at "/Index"; every other entry owns the folder it points into, so
    /// the Torrents entry stays lit on a torrent's own page.
    /// </summary>
    public static bool IsCurrent(string currentPage, string navPage) =>
        navPage == SearchPage
            ? currentPage == SearchPage
            : currentPage.StartsWith(navPage[..(navPage.LastIndexOf('/') + 1)], StringComparison.Ordinal);

    /// <summary>
    /// Every page that this configuration shows, in the order of <see cref="MenuPageKeys.All"/>, under its own label and
    /// with its badge. A test checks that the two lists match.
    /// </summary>
    public static IEnumerable<NavEntry> ShownPages(NavInputs inputs)
    {
        yield return Page(MenuPageKeys.Books, "/Books/Index", "Books") with { AlsoOwns = ["/Shelves/"] };
        if (inputs.FollowConfigured)
        {
            yield return Page(MenuPageKeys.Following, "/Following/Index", "Following", Badge("follow-badge", inputs.FollowCount, FindsTitle(inputs.FollowCount)));
        }

        yield return Page(MenuPageKeys.Series, "/Series/Index", "Series");
        if (inputs.ListsConfigured)
        {
            yield return Page(MenuPageKeys.Lists, "/Lists/Index", "Lists");
        }

        yield return Page(MenuPageKeys.LibraryCheck, "/LibraryCheck/Index", "Library check", Badge("library-check-badge", inputs.LibraryFindings, "Findings of the last Library check"));
        yield return new NavEntry(SearchPage, "Search MAM") { Key = MenuPageKeys.Search, Url = "/search", AlsoOwns = ["/Search/"] };
        yield return Page(MenuPageKeys.Torrents, "/Torrents/Index", "Torrents");
        yield return Page(MenuPageKeys.Queue, "/Queue/Index", "Queue");
        yield return Page(MenuPageKeys.Jobs, "/Jobs/Index", "Jobs");
        yield return Page(MenuPageKeys.Errors, "/Errors/Index", "Errors", Badge("error-badge", inputs.ErrorCount, inputs.ErrorDescription));
        yield return Page(MenuPageKeys.Duplicates, "/Duplicates/Index", "Duplicates");
        yield return Page(MenuPageKeys.Config, "/Config/Index", "Config");
        if (inputs.HasAccount)
        {
            yield return Page(MenuPageKeys.Account, "/Account/Index", "Account");
        }

        yield return Page(MenuPageKeys.Events, "/Events/Index", "Events");
        yield return Page(MenuPageKeys.Statistics, "/Statistics/Index", "Statistics");
        if (inputs.SeedingConfigured)
        {
            yield return Page(MenuPageKeys.Unsatisfied, "/Unsatisfied/Index", "Unsats burndown");
        }

        if (inputs.HasAccount)
        {
            yield return Page(MenuPageKeys.MamApi, "/MamApi/Index", "MAM API stats");
        }
    }

    /// <summary>A page in its folder: its address is the folder's, as "/torrents" for "/Torrents/Index".</summary>
    private static NavEntry Page(string key, string page, string label, NavBadge? badge = null) =>
        new(page, label, badge) { Key = key, Url = page[..page.LastIndexOf('/')].ToLowerInvariant() };

    private static MenuPage[] Pages(params string[] keys) => keys.Select(key => new MenuPage(key)).ToArray();

    private static NavBadge? Badge(string id, int count, string title) => count > 0 ? new NavBadge(id, count, title) : null;

    private static string FindsTitle(int count) => $"{count} {(count == 1 ? "find" : "finds")} to look at";
}
