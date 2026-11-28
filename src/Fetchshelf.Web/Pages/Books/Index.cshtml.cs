using System.Globalization;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Fetchshelf.Web.Pages.Books;

/// <summary>
/// The Books page: every linked book, audiobooks included, to find one and open it in the app that plays or shows it
/// best. Browses by recently added, author, series, list or library, or searches; filters by format.
/// </summary>
public class IndexModel(BookCatalogCache catalogCache, FetchshelfSettings settings) : PageModel
{
    public const string ViewAuthors = "authors";
    public const string ViewSeries = "series";
    public const string ViewLists = "lists";
    public const string ViewLibraries = "libraries";

    /// <summary>The views, Lists only when a list is configured.</summary>
    public IReadOnlyList<(string Value, string Label)> Views =>
        HasLists
            ? [("", "Recently added"), (ViewAuthors, "Authors"), (ViewSeries, "Series"), (ViewLists, "Lists"), (ViewLibraries, "Libraries")]
            : [("", "Recently added"), (ViewAuthors, "Authors"), (ViewSeries, "Series"), (ViewLibraries, "Libraries")];

    /// <summary>Whether a `[[hardcover_list]]`, `[[file_list]]` or `[[bookmarks_list]]` is configured, which shows the Lists view.</summary>
    public bool HasLists => ListDefinition.AllOf(settings).Count > 0;

    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    /// <summary>
    /// Empty for recently added, or <see cref="ViewAuthors"/>, <see cref="ViewSeries"/>, <see cref="ViewLists"/>,
    /// <see cref="ViewLibraries"/>.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public string? View { get; set; }

    /// <summary>An author whose books are shown.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Author { get; set; }

    /// <summary>A series whose books are shown.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Series { get; set; }

    /// <summary>A list whose books are shown, by its id, in the list's order.</summary>
    [BindProperty(SupportsGet = true)]
    public string? List { get; set; }

    /// <summary>A library whose books are shown, by its index in the configuration.</summary>
    [BindProperty(SupportsGet = true)]
    public int? Library { get; set; }

    /// <summary>Empty for all, or a media type by its name, such as "Ebook" or "ComicBook".</summary>
    [BindProperty(SupportsGet = true)]
    public string? MediaType { get; set; }

    /// <summary>
    /// The filter before it was by media type: "audiobooks" or "ebooks". An address that still has it, such as a
    /// bookmark, shows audiobooks or ebooks.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public string? Format { get; set; }

    /// <summary>The media types the library has, in MAM's order, with their labels: the media type filter's choices.</summary>
    public IReadOnlyList<(string Value, string Label)> MediaTypeOptions { get; private set; } = [];

    /// <summary>A genre by MAM's id, or <see cref="GenreFilters.NoGenre"/>. Used only with `genres = true`.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Genre { get; set; }

    /// <summary><c>Fiction</c>, <c>Nonfiction</c> or <see cref="GenreFilters.Neither"/>. Used only with `genres = true`.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Fiction { get; set; }

    /// <summary>Whether `genres = true`, which shows the Genre and Fiction filters.</summary>
    public bool GenresOn => settings.Genres;

    /// <summary>The Genre filter's choices: the genres among the library's books, by MAM's names, and No genre.</summary>
    public IReadOnlyList<(string Value, string Label)> GenreOptions { get; private set; } = [];

    /// <summary>The Fiction filter's choices: Neither only when a book has neither main category.</summary>
    public IReadOnlyList<(string Value, string Label)> FictionOptions { get; private set; } = GenreFilters.FictionOptions;

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    /// <summary>The Series view's <see cref="ShowSingles"/>: series with one book are listed too; hidden otherwise.</summary>
    public const string ShowSingles = "show";

    /// <summary>The Series view's <see cref="SortBySize"/>: the series with the most books first; A-Z otherwise.</summary>
    public const string SortBySize = "size";

    /// <summary>On the Series view, <see cref="ShowSingles"/> to list the series with one book as well.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Singles { get; set; }

    /// <summary>On the Series view, <see cref="SortBySize"/> for the series with the most books first.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Sort { get; set; }

    /// <summary>On the Series view, how many series with one book are hidden; 0 when they are shown, or there are none.</summary>
    public int SinglesHidden { get; private set; }

    [BindProperty(SupportsGet = true)]
    public int PageSize { get; set; } = Paging.DefaultPageSize;

