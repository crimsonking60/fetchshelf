using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Jobs;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Jobs;

/// <summary>One book or follow in a job's schedule, linked to its own page.</summary>
/// <param name="Page">The page it links to: a torrent's or a follow's.</param>
/// <param name="Estimate">The run expected to search it; null without a timer.</param>
public sealed record SearchScheduleItem(
    string Name, string Page, string RouteId, DateTimeOffset? LastSearchedAt, DateTimeOffset? DueAt, DateTimeOffset? Estimate);

/// <summary>The items coming due on one day (UTC), and the run expected to have searched them all.</summary>
public sealed record SearchScheduleDay(DateTimeOffset FirstDue, int Count, DateTimeOffset? SearchedBy);

/// <summary>
/// What the Upgrade or Follow job will search and when, and what it searched last: shown on the job's runs page.
/// Read from the same queue the job takes its searches from (<see cref="UpgradeQueue"/>, <see cref="FollowQueue"/>).
/// </summary>
/// <param name="Plural">"books", or "series and authors".</param>
/// <param name="NextRun">When the job runs next on its timer; null when it runs only from the Jobs page.</param>
/// <param name="NextRunItems">What the next run searches, in its order.</param>
/// <param name="Later">The rest, by the day they come due.</param>
/// <param name="Recent">The last ones searched, newest first.</param>
/// <param name="Caveat">When a run searches fewer than <paramref name="PerRun"/>, which the forecast doesn't foresee.</param>
public sealed record SearchSchedule(
    string Plural, int Total, int PerRun, DateTimeOffset? NextRun, IReadOnlyList<SearchScheduleItem> NextRunItems,
    IReadOnlyList<SearchScheduleDay> Later, IReadOnlyList<SearchScheduleItem> Recent, string Caveat)
{
    /// <summary>The days listed under <see cref="Later"/> at most.</summary>
    public const int DaysShown = 60;

    /// <summary>The last searches listed.</summary>
    public const int RecentShown = 20;

    public static async Task<SearchSchedule?> ForAsync(
        string? job, FetchshelfDbContext dbContext, FetchshelfSettings settings, FormatPreferenceLists preferenceLists,
        IJobRegistry jobRegistry, DateTimeOffset now) => job switch
        {
            JobNames.Upgrade when settings.Upgrade is { } upgrade => await ForUpgradeAsync(dbContext, settings, upgrade, preferenceLists, jobRegistry, now),
            JobNames.Follow when settings.Follow is { } follow => await ForFollowAsync(dbContext, settings, follow, jobRegistry, now),
            _ => null,
        };

    private static async Task<SearchSchedule> ForUpgradeAsync(
        FetchshelfDbContext dbContext, FetchshelfSettings settings, UpgradeSettings upgrade, FormatPreferenceLists preferenceLists,
        IJobRegistry jobRegistry, DateTimeOffset now)
    {
        var queue = await UpgradeQueue.ReadAsync(dbContext, upgrade, preferenceLists);
        var (nextRun, interval) = Timer(jobRegistry, JobNames.Upgrade, upgrade.SearchInterval ?? settings.SearchInterval, now);
        var estimates = SearchForecast.Estimate([.. queue.Entries.Select(e => e.DueAt)], nextRun, interval, upgrade.SearchesPerRun);
        var nextRunIndexes = NextRunIndexes(queue.Entries.Select(e => e.IsDue(now)).ToList(), estimates, nextRun, upgrade.SearchesPerRun);

        // The last searched also among the copies no longer in the queue, such as those a search found a better copy of.
        var searched = await dbContext.Torrents.AsNoTracking().Where(t => t.UpgradeSearchedAt != null)
            .Select(t => new { t.Id, t.Title, t.UpgradeSearchedAt }).ToListAsync();
        var recent = searched.OrderByDescending(t => t.UpgradeSearchedAt).Take(RecentShown)
            .Select(t => new SearchScheduleItem(t.Title, "/Torrents/Detail", t.Id, t.UpgradeSearchedAt, UpgradeQueue.DueAt(t.UpgradeSearchedAt, upgrade), null))
            .ToList();
        var nextIds = nextRunIndexes.Select(i => queue.Entries[i].TorrentId).ToList();
        var titles = await dbContext.Torrents.AsNoTracking().Where(t => nextIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Title);
        var nextItems = nextRunIndexes
            .Select(i => (Entry: queue.Entries[i], Estimate: estimates[i]))
            .Select(x => new SearchScheduleItem(titles.GetValueOrDefault(x.Entry.TorrentId, x.Entry.TorrentId), "/Torrents/Detail", x.Entry.TorrentId,
                x.Entry.LastSearchedAt, x.Entry.DueAt, x.Estimate))
            .ToList();

        return new SearchSchedule(
            "books", queue.Entries.Count, upgrade.SearchesPerRun, nextRun, nextItems,
            Days(queue.Entries.Select(e => e.DueAt).ToList(), estimates, nextRunIndexes, now), recent,
            "A run stops early once its selections fill the unsatisfied-snatch slots left over `unsat_buffer`, or "
            + "`max_active_downloads`, and searches nothing when none are left: the rest then wait for a later run.");
    }

    private static async Task<SearchSchedule> ForFollowAsync(
        FetchshelfDbContext dbContext, FetchshelfSettings settings, FollowSettings follow, IJobRegistry jobRegistry, DateTimeOffset now)
    {
        var all = await dbContext.Follows.AsNoTracking().ToListAsync();
        var (nextRun, interval) = Timer(jobRegistry, JobNames.Follow, follow.SearchInterval ?? settings.SearchInterval, now);
        // The follows on Auto with finds to look at go first in the run they are due by, so the queue is ordered as that
        // run will order it.
        var queue = FollowQueue.Order(all, follow, nextRun ?? now, await FollowQueries.WithFindsToSelectAsync(dbContext, FollowQueries.WantedSides(follow.Grab)));
        var dueAt = queue.Select(f => FollowQueue.DueAt(f, follow)).ToList();
        var estimates = SearchForecast.Estimate(dueAt, nextRun, interval, follow.SearchesPerRun);
        var nextRunIndexes = NextRunIndexes(queue.Select(f => FollowQueue.IsDue(f, follow, now)).ToList(), estimates, nextRun, follow.SearchesPerRun);

        SearchScheduleItem Item(Data.Entities.FollowEntity f, DateTimeOffset? estimate) => new(
            f.DisplayName, "/Following/Detail", f.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), f.LastSearchedAt,
            FollowQueue.DueAt(f, follow), estimate);

        return new SearchSchedule(
            "series and authors", queue.Count, follow.SearchesPerRun, nextRun,
            [.. nextRunIndexes.Select(i => Item(queue[i], estimates[i]))],
            Days(dueAt, estimates, nextRunIndexes, now),
            [.. all.Where(f => f.LastSearchedAt is not null).OrderByDescending(f => f.LastSearchedAt).Take(RecentShown).Select(f => Item(f, null))],
            "A run skips the series and authors set to download once `max_active_downloads` of Follow's selections are "
            + "waiting to be downloaded: they then wait for a later run.");
    }

    /// <summary>
    /// When the job next runs on its timer, never before now (a run that is late or under way), and the time between
    /// runs; neither when it runs only from the Jobs page.
    /// </summary>
    private static (DateTimeOffset? NextRun, TimeSpan Interval) Timer(IJobRegistry jobRegistry, string job, int intervalMinutes, DateTimeOffset now) =>
        intervalMinutes > 0 && jobRegistry.Get(job)?.NextScheduledRun is { } next
            ? (next < now ? now : next, TimeSpan.FromMinutes(intervalMinutes))
            : (null, TimeSpan.Zero);

    /// <summary>
    /// What the next run searches: on a timer, what the forecast gives that run; without one, what is due now, as a run
    /// started from the Jobs page would take it.
    /// </summary>
    private static List<int> NextRunIndexes(IReadOnlyList<bool> dueNow, IReadOnlyList<DateTimeOffset?> estimates, DateTimeOffset? nextRun, int perRun) =>
        nextRun is { } run
            ? [.. Enumerable.Range(0, estimates.Count).Where(i => estimates[i] == run)]
            : [.. Enumerable.Range(0, dueNow.Count).TakeWhile(i => dueNow[i]).Take(perRun)];

    /// <summary>Everything after the next run, by the day (UTC) it comes due; an item due now counts as due today.</summary>
    private static List<SearchScheduleDay> Days(
        IReadOnlyList<DateTimeOffset?> dueAt, IReadOnlyList<DateTimeOffset?> estimates, IReadOnlyCollection<int> nextRunIndexes, DateTimeOffset now)
    {
        var inNextRun = nextRunIndexes.ToHashSet();
        return [.. Enumerable.Range(0, dueAt.Count)
            .Where(i => !inNextRun.Contains(i))
            .Select(i => (Due: dueAt[i] is { } due && due > now ? due : now, Estimate: estimates[i]))
            .GroupBy(x => x.Due.UtcDateTime.Date)
            .OrderBy(g => g.Key)
            .Take(DaysShown)
            .Select(g => new SearchScheduleDay(g.Min(x => x.Due), g.Count(), g.Max(x => x.Estimate)))];
    }
}
