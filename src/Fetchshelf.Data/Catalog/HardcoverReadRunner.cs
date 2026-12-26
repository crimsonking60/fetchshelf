using System.Globalization;
using Fetchshelf.Clients.Hardcover;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fetchshelf.Data.Catalog;

/// <summary>What a Hardcover read run did.</summary>
/// <param name="ReadOnHardcover">The books on the Hardcover Read status.</param>
/// <param name="NotInLibrary">Those of them none of the library's books is.</param>
/// <param name="Marked">The library's books marked as read by this run, that weren't read before.</param>
public sealed record HardcoverReadRunSummary(int ReadOnHardcover, int NotInLibrary, int Marked);

/// <summary>
/// The Hardcover read job (`read_status_from_hardcover`): marks the library's books that are on the Hardcover user's Read
/// status as read. One way: nothing is written to Hardcover, and nothing is unmarked. Each book is marked once for each
/// Hardcover book (<see cref="HardcoverReadMarkEntity"/>), so a mark taken off by hand stays off.
/// </summary>
public sealed class HardcoverReadRunner(
    FetchshelfDbContext dbContext, HardcoverClient hardcover, ReadStatusStore readStatus, IReadOnlyList<Library> libraries,
    TimeProvider timeProvider, ILogger<HardcoverReadRunner> logger)
{
    public async Task<HardcoverReadRunSummary> RunAsync(CancellationToken cancellationToken = default)
    {
        var user = await hardcover.GetMeAsync(cancellationToken);
        var read = (await hardcover.GetBooksWithStatusAsync(user.Id, HardcoverReadingStatus.Read, cancellationToken))
            .DistinctBy(book => book.Id).ToList();

        var matcher = new HardcoverReadMatcher(await ReadCandidatesAsync(cancellationToken));
        var marked = (await dbContext.HardcoverReadMarks.AsNoTracking().Select(m => new { m.HardcoverBookId, m.TorrentId }).ToListAsync(cancellationToken))
            .Select(m => (m.HardcoverBookId, m.TorrentId.ToUpperInvariant())).ToHashSet();

        var notInLibrary = 0;
        var newPairs = new List<(long HardcoverBookId, string TorrentId)>();
        foreach (var book in read)
        {
            var found = matcher.Match(new HardcoverReadBook(book.Id, book.Title, book.Authors, book.Identifiers));
            if (found.Count == 0)
            {
                notInLibrary++;
                continue;
            }

            newPairs.AddRange(found.Where(id => !marked.Contains((book.Id, id.ToUpperInvariant()))).Select(id => (book.Id, id)));
        }

        var toMark = newPairs.Select(pair => pair.TorrentId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var alreadyRead = await readStatus.ReadAsync(cancellationToken);
        var newlyRead = toMark.Count(id => !alreadyRead.Contains(id));
        await readStatus.SetAsync(toMark, true, cancellationToken);

        // Remembered after the marks are saved: a run that fails between the two marks the book again, which is harmless.
        if (newPairs.Count > 0)
        {
            var now = timeProvider.GetUtcNow();
            dbContext.HardcoverReadMarks.AddRange(newPairs.Select(pair => new HardcoverReadMarkEntity
            {
                HardcoverBookId = pair.HardcoverBookId,
                TorrentId = pair.TorrentId,
                MarkedAt = now,
            }));
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        logger.LogInformation(
            "Hardcover read: {Read} books read on Hardcover, {NotInLibrary} of them not in the library; {Marked} books marked as read",
            read.Count, notInLibrary, newlyRead);
        return new HardcoverReadRunSummary(read.Count, notInLibrary, newlyRead);
    }

    /// <summary>The Books page's books, with the ISBNs and ASINs they are known by and the Hardcover book a lookup found.</summary>
    private async Task<IReadOnlyList<HardcoverReadCandidate>> ReadCandidatesAsync(CancellationToken cancellationToken)
    {
        var catalog = await new BookCatalogReader(dbContext, libraries).ReadAsync(cancellationToken);
        var metadataById = await dbContext.Torrents.AsNoTracking()
            .Where(t => t.LibraryPath != null)
            .Select(t => new { t.Id, t.MetadataJson })
            .ToDictionaryAsync(t => t.Id, t => t.MetadataJson, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var lookups = await dbContext.BookLookups.AsNoTracking()
            .Where(l => l.Source != null)
            .Select(l => new { l.TorrentId, l.Source, l.MatchedBy, l.ExternalId, l.Isbn })
            .ToDictionaryAsync(l => l.TorrentId, StringComparer.OrdinalIgnoreCase, cancellationToken);

        return catalog.Books.Select(book =>
        {
            var metadata = metadataById.TryGetValue(book.Id, out var json) ? TorrentMetadataSerializer.Deserialize(json) : null;
            lookups.TryGetValue(book.Id, out var lookup);
            var lookedUpIsbn = lookup is null || metadata is null ? null
                : lookup.MatchedBy == BookLookup.ByIsbn ? lookup.Isbn
                : LookedUpIsbn.Fill(metadata.MediaType, metadata.Isbn, lookup.MatchedBy, lookup.Isbn);
            long? hardcoverId = lookup?.Source == BookLookup.Hardcover
                && long.TryParse(lookup.ExternalId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
            return new HardcoverReadCandidate(
                book.Id, book.Title, book.Authors, book.MediaType,
                BookIdentifiers.From([metadata?.Isbn, metadata?.Asin, lookedUpIsbn]), hardcoverId);
        }).ToList();
    }
}