    /// <summary>What the page shows below the toolbar: a heading for a narrowed list, else null.</summary>
    public string? Heading { get; private set; }

    /// <summary>The books on this page, when it shows books.</summary>
    public IReadOnlyList<BookCardViewModel>? Books { get; private set; }

    /// <summary>The authors, series or libraries on this page, when it shows one of those lists.</summary>
    public IReadOnlyList<BookGroupLink>? Groups { get; private set; }

    /// <summary>How many authors and series a search shows above its books, the best matches; a link opens them all.</summary>
    public const int SearchGroupsShown = 8;

    /// <summary>In a search: the best-matching authors, at most <see cref="SearchGroupsShown"/>.</summary>
    public IReadOnlyList<BookGroupLink>? MatchedAuthors { get; private set; }

    /// <summary>In a search: how many authors match in all.</summary>
    public int MatchedAuthorsTotal { get; private set; }

    /// <summary>In a search: the best-matching series, at most <see cref="SearchGroupsShown"/>.</summary>
    public IReadOnlyList<BookGroupLink>? MatchedSeries { get; private set; }

    /// <summary>In a search: how many series match in all.</summary>
    public int MatchedSeriesTotal { get; private set; }

    /// <summary>Whether the page shows a search's authors, series and books.</summary>
    public bool IsSearch => MatchedAuthors is not null;

    /// <summary>
    /// Whether the search box filters the list shown, on the Authors, Series and Lists views, rather than searching
    /// the library; it then updates the list while typing.
    /// </summary>
    public bool FiltersList =>
        string.IsNullOrEmpty(Author) && string.IsNullOrEmpty(Series) && string.IsNullOrEmpty(List) && Library is null
        && View is ViewAuthors or ViewSeries or ViewLists;

    /// <summary>The search box's placeholder: what it does on this view.</summary>
    public string SearchPlaceholder =>
        !FiltersList ? "Search authors, series and titles"
        : View switch { ViewAuthors => "Filter authors", ViewSeries => "Filter series", _ => "Filter lists" };

    /// <summary>The Authors or Series view filtered by this search: where a search's "all" link goes.</summary>
    public Dictionary<string, string> FilteredListRoute(string view)
    {
        var route = RouteFor(nameof(View), view);
        route[nameof(Q)] = Q?.Trim() ?? string.Empty;
        if (view == ViewSeries)
        {
            route[nameof(Singles)] = ShowSingles;
        }

        return route;
    }

    /// <summary>The series shown, for the link to its row on the Series page.</summary>
    public string? SeriesShown { get; private set; }

    /// <summary>The list shown, by its id, for the link to its own page.</summary>
    public string? ListShown { get; private set; }

    /// <summary>Whether the library has any book at all, before the search and filter.</summary>
    public bool LibraryEmpty { get; private set; }

    public int TotalCount { get; private set; }

    public int TotalPages { get; private set; } = 1;

    public int ShownCount => Books?.Count ?? Groups?.Count ?? 0;

    /// <summary>The media type chosen; null for all, or a name that isn't one.</summary>
    public Fetchshelf.Core.Metadata.MediaType? ChosenMediaType =>
        Enum.TryParse<Fetchshelf.Core.Metadata.MediaType>(MediaType, ignoreCase: true, out var mediaType) && Enum.IsDefined(mediaType) && !int.TryParse(MediaType, out _)
            ? mediaType
            : null;

    /// <summary>The address's values without the page number: what every link on the page keeps.</summary>
    public Dictionary<string, string> RouteValues =>
        new Dictionary<string, string>
        {
            [nameof(Q)] = Q ?? string.Empty,
            [nameof(View)] = View ?? string.Empty,
            [nameof(Author)] = Author ?? string.Empty,
            [nameof(Series)] = Series ?? string.Empty,
            [nameof(List)] = List ?? string.Empty,
            [nameof(Library)] = Library?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            [nameof(MediaType)] = MediaType ?? string.Empty,
            [nameof(Genre)] = GenresOn ? Genre ?? string.Empty : string.Empty,
            [nameof(Fiction)] = GenresOn ? Fiction ?? string.Empty : string.Empty,
            [nameof(Singles)] = View == ViewSeries ? Singles ?? string.Empty : string.Empty,
            [nameof(Sort)] = View == ViewSeries ? Sort ?? string.Empty : string.Empty,
            [nameof(PageSize)] = PageSize.ToString(CultureInfo.InvariantCulture),
        }
            .Where(pair => pair.Value.Length > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value);

