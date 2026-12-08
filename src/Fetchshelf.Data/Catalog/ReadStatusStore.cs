using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Catalog;

/// <summary>
/// Which books have been read (`read_status`), kept by record in the database and read per request, as it changes with
/// a click. A book marked as read that a better copy replaced makes that copy read too.
/// </summary>
public sealed class ReadStatusStore(FetchshelfDbContext dbContext, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>The ids of the books read: those marked, and the copies that replaced them.</summary>
    public async Task<IReadOnlySet<string>> ReadAsync(CancellationToken cancellationToken = default)
    {
        var marked = await dbContext.ReadBooks.AsNoTracking().Select(r => r.TorrentId).ToListAsync(cancellationToken);
        if (marked.Count == 0)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var replacedBy = await Replacements.ReadAsync(dbContext, marked, cancellationToken);
        return marked.Select(id => Replacements.Latest(id, replacedBy)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether this book has been read.</summary>
    public async Task<bool> IsReadAsync(string bookId, CancellationToken cancellationToken = default) =>
        (await ReadAsync(cancellationToken)).Contains(bookId);

    /// <summary>
    /// Marks the book as read, or not: unmarking also unmarks the copies it replaced, as they would make it read again. An
    /// id that is no record is left alone.
    /// </summary>
    public async Task SetAsync(string bookId, bool read, CancellationToken cancellationToken = default)
    {
        if (read)
        {
            if (!await IsReadAsync(bookId, cancellationToken) && await dbContext.Torrents.AnyAsync(t => t.Id == bookId, cancellationToken))
            {
                dbContext.ReadBooks.Add(new ReadBookEntity { TorrentId = bookId, ReadAt = _time.GetUtcNow() });
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return;
        }

        var marked = await dbContext.ReadBooks.AsNoTracking().Select(r => r.TorrentId).ToListAsync(cancellationToken);
        var replacedBy = await Replacements.ReadAsync(dbContext, marked, cancellationToken);
        var toUnmark = marked.Where(id => string.Equals(Replacements.Latest(id, replacedBy), bookId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (toUnmark.Count > 0)
        {
            await dbContext.ReadBooks.Where(r => toUnmark.Contains(r.TorrentId)).ExecuteDeleteAsync(cancellationToken);
        }
    }
}
