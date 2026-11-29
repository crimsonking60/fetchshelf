using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>
/// The library copies the Upgrade job searches, in the order it takes them: those that could be in a better format, in the
/// configured libraries; never searched first, then the longest ago. The job reads its due copies from here, and the
/// pages what it will search and when.
/// </summary>
public sealed class UpgradeQueue
{
    /// <summary>One copy the Upgrade job searches.</summary>
    /// <param name="DueAt">When it is next due a search: its last search and `search_again_after`; null when never searched.</param>
    public sealed record Entry(string TorrentId, DateTimeOffset? LastSearchedAt, DateTimeOffset? DueAt)
    {
        public bool IsDue(DateTimeOffset now) => DueAt is not { } due || due <= now;
    }

    private UpgradeQueue(IReadOnlyList<Entry> entries) => Entries = entries;

    /// <summary>Every copy that could be better, in the order the job takes them: due first, then by when each is due.</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>The copies due a search by <paramref name="now"/>, the first ones in <see cref="Entries"/>.</summary>
    public IEnumerable<Entry> Due(DateTimeOffset now) => Entries.TakeWhile(e => e.IsDue(now));

    /// <summary>Whether the Upgrade job searches this copy at all, whether it is due or not.</summary>
    public static bool Searches(TorrentEntity torrent, UpgradeSettings settings, FormatPreferenceLists preferenceLists) =>
        torrent is { LibraryPath: not null, ReplacedWithTorrentId: null, CollectionTorrentId: null }
        && (torrent.ChosenAudioExtension != null || torrent.ChosenEbookExtension != null)
        && (settings.Libraries.Count == 0 || (torrent.LinkerName is { } linker && settings.Libraries.Contains(linker)))
        && CouldBeUpgraded(torrent, preferenceLists);

    /// <summary>When the copy is next due a search; null when it was never searched, so it is due now.</summary>
    public static DateTimeOffset? DueAt(DateTimeOffset? lastSearchedAt, UpgradeSettings settings) =>
        lastSearchedAt + TimeSpan.FromDays(settings.SearchAgainAfter);

    /// <summary>
    /// Reads the queue. Only the columns that decide it are read for the whole library; the pages and the job load the
    /// copies they need whole.
    /// </summary>
    public static async Task<UpgradeQueue> ReadAsync(
        FetchshelfDbContext dbContext, UpgradeSettings settings, FormatPreferenceLists preferenceLists, CancellationToken cancellationToken = default)
    {
        // A book of a split collection isn't searched for: it came with its collection, and many come at once.
        var query = dbContext.Torrents.AsNoTracking().Where(t => t.LibraryPath != null && t.ReplacedWithTorrentId == null
            && t.CollectionTorrentId == null
            && (t.ChosenAudioExtension != null || t.ChosenEbookExtension != null));
        if (settings.Libraries.Count > 0)
        {
            query = query.Where(t => t.LinkerName != null && settings.Libraries.Contains(t.LinkerName));
        }

        var rows = await query
            .Select(t => new TorrentEntity
            {
                Id = t.Id,
                MamId = t.MamId,
                Title = string.Empty,
                NormalizedTitleKey = string.Empty,
                // Only needed for the media type of a copy whose column is empty, which happens when its metadata can't be read.
                MetadataJson = t.MediaType == null ? t.MetadataJson : string.Empty,
                MediaType = t.MediaType,
                CreatedAt = t.CreatedAt,
                LibraryPath = t.LibraryPath,
                LinkerName = t.LinkerName,
                ChosenAudioExtension = t.ChosenAudioExtension,
                ChosenEbookExtension = t.ChosenEbookExtension,
                UpgradeSearchedAt = t.UpgradeSearchedAt,
            })
            .ToListAsync(cancellationToken);

        // SQLite can't compare DateTimeOffset values, so the order is made here.
        var entries = rows.Where(t => CouldBeUpgraded(t, preferenceLists))
            .OrderBy(t => t.UpgradeSearchedAt ?? DateTimeOffset.MinValue)
            .ThenBy(t => t.CreatedAt)
            .Select(t => new Entry(t.Id, t.UpgradeSearchedAt, DueAt(t.UpgradeSearchedAt, settings)))
            .ToList();
        return new UpgradeQueue(entries);
    }

    private static bool CouldBeUpgraded(TorrentEntity torrent, FormatPreferenceLists preferenceLists)
    {
        try
        {
            return LibraryCopyRank.CouldBeUpgraded(torrent, preferenceLists);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return false; // unreadable metadata and no media type: nothing to search for
        }
    }
}
