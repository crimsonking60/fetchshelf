using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Catalog;

/// <summary>A library in the catalog: its index in the configuration and the name it is shown with.</summary>
public sealed record CatalogLibrary(int Index, string Name);

/// <summary>A name in a navigation list (an author or a series) and how many books it has.</summary>
public sealed record CatalogGroup(string Name, int BookCount);

/// <summary>One book of a list that is in the library: the list item it is for, and the book.</summary>
/// <param name="ItemId">The list item's id at the list's service, so a book with two copies counts once.</param>
/// <param name="BookId">The <see cref="CatalogBook.Id"/>.</param>
public sealed record CatalogListBook(string ItemId, string BookId);

/// <summary>
/// A configured list (`[[hardcover_list]]`, `[[file_list]]`, `[[bookmarks_list]]`) and its books in the library, in the
/// list's order.
/// </summary>
/// <param name="Id">The list's id, as the Lists page has it.</param>
/// <param name="Name">The list's name, as the Lists page shows it.</param>
/// <param name="Books">The list's books that are in the library, in the list's order.</param>
/// <param name="ItemCount">How many books the list has, in the library or not.</param>
public sealed record CatalogList(string Id, string Name, IReadOnlyList<CatalogListBook> Books, int ItemCount)
{
    /// <summary>How many of the list's books are in the library: a book with an audiobook and an ebook counts once.</summary>
    public int BooksInLibrary => Books.Select(book => book.ItemId).Distinct(StringComparer.Ordinal).Count();
}

