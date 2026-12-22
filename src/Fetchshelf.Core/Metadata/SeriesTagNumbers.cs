using System.Text.RegularExpressions;

namespace Fetchshelf.Core.Metadata;

/// <summary>
/// Numbers from an upload's tags for the series MAM names without one: a tag such as <c>The Tide Songs #2</c> gives
/// the series <c>Tide Songs</c> its number. Only a tag naming that same series counts (names compared as
/// <see cref="SeriesNameKey"/> compares them, so a leading <i>The</i> and case don't matter), and only when the tags
/// give it one number; a series with a number from MAM, or with numbers MAM gave but that couldn't be read, is
/// left alone.
/// </summary>
public static partial class SeriesTagNumbers
{
    // A series name (back to a separator), "#", and its number: "2", "2.5" or a range, "1-3".
    [GeneratedRegex(@"(?<name>[^,;|/()\[\]#]+?)\s*#\s*(?<numbers>\d+(?:\.\d+)?(?:\s*-\s*\d+(?:\.\d+)?)?)(?![\d.])")]
    private static partial Regex TagPattern();

    /// <summary><paramref name="series"/>, with numbers from <paramref name="tags"/> for those without any.</summary>
    public static IReadOnlyList<Series> Apply(IReadOnlyList<Series> series, string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags) || !series.Any(Unnumbered))
        {
            return series;
        }

        var found = TagPattern().Matches(tags)
            .Select(match => (Key: SeriesNameKey.Of(match.Groups["name"].Value.Trim()), Numbers: match.Groups["numbers"].Value))
            .Where(tag => tag.Key.Length > 0)
            .ToList();
        return series.Select(one => Unnumbered(one) ? Numbered(one, found) : one).ToList();
    }

    private static bool Unnumbered(Series series) => series.Entries.Count == 0 && !series.HadParseWarning;

    private static Series Numbered(Series series, IReadOnlyList<(string Key, string Numbers)> found)
    {
        var key = SeriesNameKey.Of(series.Name);
        var numbers = found.Where(tag => tag.Key == key)
            .Select(tag => SeriesParser.Parse(series.Name, tag.Numbers))
            .Where(parsed => parsed.Entries.Count > 0)
            .DistinctBy(SeriesParser.FormatLine)
            .ToList();
        // Two different numbers for one series: the tags don't settle it.
        return numbers.Count == 1 ? numbers[0] : series;
    }
}
