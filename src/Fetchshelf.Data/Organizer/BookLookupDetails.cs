using System.Text.Json;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Organizer;

/// <summary>
/// What `metadata.json`, `metadata.opf`, Audiobookshelf and OPDS take from a book's lookup (<see cref="BookLookupEntity"/>)
/// and from a year set by hand (<see cref="TorrentEntity.EditedPublishedYear"/>).
/// </summary>
public static class BookLookupDetails
{
    /// <param name="lookup">The book's lookup row, if any; one with no source (not found) adds nothing.</param>
    /// <param name="editedYear">The year set by hand, which comes before the looked-up one.</param>
    /// <param name="lookedUpDescription">
    /// `description = "lookup"`: the looked-up description in place of MAM's, though not of one written by hand.
    /// </param>
    public static LookedUpDetails From(BookLookupEntity? lookup, int? editedYear, TorrentMetadata metadata, bool lookedUpDescription)
    {
        var found = lookup is { Source: not null } ? lookup : null;
        if (found is null && editedYear is null)
        {
            return LookedUpDetails.None;
        }

        return new LookedUpDetails
        {
            PublishedYear = editedYear ?? found?.PublishedYear,
            Pages = found?.Pages,
            Genres = found?.GenresJson is { } json ? JsonSerializer.Deserialize<List<string>>(json) ?? [] : [],
            Description = lookedUpDescription && !metadata.DescriptionEditedByHand && !string.IsNullOrWhiteSpace(found?.Description)
                ? found.Description
                : null,
            Isbn = found is null ? null : LookedUpIsbn.Fill(metadata.MediaType, metadata.Isbn, found.MatchedBy, found.Isbn),
        };
    }

    /// <summary>The details of a torrent, read from the database.</summary>
    public static async Task<LookedUpDetails> ForAsync(
        FetchshelfDbContext dbContext, TorrentEntity torrent, TorrentMetadata metadata, bool lookedUpDescription, CancellationToken cancellationToken = default)
    {
        var lookup = await dbContext.BookLookups.AsNoTracking().FirstOrDefaultAsync(l => l.TorrentId == torrent.Id, cancellationToken);
        return From(lookup, torrent.EditedPublishedYear, metadata, lookedUpDescription);
    }
}
