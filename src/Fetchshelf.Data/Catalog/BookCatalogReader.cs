using System.Text.Json;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Catalog;

/// <summary>
/// Builds the <see cref="BookCatalog"/> from the database: every linked torrent with an audio or ebook file in a
/// configured library. Torrents are matched to libraries by their folder, as the Link job does, since a library's name
/// is optional. A split collection's books are each their own record with their own folder; the collection's own record
/// has none and is left out.
/// </summary>
/// <param name="mamGenreNames">`genres = true`: the books' genres by MAM's names, with Fiction or Nonfiction.</param>
/// <param name="lookedUpDescription">`description = "lookup"`: a book's looked-up description in place of MAM's.</param>
public sealed class BookCatalogReader(
    FetchshelfDbContext dbContext, IReadOnlyList<Library> libraries, bool mamGenreNames = false, bool lookedUpDescription = false)
{
    /// <summary>Which of these torrents are books in the catalog, without reading the rest of the library.</summary>
    public async Task<IReadOnlySet<string>> BooksAmongAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        var rows = await dbContext.Torrents.AsNoTracking()
            .Where(t => ids.Contains(t.Id) && t.LibraryPath != null && (t.ChosenAudioExtension != null || t.ChosenEbookExtension != null))
            .Select(t => new { t.Id, t.MetadataJson, t.LibraryPath, t.LinkedFilesJson, t.ChosenAudioExtension, t.ChosenEbookExtension, t.CreatedAt })
            .ToListAsync(cancellationToken);
        return rows
            .Where(row => LibraryFolders.IndexContaining(libraries, row.LibraryPath!) is { } index
                && CatalogBooks.From(
                    row.Id, TorrentMetadataSerializer.Deserialize(row.MetadataJson), row.LibraryPath!, row.CreatedAt, index,
                    row.ChosenAudioExtension, row.ChosenEbookExtension, FilesOf(row.LinkedFilesJson)) is not null)
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<(string RelativePath, long SizeBytes)> FilesOf(string? linkedFilesJson) =>
        (linkedFilesJson is null ? [] : JsonSerializer.Deserialize<List<LinkedFileRecord>>(linkedFilesJson) ?? [])
            .Select(file => (file.RelativePath, file.SizeBytes));

    public async Task<BookCatalog> ReadAsync(CancellationToken cancellationToken = default)
    {
        var rows = await dbContext.Torrents.AsNoTracking()
            .Where(t => t.LibraryPath != null && (t.ChosenAudioExtension != null || t.ChosenEbookExtension != null))
            .Select(t => new { t.Id, t.MetadataJson, t.LibraryPath, t.LinkedFilesJson, t.ChosenAudioExtension, t.ChosenEbookExtension, t.CreatedAt, t.AbsId, t.CollectionTorrentId, t.EditedPublishedYear })
            .ToListAsync(cancellationToken);

        // The years and pages the book lookups found, kept apart from MAM's metadata, and their descriptions when those are used.
        var found = await dbContext.BookLookups.AsNoTracking()
            .Where(l => l.PublishedYear != null || l.Pages != null || l.Isbn != null || (lookedUpDescription && l.Description != null))
            .Select(l => new { l.TorrentId, l.PublishedYear, l.Pages, l.MatchedBy, l.Isbn, Description = lookedUpDescription ? l.Description : null })
            .ToDictionaryAsync(l => l.TorrentId, cancellationToken);
        // What grabbed each torrent, by its latest Grabbed event; a split collection's books by the collection's.
        var grabbed = (await dbContext.Events.AsNoTracking()
                .Where(e => e.Kind == Entities.EventKind.Grabbed && e.TorrentId != null && e.GrabberName != null)
                .Select(e => new { e.TorrentId, e.GrabberName, e.Id })
                .ToListAsync(cancellationToken))
            .GroupBy(e => e.TorrentId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.MaxBy(e => e.Id)!.GrabberName, StringComparer.OrdinalIgnoreCase);
        var books = new List<CatalogBook>();
        foreach (var row in rows)
        {
            if (LibraryFolders.IndexContaining(libraries, row.LibraryPath!) is not { } index)
            {
                continue;
            }

            var metadata = TorrentMetadataSerializer.Deserialize(row.MetadataJson);
            var book = CatalogBooks.From(
                row.Id, metadata, row.LibraryPath!, row.CreatedAt, index,
                row.ChosenAudioExtension, row.ChosenEbookExtension, FilesOf(row.LinkedFilesJson), mamGenreNames);
            if (book is not null)
            {
                var lookup = found.GetValueOrDefault(row.Id);
                books.Add(book with
                {
                    AbsId = row.AbsId,
                    HasOwnFolder = !libraries[index].IsSeriesLayout,
                    PublishedYear = row.EditedPublishedYear ?? lookup?.PublishedYear,
                    Pages = lookup?.Pages,
                    Isbn = BookIdentifiers.Isbn(metadata.Isbn) ?? LookedUpIsbn.Fill(metadata.MediaType, metadata.Isbn, lookup?.MatchedBy, lookup?.Isbn),
                    // A description written by hand comes before a looked-up one.
                    Description = metadata.DescriptionEditedByHand || string.IsNullOrWhiteSpace(lookup?.Description) ? book.Description : lookup.Description,
                    GrabbedBy = grabbed.GetValueOrDefault(row.CollectionTorrentId ?? row.Id),
                });
            }
        }

        return new BookCatalog(books, libraries.Select((library, index) => new CatalogLibrary(index, NameOf(library))).ToList());
    }

    /// <summary>A library's name, or for an unnamed one the last part of its folder.</summary>
    public static string NameOf(Library library) =>
        !string.IsNullOrWhiteSpace(library.Name) ? library.Name
        : Path.GetFileName(library.LibraryDir.TrimEnd('/', '\\')) is { Length: > 0 } folder ? folder
        : library.LibraryDir;
}
