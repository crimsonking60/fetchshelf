namespace Fetchshelf.Core.AutoDownloader;

/// <summary>
/// How many torrents a selecting job's run may select. Only the block's `max_active_downloads` caps it: the free
/// unsatisfied-snatch slots, `unsat_buffer`, the ratio and the wedges are the Download job's to weigh, when it starts each
/// torrent, in the queue's order.
/// </summary>
public static class SelectionBudget
{
    /// <summary>The `max_active_downloads` of an `[[autograb]]` that sets none: a broad filter would otherwise queue everything it matches.</summary>
    public const int DefaultAutograbCap = 20;

    /// <summary>`max_active_downloads` − the block's selections already waiting, floored at 0; no cap means no limit.</summary>
    public static long Compute(long? maxActiveDownloads, long currentActiveForGrabber) =>
        maxActiveDownloads is { } cap ? Math.Max(0, cap - currentActiveForGrabber) : long.MaxValue;

    /// <summary>Where <see cref="Compute"/>'s number comes from, for log lines and run summaries.</summary>
    /// <param name="isDefault">Whether the cap is <see cref="DefaultAutograbCap"/>, as the block sets none.</param>
    public static string Explain(long? maxActiveDownloads, long currentActiveForGrabber, bool isDefault = false) =>
        maxActiveDownloads is { } cap
            ? $"max_active_downloads {cap}{(isDefault ? " (an autograb's default)" : "")} - {currentActiveForGrabber} already queued"
            : "no max_active_downloads";

    /// <summary>
    /// The unsatisfied-snatch slots the Download job may still fill for a block: unsat limit − unsat count −
    /// `unsat_buffer`, floored at 0.
    /// </summary>
    public static long FreeSlots(long unsatLimit, long unsatCount, long unsatBuffer) => Math.Max(0, unsatLimit - unsatCount - unsatBuffer);

    /// <summary>Where <see cref="FreeSlots"/>'s number comes from.</summary>
    public static string ExplainFreeSlots(long unsatLimit, long unsatCount, long unsatBuffer) =>
        $"unsatisfied-snatch slots: {unsatLimit} allowed - {unsatCount} in use - unsat_buffer {unsatBuffer}";
}
