using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>The queries over selections that the Download job and the Account page share.</summary>
public static class SelectionQueue
{
    /// <summary>
    /// The total size of torrents started but not yet finished at a cost that spends ratio, and not with a wedge: MAM
    /// doesn't count them as downloaded yet, so the ratio budget takes them off itself.
    /// </summary>
    public static async Task<long> InFlightBytesAsync(FetchshelfDbContext dbContext, CancellationToken cancellationToken = default)
    {
        var ratioSpendingCosts = Enum.GetValues<SelectedTorrentCost>().Where(DownloadBudget.SpendsRatio).Select(c => c.ToString()).ToList();
        var startedNonFree = await dbContext.SelectedTorrents
            .Where(s => s.StartedAt != null && s.RemovedAt == null && !s.StartedWithWedge)
            .Where(s => ratioSpendingCosts.Contains(s.CostDecision))
            .Select(s => s.MetadataJson)
            .ToListAsync(cancellationToken);

        return startedNonFree.Sum(json => TorrentMetadataSerializer.Deserialize(json).TotalSizeBytes);
    }

    /// <summary>
    /// The selections an autograb has waiting, which its `max_active_downloads` caps (20 when it sets none). A named
    /// autograb's are found by its name; the unnamed ones' selections carry no name, so they count together.
    /// </summary>
    public static Task<int> ActiveForAutograbAsync(FetchshelfDbContext dbContext, AutograbEntry entry, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(entry.Name)
            ? ActiveForUnnamedAutograbsAsync(dbContext, cancellationToken)
            : ActiveForGrabberAsync(dbContext, entry.Name, cancellationToken: cancellationToken);

    /// <summary>The selections waiting under no grabber name: those of the autograbs without a name, which share one cap.</summary>
    public static Task<int> ActiveForUnnamedAutograbsAsync(FetchshelfDbContext dbContext, CancellationToken cancellationToken = default) =>
        dbContext.SelectedTorrents.CountAsync(s => s.RemovedAt == null && s.StartedAt == null && s.GrabberName == null, cancellationToken);

    /// <summary>
    /// The selections waiting to be downloaded (not removed, not started) under a grabber name, which a block's
    /// `max_active_downloads` caps. With <paramref name="isPrefix"/>, every name that starts with it counts together, as
    /// the Follow job's "Follow: …" names do.
    /// </summary>
    public static Task<int> ActiveForGrabberAsync(
        FetchshelfDbContext dbContext, string grabberName, bool isPrefix = false, CancellationToken cancellationToken = default) =>
        dbContext.SelectedTorrents
            .Where(s => s.RemovedAt == null && s.StartedAt == null)
            .Where(s => isPrefix ? s.GrabberName != null && s.GrabberName.StartsWith(grabberName) : s.GrabberName == grabberName)
            .CountAsync(cancellationToken);

    /// <summary>
    /// The selections the Download job takes, in the queue's order: waiting to be downloaded and not paused.
    /// </summary>
    public static async Task<List<Entities.SelectedTorrentEntity>> PendingAsync(FetchshelfDbContext dbContext, CancellationToken cancellationToken = default) =>
        (await WaitingAsync(dbContext, cancellationToken)).Where(s => s.PausedAt == null).ToList();

    /// <summary>The selections waiting to be downloaded, paused ones too, in the queue's order.</summary>
    public static async Task<List<Entities.SelectedTorrentEntity>> WaitingAsync(FetchshelfDbContext dbContext, CancellationToken cancellationToken = default) =>
        InQueueOrder(await dbContext.SelectedTorrents
            .Where(s => s.StartedAt == null && s.RemovedAt == null)
            .ToListAsync(cancellationToken))
            .ToList();

    /// <summary>
    /// Selections in the queue's order: by place, then oldest first. SQLite's EF provider can't translate ORDER BY on a
    /// DateTimeOffset column, so this orders in memory.
    /// </summary>
    public static IEnumerable<Entities.SelectedTorrentEntity> InQueueOrder(IEnumerable<Entities.SelectedTorrentEntity> selections) =>
        selections.OrderBy(s => s.Position).ThenBy(s => s.CreatedAt).ThenBy(s => s.Id);

    /// <summary>
    /// The place for a new selection: above every waiting one for a selection by hand (<paramref name="atTop"/>), as
    /// someone is waiting for it, else below them.
    /// </summary>
    public static async Task<double> NewPositionAsync(FetchshelfDbContext dbContext, bool atTop, CancellationToken cancellationToken = default)
    {
        var waiting = dbContext.SelectedTorrents.Where(s => s.StartedAt == null && s.RemovedAt == null);
        if (!await waiting.AnyAsync(cancellationToken))
        {
            return 1;
        }

        return atTop
            ? await waiting.MinAsync(s => s.Position, cancellationToken) - 1
            : await waiting.MaxAsync(s => s.Position, cancellationToken) + 1;
    }

    /// <summary>
    /// Moves waiting selections in the queue (<see cref="QueueOrder.Move"/>), paused ones too, and numbers the
    /// waiting ones 1, 2, 3… in their new order. Ids of selections no longer waiting are ignored.
    /// </summary>
    public static async Task MoveAsync(
        FetchshelfDbContext dbContext, IReadOnlyCollection<int> ids, QueueMove move, CancellationToken cancellationToken = default)
    {
        var waiting = await WaitingAsync(dbContext, cancellationToken);
        var byId = waiting.ToDictionary(s => s.Id);
        var order = QueueOrder.Move(waiting.Select(s => s.Id).ToList(), ids, move);
        for (var i = 0; i < order.Count; i++)
        {
            byId[order[i]].Position = i + 1;
        }

        // In a new place the next run may find something else: what the last one found no longer applies.
        foreach (var id in ids.Where(byId.ContainsKey))
        {
            ForgetLastOutcome(byId[id]);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Pauses (<paramref name="paused"/>) or resumes waiting selections; a paused one keeps its place and its time. A
    /// selection that has started is in qBittorrent, and is left as it is. Returns how many changed.
    /// </summary>
    public static async Task<int> SetPausedAsync(
        FetchshelfDbContext dbContext, IReadOnlyCollection<int> ids, bool paused, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var selections = await dbContext.SelectedTorrents
            .Where(s => ids.Contains(s.Id) && s.StartedAt == null && s.RemovedAt == null && (paused ? s.PausedAt == null : s.PausedAt != null))
            .ToListAsync(cancellationToken);
        foreach (var selection in selections)
        {
            selection.PausedAt = paused ? now : null;
            if (!paused)
            {
                ForgetLastOutcome(selection);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return selections.Count;
    }

    /// <summary>Whether the torrent waits in the queue, paused: a new selection of it would only say it is already selected.</summary>
    public static Task<bool> IsPausedAsync(FetchshelfDbContext dbContext, long mamId, CancellationToken cancellationToken = default) =>
        dbContext.SelectedTorrents.AnyAsync(
            s => s.MamId == mamId && s.RemovedAt == null && s.StartedAt == null && s.PausedAt != null, cancellationToken);

    /// <summary>How many waiting selections are paused, which the Download job leaves.</summary>
    public static Task<int> PausedCountAsync(FetchshelfDbContext dbContext, CancellationToken cancellationToken = default) =>
        dbContext.SelectedTorrents.CountAsync(s => s.StartedAt == null && s.RemovedAt == null && s.PausedAt != null, cancellationToken);

    /// <summary>Clears what the last Download run found, once a change on the Queue page may make the next one find something else.</summary>
    public static void ForgetLastOutcome(Entities.SelectedTorrentEntity selection) =>
        (selection.LastOutcome, selection.LastOutcomeDetail, selection.LastOutcomeAt) = (null, null, null);
}
