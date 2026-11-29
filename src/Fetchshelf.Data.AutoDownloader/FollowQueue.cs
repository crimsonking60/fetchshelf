using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>
/// The follows the Follow job searches, in the order it takes them: every series and author not ignored; never searched
/// first, then the longest ago. The job takes its due follows from here, and the pages what it will search and when.
/// </summary>
public static class FollowQueue
{
    /// <summary>When the follow is next due a search: its last search and `search_again_after`; null when never searched.</summary>
    public static DateTimeOffset? DueAt(FollowEntity follow, FollowSettings settings) =>
        follow.LastSearchedAt + TimeSpan.FromHours(settings.SearchAgainAfter);

    public static bool IsDue(FollowEntity follow, FollowSettings settings, DateTimeOffset now) =>
        DueAt(follow, settings) is not { } due || due <= now;

    /// <summary>The follows the job searches, in its order, from all of them.</summary>
    public static List<FollowEntity> Order(IEnumerable<FollowEntity> follows) =>
        [.. follows.Where(f => f.Mode != FollowMode.Ignore).OrderBy(f => f.LastSearchedAt ?? DateTimeOffset.MinValue).ThenBy(f => f.Id)];
}
