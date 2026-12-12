using System.Text.Json;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Catalog;

/// <summary>
/// Which books of the catalog each configured list's books are, for the Books page's and OPDS's Lists. Each format of each
/// book on a list is found, in order:
/// <list type="bullet">
/// <item>by its MAM id, a recorded torrent's (for a split collection, the collection's book with the list book's title);</item>
/// <item>else by a duplicate's MAM id: the torrent it was a duplicate of;</item>
/// <item>a torrent replaced by a better copy stands for that copy;</item>
/// <item>
/// else, for a format the list found in the library or selected, a book in the catalog in that format with the list
/// book's title and one of its authors, as the list jobs judge it.
/// </item>
/// </list>
/// Only books in the catalog count. Books no longer on the list are left out; books marked done are kept.
/// </summary>
public sealed class ListShelfReader(FetchshelfDbContext dbContext)
{
    /// <summary>How many better copies are followed from a replaced torrent, in case of a loop in the markers.</summary>
    private const int MaxReplacements = 10;

    /// <param name="lists">The configured lists' ids and names, in configuration order.</param>
    /// <param name="catalog">The catalog the lists' books are found in.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    public async Task<IReadOnlyList<CatalogList>> ReadAsync(
        IReadOnlyList<(string Id, string Name)> lists, BookCatalog catalog, CancellationToken cancellationToken = default)
    {
        if (lists.Count == 0)
        {
            return [];
        }

        var listIds = lists.Select(list => list.Id).ToList();
        var items = await dbContext.ListItems.AsNoTracking()
            .Where(item => listIds.Contains(item.ListId) && item.RemovedAt == null)
            .OrderBy(item => item.Position)
            .ToListAsync(cancellationToken);
        if (items.Count == 0)
        {
            return [];
        }

        var mamIds = items.SelectMany(item => new[] { item.AudioMamId, item.EbookMamId }).OfType<long>().Distinct().ToList();
        var torrents = await dbContext.Torrents.AsNoTracking()
            .Where(t => mamIds.Contains(t.MamId))
            .Select(t => new { t.Id, t.MamId, t.Title, t.ReplacedWithTorrentId })
            .ToListAsync(cancellationToken);
        var duplicates = await dbContext.DuplicateTorrents.AsNoTracking()
            .Where(d => mamIds.Contains(d.MamId))
            .Select(d => new { d.MamId, d.DuplicateOfTorrentId })
            .ToListAsync(cancellationToken);

        // The torrents a replaced one leads to, read until no new ones turn up.
        var replacedBy = torrents.Where(t => t.ReplacedWithTorrentId is not null).ToDictionary(t => t.Id, t => t.ReplacedWithTorrentId!, StringComparer.OrdinalIgnoreCase);
        var toRead = replacedBy.Values.Concat(duplicates.Select(d => d.DuplicateOfTorrentId)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var read = new HashSet<string>(replacedBy.Keys, StringComparer.OrdinalIgnoreCase);
        for (var round = 0; round < MaxReplacements && toRead.Count > 0; round++)
        {
            read.UnionWith(toRead);
            var next = await dbContext.Torrents.AsNoTracking()
                .Where(t => toRead.Contains(t.Id) && t.ReplacedWithTorrentId != null)
                .Select(t => new { t.Id, t.ReplacedWithTorrentId })
                .ToListAsync(cancellationToken);
            foreach (var torrent in next)
            {
                replacedBy[torrent.Id] = torrent.ReplacedWithTorrentId!;
            }

            toRead = next.Select(t => t.ReplacedWithTorrentId!).Where(id => !read.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        string? InCatalog(string torrentId)
        {
            var id = torrentId;
            for (var step = 0; step <= MaxReplacements; step++)
            {
                if (catalog.Find(id) is { } book)
                {
                    return book.Id;
                }

                if (!replacedBy.TryGetValue(id, out var better))
                {
                    return null;
                }

                id = better;
            }

            return null;
        }

        var torrentsByMamId = torrents.ToLookup(t => t.MamId);
        var duplicatesByMamId = duplicates.ToLookup(d => d.MamId);

        // A split collection's books share its MAM id: the one with the list book's title is the list's book.
        string? ByMamId(long mamId, string title)
        {
            var found = torrentsByMamId[mamId].Select(t => (Torrent: t, BookId: InCatalog(t.Id))).Where(pair => pair.BookId is not null).ToList();
            if (found.Count > 1)
            {
                var titleKey = TitleNormalizer.Normalize(title);
                found = found.Where(pair => TitleNormalizer.Normalize(pair.Torrent.Title) == titleKey).ToList();
            }

            return found.Count == 1 ? found[0].BookId
                : duplicatesByMamId[mamId].Select(d => InCatalog(d.DuplicateOfTorrentId)).FirstOrDefault(id => id is not null);
        }

        var byTitle = catalog.Books.ToLookup(book => TitleNormalizer.Normalize(book.Title));

        string? ByTitle(ListItemEntity item, IReadOnlyList<string> authors, FilterMainType side) =>
            ListLibraryMatcher.FindMatch(
                item.BookTitle, authors, side, byTitle[TitleNormalizer.Normalize(item.BookTitle)], book => (book.Title, book.Authors, book.MediaType))?.Id;

        string? Side(ListItemEntity item, Lazy<IReadOnlyList<string>> authors, long? mamId, string? status, FilterMainType side) =>
            (mamId is { } id ? ByMamId(id, item.BookTitle) : null)
            ?? (status is ListItemSideStatus.Existing or ListItemSideStatus.Selected ? ByTitle(item, authors.Value, side) : null);

        var booksByList = new Dictionary<string, List<CatalogListBook>>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var authors = new Lazy<IReadOnlyList<string>>(() => JsonSerializer.Deserialize<List<string>>(item.AuthorsJson) ?? []);
            var found = new[]
            {
                Side(item, authors, item.AudioMamId, item.AudioStatus, FilterMainType.Audio),
                Side(item, authors, item.EbookMamId, item.EbookStatus, FilterMainType.Ebook),
            };
            foreach (var bookId in found.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!booksByList.TryGetValue(item.ListId, out var listBooks))
                {
                    booksByList[item.ListId] = listBooks = [];
                }

                listBooks.Add(new CatalogListBook(item.ExternalId, bookId));
            }
        }

        var addedAt = await dbContext.Lists.AsNoTracking()
            .Where(list => listIds.Contains(list.Id))
            .Select(list => new { list.Id, list.CreatedAt })
            .ToDictionaryAsync(list => list.Id, list => list.CreatedAt, StringComparer.Ordinal, cancellationToken);
        var itemCounts = items.GroupBy(item => item.ListId).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return lists
            .DistinctBy(list => list.Id)
            .Select(list => new CatalogList(list.Id, list.Name, booksByList.GetValueOrDefault(list.Id) ?? [], itemCounts.GetValueOrDefault(list.Id),
                addedAt.TryGetValue(list.Id, out var added) ? added : null))
            .ToList();
    }
}
