namespace Fetchshelf.Core.Catalog;

/// <summary>
/// The orders the Books page can show a view's books in, beside the view's own (newest first for every book, series
/// order for an author or a series, the list's order for a list).
/// </summary>
public static class CatalogSort
{
    /// <summary>Newest first, by when the book was linked.</summary>
    public const string Recent = "recent";

    /// <summary>By title, A-Z, numbers compared as numbers.</summary>
    public const string Title = "title";

    /// <summary>
    /// <paramref name="books"/> in the order <paramref name="sort"/> names; as they are for no sort or one that isn't
    /// known. Books that tie keep their order.
    /// </summary>
    public static IReadOnlyList<CatalogBook> Apply(IReadOnlyList<CatalogBook> books, string? sort) =>
        sort switch
        {
            Recent => books.OrderByDescending(book => book.AddedAt).ToList(),
            Title => books.OrderBy(book => book.Title, NumberAwareComparer.Instance).ToList(),
            _ => books,
        };
}
