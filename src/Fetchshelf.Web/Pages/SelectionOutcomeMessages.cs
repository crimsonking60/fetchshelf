using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.AutoDownloader;

namespace Fetchshelf.Web.Pages;

/// <summary>
/// What the account as MAM last gave it says of a new selection: null <see cref="WaitsBecause"/> when the next Download
/// run would start it, else why it waits ("no unsatisfied-snatch slot is free (40 of 40 in use, unsat_buffer 10)").
/// </summary>
public sealed record DownloadForecast(string? WaitsBecause);

/// <summary>What a Download click on the Search or Following page says about the selection it started.</summary>
public static class SelectionOutcomeMessages
{
    /// <param name="forecast">
    /// Whether the account allows the selection to start, by the last account read; null when that isn't known (no read
    /// yet), and the message then doesn't promise a start.
    /// </param>
    /// <param name="paused">Whether the torrent, already selected, waits paused in the queue (<see cref="SelectionQueue.IsPausedAsync"/>).</param>
    public static string Describe(
        SelectionOutcome outcome, TorrentMetadata metadata, FormatPreferenceLists preferenceLists, bool downloadStarted,
        DownloadForecast? forecast = null, bool paused = false)
    {
        var title = $"\"{metadata.Title}\"";
        var when = forecast is { WaitsBecause: { } reason }
            ? $"it waits in the queue: {reason}."
            : !downloadStarted ? "it starts at the next Download run."
            : forecast is null ? "the Download job is running now, and starts it if the account allows."
            : "the Download job is starting it now.";
        return outcome switch
        {
            SelectionOutcome.Selected => $"Selected {title}; {when}",
            SelectionOutcome.SelectedAsUpgrade =>
                $"Selected {title}, a better copy than the one in the library; {when} The Clean job retires the old copy once this one is linked.",
            SelectionOutcome.RefreshedSelected => paused
                ? $"{title} is already in the queue, paused; Resume on the Queue page lets it download."
                : $"{title} is already selected.",
            SelectionOutcome.RefreshedLibrary => $"{title} is already downloaded.",
            SelectionOutcome.NoPreferredFormat =>
                $"{title} was not selected: none of its file types ({string.Join(", ", metadata.FileTypes)}) is in your "
                + $"{preferenceLists.SettingNameFor(metadata.MediaType)} setting ({string.Join(", ", preferenceLists.For(metadata.MediaType))}).",
            SelectionOutcome.DuplicateOfSelected => $"{title} was not selected: a copy is already selected.",
            SelectionOutcome.DuplicateOfLibrary => $"{title} was not selected: a copy is already in your library.",
            SelectionOutcome.CostNotFree => $"{title} was not selected: it is not free and the chosen cost does not allow it.",
            _ => $"{title} was not selected ({outcome}).",
        };
    }
}
