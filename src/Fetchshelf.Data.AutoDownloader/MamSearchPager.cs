using System.Runtime.CompilerServices;
using Fetchshelf.Clients.Mam;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>
/// One page of a search read through <see cref="MamSearchPager"/>.
/// </summary>
/// <param name="Number">Its number, from 1.</param>
/// <param name="Offset">The result it starts at.</param>
/// <param name="PerPage">How many results were asked for.</param>
/// <param name="Result">MAM's answer.</param>
/// <param name="Fresh">Its torrents not on an earlier page, in MAM's order.</param>
/// <param name="IsLast">Whether MAM has no more: the page is short, or reaches the count MAM gives.</param>
/// <param name="ReachedLimit">Whether the most results asked for are read while MAM may have more.</param>
public sealed record MamSearchPage(
    int Number, long Offset, long PerPage, MamSearchResult Result, IReadOnlyList<MamTorrentRecord> Fresh, bool IsLast, bool ReachedLimit)
{
    /// <summary>Whether MAM gave only torrents an earlier page had: it didn't move on, and reading on would repeat them.</summary>
    public bool NothingNew => Result.Data.Count > 0 && Fresh.Count == 0;
}

/// <summary>
/// Reads up to a number of results of one MAM search, asking for up to <see cref="MamSearchQuery.MaxPerPage"/> at a
/// time, so a long list takes a tenth of the requests it would at 100. Pages come as they are read, so a caller that has
/// what it needs stops part-way and no further request is made. The reading stops by itself at the end of MAM's results
/// (<see cref="MamSearchPage.IsLast"/>), at the limit, or at a page of torrents already seen. <see cref="MamClient"/>
/// itself keeps 400 ms between search requests; a caller that passes a delay waits <see cref="PolitenessDelay"/> before
/// each request after the first as well.
/// </summary>
public static class MamSearchPager
{
    public static readonly TimeSpan PolitenessDelay = TimeSpan.FromMilliseconds(400);

    /// <param name="search">Sends the search for one page: its offset and how many results to ask for.</param>
    /// <param name="maxResults">The most results to read.</param>
    /// <param name="perPage">The most results to ask for at a time, at most <see cref="MamSearchQuery.MaxPerPage"/>.</param>
    /// <param name="delay">Waits <see cref="PolitenessDelay"/> between requests; none of its own when null.</param>
    public static async IAsyncEnumerable<MamSearchPage> ReadAsync(
        Func<long, long, CancellationToken, Task<MamSearchResult>> search,
        long maxResults,
        long perPage = MamSearchQuery.MaxPerPage,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        perPage = Math.Clamp(perPage, 1, MamSearchQuery.MaxPerPage);
        var seen = new HashSet<long>();
        var offset = 0L;
        for (var number = 1; offset < maxResults; number++)
        {
            if (number > 1 && delay is not null)
            {
                await delay(PolitenessDelay, cancellationToken);
            }

            var asked = Math.Min(perPage, maxResults - offset);
            var result = await search(offset, asked, cancellationToken);
            // A torrent uploaded while the pages are read pushes the others down a place: it is seen twice, kept once.
            var fresh = result.Data.Where(record => seen.Add(record.MamId)).ToList();
            // MAM gives two counts, found and total; the larger is taken, so a count of the page alone doesn't end the
            // reading early.
            var count = Math.Max(result.Found, result.Total);
            var isLast = result.Data.Count < asked || (count > 0 && offset + asked >= count);
            var page = new MamSearchPage(number, offset, asked, result, fresh, isLast, !isLast && offset + asked >= maxResults);
            yield return page;
            if (page.IsLast || page.NothingNew)
            {
                yield break;
            }

            offset += asked;
        }
    }

    /// <summary>The largest <c>max_pages</c> × 100 results: <c>max_pages</c> counts hundreds of results.</summary>
    public static long ResultsFor(int maxPages) => maxPages * (long)MamSearchQuery.PerPageDefault;
}
