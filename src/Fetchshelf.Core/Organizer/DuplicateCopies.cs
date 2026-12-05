using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Organizer;

/// <summary>Finds linked copies of the same book and decides which copy to keep.</summary>
public static class DuplicateCopies
{
    /// <summary>
    /// Whether two linked copies are the same book: the same normalized title, and <see cref="SameBookComparer"/>
    /// agrees. The comparer alone leaves titles out, since its other callers have already matched them.
    /// </summary>
    public static bool AreCopiesOfSameBook(TorrentMetadata a, TorrentMetadata b)
    {
        var title = TitleNormalizer.Normalize(a.Title);
        return title.Length > 0 && title == TitleNormalizer.Normalize(b.Title) && SameBookComparer.AreSameBook(a, b);
    }

    /// <summary>
    /// Groups copies of the same book (<see cref="AreCopiesOfSameBook"/>), in the order given. Each copy is compared
    /// with the first copy of each group, so a group never mixes two books that only resemble a third.
    /// </summary>
    /// <remarks>
    /// Only groups with the same normalized title can match, so each copy is compared with those alone: comparing
    /// it with every group would make a large library's Clean run quadratic.
    /// </remarks>
    public static List<List<T>> GroupBySameBook<T>(IReadOnlyList<T> copies, Func<T, TorrentMetadata> metadataOf)
    {
        var groups = new List<List<T>>();
        var groupsByTitle = new Dictionary<string, List<(TorrentMetadata First, List<T> Members)>>(StringComparer.Ordinal);
        foreach (var copy in copies)
        {
            var metadata = metadataOf(copy);
            var title = TitleNormalizer.Normalize(metadata.Title);
            if (title.Length == 0)
            {
                groups.Add([copy]); // a blank title is the same book as nothing
                continue;
            }

            if (!groupsByTitle.TryGetValue(title, out var sameTitle))
            {
                sameTitle = [];
                groupsByTitle[title] = sameTitle;
            }

            var group = sameTitle.FirstOrDefault(g => SameBookComparer.AreSameBook(g.First, metadata));
            if (group.Members is not null)
            {
                group.Members.Add(copy);
            }
            else
            {
                List<T> members = [copy];
                sameTitle.Add((metadata, members));
                groups.Add(members);
            }
        }

        return groups;
    }

    /// <summary>
    /// A group of copies without books of one collection that are in it together: two books of one collection are two
    /// books, however alike their names (the issues of a magazine named after their month), so they aren't copies of
    /// each other, and which of them a third copy would duplicate can't be told either. Left out, they stay linked.
    /// </summary>
    /// <param name="collectionOf">The collection a copy is a book of; null for a torrent of its own.</param>
    public static List<T> WithoutSiblings<T>(IReadOnlyList<T> group, Func<T, string?> collectionOf)
    {
        var siblings = group.Select(collectionOf).OfType<string>()
            .GroupBy(c => c, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);
        return group.Where(c => collectionOf(c) is not { } collection || !siblings.Contains(collection)).ToList();
    }

    /// <summary>
    /// How close two bitrates must be to count as the same: an average read from VBR files, or rounded, is rarely
    /// exactly the nominal one.
    /// </summary>
    public const double BitrateTolerance = 0.05;

    /// <summary>How much two copies' lengths may differ and still be the same recording.</summary>
    public const double LengthTolerance = 0.10;

    /// <summary>
    /// The copy to keep: the best format rank (lowest, see <see cref="FormatRanker"/>); between copies that rank the
    /// same, the highest bitrate when every one of them has one (within <see cref="BitrateTolerance"/>, as a tie); then
    /// the one with the most linked bytes. On a full tie the earlier copy is kept.
    /// </summary>
    /// <param name="bitrateOf">A copy's average audio bitrate; null for an ebook, or audio whose headers couldn't be read.</param>
    public static T PickKeeper<T>(IReadOnlyList<T> copies, Func<T, int> formatRankOf, Func<T, long> linkedSizeOf, Func<T, int?>? bitrateOf = null)
    {
        var bestRank = copies.Min(formatRankOf);
        var best = copies.Where(copy => formatRankOf(copy) == bestRank).ToList();
        if (bitrateOf is not null && best.Count > 1)
        {
            var bitrates = best.Select(bitrateOf).ToList();
            if (bitrates.All(bitrate => bitrate is not null))
            {
                var top = bitrates.Max()!.Value;
                best = best.Where((_, i) => bitrates[i] >= top * (1 - BitrateTolerance)).ToList();
            }
        }

        return best.OrderByDescending(linkedSizeOf).First();
    }

    /// <summary>
    /// Whether two copies' lengths differ by more than <see cref="LengthTolerance"/>: an abridged and an unabridged
    /// recording, or a copy missing files, which aren't copies to clean up. False when either length isn't known.
    /// </summary>
    public static bool LengthsDiffer(TimeSpan? a, TimeSpan? b)
    {
        if (a is not { } first || b is not { } second)
        {
            return false;
        }

        var longer = Math.Max(first.TotalSeconds, second.TotalSeconds);
        return longer > 0 && Math.Abs(first.TotalSeconds - second.TotalSeconds) / longer > LengthTolerance;
    }
}
