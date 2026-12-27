namespace Fetchshelf.Data.AutoDownloader;

/// <summary>What happened to one selected torrent processed by <see cref="DownloadRunner"/>.</summary>
public enum DownloadOutcome
{
    NoUnsatSlot,
    OverRatioBudget,
    WedgeUnavailable,
    LinkStillStaleAfterRefresh,

    /// <summary>MAM no longer has the torrent; the selection was taken out of the queue.</summary>
    NoLongerOnMam,
    AlreadyFinishedInClient,
    AlreadyDownloadingInClient,
    AlreadyLinked,

    /// <summary>
    /// No longer free on MAM, selected by hand for a free cost: it stays queued until it is free again or its cost is
    /// changed.
    /// </summary>
    NoLongerFree,

    /// <summary>
    /// No longer free on MAM, selected by a job for a free cost: the selection was taken out of the queue, and the job can
    /// select it again if it turns free.
    /// </summary>
    RemovedNoLongerFree,
    Started,
}
