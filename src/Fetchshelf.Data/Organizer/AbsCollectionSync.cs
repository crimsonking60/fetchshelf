using System.Text.Json;
using Fetchshelf.Clients.Abs;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.Organizer;

/// <summary>What one pass over the shelves kept in Audiobookshelf did to their collections there, and to the shelves.</summary>
/// <param name="PutOn">Books added to a collection in Audiobookshelf, put on its shelf.</param>
/// <param name="TakenOff">Books taken out of a collection in Audiobookshelf, taken off its shelf.</param>
public sealed record AbsCollectionSummary(int Created, int Updated, int Deleted, int Failed, int PutOn = 0, int TakenOff = 0)
{
    public static readonly AbsCollectionSummary None = new(0, 0, 0, 0);

    public bool Any => Created + Updated + Deleted + Failed + PutOn + TakenOff > 0;
}

/// <summary>
/// Keeps each shelf marked <i>Show in Audiobookshelf</i> as a collection of the same name in every Audiobookshelf library
/// holding its books, run by the Audiobookshelf job after matching: the shelf's books that have been matched to an item,
/// in the shelf's order. Books are added and taken out, the collection renamed and reordered, to match the shelf; one
/// with none of its books any more, or of a shelf turned off or deleted, is deleted. A collection deleted in
/// Audiobookshelf is made again. Collections Fetchshelf didn't make are never touched.
/// <para>
/// Changes made in Audiobookshelf to a collection it made go the other way first, found against the books the last sync
/// left in it: a book added there goes on a plain shelf, one taken out comes off it. A book that can't go on the shelf
/// (one Fetchshelf has no record of, or added to a magic shelf's collection) stays in the collection, after the shelf's
/// books. When both sides changed, the shelf wins; the order and the name are the shelf's.
/// </para>
/// </summary>
public sealed class AbsCollectionSync(
    FetchshelfDbContext dbContext,
    AbsClient absClient,
    ShelfStore shelfStore,
    IBookCatalogSource catalogSource,
    AbsMatcherOptions? options = null,
    ILogger<AbsCollectionSync>? logger = null)
{
    private readonly IReadOnlyDictionary<string, string> _fetchshelfToAbsPaths = options?.FetchshelfToAbsPaths ?? new Dictionary<string, string>();
    private readonly ILogger<AbsCollectionSync> _logger = logger ?? NullLogger<AbsCollectionSync>.Instance;

    public async Task<AbsCollectionSummary> RunAsync(CancellationToken cancellationToken = default)
    {
        var shelves = await shelfStore.ReadAsync(cancellationToken);
        var kept = shelves.Shelves.Where(shelf => shelf.InAudiobookshelf).ToList();
        var rows = await dbContext.ShelfAbsCollections.ToListAsync(cancellationToken);
        if (kept.Count == 0 && rows.Count == 0)
        {
            return AbsCollectionSummary.None;
        }

        var (created, updated, deleted, failed, putOn, takenOff) = (0, 0, 0, 0, 0, 0);

        // The kept shelves' collections as Audiobookshelf has them now, read once; null when deleted there.
        var collections = new Dictionary<int, AbsCollectionInfo?>();
        var unreadable = new HashSet<int>();

        // What each shelf wants in each Audiobookshelf library: its matched books there, in the shelf's order.
        var wanted = new Dictionary<(int ShelfId, string LibraryId), (ShelfData Shelf, List<string> Books)>();
        if (kept.Count > 0)
        {
            var catalog = await catalogSource.GetAsync(cancellationToken);
            var libraries = await absClient.ListLibrariesAsync(cancellationToken);
            foreach (var row in rows.Where(r => kept.Any(shelf => shelf.Id == r.ShelfId)))
            {
                try
                {
                    collections[row.Id] = await absClient.GetCollectionAsync(row.CollectionId, cancellationToken);
                }
                catch (HttpRequestException ex)
                {
                    failed++;
                    unreadable.Add(row.Id);
                    _logger.LogError("Could not read the Audiobookshelf collection {CollectionId}: {Error}", row.CollectionId, ex.Message);
                }
            }

            // First what was done in Audiobookshelf to the plain shelves' collections since the last sync.
            var byItem = catalog.Recent()
                .Where(book => book.AbsId is not null)
                .Select(book => (Book: book, LibraryId: LibraryOf(libraries, book.Folder)))
                .Where(entry => entry.LibraryId is not null)
                .ToLookup(entry => (entry.LibraryId!, entry.Book.AbsId!), entry => entry.Book.Id);
            foreach (var row in rows)
            {
                if (kept.FirstOrDefault(s => s.Id == row.ShelfId) is not { IsMagic: false } shelf
                    || collections.GetValueOrDefault(row.Id) is not { } existing)
                {
                    continue;
                }

                var edits = MirroredCollection.Edits(existing.BookIds, LastBooks(row));
                var add = edits.Added.SelectMany(item => byItem[(row.AbsLibraryId, item)].Take(1)).ToList();
                if (add.Count > 0)
                {
                    var put = await shelfStore.PutAsync(shelf.Id, add, cancellationToken);
                    putOn += put;
                    if (put > 0)
                    {
                        _logger.LogInformation("Put {Count} books added in Audiobookshelf on the shelf {Shelf}", put, shelf.Name);
                    }
                }

                var remove = edits.Removed.SelectMany(item => byItem[(row.AbsLibraryId, item)]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (remove.Count > 0)
                {
                    var data = await shelfStore.ReadAsync(cancellationToken);
                    var count = 0;
                    foreach (var bookId in remove.Where(id => ShelfStore.ShelvesOf(data, id).Contains(shelf.Id)))
                    {
                        await shelfStore.TakeOffAsync(shelf.Id, bookId, cancellationToken);
                        count++;
                    }

                    takenOff += count;
                    if (count > 0)
                    {
                        _logger.LogInformation("Took {Count} books taken out in Audiobookshelf off the shelf {Shelf}", count, shelf.Name);
                    }
                }
            }

            if (putOn + takenOff > 0)
            {
                shelves = await shelfStore.ReadAsync(cancellationToken);
                kept = shelves.Shelves.Where(shelf => shelf.InAudiobookshelf).ToList();
            }

            foreach (var shelf in kept)
            {
                // Its collections stay its own even with none of its books there now: books added in Audiobookshelf may keep them.
                foreach (var row in rows.Where(r => r.ShelfId == shelf.Id))
                {
                    wanted[(shelf.Id, row.AbsLibraryId)] = (shelf, []);
                }

                if (shelf.IsMagic && shelf.Rules is null)
                {
                    // Rules that can't be read select nothing: its collections are left as they are rather than emptied.
                    continue;
                }

                foreach (var book in CatalogSort.Apply(shelves.BooksOf(shelf, catalog), shelf.Sort))
                {
                    if (book.AbsId is not { } itemId || LibraryOf(libraries, book.Folder) is not { } libraryId)
                    {
                        continue;
                    }

                    if (!wanted.TryGetValue((shelf.Id, libraryId), out var entry))
                    {
                        wanted[(shelf.Id, libraryId)] = entry = (shelf, []);
                    }

                    entry.Books.Add(itemId);
                }
            }
        }

        foreach (var ((shelfId, libraryId), (shelf, books)) in wanted)
        {
            var row = rows.FirstOrDefault(r => r.ShelfId == shelfId && r.AbsLibraryId == libraryId);
            if ((shelf.IsMagic && shelf.Rules is null) || (row is not null && unreadable.Contains(row.Id)))
            {
                continue;
            }

            try
            {
                var existing = row is null ? null : collections.TryGetValue(row.Id, out var read) ? read : await absClient.GetCollectionAsync(row.CollectionId, cancellationToken);
                switch (await SyncAsync(shelf, libraryId, books, row, existing, cancellationToken))
                {
                    case Outcome.Created:
                        created++;
                        break;
                    case Outcome.Updated:
                        updated++;
                        break;
                    case Outcome.Deleted:
                        deleted++;
                        break;
                }
            }
            catch (HttpRequestException ex)
            {
                failed++;
                _logger.LogError("Could not keep the shelf {Shelf} as a collection in Audiobookshelf: {Error}", shelf.Name, ex.Message);
            }
        }

        // Collections no shelf wants any more: of a shelf turned off or deleted.
        foreach (var row in rows.Where(r => !wanted.ContainsKey((r.ShelfId, r.AbsLibraryId))))
        {
            try
            {
                await absClient.DeleteCollectionAsync(row.CollectionId, cancellationToken);
                dbContext.ShelfAbsCollections.Remove(row);
                await dbContext.SaveChangesAsync(cancellationToken);
                deleted++;
                _logger.LogInformation("Deleted the Audiobookshelf collection {CollectionId}, which no shelf keeps any more", row.CollectionId);
            }
            catch (HttpRequestException ex)
            {
                failed++;
                _logger.LogError("Could not delete the Audiobookshelf collection {CollectionId}: {Error}", row.CollectionId, ex.Message);
            }
        }

        return new AbsCollectionSummary(created, updated, deleted, failed, putOn, takenOff);
    }

    private enum Outcome
    {
        Unchanged,
        Created,
        Updated,
        Deleted,
    }

    private static IReadOnlyList<string>? LastBooks(ShelfAbsCollectionEntity row) =>
        row.LastBooksJson is null ? null : JsonSerializer.Deserialize<List<string>>(row.LastBooksJson);

    private async Task<Outcome> SyncAsync(
        ShelfData shelf, string libraryId, List<string> books, ShelfAbsCollectionEntity? row, AbsCollectionInfo? existing, CancellationToken cancellationToken)
    {
        var shelfBooks = books.Distinct(StringComparer.Ordinal).ToList();
        var target = existing is null || row is null ? shelfBooks : MirroredCollection.Wanted(shelfBooks, existing.BookIds, LastBooks(row));
        if (target.Count == 0)
        {
            // Audiobookshelf keeps no empty collection: it is deleted, and made again when the shelf has books there.
            if (row is null)
            {
                return Outcome.Unchanged;
            }

            if (existing is not null)
            {
                await absClient.DeleteCollectionAsync(row.CollectionId, cancellationToken);
            }

            dbContext.ShelfAbsCollections.Remove(row);
            await dbContext.SaveChangesAsync(cancellationToken);
            return existing is null ? Outcome.Unchanged : Outcome.Deleted;
        }

        var last = JsonSerializer.Serialize(shelfBooks);
        if (existing is null)
        {
            var made = await absClient.CreateCollectionAsync(libraryId, shelf.Name, shelfBooks, cancellationToken);
            if (row is null)
            {
                dbContext.ShelfAbsCollections.Add(new ShelfAbsCollectionEntity { ShelfId = shelf.Id, AbsLibraryId = libraryId, CollectionId = made.Id, LastBooksJson = last });
            }
            else
            {
                (row.CollectionId, row.LastBooksJson) = (made.Id, last); // deleted in Audiobookshelf: made again
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Made the Audiobookshelf collection {Shelf} with {Count} books", shelf.Name, made.BookIds.Count);
            return Outcome.Created;
        }

        if (row!.LastBooksJson != last)
        {
            row.LastBooksJson = last;
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var changes = MirroredCollection.Changes(target, existing.BookIds);
        if (changes.None && existing.Name == shelf.Name)
        {
            return Outcome.Unchanged;
        }

        if (changes.Remove.Count > 0)
        {
            await absClient.RemoveFromCollectionAsync(existing.Id, changes.Remove, cancellationToken);
        }

        if (changes.Add.Count > 0)
        {
            await absClient.AddToCollectionAsync(existing.Id, changes.Add, cancellationToken);
        }

        if (changes.Reorder || existing.Name != shelf.Name)
        {
            await absClient.UpdateCollectionAsync(existing.Id, shelf.Name, target, cancellationToken);
        }

        _logger.LogInformation(
            "Updated the Audiobookshelf collection {Shelf}: {Added} added, {Removed} taken out", shelf.Name, changes.Add.Count, changes.Remove.Count);
        return Outcome.Updated;
    }

    /// <summary>The Audiobookshelf library with a folder holding the book's, as the matcher finds it.</summary>
    private string? LibraryOf(IReadOnlyList<AbsLibrary> libraries, string folder)
    {
        var absPath = PathMapper.Translate(_fetchshelfToAbsPaths, folder);
        return libraries.FirstOrDefault(library => library.Folders.Any(f => PathPrefix.IsSameOrUnder(absPath, f.FullPath)))?.Id;
    }
}
