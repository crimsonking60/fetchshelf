using System.Text.Json;
using Fetchshelf.Clients.Abs;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.Organizer;

/// <summary>What one lookup pass did: books found, books looked up and not found, and books left for later runs.</summary>
public sealed record BookLookupRunSummary(int Found, int NotFound, int Waiting)
{
    public int LookedUp => Found + NotFound;
}

/// <summary>`metadata_lookups`: the most books one Link run looks up; 0 looks up none.</summary>
/// <param name="MamGenreNames">`genres = true`: the looked-up genres go into the metadata files after MAM's.</param>
/// <param name="LookedUpDescription">`description = "lookup"`: the looked-up description goes into them in place of MAM's.</param>
public sealed record BookLookupOptions(int MaxPerRun, bool MamGenreNames = false, bool LookedUpDescription = false);

/// <summary>
/// With `metadata_lookups` above 0, looks linked books up at Hardcover and Open Library at the end of every Link run, after
/// covers, newest first, at most `metadata_lookups` a run, and stores what was found in <see cref="BookLookupEntity"/>,
/// apart from MAM's metadata. A book is looked up when it has no row, again 90 days after it wasn't found, and a year after
/// it was, as the sources improve. Ebooks, audiobooks, comics and manga are looked up, each book of a split collection by
/// its own title and author; a torrent that is itself a collection, or an omnibus entry (<c>1-3</c>), isn't, as the answer
/// would be one of its books'; nor are periodicals, musicology and radio. A comic book is looked up by its ISBN only:
/// the sources list collected volumes, not single issues, which seldom have one. When a lookup changes what a book's
/// metadata files hold (<see cref="BookLookupDetails"/>), they are written again, under <see cref="LibraryWriteGate"/>,
/// and its Audiobookshelf item gets the change; when it gives a book without an ISBN one, its cover is looked for again.
/// </summary>
public sealed class BookLookupWriter(
    FetchshelfDbContext dbContext,
    BookLookupOptions options,
    IBookLookupSource? source = null,
    TimeProvider? timeProvider = null,
    ILogger<BookLookupWriter>? logger = null,
    IReadOnlyList<Library>? libraries = null,
    LibraryWriteGate? writeGate = null,
    AbsClient? absClient = null)
{
    /// <summary>When a book not found is looked up again.</summary>
    public static readonly TimeSpan NotFoundAgainAfter = TimeSpan.FromDays(90);

    /// <summary>When a book found is looked up again.</summary>
    public static readonly TimeSpan FoundAgainAfter = TimeSpan.FromDays(365);

    private static readonly string[] LookedUpTypes =
        [nameof(MediaType.Ebook), nameof(MediaType.Audiobook), nameof(MediaType.ComicBook), nameof(MediaType.Manga)];

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ILogger<BookLookupWriter> _logger = logger ?? NullLogger<BookLookupWriter>.Instance;
    private readonly LibraryWriteGate _writeGate = writeGate ?? new LibraryWriteGate();

    public async Task<BookLookupRunSummary> RunAsync(CancellationToken cancellationToken = default)
    {
        if (source is null || options.MaxPerRun <= 0)
        {
            return new BookLookupRunSummary(0, 0, 0);
        }

        var now = _time.GetUtcNow();
        // SQLite can't order or compare DateTimeOffset values, so the due books are found here, from a few columns.
        var candidates = await (
                from torrent in dbContext.Torrents.AsNoTracking()
                where torrent.LibraryPath != null && torrent.CollectionBookCount == null && torrent.MediaType != null && LookedUpTypes.Contains(torrent.MediaType)
                join lookup in dbContext.BookLookups.AsNoTracking() on torrent.Id equals lookup.TorrentId into lookups
                from lookup in lookups.DefaultIfEmpty()
                select new { torrent.Id, torrent.CreatedAt, Found = lookup == null ? (bool?)null : lookup.Source != null, CheckedAt = lookup == null ? (DateTimeOffset?)null : lookup.CheckedAt })
            .ToListAsync(cancellationToken);
        var due = candidates
            .Where(c => c.CheckedAt is not { } checkedAt || now - checkedAt >= (c.Found == true ? FoundAgainAfter : NotFoundAgainAfter))
            .OrderByDescending(c => c.CreatedAt)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => c.Id)
            .ToList();

        var (found, notFound, looked) = (0, 0, 0);
        var waiting = 0;
        var stopped = false;
        foreach (var id in due)
        {
            if (stopped || looked >= options.MaxPerRun)
            {
                waiting++;
                continue;
            }

            var torrent = await dbContext.Torrents.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
            if (torrent is null)
            {
                continue;
            }

            var metadata = TorrentMetadataSerializer.Deserialize(torrent.MetadataJson);
            var query = CoverQuery.For(torrent.MamId, metadata);
            if (metadata.MediaType == MediaType.ComicBook)
            {
                // The sources list collected volumes and graphic novels, not single issues: a comic is found by its ISBN
                // only, which an issue seldom has, never by a title search that would find another book.
                query = query with { Title = string.Empty, Authors = [] };
            }

            if (IsOmnibus(metadata) || (metadata.MediaType == MediaType.ComicBook && query.Isbn is null) || !source.CanFind(query))
            {
                // Settled without a request: nothing a source can find it by, or the answer would be one of its books'.
                await StoreAsync(torrent, metadata, null, now, cancellationToken);
                continue;
            }

            looked++;
            BookLookupResult? result;
            try
            {
                result = await source.FindAsync(query, cancellationToken);
            }
            catch (CoverSourceRefusedException ex)
            {
                _logger.LogWarning("Stopped looking books up: {Error} The rest are looked up in a later run", ex.Message);
                stopped = true;
                waiting++;
                continue;
            }
            catch (CoverSourceDeferredException)
            {
                waiting++;
                continue;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                // Says nothing about the book: it is looked up again in a later run.
                _logger.LogInformation("Looking up {Title} failed: {Error}", torrent.Title, ex.Message);
                waiting++;
                continue;
            }

            await StoreAsync(torrent, metadata, result, now, cancellationToken);
            if (result is null)
            {
                notFound++;
                _logger.LogInformation("Looked up {Title}: found nowhere", torrent.Title);
            }
            else
            {
                found++;
                _logger.LogInformation(
                    "Looked up {Title}: found at {Source} by {MatchedBy}{Year}", torrent.Title, result.Source, result.MatchedBy,
                    result.PublishedYear is { } year ? $", first published {year}" : string.Empty);
            }
        }

        if (waiting > 0)
        {
            _logger.LogInformation("Book lookups: {Count} more books are looked up in the next runs", waiting);
        }

        return new BookLookupRunSummary(found, notFound, waiting);
    }

    /// <summary>Deletes the lookups of a torrent and of a split collection's books, so they are looked up again.</summary>
    public static Task ForgetAsync(FetchshelfDbContext dbContext, string torrentId, CancellationToken cancellationToken = default) =>
        dbContext.BookLookups
            .Where(l => l.TorrentId == torrentId || dbContext.Torrents.Any(t => t.Id == l.TorrentId && t.CollectionTorrentId == torrentId))
            .ExecuteDeleteAsync(cancellationToken);

    /// <summary>An omnibus entry, such as <c>1-3</c>, is several books: a lookup would find one of them.</summary>
    private static bool IsOmnibus(TorrentMetadata metadata) =>
        metadata.Series.Any(series => series.Entries.Any(entry => entry.Kind == SeriesEntryKind.Range));

    private async Task StoreAsync(
        TorrentEntity torrent, TorrentMetadata metadata, BookLookupResult? result, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = await dbContext.BookLookups.FirstOrDefaultAsync(l => l.TorrentId == torrent.Id, cancellationToken);
        var before = DetailsOf(row);
        if (row is null)
        {
            row = new BookLookupEntity { TorrentId = torrent.Id, CheckedAt = now };
            dbContext.BookLookups.Add(row);
        }

        row.CheckedAt = now;
        row.Source = result?.Source;
        row.MatchedBy = result?.MatchedBy;
        row.ExternalId = result?.ExternalId;
        row.Url = result?.Url;
        row.PublishedYear = result?.PublishedYear;
        row.PublishedYearSource = result?.PublishedYear is null ? null : result.YearSource ?? result.Source;
        row.Pages = result?.Pages;
        row.Isbn = result?.Isbn;
        row.Description = result?.Description;
        row.SeriesJson = result is { Series.Count: > 0 } ? JsonSerializer.Serialize(result.Series.Select(s => new { name = s.Name, position = s.Position, details = s.Details })) : null;
        row.GenresJson = result is { Genres.Count: > 0 } ? JsonSerializer.Serialize(result.Genres) : null;
        row.Compilation = result?.Compilation;

        var after = DetailsOf(row);
        if (after.Isbn is not null && after.Isbn != before.Isbn)
        {
            torrent.CoverCheckedAt = null; // looked for again, by the ISBN found
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        if (!after.Equals(before))
        {
            await ApplyAsync(torrent, metadata, after, cancellationToken);
        }

        LookedUpDetails DetailsOf(BookLookupEntity? lookup) =>
            BookLookupDetails.From(lookup, torrent.EditedPublishedYear, metadata, options.LookedUpDescription);
    }

    /// <summary>
    /// The book's metadata files written again with what the lookup changed, when its library writes them, and its
    /// Audiobookshelf item updated. A failure is logged: the files get it at the book's next relink.
    /// </summary>
    private async Task ApplyAsync(TorrentEntity torrent, TorrentMetadata metadata, LookedUpDetails lookedUp, CancellationToken cancellationToken)
    {
        if (torrent.LibraryPath is { } folder && libraries is not null
            && LibraryFolders.IndexContaining(libraries, folder) is { } index && LibraryMetadataFiles.AreWritten(libraries[index]))
        {
            // The Link and Clean jobs and bulk actions change library folders too; the folder is checked again under the gate.
            using var gate = await _writeGate.AcquireAsync(cancellationToken);
            try
            {
                if (Directory.Exists(folder))
                {
                    LibraryMetadataFiles.Write(libraries[index], folder, metadata, options.MamGenreNames, lookedUp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Could not write the metadata files of {Title} with what was looked up: {Error}", torrent.Title, ex.Message);
            }
        }

        if (absClient is not null && torrent.AbsId is { } absId)
        {
            try
            {
                await absClient.UpdateItemMetadataAsync(absId, metadata, lookedUp, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning("Could not give Audiobookshelf what was looked up for {Title}: {Error}", torrent.Title, ex.Message);
            }
        }
    }
}
