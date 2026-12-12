using Fetchshelf.Clients.Abs;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.Organizer;

/// <summary>What one pass over the shelves kept in Audiobookshelf did to their collections there.</summary>
public sealed record AbsCollectionSummary(int Created, int Updated, int Deleted, int Failed)
{
    public static readonly AbsCollectionSummary None = new(0, 0, 0, 0);

    public bool Any => Created + Updated + Deleted + Failed > 0;
}

/// <summary>
/// Keeps each shelf marked <i>Show in Audiobookshelf</i> as a collection of the same name in every Audiobookshelf library
/// holding its books, run by the Audiobookshelf job after matching: the shelf's books that have been matched to an item,
/// in the shelf's order. Books are added and taken out, the collection renamed and reordered, to match the shelf; one
/// with none of its books any more, or of a shelf turned off or deleted, is deleted. A collection deleted in
/// Audiobookshelf is made again. Collections Fetchshelf didn't make are never touched; changes made in Audiobookshelf
/// to one it made are undone.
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

        // What each shelf wants in each Audiobookshelf library: its matched books there, in the shelf's order.
        var wanted = new Dictionary<(int ShelfId, string LibraryId), (ShelfData Shelf, List<string> Books)>();
        if (kept.Count > 0)
        {
            var catalog = await catalogSource.GetAsync(cancellationToken);
            var libraries = await absClient.ListLibrariesAsync(cancellationToken);
            foreach (var shelf in kept)
            {
                if (shelf.IsMagic && shelf.Rules is null)
                {
                    // Rules that can't be read select nothing: its collections are left as they are rather than emptied.
                    foreach (var row in rows.Where(r => r.ShelfId == shelf.Id))
                    {
                        wanted[(shelf.Id, row.AbsLibraryId)] = (shelf, []);
                    }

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

        var (created, updated, deleted, failed) = (0, 0, 0, 0);
        foreach (var ((shelfId, libraryId), (shelf, books)) in wanted)
        {
            var row = rows.FirstOrDefault(r => r.ShelfId == shelfId && r.AbsLibraryId == libraryId);
            if (shelf.IsMagic && shelf.Rules is null)
            {
                continue;
            }

            try
            {
                switch (await SyncAsync(shelf, libraryId, books, row, cancellationToken))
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

        // Collections no shelf wants any more: of a shelf turned off or deleted, or with no books left in that library.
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

        return new AbsCollectionSummary(created, updated, deleted, failed);
    }

    private enum Outcome
    {
        Unchanged,
        Created,
        Updated,
        Deleted,
    }

    private async Task<Outcome> SyncAsync(ShelfData shelf, string libraryId, List<string> books, ShelfAbsCollectionEntity? row, CancellationToken cancellationToken)
    {
        var existing = row is null ? null : await absClient.GetCollectionAsync(row.CollectionId, cancellationToken);
        if (books.Count == 0)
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

        if (existing is null)
        {
            var made = await absClient.CreateCollectionAsync(libraryId, shelf.Name, books.Distinct(StringComparer.Ordinal).ToList(), cancellationToken);
            if (row is null)
            {
                dbContext.ShelfAbsCollections.Add(new ShelfAbsCollectionEntity { ShelfId = shelf.Id, AbsLibraryId = libraryId, CollectionId = made.Id });
            }
            else
            {
                row.CollectionId = made.Id; // deleted in Audiobookshelf: made again
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Made the Audiobookshelf collection {Shelf} with {Count} books", shelf.Name, made.BookIds.Count);
            return Outcome.Created;
        }

        var changes = MirroredCollection.Changes(books, existing.BookIds);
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
            await absClient.UpdateCollectionAsync(existing.Id, shelf.Name, books.Distinct(StringComparer.Ordinal).ToList(), cancellationToken);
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
