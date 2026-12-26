using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.AutoDownloader;

/// <summary>A book on the Hardcover Read status: its Hardcover id, title, writers, and its editions' ISBNs and ASINs.</summary>
public sealed record HardcoverReadBook(long HardcoverId, string Title, IReadOnlyList<string> Authors, IReadOnlyList<string> Identifiers);

/// <summary>
/// A book of the library, one format of one copy, as the Hardcover read job matches it: its record's id, title, authors,
/// format, the ISBN and ASIN keys it is known by (<see cref="BookIdentifiers"/>), and the Hardcover book a lookup matched
/// it to, if any.
/// </summary>
public sealed record HardcoverReadCandidate(
    string Id, string Title, IReadOnlyList<string> Authors, MediaType MediaType, IReadOnlySet<string> IdentifierKeys, long? LookedUpHardcoverId);

/// <summary>
/// Finds the library's books that are a book on the Hardcover Read status. Every format found counts, as Hardcover doesn't
/// say in which one the book was read. A book is found by any of: the lookup's match to that Hardcover book, an ISBN or
/// ASIN among the book's editions', or its title and an author (<see cref="ListLibraryMatcher"/>). A book a lookup matched
/// to another Hardcover book is that other book, and is found only by its own.
/// </summary>
public sealed class HardcoverReadMatcher
{
    private readonly ILookup<long, HardcoverReadCandidate> _byHardcoverId;
    private readonly ILookup<string, HardcoverReadCandidate> _byIdentifier;
    private readonly ILookup<string, HardcoverReadCandidate> _byTitle;

    public HardcoverReadMatcher(IEnumerable<HardcoverReadCandidate> library)
    {
        var books = library.ToList();
        _byHardcoverId = books.Where(b => b.LookedUpHardcoverId is not null).ToLookup(b => b.LookedUpHardcoverId!.Value);
        _byIdentifier = books.SelectMany(b => b.IdentifierKeys.Select(key => (key, b))).ToLookup(pair => pair.key, pair => pair.b, StringComparer.Ordinal);
        _byTitle = books.ToLookup(b => TitleNormalizer.Normalize(b.Title), StringComparer.Ordinal);
    }

    /// <summary>The ids of the library's books that are this book, in the order found; none when it isn't in the library.</summary>
    public IReadOnlyList<string> Match(HardcoverReadBook book)
    {
        bool MayBe(HardcoverReadCandidate candidate) => candidate.LookedUpHardcoverId is null || candidate.LookedUpHardcoverId == book.HardcoverId;

        var byIdentifier = BookIdentifiers.From(book.Identifiers).SelectMany(key => _byIdentifier[key]).Where(MayBe);
        var titleKey = TitleNormalizer.Normalize(book.Title);
        var byTitle = titleKey.Length == 0 ? [] : _byTitle[titleKey].Where(MayBe).Where(candidate => ListLibraryMatcher.FindMatch(
            book.Title, book.Authors, FilterMainTypeMapper.FromMediaType(candidate.MediaType), [candidate],
            c => (c.Title, c.Authors, c.MediaType)) is not null);

        return _byHardcoverId[book.HardcoverId].Concat(byIdentifier).Concat(byTitle)
            .Select(candidate => candidate.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
