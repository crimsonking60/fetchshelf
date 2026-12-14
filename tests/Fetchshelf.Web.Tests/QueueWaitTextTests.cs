using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Data.Entities;
using Fetchshelf.Web.Pages.Queue;

namespace Fetchshelf.Web.Tests;

public sealed class QueueWaitTextTests
{
    private static QueueForecastEntry Entry(QueueWait wait, bool behind = false) =>
        new(new QueuedTorrent(SelectedTorrentCost.Ratio, 3L << 30, null), wait, behind, 40, 38, 10, 1L << 30, 2, 3);

    [Fact]
    public void Line_SaysWhatTheNextRunWouldDo_WithTheNumbers()
    {
        Assert.Equal("Starts at the next Download run", QueueWaitText.Line(Entry(QueueWait.Starts), 0, 2));
        Assert.Equal("Waits: no unsatisfied-snatch slot is free (38 of 40 in use, unsat_buffer 10)", QueueWaitText.Line(Entry(QueueWait.NoUnsatSlot), 0, 2));
        Assert.Equal(
            "Waits: the ratio budget left is 1.0 GiB, less than the 3.0 GiB it needs (min_ratio 1.5)",
            QueueWaitText.Line(Entry(QueueWait.OverRatioBudget), 0, 1.5));
        Assert.Equal("Waits: no freeleech wedge to spare (2 left, wedge_buffer 3)", QueueWaitText.Line(Entry(QueueWait.NoWedge), 0, 2));
    }

    [Fact]
    public void Line_OneOnlyTheRowsAboveHoldBack_SaysSo()
    {
        Assert.Equal(
            "Waits behind the 3 above it that start first; after them, no unsatisfied-snatch slot is free (38 of 40 in use, unsat_buffer 10)",
            QueueWaitText.Line(Entry(QueueWait.NoUnsatSlot, behind: true), 3, 2));
        Assert.StartsWith("the torrents ahead of it in the queue come first, and after them ", QueueWaitText.MessageReason(Entry(QueueWait.NoWedge, behind: true), 2));
    }

    [Fact]
    public void LastRun_SaysOnlyWhatTheForecastCantSee()
    {
        Assert.StartsWith("no longer free on MAM", QueueWaitText.LastRun("NoLongerFree", null));
        Assert.Equal("failed: qBittorrent didn't answer", QueueWaitText.LastRun(SelectedTorrentEntity.FailedOutcome, "qBittorrent didn't answer"));
        Assert.Equal("not reached: the run stopped at Lantern: MAM refused", QueueWaitText.LastRun(SelectedTorrentEntity.NotReachedOutcome, "the run stopped at Lantern: MAM refused"));
        Assert.Null(QueueWaitText.LastRun("NoUnsatSlot", null));
        Assert.Null(QueueWaitText.LastRun(null, null));
    }
}
