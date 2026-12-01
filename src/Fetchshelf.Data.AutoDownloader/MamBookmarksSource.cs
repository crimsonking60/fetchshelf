using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Lists;
using Fetchshelf.Core.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>
/// The `[[bookmarks_list]]`'s books: the torrents bookmarked on MAM, newest bookmark first, read through MAM's search
/// up to 1,000 a request (<see cref="MamSearchPager"/>) under the MAM gate. Each book is one torrent, under its MAM id,
/// and the importer gets that torrent with it (<see cref="KnownTorrent"/>) instead of searching for the book. A torrent
/// that is neither an audiobook nor an ebook, or that can't be read, is left out.
/// </summary>
public sealed class MamBookmarksSource(
    MamClient mamClient,
    MamAccessGate accessGate,
    string listName,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    ILogger? logger = null) : IListBookSource
{
    /// <summary>The most bookmarks read, 1,000 a request: a guard against a search that never ends, not a limit a list reaches.</summary>
    private const long MaxResults = 100_000;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));
    private readonly ILogger _logger = logger ?? NullLogger.Instance;
    private readonly Dictionary<string, MamTorrentRecord> _torrents = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<ListBook>> GetBooksAsync(CancellationToken cancellationToken = default)
    {
        _torrents.Clear();
        var books = new List<ListBook>();
        using var _ = await accessGate.AcquireAsync($"List {listName}", cancellationToken);
        await foreach (var page in MamSearchPager.ReadAsync(
            (offset, perPage, ct) => mamClient.SearchAsync(
                new MamSearchQuery { Target = MamSearchTarget.Bookmarks, PageOffset = offset, PerPage = perPage, ReturnDownloadLink = true }, ct),
            MaxResults, delay: _delay, cancellationToken: cancellationToken))
        {
            foreach (var record in page.Result.Data)
            {
                if (ToBook(record) is { } book && _torrents.TryAdd(book.ExternalId, record))
                {
                    books.Add(book);
                }
            }
        }

        return books;
    }

    public MamTorrentRecord? KnownTorrent(string externalId) => _torrents.GetValueOrDefault(externalId);

    private ListBook? ToBook(MamTorrentRecord record)
    {
        if (GrabMatching.TryMap(record) is not { } metadata)
        {
            _logger.LogDebug("Bookmarked MAM torrent {MamId} could not be read, left out", record.MamId);
            return null;
        }

        if (FilterMainTypeMapper.FromMediaType(metadata.MediaType) is not (FilterMainType.Audio or FilterMainType.Ebook))
        {
            _logger.LogDebug("Bookmarked MAM torrent {MamId} is neither an audiobook nor an ebook, left out", record.MamId);
            return null;
        }

        var series = metadata.Series.FirstOrDefault();
        return new ListBook(record.MamId.ToString(System.Globalization.CultureInfo.InvariantCulture), metadata.Title, metadata.Authors)
        {
            SeriesName = series?.Name,
            SeriesNumber = series?.Entries.FirstOrDefault() is { } entry ? (double)entry.FirstNumber : null,
        };
    }
}
