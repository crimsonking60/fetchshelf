using System.Globalization;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Fetchshelf.Web.Pages.Books;

/// <summary>
/// The Books page: every linked book, audiobooks included, to find one and open it in the app that plays or shows it
/// best. Shows every book, or lists authors, narrators, series or lists that lead to theirs; books are sorted, narrowed by media
/// type, main category and genre, and filtered by title or author while typing.
/// </summary>
public class IndexModel(BookCatalogCache catalogCache, FetchshelfSettings settings, ShelfStore shelfStore, ReadStatusStore readStatusStore, ListCatalog listCatalog)
    : PageModel
{
    public const string ViewShelves = "shelves";

    [TempData]
    public string? Message { get; set; }

    [TempData]
    public bool MessageIsError { get; set; }

    /// <summary>A shelf's Configure panel stays open after one of its settings was saved.</summary>
    [TempData]
    public bool ConfigureOpen { get; set; }

    /// <summary>The shelves, read for each request: they change with every click, unlike the cached catalog.</summary>
    public ShelvesData Shelves { get; private set; } = ShelvesData.None;

    /// <summary>A shelf whose books are shown, by its id.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Shelf { get; set; }

    /// <summary>The shelf shown, for its Rename, Sort and Delete and its books' Take off this shelf; null on other views.</summary>
    public ShelfData? ShelfShown { get; private set; }

    /// <summary>How many names a column of the name lists holds before another is begun: about half a screen.</summary>
    public const int NamesPerColumn = 20;

    /// <summary>
    /// The most columns a name list of <paramref name="count"/> names is shown in: as many as are filled with at least
    /// <see cref="NamesPerColumn"/> names each (the browser balances them), so a list shorter than two such columns runs
    /// down one. A narrow screen has fewer, as each is 18rem wide at least.
    /// </summary>
    public static int GroupColumns(int count) => Math.Max(1, count / NamesPerColumn);

    /// <summary>Where a button on the page comes back to: this page, with its filters, sort and page.</summary>
    public string ReturnUrl => Request.Path + Request.QueryString;

    /// <summary>Whether a plain shelf exists, to choose from when putting books on one.</summary>
    public bool HasShelves => Shelves.Manual.Count > 0;

    /// <summary>On a magic shelf's page, why its rules match fewer books than they say; empty otherwise.</summary>
    public IReadOnlyList<string> ShelfProblems { get; private set; } = [];

    /// <summary>Every book the view shows, all pages, in its order: what <b>Put these on a shelf</b> puts on one.</summary>
    private IReadOnlyList<CatalogBook> _allShown = [];

    public const string ViewAuthors = "authors";
    public const string ViewNarrators = "narrators";
    public const string ViewSeries = "series";
    public const string ViewLists = "lists";
    public const string ViewLibraries = "libraries";

    /// <summary>The views along the top, Narrators only when a book has one, Lists only when a list is configured; Shelves always.</summary>
    public IReadOnlyList<(string Value, string Label)> Views =>
    [
        ("", "All books"),
        (ViewAuthors, "Authors"),
        .. HasNarrators ? [(ViewNarrators, "Narrators")] : Array.Empty<(string, string)>(),
        (ViewSeries, "Series"),
        .. HasLists ? [(ViewLists, "Lists")] : Array.Empty<(string, string)>(),
        .. HasLibraries ? [(ViewLibraries, "Libraries")] : Array.Empty<(string, string)>(),
        // Always: a first shelf is made there, so it is found before there is one.
        (ViewShelves, "Shelves"),
    ];

    /// <summary>Whether a book in the library has a narrator, which shows the Narrators view.</summary>
    public bool HasNarrators { get; private set; }

    /// <summary>Whether a `[[hardcover_list]]`, `[[file_list]]` or `[[bookmarks_list]]` is configured, which shows the Lists view.</summary>
    public bool HasLists => listCatalog.Lists.Count > 0;

    /// <summary>Whether more than one library has books, which shows the Libraries view.</summary>
    public bool HasLibraries { get; private set; }

    /// <summary>The filter box: words to find in a book's title or authors, or in the names of the list shown.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    /// <summary>
    /// Empty for every book, or <see cref="ViewAuthors"/>, <see cref="ViewNarrators"/>, <see cref="ViewSeries"/>,
    /// <see cref="ViewLists"/>, <see cref="ViewLibraries"/>.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public string? View { get; set; }

    /// <summary>An author whose books are shown.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Author { get; set; }

    /// <summary>A narrator whose books are shown.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Narrator { get; set; }

    /// <summary>A series whose books are shown.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Series { get; set; }

    /// <summary>A list whose books are shown, by its id, in the list's order.</summary>
    [BindProperty(SupportsGet = true)]
    public string? List { get; set; }

    /// <summary>A library whose books are shown, by its index in the configuration, newest first.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Library { get; set; }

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

    /// <summary>A language by its name (<c>English</c>), or empty for every language.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Language { get; set; }

    /// <summary>The languages of the books the other choices show, with the one in use; offered only when there are two or more.</summary>
    public IReadOnlyList<(string Value, string Label)> LanguageOptions { get; private set; } = [];

    /// <summary>Whether the Language choice is shown: the books shown are in more than one language, or one is chosen.</summary>
    public bool ShowsLanguageChoice => LanguageOptions.Count > 1 || ChosenLanguage is not null;

    /// <summary>The language chosen, or null for every language (and for a name that isn't one).</summary>
    public Fetchshelf.Core.Metadata.Language? ChosenLanguage =>
        Enum.TryParse<Fetchshelf.Core.Metadata.Language>(Language, ignoreCase: true, out var language) && Enum.IsDefined(language) && !int.TryParse(Language, out _)
            ? language
            : null;

    /// <summary>A genre by MAM's id, or <see cref="GenreFilters.NoGenre"/>. Used only with `genres = true`.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Genre { get; set; }

    /// <summary><c>Fiction</c>, <c>Nonfiction</c> or <see cref="GenreFilters.Neither"/>. Used only with `genres = true`.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Fiction { get; set; }

    /// <summary>Whether `genres = true`, which shows the Genre and Fiction filters.</summary>
    public bool GenresOn => settings.Genres;

    public const string ReadOnly = "read";
    public const string UnreadOnly = "unread";

    /// <summary>The Read filter, with `read_status`: <see cref="ReadOnly"/>, <see cref="UnreadOnly"/>, or empty for both.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Read { get; set; }

    /// <summary>Whether `read_status` is on, which offers the Read filter.</summary>
    public bool ReadStatusOn => settings.ReadStatus;

    /// <summary>Whether every book the view shows, all pages, is read: <b>Mark … as unread</b> instead of as read.</summary>
    public bool AllShownRead { get; private set; }

    /// <summary>The Genre filter's choices: the genres among the library's books, by MAM's names, and No genre.</summary>
    public IReadOnlyList<(string Value, string Label)> GenreOptions { get; private set; } = [];

    /// <summary>The Fiction filter's choices: Neither only when a book has neither main category.</summary>
    public IReadOnlyList<(string Value, string Label)> FictionOptions { get; private set; } = GenreFilters.FictionOptions;

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    /// <summary>The Series view's <see cref="ShowSingles"/>: series with one book are listed too; hidden otherwise.</summary>
    public const string ShowSingles = "show";

    /// <summary>The Authors, Narrators, Series and Lists views' <see cref="SortBySize"/>: the names with the most books first; A-Z otherwise.</summary>
    public const string SortBySize = "size";

    /// <summary>The Lists view's <see cref="SortByNewest"/>: the lists Fetchshelf read first most recently on top.</summary>
    public const string SortByNewest = "newest";

    /// <summary>
    /// The orders the Authors, Narrators and Lists views offer, the first (A-Z) by default; null for a view with none or
    /// with its own (Series).
    /// </summary>
    public IReadOnlyList<(string Value, string Label)>? GroupSorts => View switch
    {
        ViewAuthors or ViewNarrators => [("", "A-Z"), (SortBySize, "Most books")],
        ViewLists => [("", "A-Z"), (SortByNewest, "Newest"), (SortBySize, "Most books")],
        _ => null,
    };

    /// <summary>On the Series view, <see cref="ShowSingles"/> to list the series with one book as well.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Singles { get; set; }

    /// <summary>
    /// For books, a <see cref="CatalogSort"/> order, or empty for the view's own; on the Authors, Narrators, Series and Lists
    /// views, <see cref="SortBySize"/> for the names with the most books first, and on the Lists view
    /// <see cref="SortByNewest"/>.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public string? Sort { get; set; }

    /// <summary>For books, "asc" or "desc"; unset for the sort's natural direction (A-Z, or largest and newest first).</summary>
    [BindProperty(SupportsGet = true)]
    public string? Dir { get; set; }

    /// <summary>
    /// <see cref="BooksLayoutCookie.Gallery"/> or <see cref="BooksLayoutCookie.List"/> from the layout switch; remembered,
    /// so it is only in the switch's links.
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public string? Layout { get; set; }

    /// <summary>Whether the books are shown as the list, a table with a row per book, rather than the gallery.</summary>
    public bool IsList { get; private set; }

    /// <summary>The list layout's page size when none was chosen: rows are smaller than cards.</summary>
    public const int ListPageSize = 100;

    /// <summary>The direction asked for; null for the sort's natural one.</summary>
    public bool? SortDescending => Dir switch
    {
        SortState.Ascending => false,
        SortState.DescendingValue => true,
        _ => null,
    };

    /// <summary>Whether the view's own order is newest first: every book's, and a library's.</summary>
    private bool OwnOrderIsRecent => string.IsNullOrEmpty(Author) && string.IsNullOrEmpty(Narrator) && string.IsNullOrEmpty(Series) && string.IsNullOrEmpty(List)
        && string.IsNullOrEmpty(Shelf);

    /// <summary>
    /// The sort as the column headings mark it: the one chosen, or, with none, Added for a view whose own order is newest
    /// first, and no heading for the others.
    /// </summary>
    public SortState HeadingSort =>
        CatalogSort.IsKnown(Sort) ? new SortState(Sort!, SortDescending ?? CatalogSort.IsNaturallyDescending(Sort))
        : OwnOrderIsRecent ? new SortState(CatalogSort.Recent, true)
        : new SortState(string.Empty, false);

    /// <summary>The books on this page as the list's rows, when <see cref="IsList"/>.</summary>
    public IReadOnlyList<BookRowViewModel>? Rows { get; private set; }

    /// <summary>Whether the list has a Library column: more than one library has books, and the view isn't one library's.</summary>
    public bool ShowsLibraryColumn => HasLibraries && string.IsNullOrEmpty(Library);

    /// <summary>On the Series view, how many series with one book are hidden; 0 when they are shown, or there are none.</summary>
    public int SinglesHidden { get; private set; }

    [BindProperty(SupportsGet = true)]
    public int PageSize { get; set; } = Paging.DefaultPageSize;

    /// <summary>The author, narrator, series or list whose books are shown, else null.</summary>
    public string? Heading { get; private set; }

    /// <summary>The books on this page, when it shows books.</summary>
    public IReadOnlyList<BookCardViewModel>? Books { get; private set; }

    /// <summary>The authors, narrators, series or lists on this page, when it shows one of those.</summary>
    public IReadOnlyList<BookGroupLink>? Groups { get; private set; }

    /// <summary>
    /// Whether the page shows books (every book, or an author's, a narrator's, a series' or a list's), rather than a
    /// list of names.
    /// </summary>
    public bool ShowsBooks =>
        !string.IsNullOrEmpty(Author) || !string.IsNullOrEmpty(Narrator) || !string.IsNullOrEmpty(Series) || !string.IsNullOrEmpty(List)
        || !string.IsNullOrEmpty(Library) || !string.IsNullOrEmpty(Shelf)
        || View is not (ViewAuthors or ViewNarrators or ViewSeries or ViewLists or ViewLibraries or ViewShelves);

    /// <summary>The view marked as current along the top: an author's books under Authors, and so on.</summary>
    public string CurrentView =>
        !string.IsNullOrEmpty(Author) ? ViewAuthors
        : !string.IsNullOrEmpty(Narrator) ? ViewNarrators
        : !string.IsNullOrEmpty(Series) ? ViewSeries
        : !string.IsNullOrEmpty(List) ? ViewLists
        : !string.IsNullOrEmpty(Library) ? ViewLibraries
        : !string.IsNullOrEmpty(Shelf) ? ViewShelves
        : ShowsBooks ? string.Empty
        : View!;

    /// <summary>The filter box's placeholder: what it filters on this view.</summary>
    public string FilterPlaceholder =>
        ShowsBooks ? "Filter by title or author"
        : View switch { ViewAuthors => "Filter authors", ViewNarrators => "Filter narrators", ViewSeries => "Filter series", ViewLibraries => "Filter libraries", ViewShelves => "Filter shelves", _ => "Filter lists" };

    /// <summary>
    /// The Sort choices for the books shown: first the view's own order, the default, then the others. Every book's own
    /// order is the newest first, so it isn't offered twice.
    /// </summary>
    public IReadOnlyList<(string Value, string Label, string Dir, bool Selected)> SortOptions
    {
        get
        {
            var own = !string.IsNullOrEmpty(Author) || !string.IsNullOrEmpty(Narrator) || !string.IsNullOrEmpty(Series) ? "Series order"
                : !string.IsNullOrEmpty(List) ? "List order"
                : !string.IsNullOrEmpty(Shelf) ? $"Shelf order ({ShelfSorts.LabelOf(ShelfShown?.Sort, ShelfShown?.IsMagic == true).ToLowerInvariant()})"
                : null;
            // Each choice with the direction it sets (empty for the sort's natural one); the list's column headings set the
            // others.
            List<(string Value, string Label, string Dir)> options = own is null
                ? [("", "Recent", ""), (CatalogSort.Title, "Title", "")]
                : [("", own, ""), (CatalogSort.Recent, "Recent", ""), (CatalogSort.Title, "Title", "")];
            options.Add((CatalogSort.Published, "Published, oldest first", ""));
            options.Add((CatalogSort.Published, "Published, newest first", SortState.DescendingValue));

            // The choice in use: the view's own order (also a newest-first sort on a view whose own order it is), or the
            // sort in the direction asked for.
            var selected = !CatalogSort.IsKnown(Sort) || (Sort == CatalogSort.Recent && OwnOrderIsRecent && !Reversed) ? string.Empty : Sort!;
            var selectedDir = selected.Length > 0 && Reversed ? Dir ?? string.Empty : string.Empty;
            var listed = options.Any(option => option.Value == selected && option.Dir == selectedDir);
            var shown = options.Select(option => (option.Value, option.Label, option.Dir, listed && option.Value == selected && option.Dir == selectedDir)).ToList();
            // A column heading's sort the dropdown doesn't list, or one reversed, is shown as a choice of its own, so the
            // dropdown always says what the books are sorted by.
            if (!listed)
            {
                shown.Add((selected, SortLabel(Sort!) + (Reversed ? ", reversed" : string.Empty), Dir ?? string.Empty, true));
            }

            return shown;
        }
    }

    /// <summary>Whether the sort is against its natural direction.</summary>
    private bool Reversed => CatalogSort.IsKnown(Sort) && SortDescending is { } descending && descending != CatalogSort.IsNaturallyDescending(Sort);

    private static string SortLabel(string sort) => sort switch
    {
        CatalogSort.Recent => "Recent",
        CatalogSort.Title => "Title",
        CatalogSort.Author => "Author",
        CatalogSort.Series => "Series",
        CatalogSort.Type => "Type",
        CatalogSort.Language => "Language",
        CatalogSort.Library => "Library",
        CatalogSort.Published => "Published",
        CatalogSort.Pages => "Pages",
        _ => "Size",
    };

    /// <summary>The series shown, for the link to its row on the Series page.</summary>
    public string? SeriesShown { get; private set; }

    /// <summary>The list shown, by its id, for the link to its own page.</summary>
    public string? ListShown { get; private set; }

    /// <summary>Whether the library has any book at all, before the filters.</summary>
    public bool LibraryEmpty { get; private set; }

    public int TotalCount { get; private set; }

    public int TotalPages { get; private set; } = 1;

    public int ShownCount => Books?.Count ?? Groups?.Count ?? 0;

    /// <summary>The media type chosen; null for all, or a name that isn't one.</summary>
    public Fetchshelf.Core.Metadata.MediaType? ChosenMediaType =>
        Enum.TryParse<Fetchshelf.Core.Metadata.MediaType>(MediaType, ignoreCase: true, out var mediaType) && Enum.IsDefined(mediaType) && !int.TryParse(MediaType, out _)
            ? mediaType
            : null;

    /// <summary>The address's values without the page number: what the pager keeps.</summary>
    public Dictionary<string, string> RouteValues =>
        new Dictionary<string, string>
        {
            [nameof(Q)] = Q ?? string.Empty,
            [nameof(View)] = View ?? string.Empty,
            [nameof(Author)] = Author ?? string.Empty,
            [nameof(Narrator)] = Narrator ?? string.Empty,
            [nameof(Series)] = Series ?? string.Empty,
            [nameof(List)] = List ?? string.Empty,
            [nameof(Library)] = Library ?? string.Empty,
            [nameof(Shelf)] = Shelf ?? string.Empty,
            [nameof(Sort)] = Sort ?? string.Empty,
            [nameof(Dir)] = ShowsBooks ? Dir ?? string.Empty : string.Empty,
            [nameof(MediaType)] = ShowsBooks ? MediaType ?? string.Empty : string.Empty,
            [nameof(Language)] = ShowsBooks ? Language ?? string.Empty : string.Empty,
            [nameof(Genre)] = ShowsBooks && GenresOn ? Genre ?? string.Empty : string.Empty,
            [nameof(Fiction)] = ShowsBooks && GenresOn ? Fiction ?? string.Empty : string.Empty,
            [nameof(Read)] = ShowsBooks && ReadStatusOn ? Read ?? string.Empty : string.Empty,
            [nameof(Singles)] = View == ViewSeries ? Singles ?? string.Empty : string.Empty,
            [nameof(PageSize)] = PageSize.ToString(CultureInfo.InvariantCulture),
        }
            .Where(pair => pair.Value.Length > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value);

    private static readonly string[] FilterNames = [nameof(Fiction), nameof(MediaType), nameof(Language), nameof(Read), nameof(Genre)];

    /// <summary>The way out of the filters: it stays with the author, series, list or shelf shown.</summary>
    public ClearFiltersViewModel ClearFilters
    {
        get
        {
            var values = RouteValues;
            return new("/Books/Index", ClearFiltersViewModel.Without(values, FilterNames), FilterNames.Any(values.ContainsKey), CatalogSearch.Words(Q ?? string.Empty).Count > 0);
        }
    }

    /// <summary>
    /// What is shown (a view, an author, a narrator, a series or a list, and the Series view's options), for the form to keep when
    /// a choice changes. The books' Sort is a choice of its own.
    /// </summary>
    public IEnumerable<(string Name, string Value)> ShownRouteValues =>
        RouteValues.Where(pair => pair.Key is nameof(View) or nameof(Author) or nameof(Narrator) or nameof(Series) or nameof(List) or nameof(Library) or nameof(Shelf) or nameof(Singles)
                || (pair.Key is nameof(Sort) && !ShowsBooks))
            .Select(pair => (pair.Key, pair.Value));

    /// <summary>The view's address with <paramref name="key"/> set to <paramref name="value"/>, or left out when empty.</summary>
    public Dictionary<string, string> ViewWith(string key, string value)
    {
        var route = new Dictionary<string, string>(RouteValues);
        route.Remove(key);
        if (value.Length > 0)
        {
            route[key] = value;
        }

        return route;
    }

    /// <summary>The route values for a view, an author, a narrator, a series or a list, from its start: only the page size is kept.</summary>
    public Dictionary<string, string> RouteFor(string key, string value)
    {
        var route = new Dictionary<string, string> { [nameof(PageSize)] = PageSize.ToString(CultureInfo.InvariantCulture) };
        if (value.Length > 0)
        {
            route[key] = value;
        }

        return route;
    }

    /// <summary>
    /// The layout switch's link to <paramref name="layout"/>: this view with its filters, filter text and sort, from the
    /// first page, at that layout's own remembered page size.
    /// </summary>
    public Dictionary<string, string> LayoutRoute(string layout)
    {
        var route = new Dictionary<string, string>(RouteValues) { [nameof(Layout)] = layout };
        route.Remove(nameof(PageSize));
        return route;
    }

    public PagerViewModel Pager => new("/Books/Index", RouteValues, PageNumber, TotalPages, ShownCount, TotalCount, PageSize, "books-pager", "Book pages");

    public Task OnGetAsync(CancellationToken cancellationToken) => LoadAsync(cancellationToken);

    /// <summary>Makes a shelf, from the Shelves view, and opens it.</summary>
    public async Task<IActionResult> OnPostNewShelfAsync(string? name)
    {
        try
        {
            var shelf = await shelfStore.CreateAsync(name ?? string.Empty, HttpContext.RequestAborted);
            Message = $"Made the shelf {shelf.Name}. Put books on it from a book's details, or with Put these on a shelf under a view's books.";
            return RedirectToPage(new { Shelf = shelf.Id });
        }
        catch (ShelfNameException ex)
        {
            (Message, MessageIsError) = (ex.Message, true);
            return RedirectToPage(new { View = ViewShelves });
        }
    }

    public async Task<IActionResult> OnPostRenameShelfAsync(int shelfId, string? name)
    {
        try
        {
            await shelfStore.RenameAsync(shelfId, name ?? string.Empty, HttpContext.RequestAborted);
        }
        catch (ShelfNameException ex)
        {
            (Message, MessageIsError) = (ex.Message, true);
        }

        ConfigureOpen = true;
        return RedirectToPage(new { Shelf = shelfId });
    }

    /// <summary>Sets the shelf's own order, which its books are shown in unless another Sort is chosen.</summary>
    public async Task<IActionResult> OnPostSortShelfAsync(int shelfId, string? sort)
    {
        await shelfStore.SetSortAsync(shelfId, sort, HttpContext.RequestAborted);
        ConfigureOpen = true;
        return RedirectToPage(new { Shelf = shelfId });
    }

    /// <summary>Whether `[audiobookshelf]` is set, which offers keeping a shelf as a collection there.</summary>
    public bool AudiobookshelfOn => settings.Audiobookshelf is not null;

    /// <summary>Keeps the shelf as an Audiobookshelf collection, or stops; the Audiobookshelf job does the rest.</summary>
    public async Task<IActionResult> OnPostInAudiobookshelfAsync(int shelfId, bool inAudiobookshelf)
    {
        await shelfStore.SetInAudiobookshelfAsync(shelfId, inAudiobookshelf, HttpContext.RequestAborted);
        Message = inAudiobookshelf
            ? "The Audiobookshelf job's next run makes the shelf a collection there, of its books Audiobookshelf has."
            : "The Audiobookshelf job's next run deletes the shelf's collections there.";
        ConfigureOpen = true;
        return RedirectToPage(new { Shelf = shelfId });
    }

    /// <summary>Deletes the shelf; its books are untouched.</summary>
    public async Task<IActionResult> OnPostDeleteShelfAsync(int shelfId)
    {
        var shelf = (await shelfStore.ReadAsync(HttpContext.RequestAborted)).Find(shelfId);
        await shelfStore.DeleteAsync(shelfId, HttpContext.RequestAborted);
        Message = shelf is null ? null
            : $"Deleted the shelf {shelf.Name}. Its books are still in the library."
                + (shelf.InAudiobookshelf ? " Its Audiobookshelf collections are deleted at the Audiobookshelf job's next run." : "");
        return RedirectToPage(new { View = ViewShelves });
    }

    /// <summary>Takes a book off the shelf shown, staying on its page.</summary>
    public async Task<IActionResult> OnPostTakeOffAsync(int shelfId, string bookId, string? returnUrl)
    {
        await shelfStore.TakeOffAsync(shelfId, bookId, HttpContext.RequestAborted);
        return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToPage(new { Shelf = shelfId });
    }

    /// <summary>
    /// <b>Put these on a shelf</b>: every book the view shows, all pages, with its filters, put on the chosen shelf, or on a
    /// new one by <paramref name="newShelf"/>'s name.
    /// </summary>
    public async Task<IActionResult> OnPostPutOnShelfAsync(int? targetShelf, string? newShelf, string? returnUrl)
    {
        var back = Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : (IActionResult)RedirectToPage();
        int shelfId;
        string shelfName;
        try
        {
            if (!string.IsNullOrWhiteSpace(newShelf))
            {
                var made = await shelfStore.CreateAsync(newShelf, HttpContext.RequestAborted);
                (shelfId, shelfName) = (made.Id, made.Name);
            }
            else if ((await shelfStore.ReadAsync(HttpContext.RequestAborted)).Find(targetShelf ?? 0) is { IsMagic: false } chosen)
            {
                (shelfId, shelfName) = (chosen.Id, chosen.Name);
            }
            else
            {
                (Message, MessageIsError) = ("Choose a shelf, or give a new one a name.", true);
                return back;
            }
        }
        catch (ShelfNameException ex)
        {
            (Message, MessageIsError) = (ex.Message, true);
            return back;
        }

        await LoadAsync(HttpContext.RequestAborted);
        var put = await shelfStore.PutAsync(shelfId, _allShown.Select(book => book.Id).ToList(), HttpContext.RequestAborted);
        var already = _allShown.Count - put;
        Message = $"Put {put} {(put == 1 ? "book" : "books")} on {shelfName}"
            + (already == 1 ? "; 1 was on it already." : already > 1 ? $"; {already} were on it already." : ".");
        return back;
    }

    /// <summary>
    /// <b>Mark these as read</b>, or as unread when all are read already: every book the view shows, all pages, with its
    /// filters.
    /// </summary>
    public async Task<IActionResult> OnPostMarkReadAsync(bool read, string? returnUrl)
    {
        if (!ReadStatusOn)
        {
            return NotFound();
        }

        await LoadAsync(HttpContext.RequestAborted);
        await readStatusStore.SetAsync(_allShown.Select(book => book.Id).ToList(), read, HttpContext.RequestAborted);
        var count = _allShown.Count;
        Message = $"Marked {(count == 1 ? "1 book" : $"{count} books")} as {(read ? "read" : "unread")}.";
        return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToPage();
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var layout = BooksLayoutCookie.Apply(HttpContext, Layout);
        IsList = ShowsBooks && layout == BooksLayoutCookie.List;
        // Each layout has its own remembered page size; the list's is larger, as its rows are smaller than cards.
        PageSize = IsList
            ? PageSizeCookie.Apply(HttpContext, "books-list", Request.Query.ContainsKey(nameof(PageSize)) ? PageSize : ListPageSize)
            : PageSizeCookie.Apply(HttpContext, "books", PageSize);
        var all = await catalogCache.GetAsync(cancellationToken);
        LibraryEmpty = all.Books.Count == 0;
        HasNarrators = all.Books.Any(book => book.Narrators.Count > 0);
        HasLibraries = all.Libraries.Count > 1;
        Shelves = await shelfStore.ReadAsync(cancellationToken);
        var query = Q?.Trim() ?? string.Empty;
        if (!ShowsBooks)
        {
            ShowGroups(all, query);
            return;
        }

        if (string.IsNullOrEmpty(MediaType) && Format is "audiobooks" or "ebooks")
        {
            MediaType = Format == "audiobooks" ? nameof(Fetchshelf.Core.Metadata.MediaType.Audiobook) : nameof(Fetchshelf.Core.Metadata.MediaType.Ebook);
        }

        IReadOnlyList<CatalogBook> books;
        if (!string.IsNullOrEmpty(Author))
        {
            Heading = Author;
            books = all.ByAuthor(Author);
        }
        else if (!string.IsNullOrEmpty(Narrator))
        {
            Heading = Narrator;
            books = all.ByNarrator(Narrator);
        }
        else if (!string.IsNullOrEmpty(Series))
        {
            Heading = Series;
            SeriesShown = Series;
            books = all.BySeries(Series);
        }
        else if (!string.IsNullOrEmpty(List))
        {
            Heading = all.FindList(List)?.Name ?? "List";
            ListShown = List;
            books = all.ByList(List);
        }
        else if (!string.IsNullOrEmpty(Library))
        {
            var index = int.TryParse(Library, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1;
            Heading = all.Libraries.FirstOrDefault(library => library.Index == index)?.Name ?? "Library";
            books = all.ByLibrary(index);
        }
        else if (!string.IsNullOrEmpty(Shelf))
        {
            ShelfShown = int.TryParse(Shelf, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? Shelves.Find(id) : null;
            Heading = ShelfShown?.Name ?? "Shelf";
            ShelfProblems = ShelfShown is { } shown ? Shelves.ProblemsOf(shown, all) : [];
            // In the shelf's own order, unless the page asks for another.
            books = ShelfShown is { } shelf
                ? (string.IsNullOrEmpty(Sort) ? CatalogSort.Apply(Shelves.BooksOf(shelf, all), shelf.Sort) : Shelves.BooksOf(shelf, all))
                : [];
        }
        else
        {
            books = all.Recent();
        }

        books = CatalogSearch.FilterBooks(books, query);

        // Each choice offers what the books shown by the other choices have, so none of its choices finds nothing; the
        // choice in use stays offered.
        var chosen = ChosenMediaType;
        bool MediaTypeMatches(CatalogBook book) => chosen is null || book.MediaType == chosen;
        var chosenLanguage = ChosenLanguage;
        bool LanguageMatches(CatalogBook book) => chosenLanguage is null || book.Language == chosenLanguage;
        bool FictionMatches(CatalogBook book) => !GenresOn || GenreFilters.Matches(book.GenreCategories, book.FictionCategory, null, Fiction);
        bool GenreMatches(CatalogBook book) => !GenresOn || GenreFilters.Matches(book.GenreCategories, book.FictionCategory, Genre, null);
        var read = ReadStatusOn ? await readStatusStore.ReadAsync(cancellationToken) : null;
        bool ReadMatches(CatalogBook book) => read is null || Read is not (ReadOnly or UnreadOnly) || read.Contains(book.Id) == (Read == ReadOnly);
        books = books.Where(ReadMatches).ToList();
        MediaTypeOptions = books.Where(book => LanguageMatches(book) && FictionMatches(book) && GenreMatches(book)).Select(book => book.MediaType)
            .Concat(chosen is { } inUse ? [inUse] : [])
            .Distinct().Order()
            .Select(mediaType => (mediaType.ToString(), MediaTypeLabels.Of(mediaType))).ToList();
        LanguageOptions = books.Where(book => MediaTypeMatches(book) && FictionMatches(book) && GenreMatches(book)).Select(book => book.Language)
            .Concat(chosenLanguage is { } languageInUse ? [languageInUse] : [])
            .Distinct()
            .Select(language => (language.ToString(), Fetchshelf.Core.Metadata.LanguageNameResolver.DisplayName(language)))
            .OrderBy(option => option.Item2, StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true))
            .ToList();
        if (GenresOn)
        {
            FictionOptions = GenreFilters.PresentFictionChoices(
                books.Where(book => MediaTypeMatches(book) && LanguageMatches(book) && GenreMatches(book)).Select(book => book.FictionCategory), Fiction);
            var forGenres = books.Where(book => MediaTypeMatches(book) && LanguageMatches(book) && FictionMatches(book)).ToList();
            GenreOptions = GenreFilters.Options(
                forGenres.SelectMany(book => book.GenreCategories).Distinct(), Genre, noGenre: forGenres.Any(book => book.GenreCategories.Count == 0));
        }

        var libraryNames = all.Libraries.ToDictionary(library => library.Index, library => library.Name);
        books = CatalogSort.Apply(
            books.Where(book => MediaTypeMatches(book) && LanguageMatches(book) && FictionMatches(book) && GenreMatches(book)).ToList(), Sort, SortDescending, Series,
            index => libraryNames.GetValueOrDefault(index, string.Empty));
        _allShown = books;
        TotalCount = books.Count;
        AllShownRead = read is not null && books.Count > 0 && books.All(book => read.Contains(book.Id));
        (var page, PageNumber, TotalPages) = Paging.Slice(books, TotalCount, PageNumber, PageSize);
        Books = page.Select(book => BookCardViewModel.From(book, Series)).ToList();
        if (IsList)
        {
            Rows = page.Select(book => BookRowViewModel.From(book, Series, libraryNames.GetValueOrDefault(book.LibraryIndex))).ToList();
        }
    }

    /// <summary>The Authors, Narrators, Series, Lists or Libraries view, of every book: the media type and genre filters are for books.</summary>
    private void ShowGroups(BookCatalog catalog, string query)
    {
        IReadOnlyList<BookGroupLink> groups;
        if (View == ViewAuthors)
        {
            IEnumerable<CatalogGroup> authors = query.Length > 0 ? catalog.FilterAuthors(query) : catalog.Authors();
            if (Sort == SortBySize)
            {
                authors = authors.OrderByDescending(group => group.BookCount); // stable: A-Z among the same number
            }

            groups = authors.Select(group => new BookGroupLink(group.Name, group.BookCount, RouteFor(nameof(Author), group.Name))).ToList();
        }
        else if (View == ViewNarrators)
        {
            IEnumerable<CatalogGroup> narrators = query.Length > 0 ? catalog.FilterNarrators(query) : catalog.Narrators();
            if (Sort == SortBySize)
            {
                narrators = narrators.OrderByDescending(group => group.BookCount); // stable: A-Z among the same number
            }

            groups = narrators.Select(group => new BookGroupLink(group.Name, group.BookCount, RouteFor(nameof(Narrator), group.Name))).ToList();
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

            groups = shown.Select(group => new BookGroupLink(group.Name, group.BookCount, RouteFor(nameof(Series), group.Name))).ToList();
        }
        else if (View == ViewShelves)
        {
            // In their own order, each counted in the books on it now.
            var words = CatalogSearch.Words(query);
            groups = Shelves.Shelves
                .Where(shelf => query.Length == 0 || CatalogSearch.Matches(shelf.Name, words))
                .Select(shelf => (Shelf: shelf, Count: Shelves.BooksOf(shelf, catalog).Count))
                .Select(item => new BookGroupLink(
                    item.Shelf.Name, item.Count, RouteFor(nameof(Shelf), item.Shelf.Id.ToString(CultureInfo.InvariantCulture)),
                    item.Shelf.IsMagic ? $"{item.Count} {(item.Count == 1 ? "book" : "books")}, magic shelf" : null))
                .ToList();
        }
        else if (View == ViewLibraries)
        {
            // Few enough to read down one column, A-Z.
            var words = CatalogSearch.Words(query);
            groups = catalog.Libraries
                .Where(library => query.Length == 0 || CatalogSearch.Matches(library.Name, words))
                .OrderBy(library => library.Name, StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true))
                .Select(library => new BookGroupLink(
                    library.Name, catalog.ByLibrary(library.Index).Count, RouteFor(nameof(Library), library.Index.ToString(CultureInfo.InvariantCulture))))
                .ToList();
        }
        else
        {
            // A-Z, the newest first or the most books first; counted in books, a book with both formats once.
            var words = CatalogSearch.Words(query);
            IEnumerable<CatalogList> lists = catalog.Lists
                .Where(list => query.Length == 0 || CatalogSearch.Matches(list.Name, words))
                .OrderBy(list => list.Name, StringComparer.Create(CultureInfo.InvariantCulture, ignoreCase: true));
            lists = Sort switch
            {
                SortByNewest => lists.OrderByDescending(list => list.AddedAt ?? DateTimeOffset.MinValue), // stable: A-Z among the same
                SortBySize => lists.OrderByDescending(list => list.BooksInLibrary),
                _ => lists,
            };
            groups = lists
                .Select(list => new BookGroupLink(
                    list.Name, list.BooksInLibrary, RouteFor(nameof(List), list.Id), $"{list.BooksInLibrary} of {list.ItemCount} {(list.ItemCount == 1 ? "book" : "books")} in the library"))
                .ToList();
        }

        TotalCount = groups.Count;
        (var page, PageNumber, TotalPages) = Paging.Slice(groups, TotalCount, PageNumber, PageSize);
        Groups = page;
    }
}

/// <summary>An author, series or list in a list: its name, its number of books, and the route to them.</summary>
/// <param name="CountText">What is shown for the number of books, when not just "<paramref name="BookCount"/> books".</param>
public sealed record BookGroupLink(string Name, int BookCount, Dictionary<string, string> Route, string? CountText = null)
{
    public string ShownCount => CountText ?? $"{BookCount} {(BookCount == 1 ? "book" : "books")}";
}
