namespace Fetchshelf.Core.AutoDownloader;

/// <summary>
/// When a job that searches a few items per run (Upgrade's books, Follow's series and authors) is likely to reach each
/// item: every run takes up to its number per run of the items due by then, the longest-waiting first.
/// </summary>
public static class SearchForecast
{
    /// <summary>
    /// The run expected to search each item, assuming every run searches as many as it may. An item is searched again
    /// later, after its own wait, but only its next search is forecast.
    /// </summary>
    /// <param name="dueAt">When each item is due, in the order the job takes them; null for an item due now.</param>
    /// <param name="nextRun">When the job runs next; null when it has no timer, which forecasts nothing.</param>
    /// <param name="interval">The time between runs.</param>
    /// <param name="perRun">How many items one run searches at most.</param>
    /// <returns>One time per item, in the same order; null for each when nothing is forecast.</returns>
    public static IReadOnlyList<DateTimeOffset?> Estimate(
        IReadOnlyList<DateTimeOffset?> dueAt, DateTimeOffset? nextRun, TimeSpan interval, int perRun)
    {
        var estimates = new DateTimeOffset?[dueAt.Count];
        if (nextRun is not { } run || interval <= TimeSpan.Zero || perRun < 1)
        {
            return estimates;
        }

        var taken = 0;
        var next = 0;
        while (next < dueAt.Count)
        {
            if (dueAt[next] is { } due && due > run)
            {
                // Nothing more is due by this run: on to the first run after the next item is due.
                var runsAhead = (long)Math.Ceiling((due - run).Ticks / (double)interval.Ticks);
                run += TimeSpan.FromTicks(interval.Ticks * Math.Max(1, runsAhead));
                taken = 0;
                continue;
            }

            estimates[next++] = run;
            if (++taken == perRun)
            {
                run += interval;
                taken = 0;
            }
        }

        return estimates;
    }
}
