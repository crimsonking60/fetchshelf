using System.Globalization;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Entities;

namespace Fetchshelf.Web.Pages.Queue;

/// <summary>Why a waiting selection waits, in words, for the Queue page and the message after a Download.</summary>
public static class QueueWaitText
{
    /// <summary>What holds it back, with the numbers it meets: "no unsat slot (40/40, unsat_buffer 10)". Null for one that starts.</summary>
    public static string? Reason(QueueForecastEntry entry, double minRatio) => entry.Wait switch
    {
        QueueWait.NoUnsatSlot => string.Create(CultureInfo.InvariantCulture,
            $"no unsat slot ({entry.UnsatCount}/{entry.UnsatLimit}, unsat_buffer {entry.UnsatBuffer})"),
        QueueWait.OverRatioBudget => string.Create(CultureInfo.InvariantCulture,
            $"over the ratio budget ({DownloadBudget.FormatBytes(Math.Max(entry.RatioBudgetBytes, 0))} left, needs {DownloadBudget.FormatBytes(entry.Torrent.SizeBytes)}, min_ratio {minRatio})"),
        QueueWait.NoWedge => string.Create(CultureInfo.InvariantCulture,
            $"no wedge to spare ({entry.WedgesAvailable} left, wedge_buffer {entry.WedgeBuffer})"),
        _ => null,
    };

    /// <summary>The reason as the message after a Download gives it, saying when only the torrents ahead of it are in the way.</summary>
    public static string? MessageReason(QueueForecastEntry entry, double minRatio) =>
        Reason(entry, minRatio) is { } reason && entry.Behind ? $"the torrents ahead of it in the queue come first, and after them {reason}" : Reason(entry, minRatio);

    /// <summary>
    /// The Queue page's line for a waiting selection: "Starts at the next Download run", the reason ("No unsat slot (…)"),
    /// or, when only the <paramref name="startingAhead"/> ahead of it that start are in the way, "Behind the 3 above it; then no unsat slot (…)".
    /// </summary>
    public static string Line(QueueForecastEntry entry, int startingAhead, double minRatio)
    {
        if (Reason(entry, minRatio) is not { } reason)
        {
            return "Starts at the next Download run";
        }

        return entry.Behind
            ? string.Create(CultureInfo.InvariantCulture, $"Behind the {startingAhead} above it; then {reason}")
            : string.Concat(reason[..1].ToUpperInvariant(), reason[1..]);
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
