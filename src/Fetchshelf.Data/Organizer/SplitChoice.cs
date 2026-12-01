using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Organizer;

/// <summary>
/// A collection's own choice to be split into its books or kept whole (<see cref="TorrentEntity.SplitCollection"/>),
/// set on its page or with the Torrents page's <b>Split collections</b>. Stored only as an exception to its library's
/// `split_collections`, so a later change of the library's setting still reaches it.
/// </summary>
public static class SplitChoice
{
    /// <summary>What is stored for <paramref name="split"/>: null when the library does the same anyway.</summary>
    public static bool? Stored(bool split, bool librarySplits) => split == librarySplits ? null : split;

    /// <summary>
    /// Whether the torrent's library splits collections (its `split_collections`, the global one unless it sets its own):
    /// the library that linked it, by name or by its folder or its books', else the library whose category it has. Else
    /// the global `split_collections`.
    /// </summary>
    public static async Task<bool> LibrarySplitsAsync(
        FetchshelfDbContext dbContext, FetchshelfSettings settings, TorrentEntity record, CancellationToken cancellationToken = default)
    {
        var path = record.LibraryPath
            ?? await dbContext.Torrents.AsNoTracking().Where(t => t.CollectionTorrentId == record.Id && t.LibraryPath != null)
                .Select(t => t.LibraryPath).FirstOrDefaultAsync(cancellationToken);
        var library = settings.Library.FirstOrDefault(l => l.Name is not null && l.Name == record.LinkerName)
            ?? (path is not null && LibraryFolders.IndexContaining(settings.Library, path) is { } index ? settings.Library[index] : null)
            ?? settings.Library.FirstOrDefault(l => l.Category is not null && l.Category == record.QBittorrentCategory);
        return library?.SplitCollections ?? settings.SplitCollections;
    }
}