    /// <summary>Whether the media type, fiction or genre filter is in use.</summary>
    public bool HasFilters =>
        !string.IsNullOrEmpty(MediaType) || (GenresOn && (!string.IsNullOrEmpty(Genre) || !string.IsNullOrEmpty(Fiction)));

    /// <summary>The address without the media type, fiction and genre filters: what is shown and the search stay.</summary>
    public Dictionary<string, string> WithoutFilters =>
        RouteValues.Where(pair => pair.Key is not (nameof(MediaType) or nameof(Genre) or nameof(Fiction))).ToDictionary(pair => pair.Key, pair => pair.Value);

    /// <summary>What is shown (a view, an author, a series or a library), for the filter form to keep when a filter changes.</summary>
    public IEnumerable<(string Name, string Value)> ShownRouteValues =>
        RouteValues.Where(pair => pair.Key is nameof(View) or nameof(Author) or nameof(Series) or nameof(List) or nameof(Library) or nameof(Singles) or nameof(Sort))
            .Select(pair => (pair.Key, pair.Value));

    /// <summary>The Series view's address with <paramref name="key"/> set to <paramref name="value"/>, or left out when empty, from the first page.</summary>
    public Dictionary<string, string> SeriesViewWith(string key, string value)
    {
        var route = new Dictionary<string, string>(RouteValues);
        route.Remove(key);
        if (value.Length > 0)
        {
            route[key] = value;
        }

        return route;
    }

    /// <summary>The route values for another view or list, keeping the media type, genre and fiction filters and the page size.</summary>
    public Dictionary<string, string> RouteFor(string key, string value)
    {
        var route = new Dictionary<string, string> { [nameof(PageSize)] = PageSize.ToString(CultureInfo.InvariantCulture) };
        if (!string.IsNullOrEmpty(MediaType))
        {
            route[nameof(MediaType)] = MediaType;
        }

        if (GenresOn && !string.IsNullOrEmpty(Genre))
        {
            route[nameof(Genre)] = Genre;
        }

        if (GenresOn && !string.IsNullOrEmpty(Fiction))
        {
            route[nameof(Fiction)] = Fiction;
        }

        if (value.Length > 0)
        {
            route[key] = value;
        }

        return route;
    }

    public PagerViewModel Pager => new("/Books/Index", RouteValues, PageNumber, TotalPages, ShownCount, TotalCount, PageSize, "books-pager", "Book pages");

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        PageSize = PageSizeCookie.Apply(HttpContext, "books", PageSize);
        var all = await catalogCache.GetAsync(cancellationToken);
        LibraryEmpty = all.Books.Count == 0;
        if (string.IsNullOrEmpty(MediaType) && Format is "audiobooks" or "ebooks")
        {
            MediaType = Format == "audiobooks" ? nameof(Fetchshelf.Core.Metadata.MediaType.Audiobook) : nameof(Fetchshelf.Core.Metadata.MediaType.Ebook);
        }

        MediaTypeOptions = all.Books.Select(book => book.MediaType).Distinct().Order()
            .Select(mediaType => (mediaType.ToString(), MediaTypeLabels.Of(mediaType))).ToList();
        var catalog = ChosenMediaType is { } chosen ? all.Narrow(book => book.MediaType == chosen) : all;
        if (GenresOn)
        {
            GenreOptions = GenreFilters.Options(all.Books.SelectMany(book => book.GenreCategories).Distinct(), Genre);
            FictionOptions = GenreFilters.FictionChoices(all.Books.Any(book => book.FictionCategory is null), Fiction);
            if (!string.IsNullOrEmpty(Genre) || !string.IsNullOrEmpty(Fiction))
            {
                catalog = catalog.Narrow(book => GenreFilters.Matches(book.GenreCategories, book.FictionCategory, Genre, Fiction));
            }
        }

