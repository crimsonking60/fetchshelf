using System.Globalization;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Entities;

namespace Fetchshelf.Web.Pages.Queue;

/// <summary>Why a waiting selection waits, in words, for the Queue page and the message after a Download.</summary>
public static class QueueWaitText
{
    /// <summary>What holds it back, with the numbers it meets: "no unsatisfied-snatch slot is free (40 of 40 in use, unsat_buffer 10)". Null for one that starts.</summary>
    public static string? Reason(QueueForecastEntry entry, double minRatio) => entry.Wait switch
    {
        QueueWait.NoUnsatSlot => string.Create(CultureInfo.InvariantCulture,
            $"no unsatisfied-snatch slot is free ({entry.UnsatCount} of {entry.UnsatLimit} in use, unsat_buffer {entry.UnsatBuffer})"),
        QueueWait.OverRatioBudget => string.Create(CultureInfo.InvariantCulture,
            $"the ratio budget left is {DownloadBudget.FormatBytes(Math.Max(entry.RatioBudgetBytes, 0))}, less than the {DownloadBudget.FormatBytes(entry.Torrent.SizeBytes)} it needs (min_ratio {minRatio})"),
        QueueWait.NoWedge => string.Create(CultureInfo.InvariantCulture,
            $"no freeleech wedge to spare ({entry.WedgesAvailable} left, wedge_buffer {entry.WedgeBuffer})"),
        _ => null,
    };

    /// <summary>The reason as the message after a Download gives it, saying when only the torrents ahead of it are in the way.</summary>
    public static string? MessageReason(QueueForecastEntry entry, double minRatio) =>
        Reason(entry, minRatio) is { } reason && entry.Behind ? $"the torrents ahead of it in the queue come first, and after them {reason}" : Reason(entry, minRatio);

    /// <summary>
    /// The Queue page's line for a waiting selection: "Starts at the next Download run", "Waits: …", or, when only the
    /// <paramref name="startingAhead"/> ahead of it that start are in the way, "Waits behind the 3 above it that start first; after them, …".
    /// </summary>
    public static string Line(QueueForecastEntry entry, int startingAhead, double minRatio)
    {
        if (Reason(entry, minRatio) is not { } reason)
        {
            return "Starts at the next Download run";
        }

        return entry.Behind
            ? string.Create(CultureInfo.InvariantCulture, $"Waits behind the {startingAhead} above it that start first; after them, {reason}")
            : $"Waits: {reason}";
    }

    /// <summary>
    /// What the last Download run found that the forecast can't see, which only MAM or qBittorrent could say; null for
    /// what the forecast says anyway (the account's numbers).
    /// </summary>
    public static string? LastRun(string? outcome, string? detail) => outcome switch
    {
        nameof(DownloadOutcome.NoLongerFree) => "no longer free on MAM; it waits until it is free again, or until its cost is changed with Update",
        SelectedTorrentEntity.FailedOutcome => $"failed: {detail}",
        SelectedTorrentEntity.NotReachedOutcome => $"not reached: {detail}",
        _ => null,
    };
}
