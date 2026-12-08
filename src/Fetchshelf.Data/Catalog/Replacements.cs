using Fetchshelf.Core.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Catalog;

/// <summary>Which records were replaced by better copies, for what is kept by record (shelves, read status) to follow them.</summary>
internal static class Replacements
{
    /// <summary>The replacement chains from these records, as far as <see cref="ShelfResolver.MaxReplacements"/> steps.</summary>
    public static async Task<Dictionary<string, string>> ReadAsync(FetchshelfDbContext dbContext, List<string> ids, CancellationToken cancellationToken)
    {
        var replacedBy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var toRead = ids;
        for (var step = 0; step < ShelfResolver.MaxReplacements && toRead.Count > 0; step++)
        {
            var next = await dbContext.Torrents.AsNoTracking()
                .Where(t => toRead.Contains(t.Id) && t.ReplacedWithTorrentId != null)
                .Select(t => new { t.Id, t.ReplacedWithTorrentId })
                .ToListAsync(cancellationToken);
            foreach (var torrent in next)
            {
                replacedBy[torrent.Id] = torrent.ReplacedWithTorrentId!;
            }

            toRead = next.Select(t => t.ReplacedWithTorrentId!).Where(id => !replacedBy.ContainsKey(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        return replacedBy;
    }

    /// <summary>The copy that replaced <paramref name="id"/> in the end, or <paramref name="id"/> itself.</summary>
    public static string Latest(string id, IReadOnlyDictionary<string, string> replacedBy)
    {
        for (var step = 0; step < ShelfResolver.MaxReplacements && replacedBy.TryGetValue(id, out var better); step++)
        {
            id = better;
        }

        return id;
    }
}
