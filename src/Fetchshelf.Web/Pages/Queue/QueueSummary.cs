using Fetchshelf.Core.AutoDownloader;

namespace Fetchshelf.Web.Pages.Queue;

/// <summary>Some of the queue: how many torrents, and their size together.</summary>
public sealed record QueueGroup(string Label, int Count, long SizeBytes)
{
    public string Size => DownloadBudget.FormatBytes(SizeBytes);
}

/// <summary>
/// The numbers above the Queue page's table, from the queue alone: how much is in it, how much waits for the Download
/// job, how much is paused and how much has started, and the queue by cost, by media type and by what picked it.
/// </summary>
public sealed record QueueSummary(
    QueueGroup All,
    QueueGroup Waiting,
    QueueGroup Paused,
    QueueGroup Started,
    DateTimeOffset? OldestWaiting,
    IReadOnlyList<QueueGroup> ByCost,
    IReadOnlyList<QueueGroup> ByMediaType,
    IReadOnlyList<QueueGroup> BySource)
{
    /// <param name="rows">The queue.</param>
    /// <param name="sourceOf">What kind of block a grabber name is (Autograb, List, Follow…).</param>
    public static QueueSummary Of(IReadOnlyList<SelectedTorrentViewModel> rows, Func<string, string> sourceOf)
    {
        var waiting = rows.Where(r => r.StartedAt is null && !r.IsPaused).ToList();
        return new QueueSummary(
            Group("All", rows),
            Group("Waiting", waiting),
            Group("Paused", rows.Where(r => r.IsPaused)),
            Group("Started", rows.Where(r => r.StartedAt is not null)),
            waiting.Count == 0 ? null : waiting.Min(r => r.CreatedAt),
            rows.GroupBy(r => CostLabel(r.CostDecision)).Select(g => Group(g.Key, g)).OrderBy(g => CostOrder(g.Label)).ThenBy(g => g.Label, StringComparer.Ordinal).ToList(),
            ByCount(rows.GroupBy(r => r.MediaTypeLabel.Length == 0 ? "Unknown" : r.MediaTypeLabel)),
            ByCount(rows.GroupBy(r => string.IsNullOrEmpty(r.GrabberName) ? "Other" : sourceOf(r.GrabberName))));
    }

    /// <summary>A cost as the summary groups it: the free kinds as one, as they all cost nothing.</summary>
    public static string CostLabel(string costDecision) =>
        Enum.TryParse<SelectedTorrentCost>(costDecision, out var cost)
            ? cost switch
            {
                SelectedTorrentCost.UseWedge => "Wedge",
                SelectedTorrentCost.TryWedge => "Wedge if one is left",
                SelectedTorrentCost.Ratio => "Ratio",
                _ => "Free",
            }
            : costDecision;

    private static int CostOrder(string label) => label switch
    {
        "Free" => 0,
        "Wedge" => 1,
        "Wedge if one is left" => 2,
        "Ratio" => 3,
        _ => 4,
    };

    private static List<QueueGroup> ByCount(IEnumerable<IGrouping<string, SelectedTorrentViewModel>> groups) =>
        groups.Select(g => Group(g.Key, g)).OrderByDescending(g => g.Count).ThenBy(g => g.Label, StringComparer.Ordinal).ToList();

    private static QueueGroup Group(string label, IEnumerable<SelectedTorrentViewModel> rows)
    {
        var list = rows as IReadOnlyCollection<SelectedTorrentViewModel> ?? rows.ToList();
        return new QueueGroup(label, list.Count, list.Sum(r => r.SizeBytes));
    }
}
