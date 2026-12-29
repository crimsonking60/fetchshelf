using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Catalog;

/// <summary>
/// The orders the Books page can show a view's books in, beside the view's own (newest first for every book, series
/// order for an author or a series, the list's order for a list): the Sort dropdown's and the list layout's column
/// headings'. Each has a natural direction, A-Z for text and largest or newest first for size and recent, which the
/// other reverses.
/// </summary>
public static class CatalogSort
{
    /// <summary>By when the book was linked, newest first.</summary>
    public const string Recent = "recent";

    /// <summary>By title, A-Z, numbers compared as numbers.</summary>
    public const string Title = "title";

    /// <summary>By the first author, A-Z; books without one last.</summary>
    public const string Author = "author";

    /// <summary>By series name, then number; books in no series last.</summary>
    public const string Series = "series";

    /// <summary>By media type, in MAM's order (the media type filter's).</summary>
    public const string Type = "type";

    /// <summary>By language name, A-Z.</summary>
    public const string Language = "language";

    /// <summary>By library name, A-Z.</summary>
    public const string Library = "library";

    /// <summary>By the size of the book's files together, largest first.</summary>
    public const string Size = "size";

    /// <summary>By the year first published, oldest first; books without a year last, the newest added first among them.</summary>
    public const string Published = "published";

    /// <summary>By the looked-up pages, fewest first; books without them last, the newest added first among them.</summary>
    public const string Pages = "pages";

    /// <summary>Whether <paramref name="sort"/> is one of the orders.</summary>
    public static bool IsKnown(string? sort) => sort is Recent or Title or Author or Series or Type or Language or Library or Size or Published or Pages;

    /// <summary>Whether <paramref name="sort"/>'s natural direction is largest or newest first.</summary>
    public static bool IsNaturallyDescending(string? sort) => sort is Recent or Size;

    /// <summary>The size of a book's files together.</summary>
    public static long SizeOf(CatalogBook book) => book.AudioFiles.Sum(file => file.SizeBytes) + book.EbookFiles.Sum(file => file.SizeBytes);

    /// <summary>
    /// <paramref name="books"/> in the order <paramref name="sort"/> names; as they are for no sort or one that isn't
    /// known. Books that tie keep their order, and a book without the value (no author, no series) comes last either way.
    /// </summary>
    /// <param name="books">The view's books, in its own order.</param>
    /// <param name="sort">One of the orders, or null.</param>
    /// <param name="descending">The direction; null for the sort's natural one.</param>
    /// <param name="series">On a series' own books, that series: its number is the one sorted by.</param>
    /// <param name="libraryName">A library's name by its index, for <see cref="Library"/>.</param>
    public static IReadOnlyList<CatalogBook> Apply(
        IReadOnlyList<CatalogBook> books, string? sort, bool? descending = null, string? series = null, Func<int, string>? libraryName = null)
    {
        if (!IsKnown(sort))
        {
            return books;
        }

        var down = descending ?? IsNaturallyDescending(sort);
        var text = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, ignoreCase: true);
        return sort switch
        {
            Recent => Order(books, book => book.AddedAt, down),
            Title => Order(books, book => book.Title, down, NumberAwareComparer.Instance),
            Author => Missing(books, book => book.Authors.Count == 0, ordered => Order(ordered, book => book.Authors[0], down, text)),
            Series => Missing(books, book => SeriesOf(book, series) is null, ordered =>
            {
                var byName = down
                    ? ordered.OrderByDescending(book => SeriesOf(book, series)!.Name, text)
                    : ordered.OrderBy(book => SeriesOf(book, series)!.Name, text);
                return (down
                    ? byName.ThenByDescending(book => SeriesOf(book, series)!.Number ?? decimal.MaxValue)
                    : byName.ThenBy(book => SeriesOf(book, series)!.Number ?? decimal.MaxValue)).ToList();
            }),
            Type => Order(books, book => (int)book.MediaType, down),
            Language => Order(books, book => LanguageNameResolver.DisplayName(book.Language), down, text),
            Library => Order(books, book => libraryName?.Invoke(book.LibraryIndex) ?? string.Empty, down, text),
            Published => [.. Order(books.Where(book => book.PublishedYear is not null), book => book.PublishedYear, down),
                .. books.Where(book => book.PublishedYear is null).OrderByDescending(book => book.AddedAt)],
            Pages => [.. Order(books.Where(book => book.Pages is not null), book => book.Pages, down),
                .. books.Where(book => book.Pages is null).OrderByDescending(book => book.AddedAt)],
            _ => Order(books, SizeOf, down),
        };
    }

    /// <summary>The series sorted by: <paramref name="series"/> when given, else the book's first.</summary>
    private static CatalogSeries? SeriesOf(CatalogBook book, string? series) =>
        series is null ? book.Series.FirstOrDefault() : book.Series.FirstOrDefault(s => s.Name == series);

    private static List<CatalogBook> Order<TKey>(IEnumerable<CatalogBook> books, Func<CatalogBook, TKey> key, bool descending, IComparer<TKey>? comparer = null) =>
        (descending ? books.OrderByDescending(key, comparer) : books.OrderBy(key, comparer)).ToList();

    /// <summary>The books with the value ordered by <paramref name="order"/>, then those without it, as they were.</summary>
    private static List<CatalogBook> Missing(
        IReadOnlyList<CatalogBook> books, Func<CatalogBook, bool> lacks, Func<IEnumerable<CatalogBook>, List<CatalogBook>> order) =>
        [.. order(books.Where(book => !lacks(book))), .. books.Where(lacks)];
}
