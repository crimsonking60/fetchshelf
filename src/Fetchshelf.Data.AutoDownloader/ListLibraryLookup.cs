using System.Text.Json;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Lists;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>Whether the library already has a list's book in one format, as a list's runs and a match by hand ask it.</summary>
internal static class ListLibraryLookup
{
    /// <summary>
    /// The MAM id of a recorded torrent that is the book in this format: by an ISBN of the book's that a lookup found for
    /// it (<see cref="LookedUpIsbn"/>, or the edition of MAM's own ISBN), else by its title; null when there is none.
    /// </summary>
    public static async Task<long?> FindAsync(FetchshelfDbContext dbContext, ListItemEntity item, IReadOnlyList<string> authors, FilterMainType side, CancellationToken cancellationToken)
    {
        if (await FindByIsbnAsync(dbContext, item, side, cancellationToken) is { } byIsbn)
        {
            return byIsbn;
        }

        var normalizedTitle = TitleNormalizer.Normalize(item.BookTitle);
        var candidates = await dbContext.Torrents.AsNoTracking()
            .Where(t => t.NormalizedTitleKey == normalizedTitle)
            .Select(t => new { t.MamId, t.MetadataJson })
            .ToListAsync(cancellationToken);

        return ListLibraryMatcher.FindMatch(
            item.BookTitle, authors, side,
            candidates.Select(c => new ListCandidate<long> { Metadata = TorrentMetadataSerializer.Deserialize(c.MetadataJson), Payload = c.MamId }))?.Payload;
    }

    private static async Task<long?> FindByIsbnAsync(FetchshelfDbContext dbContext, ListItemEntity item, FilterMainType side, CancellationToken cancellationToken)
    {
        var identifiers = item.IdentifiersJson is { } json ? JsonSerializer.Deserialize<List<string>>(json) ?? [] : [];
        if (identifiers.Count == 0)
        {
            return null;
        }

        var found = await (
                from lookup in dbContext.BookLookups.AsNoTracking()
                where lookup.Source != null && lookup.Isbn != null && identifiers.Contains(lookup.Isbn)
                join torrent in dbContext.Torrents.AsNoTracking() on lookup.TorrentId equals torrent.Id
                select new { torrent.MamId, torrent.MetadataJson, lookup.MatchedBy, lookup.Isbn })
            .ToListAsync(cancellationToken);
        foreach (var candidate in found)
        {
            var metadata = TorrentMetadataSerializer.Deserialize(candidate.MetadataJson);
            var isBook = candidate.MatchedBy == "isbn" || LookedUpIsbn.Fill(metadata.MediaType, metadata.Isbn, candidate.MatchedBy, candidate.Isbn) is not null;
            if (isBook && FilterMainTypeMapper.FromMediaType(metadata.MediaType) == side)
            {
                return candidate.MamId;
            }
        }

        return null;
    }
}
