using Fetchshelf.Core.AutoDownloader;

namespace Fetchshelf.Core.AutoDownloader.Tests;

public class DownloadQueueForecastTests
{
    private static readonly SafetyBuffers NoBuffers = new(0, 0, []);

    private static DownloadRunBudget Budget(long unsatLimit = 20, long unsatCount = 0, long wedges = 10, long ratioBytes = 1_000) =>
        new(unsatLimit, unsatCount, wedges, ratioBytes);

    [Fact]
    public void CountStartable_EverythingFits_CountsTheWholeQueue() =>
        Assert.Equal(2, DownloadQueueForecast.CountStartable(
            [new(SelectedTorrentCost.Ratio, 100, null), new(SelectedTorrentCost.GlobalFreeleech, 5_000, null)], Budget(), NoBuffers));

    [Fact]
    public void CountStartable_RatioBudget_IsUsedUpAlongTheQueue()
    {
        // 600 + 600 would pass the 1,000 budget; the free one after them costs no ratio.
        QueuedTorrent[] queue =
        [
            new(SelectedTorrentCost.Ratio, 600, null),
            new(SelectedTorrentCost.Ratio, 600, null),
            new(SelectedTorrentCost.Vip, 600, null),
        ];

        Assert.Equal(2, DownloadQueueForecast.CountStartable(queue, Budget(), NoBuffers));
    }

    [Fact]
    public void CountStartable_UnsatSlots_StopAtTheTorrentsOwnBuffer()
    {
        // 20 allowed, 17 in use: the global buffer of 1 leaves 2 slots; "careful" keeps 3 free and gets none.
        var buffers = new SafetyBuffers(1, 0, [new BlockBuffers("careful", 3, null)]);
        QueuedTorrent[] queue =
        [
            new(SelectedTorrentCost.Vip, 1, "careful"),
            new(SelectedTorrentCost.Vip, 1, null),
            new(SelectedTorrentCost.Vip, 1, null),
            new(SelectedTorrentCost.Vip, 1, null),
        ];

        Assert.Equal(2, DownloadQueueForecast.CountStartable(queue, Budget(unsatCount: 17), buffers));
    }

    [Fact]
    public void CountStartable_UseWedge_NeedsAWedgeBeyondTheBufferAndSpendsIt()
    {
        var buffers = new SafetyBuffers(0, 1, []);
        QueuedTorrent[] queue = [new(SelectedTorrentCost.UseWedge, 1, null), new(SelectedTorrentCost.UseWedge, 1, null)];

        Assert.Equal(1, DownloadQueueForecast.CountStartable(queue, Budget(wedges: 2), buffers));
    }

    [Fact]
    public void CountStartable_TryWedgeWithoutWedges_StillStartsWithinTheRatioBudget() =>
        Assert.Equal(1, DownloadQueueForecast.CountStartable([new(SelectedTorrentCost.TryWedge, 100, null)], Budget(wedges: 0), NoBuffers));

    [Fact]
    public void CountStartable_UseWedge_StartsWithTheRatioBudgetSpent() =>
        Assert.Equal(1, DownloadQueueForecast.CountStartable([new(SelectedTorrentCost.UseWedge, 5_000, null)], Budget(ratioBytes: 0), NoBuffers));

    [Fact]
    public void CountStartable_TryWedgeThatGetsAWedge_LeavesTheRatioBudgetForTheNext()
    {
        // The try_wedge torrent takes a wedge, so the 1,000 bytes of budget are still there for the ratio one after it.
        QueuedTorrent[] queue = [new(SelectedTorrentCost.TryWedge, 900, null), new(SelectedTorrentCost.Ratio, 900, null)];

        Assert.Equal(2, DownloadQueueForecast.CountStartable(queue, Budget(), NoBuffers));
    }

    [Fact]
    public void Explain_SaysWhyEachWaits_WithTheNumbersItMeets()
    {
        // 2 slots free beyond the buffer of 1, 500 bytes of ratio budget, 2 wedges with a buffer of 1.
        var queue = new[]
        {
            new QueuedTorrent(SelectedTorrentCost.Ratio, 300, null, MamId: 1),
            new QueuedTorrent(SelectedTorrentCost.Ratio, 300, null, MamId: 2),
            new QueuedTorrent(SelectedTorrentCost.UseWedge, 900, null, MamId: 3),
            new QueuedTorrent(SelectedTorrentCost.UseWedge, 900, null, MamId: 4),
        };

        var entries = DownloadQueueForecast.Explain(queue, new DownloadRunBudget(10, 7, 2, 500), new SafetyBuffers(1, 1, []));

        // The last finds neither a slot nor a wedge beyond the buffers; the wedge is named, as the harder block.
        Assert.Equal([QueueWait.Starts, QueueWait.OverRatioBudget, QueueWait.Starts, QueueWait.NoWedge], entries.Select(e => e.Wait));
        // The second fits the account's budget alone: only the first, ahead of it, takes what it needs.
        Assert.True(entries[1].Behind);
        Assert.Equal(200, entries[1].RatioBudgetBytes);
        // The last finds the slots the two started before it took: 9 of 10 in use.
        Assert.Equal((9L, 10L, 1), (entries[3].UnsatCount, entries[3].UnsatLimit, entries[3].UnsatBuffer));
        Assert.True(entries[3].Behind);
        Assert.Equal(2, DownloadQueueForecast.CountStartable(queue, new DownloadRunBudget(10, 7, 2, 500), new SafetyBuffers(1, 1, [])));
    }

    [Fact]
    public void Explain_ATorrentTheAccountCantTakeAtAll_IsNotBehind()
    {
        var entries = DownloadQueueForecast.Explain(
            [new QueuedTorrent(SelectedTorrentCost.UseWedge, 100, null)], new DownloadRunBudget(10, 0, 1, 1_000), new SafetyBuffers(0, 1, []));

        var entry = Assert.Single(entries);
        Assert.Equal(QueueWait.NoWedge, entry.Wait);
        Assert.False(entry.Behind);
    }

    [Fact]
    public void Explain_NoWedgeAndNoUnsatSlot_NamesTheWedge()
    {
        // Slots free up with time; a wedge has to be bought, so it is the reason given.
        var entries = DownloadQueueForecast.Explain(
            [new QueuedTorrent(SelectedTorrentCost.UseWedge, 100, null)], Budget(unsatLimit: 20, unsatCount: 20, wedges: 0), NoBuffers);

        Assert.Equal(QueueWait.NoWedge, Assert.Single(entries).Wait);
    }
}
