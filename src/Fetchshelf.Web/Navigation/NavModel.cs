namespace Fetchshelf.Web.Navigation;

/// <summary>A count on a navigation entry: what needs a look. <paramref name="Id"/> is the element id the tests and scripts know it by.</summary>
public sealed record NavBadge(string Id, int Count, string Title);

/// <summary>One link in the navigation: a page (as its Razor Pages path), its label and, when something needs attention, a badge.</summary>
public sealed record NavEntry(string Page, string Label, NavBadge? Badge = null);

/// <summary>
/// A section on the top bar: its pages, shown on a second bar while one of them is open. The section's own link opens
/// its first page and carries the sum of its entries' badges.
/// </summary>
/// <param name="AlsoOwns">Folders of pages that belong to the section without an entry of their own, such as a search
/// result's page under Search MAM.</param>
public sealed record NavSection(string Label, IReadOnlyList<NavEntry> Entries, IReadOnlyList<string>? AlsoOwns = null)
{
    public string Page => Entries[0].Page;

    /// <summary>Whether the section has a second bar: more than one page.</summary>
    public bool HasSubmenu => Entries.Count > 1;

    public int BadgeTotal => Entries.Sum(e => e.Badge?.Count ?? 0);

    /// <summary>"Errors: 3", for the tooltip of the section's count.</summary>
    public string BadgeTitle => string.Join(", ", Entries.Where(e => e.Badge is not null).Select(e => $"{e.Label}: {e.Badge!.Count}"));

    /// <summary>Whether <paramref name="currentPage"/> belongs to the section: one of its entries, or a folder it also owns.</summary>
    public bool Owns(string currentPage) =>
        Entries.Any(e => NavModel.IsCurrent(currentPage, e.Page))
        || (AlsoOwns ?? []).Any(folder => currentPage.StartsWith(folder, StringComparison.Ordinal));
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
/// The main navigation: four sections on the top bar (Library, Search MAM, Manage, Insight), and the open section's
/// pages on a second bar under it. Entries that depend on the configuration are added when it has them.
/// </summary>
public sealed record NavModel(IReadOnlyList<NavSection> Sections)
{
    public const string SearchPage = "/Index";

    public static NavModel Build(NavInputs inputs)
    {
        // What is in the library and what is missing from it.
        List<NavEntry> library = [new("/Books/Index", "Books")];
        if (inputs.FollowConfigured)
        {
            library.Add(new("/Following/Index", "Following", Badge("follow-badge", inputs.FollowCount, FindsTitle(inputs.FollowCount))));
        }

        library.Add(new("/Series/Index", "Series"));

        if (inputs.ListsConfigured)
        {
            library.Add(new("/Lists/Index", "Lists"));
        }

        library.Add(new("/LibraryCheck/Index", "Library check", Badge("library-check-badge", inputs.LibraryFindings, "Findings of the last Library check")));

        // The torrents and the work on them.
        List<NavEntry> manage =
        [
            new("/Torrents/Index", "Torrents"),
            new("/Queue/Index", "Queue"),
            new("/Jobs/Index", "Jobs"),
            new("/Errors/Index", "Errors", Badge("error-badge", inputs.ErrorCount, inputs.ErrorDescription)),
            new("/Duplicates/Index", "Duplicates"),
            new("/Config/Index", "Config"),
        ];

        // Looking back.
        List<NavEntry> insight = [];
        if (inputs.HasAccount)
        {
            insight.Add(new("/Account/Index", "Account"));
        }

        insight.Add(new("/Events/Index", "Events"));
        insight.Add(new("/Statistics/Index", "Statistics"));
        if (inputs.SeedingConfigured)
        {
            insight.Add(new("/Unsatisfied/Index", "Unsats burndown"));
        }

        if (inputs.HasAccount)
        {
            insight.Add(new("/MamApi/Index", "MAM API stats"));
        }

        return new NavModel(
        [
            new("Library", library, ["/Shelves/"]),
            new("Search MAM", [new(SearchPage, "Search MAM")], ["/Search/"]),
            new("Manage", manage),
            new("Insight", insight),
        ]);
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

    private static NavBadge? Badge(string id, int count, string title) => count > 0 ? new NavBadge(id, count, title) : null;

    private static string FindsTitle(int count) => $"{count} {(count == 1 ? "find" : "finds")} to look at";
}
