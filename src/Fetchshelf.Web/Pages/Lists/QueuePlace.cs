using System.Globalization;

namespace Fetchshelf.Web.Pages.Lists;

/// <summary>Where a list book's selected torrent stands in the queue, for its status on the list's page.</summary>
/// <param name="SelectionId">The selection, for the link to its row on the Queue page.</param>
/// <param name="GrabberName">What picked it, which the Queue page is filtered by, so the row is on the page the link opens.</param>
/// <param name="Number">Its number among the waiting selections, paused ones too; null once started.</param>
/// <param name="Total">How many selections wait.</param>
/// <param name="Reason">Why it waits, or that it starts at the next run (<see cref="Queue.QueueWaitText.Line"/>); null when not known.</param>
public sealed record QueuePlace(int SelectionId, string? GrabberName, int? Number, int Total, bool Paused, bool Started, string? Reason)
{
    /// <summary>"Queued (number 12 of 40)", "Queued, paused (number 12 of 40)" or "Downloading", linking its row.</summary>
    public ListItemSideViewModel Describe()
    {
        if (Started)
        {
            return new ListItemSideViewModel("Downloading", "/Queue?State=downloading");
        }

        var link = (GrabberName is null ? "/Queue" : $"/Queue?Source={Uri.EscapeDataString(GrabberName)}")
            + $"#selection-{SelectionId.ToString(CultureInfo.InvariantCulture)}";
        var place = string.Create(CultureInfo.InvariantCulture, $"number {Number} of {Total}");
        return Paused
            ? new ListItemSideViewModel($"Queued, paused ({place})", link) { Hint = "Paused on the Queue page: the Download job leaves it until it is resumed" }
            : new ListItemSideViewModel($"Queued ({place})", link) { Hint = Reason };
    }
}
