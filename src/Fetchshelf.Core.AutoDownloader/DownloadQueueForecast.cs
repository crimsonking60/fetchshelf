namespace Fetchshelf.Core.AutoDownloader;

/// <summary>A selection waiting for the Download job: its cost, size, and the autograb that queued it, if any.</summary>
/// <param name="MamId">The torrent, so a caller can find its own entry in <see cref="DownloadQueueForecast.Explain"/>.</param>
public sealed record QueuedTorrent(SelectedTorrentCost Cost, long SizeBytes, string? GrabberName, long MamId = 0);

/// <summary>What the next Download run would do with one waiting selection, by the account's numbers.</summary>
public enum QueueWait
{
    /// <summary>It would be started.</summary>
    Starts,

    /// <summary>Starting it would leave fewer free unsatisfied-snatch slots than its `unsat_buffer`.</summary>
    NoUnsatSlot,

    /// <summary>It spends ratio, and is larger than the ratio budget left.</summary>
    OverRatioBudget,

    /// <summary>Its cost is a wedge, and none is left beyond its `wedge_buffer`.</summary>
    NoWedge,
}

/// <summary>
/// One selection's place in the forecast, with the numbers it meets: those left once the selections ahead of it in the
/// queue have taken their share, as the Download job would meet them.
/// </summary>
/// <param name="Behind">
/// Whether it waits only because those ahead of it take what is left: by the account's numbers alone it would start.
/// </param>
public sealed record QueueForecastEntry(
    QueuedTorrent Torrent,
    QueueWait Wait,
    bool Behind,
    long UnsatLimit,
    long UnsatCount,
    int UnsatBuffer,
    long RatioBudgetBytes,
    long WedgesAvailable,
    int WedgeBuffer);

/// <summary>How much of the queue the account's numbers would let the Download job start.</summary>
public static class DownloadQueueForecast
{
    /// <summary>
    /// Goes through the queue in order with the Download job's own checks (a free unsatisfied-snatch slot beyond
    /// `unsat_buffer`, room in the ratio budget, a wedge beyond `wedge_buffer`) and counts the torrents that pass,
    /// using up the budget as the job would. An estimate: the job also finds torrents that are already in qBittorrent or
    /// no longer free, which only MAM and qBittorrent can say.
    /// </summary>
    public static int CountStartable(IEnumerable<QueuedTorrent> queue, DownloadRunBudget budget, SafetyBuffers buffers) =>
        Explain(queue, budget, buffers).Count(e => e.Wait == QueueWait.Starts);

    /// <summary>
    /// The same walk as <see cref="CountStartable"/>, with what becomes of each selection and why: one entry per
    /// torrent, in queue order. The budget is used up as the walk goes.
    /// </summary>
    public static IReadOnlyList<QueueForecastEntry> Explain(IEnumerable<QueuedTorrent> queue, DownloadRunBudget budget, SafetyBuffers buffers)
    {
        var (startUnsat, startWedges, startRatio) = (budget.UnsatCount, budget.WedgesAvailable, budget.RatioBudgetBytes);
        var entries = new List<QueueForecastEntry>();
        foreach (var torrent in queue)
        {
            var (unsatBuffer, wedgeBuffer) = (buffers.UnsatBufferFor(torrent.GrabberName), buffers.WedgeBufferFor(torrent.GrabberName));
            var wait = Check(torrent, budget.UnsatLimit, budget.UnsatCount, budget.WedgesAvailable, budget.RatioBudgetBytes, unsatBuffer, wedgeBuffer);
            var behind = wait != QueueWait.Starts
                && Check(torrent, budget.UnsatLimit, startUnsat, startWedges, startRatio, unsatBuffer, wedgeBuffer) == QueueWait.Starts;
            entries.Add(new QueueForecastEntry(
                torrent, wait, behind, budget.UnsatLimit, budget.UnsatCount, unsatBuffer, budget.RatioBudgetBytes, budget.WedgesAvailable, wedgeBuffer));
            if (wait != QueueWait.Starts)
            {
                continue;
            }

            var withWedge = torrent.Cost is SelectedTorrentCost.UseWedge or SelectedTorrentCost.TryWedge
                && DownloadBudget.DecideWedge(torrent.Cost, budget.WedgesAvailable, wedgeBuffer, isAlreadyFree: false) == WedgeDecision.UseWedge;
            if (withWedge)
            {
                budget.WedgeSpent();
            }

            budget.Started(torrent.Cost, torrent.SizeBytes, withWedge);
        }

        return entries;
    }

    /// <summary>
    /// The Download job's checks against the given numbers. A torrent must pass them all, so their order only picks the
    /// reason given when it fails more than one: the hardest block first. A missing wedge has to be bought, while slots
    /// free up and the ratio budget grows with time.
    /// </summary>
    private static QueueWait Check(
        QueuedTorrent torrent, long unsatLimit, long unsatCount, long wedges, long ratioBudgetBytes, int unsatBuffer, int wedgeBuffer)
    {
        if (torrent.Cost is SelectedTorrentCost.UseWedge or SelectedTorrentCost.TryWedge
            && DownloadBudget.DecideWedge(torrent.Cost, wedges, wedgeBuffer, isAlreadyFree: false) == WedgeDecision.Fail)
        {
            return QueueWait.NoWedge;
        }

        if (!DownloadBudget.HasFreeUnsatSlot(unsatLimit, unsatCount, unsatBuffer))
        {
            return QueueWait.NoUnsatSlot;
        }

        return DownloadBudget.FitsRatioBudget(torrent.Cost, torrent.SizeBytes, ratioBudgetBytes)
            ? QueueWait.Starts
            : QueueWait.OverRatioBudget;
    }
}
