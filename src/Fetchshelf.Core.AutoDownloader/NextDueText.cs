using System.Globalization;

namespace Fetchshelf.Core.AutoDownloader;

/// <summary>A run summary's word on when the next searches come due, for a run that found none due.</summary>
public static class NextDueText
{
    /// <summary>
    /// "the next is due 2026-12-14 09:39 UTC, 128 books that day": the earliest due time, and how many fall due on that
    /// day (UTC). Items due now (null) are left out: a run that found none due has none.
    /// </summary>
    public static string For(IEnumerable<DateTimeOffset?> dueAt, string singular, string plural)
    {
        var dues = dueAt.OfType<DateTimeOffset>().Select(d => d.ToUniversalTime()).ToList();
        if (dues.Count == 0)
        {
            return $"no {singular} is due later";
        }

        var first = dues.Min();
        var thatDay = dues.Count(d => d.Date == first.Date);
        return $"the next is due {first.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC, "
            + $"{thatDay} {(thatDay == 1 ? singular : plural)} that day";
    }
}