        var query = Q?.Trim() ?? string.Empty;
        if (query.Length > 0 && !FiltersList)
        {
            Heading = $"Search: {query}";
            var authors = catalog.SearchAuthors(query);
            MatchedAuthorsTotal = authors.Count;
            MatchedAuthors = authors.Take(SearchGroupsShown).Select(group => new BookGroupLink(group.Name, group.BookCount, RouteFor(nameof(Author), group.Name))).ToList();
            var series = catalog.SearchSeries(query);
            MatchedSeriesTotal = series.Count;
            MatchedSeries = series.Take(SearchGroupsShown).Select(group => new BookGroupLink(group.Name, group.BookCount, RouteFor(nameof(Series), group.Name))).ToList();
            ShowBooks(catalog.SearchTitles(query));
        }
        else if (!string.IsNullOrEmpty(Author))
        {
            Heading = Author;
            ShowBooks(catalog.ByAuthor(Author));
        }
        else if (!string.IsNullOrEmpty(Series))
        {
            Heading = Series;
            SeriesShown = Series;
            ShowBooks(catalog.BySeries(Series), Series);
        }
        else if (!string.IsNullOrEmpty(List))
        {
            Heading = all.FindList(List)?.Name ?? "List";
            ListShown = List;
            ShowBooks(catalog.ByList(List));
        }
        else if (Library is { } index)
        {
            Heading = all.Libraries.FirstOrDefault(library => library.Index == index)?.Name ?? "Library";
            ShowBooks(catalog.ByLibrary(index));
        }
        else if (View == ViewAuthors)
        {
            var authors = query.Length > 0 ? catalog.FilterAuthors(query) : catalog.Authors();
            ShowGroups(authors.Select(group => new BookGroupLink(group.Name, group.BookCount, RouteFor(nameof(Author), group.Name))).ToList());
        }
        else if (View == ViewSeries)
        {
            // Hundreds of series with one book (a later book of a series, or a book of a collection) would bury the rest.
            // A series looked for by name is shown even with one book.
            var series = query.Length > 0 ? catalog.FilterSeries(query) : catalog.Series();
            IEnumerable<CatalogGroup> shown = series;
            if (Singles != ShowSingles && query.Length == 0)
            {
                SinglesHidden = series.Count(group => group.BookCount == 1);
                shown = series.Where(group => group.BookCount > 1);
            }

            if (Sort == SortBySize)
            {
                shown = shown.OrderByDescending(group => group.BookCount); // stable: A-Z among the same number
            }

            ShowGroups(shown.Select(group => new BookGroupLink(group.Name, group.BookCount, RouteFor(nameof(Series), group.Name))).ToList());
        }
        else if (View == ViewLists)
        {
            // In configuration order, as the Lists page has them; counted in books, a book with both formats once.
            var words = CatalogSearch.Words(query);
            ShowGroups(catalog.Lists
                .Where(list => query.Length == 0 || CatalogSearch.Matches(list.Name, words))
                .Select(list => new BookGroupLink(
                    list.Name, list.BooksInLibrary, RouteFor(nameof(List), list.Id), $"{list.BooksInLibrary} of {list.ItemCount} {(list.ItemCount == 1 ? "book" : "books")} in the library"))
                .ToList());
        }
        else if (View == ViewLibraries)
        {
            // Few enough to read down one column, A-Z.
            ShowGroups(catalog.Libraries
                .OrderBy(library => library.Name, StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true))
                .Select(library => new BookGroupLink(
                    library.Name, catalog.ByLibrary(library.Index).Count, RouteFor(nameof(Library), library.Index.ToString(CultureInfo.InvariantCulture))))
                .ToList());
        }
        else
        {
            ShowBooks(catalog.Recent());
        }
    }

    private void ShowBooks(IReadOnlyList<CatalogBook> books, string? series = null)
    {
        TotalCount = books.Count;
        (var page, PageNumber, TotalPages) = Paging.Slice(books, TotalCount, PageNumber, PageSize);
        Books = page.Select(book => BookCardViewModel.From(book, series)).ToList();
    }

    private void ShowGroups(IReadOnlyList<BookGroupLink> groups)
    {
        TotalCount = groups.Count;
        (var page, PageNumber, TotalPages) = Paging.Slice(groups, TotalCount, PageNumber, PageSize);
        Groups = page;
    }
}

/// <summary>An author, series, list or library in a list: its name, its number of books, and the route to them.</summary>
/// <param name="CountText">What is shown for the number of books, when not just "<paramref name="BookCount"/> books".</param>
public sealed record BookGroupLink(string Name, int BookCount, Dictionary<string, string> Route, string? CountText = null)
{
    public string ShownCount => CountText ?? $"{BookCount} {(BookCount == 1 ? "book" : "books")}";
}
