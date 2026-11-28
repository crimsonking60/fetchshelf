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

            if (Fuzz.Ratio(title, candidateTitle) < TitleScoreThreshold)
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
}
