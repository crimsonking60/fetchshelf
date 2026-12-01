namespace Fetchshelf.Core.Catalog;

/// <summary>One book on a shelf, by its record, with when it was put there.</summary>
public sealed record ShelfItem(string TorrentId, DateTimeOffset AddedAt);

/// <summary>
/// A shelf's books, from its items and the cached <see cref="BookCatalog"/>. Shelves change with every click, so they are
/// read apart from the catalog and resolved against it per request.
/// </summary>
public static class ShelfResolver
{
    /// <summary>The most replacements followed from a book put on a shelf to the copy that replaced it.</summary>
    public const int MaxReplacements = 10;

    /// <summary>
    /// The shelf's books, the latest put on first: a replaced copy shows as the one that replaced it (following
    /// <paramref name="replacedBy"/>, at most <see cref="MaxReplacements"/> steps), and a book not in the catalog (unlinked,
    /// or in no library) is left out, to come back if it is linked again. A book on it twice, as two copies the second
    /// replaced, shows once.
    /// </summary>
    public static IReadOnlyList<CatalogBook> Resolve(BookCatalog catalog, IEnumerable<ShelfItem> items, IReadOnlyDictionary<string, string> replacedBy)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var books = new List<CatalogBook>();
        foreach (var item in items.OrderByDescending(item => item.AddedAt).ThenBy(item => item.TorrentId, StringComparer.Ordinal))
        {
            var id = item.TorrentId;
            for (var step = 0; step < MaxReplacements && replacedBy.TryGetValue(id, out var better); step++)
            {
                id = better;
            }

            if (catalog.Find(id) is { } book && seen.Add(book.Id))
            {
                books.Add(book);
            }
        }

        return books;
    }
}
