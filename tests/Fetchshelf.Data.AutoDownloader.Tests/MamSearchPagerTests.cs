using Fetchshelf.Clients.Mam;

namespace Fetchshelf.Data.AutoDownloader.Tests;

public sealed class MamSearchPagerTests
{
    private static MamTorrentRecord Record(long mamId) => new()
    {
        MamId = mamId,
        Title = $"Book {mamId}",
        Authors = new Dictionary<long, string>(),
        Narrators = new Dictionary<long, string>(),
        Series = [],
        MediaTypeId = 1,
        OldMainCategoryId = 13,
        FictionCategoryId = 1,
        LegacyCategoryId = 39,
        GenreCategoryIds = [],
        LanguageId = 1,
        FlagsRaw = 0,
        FileTypesRaw = "m4b",
        FileCount = 1,
        SizeRaw = "100 MiB",
        TagsRaw = string.Empty,
        UploaderId = 1,
        UploaderName = "uploader",
        UploadedAt = DateTimeOffset.UnixEpoch,
        Seeders = 1,
        Leechers = 0,
        TimesCompleted = 0,
        IsFree = false,
        IsPersonalFreeleech = false,
        IsFreeleechVip = false,
        IsVip = false,
        VipExpireUnixSeconds = 0,
    };

    /// <summary>A MAM with <paramref name="count"/> results, answering each search with the slice it asks for.</summary>
    private static (Func<long, long, CancellationToken, Task<MamSearchResult>> Search, List<(long Offset, long PerPage)> Requests) Mam(
        int count, bool giveCount = true, bool ignoreOffset = false)
    {
        var requests = new List<(long, long)>();
        Task<MamSearchResult> Search(long offset, long perPage, CancellationToken _)
        {
            requests.Add((offset, perPage));
            var start = ignoreOffset ? 0 : offset;
            var data = Enumerable.Range((int)start, (int)Math.Clamp(count - start, 0, perPage)).Select(i => Record(i + 1)).ToList();
            var total = giveCount ? count : 0;
            return Task.FromResult(new MamSearchResult { PerPage = (int)perPage, Start = (int)start, Total = total, Found = total, Data = data });
        }

        return (Search, requests);
    }

    private static async Task<List<MamSearchPage>> ReadAllAsync(IAsyncEnumerable<MamSearchPage> pages)
    {
        var read = new List<MamSearchPage>();
        await foreach (var page in pages)
        {
            read.Add(page);
        }

        return read;
    }

    [Fact]
    public async Task OnePageOf100_IsOneRequestFor100()
    {
        var (search, requests) = Mam(5000);

        var pages = await ReadAllAsync(MamSearchPager.ReadAsync(search, MamSearchPager.ResultsFor(1)));

        Assert.Equal([(0L, 100L)], requests);
        Assert.True(Assert.Single(pages).ReachedLimit);
    }

    [Fact]
    public async Task FiftyPages_Of2345Results_AreThreeRequestsOf1000_EndingAtTheShortOne()
    {
        var (search, requests) = Mam(2345);

        var pages = await ReadAllAsync(MamSearchPager.ReadAsync(search, MamSearchPager.ResultsFor(50)));

        Assert.Equal([(0L, 1000L), (1000L, 1000L), (2000L, 1000L)], requests);
        Assert.Equal([1000, 1000, 345], pages.Select(page => page.Result.Data.Count));
        Assert.True(pages[^1].IsLast);
        Assert.False(pages[^1].ReachedLimit);
    }

    [Fact]
    public async Task ALimitThatIsNotAThousand_AsksForWhatIsLeft()
    {
        var (search, requests) = Mam(5000);

        await ReadAllAsync(MamSearchPager.ReadAsync(search, MamSearchPager.ResultsFor(13)));

        Assert.Equal([(0L, 1000L), (1000L, 300L)], requests);
    }

    [Fact]
    public async Task AFullPageReachingMamsCount_IsTheLast()
    {
        var (search, requests) = Mam(2000);

        var pages = await ReadAllAsync(MamSearchPager.ReadAsync(search, 10_000));

        Assert.Equal(2, requests.Count);
        Assert.True(pages[^1].IsLast);
    }

    [Fact]
    public async Task WithoutACountFromMam_PagesAreReadUntilAShortOne()
    {
        var (search, requests) = Mam(2000, giveCount: false);

        await ReadAllAsync(MamSearchPager.ReadAsync(search, 10_000));

        Assert.Equal(3, requests.Count);
    }

    [Fact]
    public async Task StoppingPartWayThroughAPage_MakesNoFurtherRequest()
    {
        var (search, requests) = Mam(5000);

        await foreach (var page in MamSearchPager.ReadAsync(search, 5000))
        {
            Assert.Equal(1000, page.Result.Data.Count);
            break;
        }

        Assert.Single(requests);
    }

    [Fact]
    public async Task APageOfTorrentsAlreadySeen_StopsTheReading()
    {
        var (search, requests) = Mam(5000, ignoreOffset: true);

        var pages = await ReadAllAsync(MamSearchPager.ReadAsync(search, 5000));

        Assert.Equal(2, requests.Count);
        Assert.True(pages[^1].NothingNew);
        Assert.Equal(1000, pages.Sum(page => page.Fresh.Count));
    }

    [Fact]
    public async Task TheDelay_IsWaitedBetweenRequestsOnly()
    {
        var (search, _) = Mam(2345);
        var waits = new List<TimeSpan>();

        await ReadAllAsync(MamSearchPager.ReadAsync(search, 5000, delay: (wait, _) =>
        {
            waits.Add(wait);
            return Task.CompletedTask;
        }));

        Assert.Equal([MamSearchPager.PolitenessDelay, MamSearchPager.PolitenessDelay], waits);
    }

    [Fact]
    public async Task ASmallerPerPage_IsKept()
    {
        var (search, requests) = Mam(250);

        await ReadAllAsync(MamSearchPager.ReadAsync(search, 10_000, perPage: 100));

        Assert.Equal([(0L, 100L), (100L, 100L), (200L, 100L)], requests);
    }
}
