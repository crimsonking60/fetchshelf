namespace Fetchshelf.Core.Metadata;

/// <summary>Implements the "same book" equivalence test.</summary>
public static class SameBookComparer
{
    /// <summary>
    /// Two torrents are the same book only when all hold: media types are equal (except Ebook and
    /// Comic Book are interchangeable); languages are equal; editions agree (see <see cref="EditionsAgree"/>); they share at
    /// least one author; and either
    /// both have no narrators or they share at least one narrator. Names are compared by <see cref="PersonNameKey"/>.
    /// </summary>
    public static bool AreSameBook(TorrentMetadata a, TorrentMetadata b)
    {
        return MediaTypesMatch(a.MediaType, b.MediaType)
            && a.Language == b.Language
            && EditionsAgree(a.Edition, b.Edition)
            && ShareAtLeastOne(a.Authors, b.Authors)
            && NarratorsAgree(a.Narrators, b.Narrators);
    }

    private static bool MediaTypesMatch(MediaType a, MediaType b)
    {
        if (a == b)
        {
            return true;
        }

        var interchangeable = new HashSet<MediaType> { MediaType.Ebook, MediaType.ComicBook };
        return interchangeable.Contains(a) && interchangeable.Contains(b);
    }

    /// <summary>
    /// Whether two editions are of one book: only edition numbers keep copies apart, so a 2nd and a 3rd edition differ,
    /// and so do a 2nd edition and a copy without one. A label without a number (<c>UK Edition</c>, <c>Revised Edition</c>,
    /// <c>Illustrated Edition</c>, <c>2020 Edition</c>) and an anniversary (<c>30th Anniversary Edition</c>, whose number
    /// counts years, not editions) are usually the same text, so they agree with each other and with no edition.
    /// </summary>
    private static bool EditionsAgree(Edition? a, Edition? b) => EditionNumber(a) == EditionNumber(b);

    /// <summary>The edition's number as far as being the same book goes; 0 for none, a label alone or an anniversary.</summary>
    private static int EditionNumber(Edition? edition) =>
        edition is null || edition.Label.Contains("anniversary", StringComparison.OrdinalIgnoreCase) ? 0 : edition.Number;

    /// <summary>
    /// Whether the two lists name one person in common, compared by <see cref="PersonNameKey"/>, so spellings that
    /// differ only in case, spacing or punctuation agree. A name with no letters or digits matches nobody.
    /// </summary>
    private static bool ShareAtLeastOne(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var keys = a.Select(PersonNameKey.Of).Where(key => key.Length > 0).ToHashSet(StringComparer.Ordinal);
        return b.Select(PersonNameKey.Of).Any(keys.Contains);
    }

    private static bool NarratorsAgree(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count == 0 && b.Count == 0)
        {
            return true;
        }

        return ShareAtLeastOne(a, b);
    }
}
