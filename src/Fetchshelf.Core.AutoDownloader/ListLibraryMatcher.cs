using Fetchshelf.Core.Metadata;
using FuzzySharp;

namespace Fetchshelf.Core.AutoDownloader;

/// <summary>
/// Fuzzy-matches a list item's title and authors against the library, so a book already owned in a format is not
/// searched for again in that format.
/// </summary>
public static class ListLibraryMatcher
{
    private const int TitleScoreThreshold = 80;
    private const int AuthorScoreThreshold = 90;

    /// <summary>
    /// Returns the first candidate of <paramref name="mainType"/> whose title scores at least
    /// <see cref="TitleScoreThreshold"/> and shares at least one author scoring above
    /// <see cref="AuthorScoreThreshold"/> with <paramref name="authors"/>, or null if none match. A book without authors,
    /// such as a title-only line in a list file, matches on the title alone.
    /// </summary>
    public static ListCandidate<T>? FindMatch<T>(
        string title, IReadOnlyList<string> authors, FilterMainType mainType, IEnumerable<ListCandidate<T>> candidates) =>
        FindMatch(title, authors, mainType, candidates, candidate => (candidate.Metadata.Title, candidate.Metadata.Authors, candidate.Metadata.MediaType));

    /// <summary>The same, for candidates that aren't torrents, such as the Books page's books.</summary>
    /// <param name="describe">A candidate's title, authors and media type.</param>
    public static T? FindMatch<T>(
        string title, IReadOnlyList<string> authors, FilterMainType mainType, IEnumerable<T> candidates,
        Func<T, (string Title, IReadOnlyList<string> Authors, MediaType MediaType)> describe)
        where T : class
    {
        foreach (var candidate in candidates)
        {
            var (candidateTitle, candidateAuthors, mediaType) = describe(candidate);
            if (FilterMainTypeMapper.FromMediaType(mediaType) != mainType)
            {
                continue;
            }

            if (TitleScore(title, candidateTitle) < TitleScoreThreshold)
            {
                continue;
            }

            var hasMatchingAuthor = authors.Count == 0 || candidateAuthors.Any(
                candidateAuthor => authors.Any(author => AuthorNameKey.Similarity(author, candidateAuthor) > AuthorScoreThreshold));
            if (!hasMatchingAuthor)
            {
                continue;
            }

            return candidate;
        }

        return null;
    }

    /// <summary>
    /// How close a candidate's title is to a list's title, 0 to 100. A subtitle on one side only counts for nothing:
    /// a list title with a colon also scores its part before the colon, as in "Good Omens: The Nice and Accurate
    /// Prophecies of Agnes Nutter, Witch" and an upload called "Good Omens"; a list title without one is also scored
    /// against the part of the candidate's title before its colon, as in "The Arabian Nights" and an upload called "The
    /// Arabian Nights: One Thousand and One Nights". The higher score counts. When both have a colon, both are taken
    /// whole, so "Mistborn: The Final Empire" doesn't match "Mistborn: Secret History".
    /// </summary>
    public static int TitleScore(string listTitle, string candidateTitle)
    {
        var score = Fuzz.Ratio(listTitle, candidateTitle);
        if (MainTitle(listTitle) is { } listMain)
        {
            return Math.Max(score, Fuzz.Ratio(listMain, candidateTitle));
        }

        return MainTitle(candidateTitle) is { } candidateMain ? Math.Max(score, Fuzz.Ratio(listTitle, candidateMain)) : score;
    }

    /// <summary>
    /// True when the candidate's title only matches the list's once its subtitle is left out, and its series number
    /// is another than the list's: "Mistborn: Secret History", Mistborn 3.5, for a list's "Mistborn", Mistborn 1. Without
    /// a series on either side, or in another series, there is nothing to tell them apart by, and it is false.
    /// </summary>
    public static bool IsAnotherBookOfTheSeries(string listTitle, (string Name, double Number)? series, string candidateTitle, IReadOnlyList<Series> candidateSeries)
    {
        if (series is not { } wanted || MainTitle(listTitle) is not null || MainTitle(candidateTitle) is null
            || Fuzz.Ratio(listTitle, candidateTitle) >= TitleScoreThreshold)
        {
            return false;
        }

        var number = (decimal)wanted.Number;
        var sameSeries = candidateSeries.Where(s => s.Entries.Count > 0 && Fuzz.Ratio(wanted.Name, s.Name) >= 90).ToList();
        return sameSeries.Count > 0 && !sameSeries.Any(s => s.Entries.Any(e => e.FirstNumber == number));
    }

    /// <summary>The part of a title before its first colon; null when it has none, or nothing before it.</summary>
    private static string? MainTitle(string title)
    {
        var colon = title.IndexOf(':');
        return colon > 0 && title[..colon].Trim() is { Length: > 0 } main ? main : null;
    }
}
