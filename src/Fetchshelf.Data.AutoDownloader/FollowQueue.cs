using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>
/// The follows the Follow job searches, in the order it takes them: every series and author not ignored. First the due
/// ones on Auto with finds to look at, as their search downloads them; then the rest, never searched first, then the
/// longest ago. The job takes its due follows from here, and the pages what it will search and when.
/// </summary>
public static class FollowQueue
{
    /// <summary>When the follow is next due a search: its last search and `search_again_after`; null when never searched.</summary>
    public static DateTimeOffset? DueAt(FollowEntity follow, FollowSettings settings) =>
        follow.LastSearchedAt + TimeSpan.FromHours(settings.SearchAgainAfter);

    public static bool IsDue(FollowEntity follow, FollowSettings settings, DateTimeOffset now) =>
        DueAt(follow, settings) is not { } due || due <= now;

    /// <summary>The follows the job searches, in its order, from all of them.</summary>
    /// <param name="withFindsToLookAt">
    /// The follows with finds to look at that a search would select (<see cref="FollowQueries.WithFindsToSelectAsync"/>).
    /// </param>
    public static List<FollowEntity> Order(
        IEnumerable<FollowEntity> follows, FollowSettings settings, DateTimeOffset now, IReadOnlySet<int> withFindsToLookAt) =>
        [.. follows.Where(f => f.Mode != FollowMode.Ignore)
            .OrderBy(f => f.Mode == FollowMode.Download && withFindsToLookAt.Contains(f.Id) && IsDue(f, settings, now) ? 0 : 1)
            .ThenBy(f => f.LastSearchedAt ?? DateTimeOffset.MinValue)
            .ThenBy(f => f.Id)];
}