/// <summary>
/// Every linked book, and the views the OPDS feeds and the Books page are built from. Built once and then only read, so
/// it can be shared between requests.
/// </summary>
/// <param name="lists">
/// The configured lists, with the books of theirs that are in the library; the catalog keeps the books that are among its
/// own, and only the lists left with one.
/// </param>
public sealed class BookCatalog(IReadOnlyList<CatalogBook> books, IReadOnlyList<CatalogLibrary> libraries, IReadOnlyList<CatalogList>? lists = null)
{
    private static readonly StringComparer NameOrder = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, ignoreCase: true);

    private readonly Dictionary<string, CatalogBook> _byId = books.ToDictionary(book => book.Id, StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, BookCatalog> _byLibrary = new();

    public IReadOnlyList<CatalogBook> Books { get; } = books;

    /// <summary>The libraries that have at least one book, in configuration order.</summary>
    public IReadOnlyList<CatalogLibrary> Libraries { get; } =
        libraries.Where(library => books.Any(book => book.LibraryIndex == library.Index)).ToList();

    /// <summary>The lists with at least one book in this catalog, in configuration order, each with only those books.</summary>
    public IReadOnlyList<CatalogList> Lists => _lists ??= (lists ?? [])
        .Select(list => list with { Books = list.Books.Where(book => _byId.ContainsKey(book.BookId)).ToList() })
        .Where(list => list.Books.Count > 0)
        .ToList();

    private IReadOnlyList<CatalogList>? _lists;

    public CatalogBook? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>The list with this id, if it has a book in this catalog.</summary>
    public CatalogList? FindList(string id) => Lists.FirstOrDefault(list => list.Id == id);

    /// <summary>The same books and libraries with these lists.</summary>
    public BookCatalog WithLists(IReadOnlyList<CatalogList> withLists) => new(Books, libraries, withLists);

    /// <summary>A list's books in the list's order, each once; empty for a list with none in this catalog.</summary>
    public IReadOnlyList<CatalogBook> ByList(string id) =>
        FindList(id) is { } list
            ? list.Books.Select(book => book.BookId).Distinct(StringComparer.OrdinalIgnoreCase).Select(bookId => _byId[bookId]).ToList()
            : [];

    /// <summary>
    /// The catalog of the books that pass <paramref name="keep"/> in the libraries <paramref name="libraryIndexes"/>
    /// names (every library when null), with the same views.
    /// </summary>
    public BookCatalog Narrow(Func<CatalogBook, bool> keep, IReadOnlySet<int>? libraryIndexes = null)
    {
        bool InLibraries(int index) => libraryIndexes is null || libraryIndexes.Contains(index);
        return new BookCatalog(
            Books.Where(book => InLibraries(book.LibraryIndex) && keep(book)).ToList(),
            libraries.Where(library => InLibraries(library.Index)).ToList(),
            lists);
    }

    /// <summary>Every book, newest first.</summary>
    public IReadOnlyList<CatalogBook> Recent() => Newest(Books);

    /// <summary>Every author, A-Z, with the number of books they wrote or co-wrote.</summary>
    public IReadOnlyList<CatalogGroup> Authors() => Groups(Books.SelectMany(book => book.Authors));

    /// <summary>One author's books, by series and number, then by title.</summary>
    public IReadOnlyList<CatalogBook> ByAuthor(string author) =>
        Books.Where(book => book.Authors.Contains(author, StringComparer.Ordinal))
            .OrderBy(book => book.Series.Count == 0 ? 1 : 0)
            .ThenBy(book => book.Series.Count > 0 ? book.Series[0].Name : string.Empty, NameOrder)
            .ThenBy(book => book.Series.Count > 0 ? book.Series[0].Number ?? decimal.MaxValue : decimal.MaxValue)
            .ThenBy(book => book.Title, NameOrder)
            .ToList();

    /// <summary>Every series, A-Z, with the number of books in it.</summary>
    public IReadOnlyList<CatalogGroup> Series() => Groups(Books.SelectMany(book => book.Series.Select(series => series.Name)));

    /// <summary>One series' books in series order; books without a number come last, by title.</summary>
    public IReadOnlyList<CatalogBook> BySeries(string name) =>
        Books.Select(book => (Book: book, Series: book.Series.FirstOrDefault(series => series.Name == name)))
            .Where(pair => pair.Series is not null)
            .OrderBy(pair => pair.Series!.Number ?? decimal.MaxValue)
            .ThenBy(pair => pair.Book.Title, NameOrder)
            .Select(pair => pair.Book)
            .ToList();

    /// <summary>One library's books, newest first.</summary>
    public IReadOnlyList<CatalogBook> ByLibrary(int index) => Newest(Books.Where(book => book.LibraryIndex == index));

    /// <summary>
    /// The catalog of one library, with the same views as the whole catalog; null when no library with books has that
    /// index. Built once per library and kept, like the catalog itself.
    /// </summary>
    public BookCatalog? ForLibrary(int index) =>
        Libraries.FirstOrDefault(library => library.Index == index) is { } library
            ? _byLibrary.GetOrAdd(index, _ => new BookCatalog(Books.Where(book => book.LibraryIndex == index).ToList(), [library], lists))
            : null;

    /// <summary>
    /// The books with every word of <paramref name="query"/> in their title, an author or a series name, newest first:
    /// the OPDS catalog's search, whose readers expect books.
    /// </summary>
    public IReadOnlyList<CatalogBook> Search(string query) =>
        string.IsNullOrWhiteSpace(query)
            ? []
            : Newest(Books.Where(book =>
                TorrentSearchMatcher.MatchesAny([book.Title, .. book.Authors, .. book.Series.Select(series => series.Name)], query)));

    /// <summary>
    /// The authors with every word of <paramref name="query"/> in their name (see <see cref="CatalogSearch"/>), the best
    /// matches first: names that start with the query, then those with a word starting with each word, then the rest;
    /// within each, the authors with the most books first, then A-Z.
    /// </summary>
    public IReadOnlyList<CatalogGroup> SearchAuthors(string query) => Ranked(Authors(), query);

    /// <summary>The series with every word of <paramref name="query"/> in their name, the best matches first, as <see cref="SearchAuthors"/>.</summary>
    public IReadOnlyList<CatalogGroup> SearchSeries(string query) => Ranked(Series(), query);

    /// <summary>The authors with every word of <paramref name="query"/> in their name, A-Z, as the Authors list shows them.</summary>
    public IReadOnlyList<CatalogGroup> FilterAuthors(string query) => Filtered(Authors(), query);

    /// <summary>The series with every word of <paramref name="query"/> in their name, A-Z, as the Series list shows them.</summary>
    public IReadOnlyList<CatalogGroup> FilterSeries(string query) => Filtered(Series(), query);

    /// <summary>
    /// The books with every word of <paramref name="query"/> in their title, not in an author's or series' name: titles
    /// that start with the query first, then those with a word starting with each word, then the rest; newest first
    /// within each.
    /// </summary>
    public IReadOnlyList<CatalogBook> SearchTitles(string query)
    {
        var words = CatalogSearch.Words(query);
        return Newest(Books.Where(book => CatalogSearch.Matches(book.Title, words)))
            .OrderBy(book => CatalogSearch.Rank(book.Title, words)) // stable: newest first within a rank
            .ToList();
    }

    private static List<CatalogGroup> Ranked(IReadOnlyList<CatalogGroup> groups, string query)
    {
        var words = CatalogSearch.Words(query);
        return groups.Where(group => CatalogSearch.Matches(group.Name, words))
            .OrderBy(group => CatalogSearch.Rank(group.Name, words))
            .ThenByDescending(group => group.BookCount)
            .ThenBy(group => group.Name, NameOrder)
            .ToList();
    }

    private static List<CatalogGroup> Filtered(IReadOnlyList<CatalogGroup> groups, string query)
    {
        var words = CatalogSearch.Words(query);
        return groups.Where(group => CatalogSearch.Matches(group.Name, words)).ToList();
    }

    private static List<CatalogBook> Newest(IEnumerable<CatalogBook> books) =>
        books.OrderByDescending(book => book.AddedAt).ThenBy(book => book.Title, NameOrder).ToList();

    private static List<CatalogGroup> Groups(IEnumerable<string> names) =>
        names.Where(name => !string.IsNullOrWhiteSpace(name))
            .GroupBy(name => name, StringComparer.Ordinal)
            .Select(group => new CatalogGroup(group.Key, group.Count()))
            .OrderBy(group => group.Name, NameOrder)
            .ToList();
}
