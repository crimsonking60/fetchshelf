namespace Fetchshelf.Web.Pages;

/// <summary>
/// The way out of a list's filters (<c>Shared/_ClearFilters.cshtml</c>): <b>Clear filters</b> while a filter is in use,
/// beside the filters and in the message of a list they leave empty. It keeps the search text, the sort and the page
/// size. In the message, with only a search in use, it is <b>Clear the search</b>.
/// </summary>
/// <param name="Page">The list's page.</param>
/// <param name="Kept">The route values without the filters; empty ones are left out of the link.</param>
/// <param name="FiltersInUse">Whether a filter is in use, not counting the search text.</param>
/// <param name="Searched">Whether a search text is in use.</param>
public sealed record ClearFiltersViewModel(string Page, IReadOnlyDictionary<string, string> Kept, bool FiltersInUse, bool Searched = false)
{
    /// <summary>The search text's name in every list's address.</summary>
    private const string SearchKey = "Q";

    /// <summary>Whether this is the link in the message of an empty list, rather than the one beside the filters.</summary>
    public bool InMessage { get; private init; }

    /// <summary>The link for the message of an empty list.</summary>
    public ClearFiltersViewModel ForMessage() => this with { InMessage = true };

    /// <summary>Whether the list is narrowed at all, by a filter or a search, so an empty one is empty because of it.</summary>
    public bool Narrowed => FiltersInUse || Searched;

    public bool IsShown => FiltersInUse || (InMessage && Searched);

    public string Id => InMessage ? "empty-clear-filters" : "clear-filters";

    public string Text => FiltersInUse ? "Clear filters" : "Clear the search";

    /// <summary>The link's route values; a fresh dictionary each time, since a link's tag helper adds to it.</summary>
    public Dictionary<string, string> RouteValues() =>
        Kept.Where(pair => pair.Value.Length > 0 && (FiltersInUse || pair.Key != SearchKey)).ToDictionary(pair => pair.Key, pair => pair.Value);

    /// <summary><paramref name="values"/> without the <paramref name="filters"/>, for <see cref="Kept"/>.</summary>
    public static Dictionary<string, string> Without(IReadOnlyDictionary<string, string> values, params string[] filters) =>
        values.Where(pair => !filters.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);
}
