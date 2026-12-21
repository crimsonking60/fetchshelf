using System.Globalization;

namespace Fetchshelf.Core.Metadata;

/// <summary>
/// The Torrents list's search: every word of the query must appear in the title, an author or a series name,
/// ignoring case and accents, so "bronte jane" finds "Jane Eyre" by Charlotte Brontë. A query that is one word of at
/// least <see cref="MinHashLength"/> hexadecimal digits also finds the torrent whose info-hash starts with it.
/// </summary>
public static class TorrentSearchMatcher
{
    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    /// <summary>The fewest digits taken as the start of an info-hash, so a short word like "cafe" isn't one.</summary>
    public const int MinHashLength = 8;

    public static bool Matches(TorrentMetadata metadata, string query) =>
        MatchesAny([metadata.Title, .. metadata.Authors, .. metadata.Series.Select(series => series.Name)], query);

    /// <summary>Whether every word of <paramref name="query"/> appears in one of <paramref name="fields"/>, ignoring case and accents.</summary>
    public static bool MatchesAny(IReadOnlyList<string> fields, string query) =>
        query
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(word => fields.Any(field => CultureInfo.InvariantCulture.CompareInfo.IndexOf(field, word, Loose) >= 0));

    /// <summary>
    /// Whether <paramref name="query"/>, trimmed, is the start of <paramref name="hash"/>: at least
    /// <see cref="MinHashLength"/> hexadecimal digits and nothing else, ignoring case.
    /// </summary>
    public static bool MatchesHash(string hash, string query)
    {
        var prefix = query.Trim();
        return prefix.Length >= MinHashLength
            && prefix.All(char.IsAsciiHexDigit)
            && hash.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
