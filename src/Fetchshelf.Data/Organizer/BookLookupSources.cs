using Fetchshelf.Clients.Covers;
using Fetchshelf.Clients.Hardcover;
using Fetchshelf.Core.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.Organizer;

/// <summary>One of a book's series as a lookup found it.</summary>
public sealed record LookupSeries(string Name, double? Position, string? Details);

/// <summary>
/// What a book lookup found about one book: where, how it was matched, and the book's first publication year, pages,
/// ISBN, description, series and genres, as far as the source has them.
/// </summary>
/// <param name="Source">The source's name: <c>Hardcover</c> or <c>Open Library</c>.</param>
/// <param name="MatchedBy">How it was matched: <see cref="BookLookup.ByIsbn"/>, <see cref="BookLookup.ByAsin"/> or <see cref="BookLookup.ByTitle"/>.</param>
/// <param name="ExternalId">The book's id at the source.</param>
/// <param name="YearSource">Which source gave the year, when another than <paramref name="Source"/> did.</param>
public sealed record BookLookupResult(string Source, string MatchedBy, string ExternalId)
{
    /// <summary>The book's page at the source.</summary>
    public string? Url { get; init; }

    public int? PublishedYear { get; init; }

    public string? YearSource { get; init; }

    public int? Pages { get; init; }

    public string? Isbn { get; init; }

    public string? Description { get; init; }

    public IReadOnlyList<LookupSeries> Series { get; init; } = [];

    public IReadOnlyList<string> Genres { get; init; } = [];

    public bool? Compilation { get; init; }
}

/// <summary>Names shared by the lookup sources.</summary>
public static class BookLookup
{
    public const string ByIsbn = "isbn";
    public const string ByAsin = "asin";
    public const string ByTitle = "title";

    public const string Hardcover = "Hardcover";
    public const string OpenLibrary = "Open Library";

    /// <summary>An Open Library work's page, from its key.</summary>
    public static string? OpenLibraryUrl(string key) => key.StartsWith("/works/", StringComparison.Ordinal) ? $"https://openlibrary.org{key}" : null;

    /// <summary>
    /// Whether a title search's result is the book: the same title key, and an author in common by name key, or by name
    /// key without middle initials ("Steve J McHugh" on MAM is "Steve McHugh" elsewhere).
    /// </summary>
    public static bool IsTheBook(string title, IReadOnlyList<string> authors, CoverQuery book)
    {
        if (TitleNormalizer.Normalize(title) != TitleNormalizer.Normalize(book.Title))
        {
            return false;
        }

        var keys = book.Authors.Select(PersonNameKey.Of).ToHashSet(StringComparer.Ordinal);
        var withoutInitials = book.Authors.Select(PersonNameKey.WithoutMiddleInitials).ToHashSet(StringComparer.Ordinal);
        return authors.Any(author => keys.Contains(PersonNameKey.Of(author)) || withoutInitials.Contains(PersonNameKey.WithoutMiddleInitials(author)));
    }
}

/// <summary>
/// A service a book is looked up at, by what <see cref="CoverQuery"/> holds: its ISBN, an audiobook's ASIN, its title and
/// authors. Nothing else is sent. Like <see cref="ICoverSource"/>, it throws <see cref="CoverSourceRefusedException"/> to
/// end the run's lookups at it, or <see cref="CoverSourceDeferredException"/> to leave this book for a later run.
/// </summary>
public interface IBookLookupSource
{
    bool CanFind(CoverQuery book);

    /// <summary>What the source has about the book; null when it doesn't have it.</summary>
    Task<BookLookupResult?> FindAsync(CoverQuery book, CancellationToken cancellationToken = default);
}

/// <summary>
/// Hardcover, with the `[hardcover]` token: the edition with the book's ISBN or ASIN, then its book; else a search by title
/// and first author, whose hits carry what a lookup reads, taken only when its title and an author match the book's, as its
/// covers are. Queries are spaced a second apart. Its API is officially beta: an answer of an unexpected shape fails it for
/// the run rather than storing nonsense.
/// </summary>
public sealed class HardcoverLookupSource(HardcoverClient client, RequestSpacer? spacer = null) : IBookLookupSource
{
    private readonly RequestSpacer _spacer = spacer ?? new RequestSpacer(TimeSpan.FromSeconds(1));

    public bool CanFind(CoverQuery book) => book.Isbn is not null || book.AudiobookAsin is not null || (book.Title.Length > 0 && book.Authors.Count > 0);

    public async Task<BookLookupResult?> FindAsync(CoverQuery book, CancellationToken cancellationToken = default)
    {
        try
        {
            if (book.Isbn is not null || book.AudiobookAsin is not null)
            {
                var isbns = BookIdentifiers.Keys(book.Isbn).ToList();
                await _spacer.WaitTurnAsync(cancellationToken);
                if (await client.LookUpEditionAsync(
                        isbns.FirstOrDefault(key => key.Length == 13), isbns.FirstOrDefault(key => key.Length == 10), book.AudiobookAsin, cancellationToken) is { } edition)
                {
                    return Result(edition, book.Isbn is not null ? BookLookup.ByIsbn : BookLookup.ByAsin);
                }
            }

            if (book.Title.Length == 0 || book.Authors.Count == 0)
            {
                return null;
            }

            await _spacer.WaitTurnAsync(cancellationToken);
            var hits = await client.SearchBooksAsync($"{book.Title} {book.Authors[0]}", cancellationToken: cancellationToken);
            return hits.FirstOrDefault(hit => hit.Lookup is not null && BookLookup.IsTheBook(hit.Title, hit.Authors, book))?.Lookup is { } found
                ? Result(found, BookLookup.ByTitle)
                : null;
        }
        catch (HardcoverException ex)
        {
            throw new CoverSourceRefusedException($"Hardcover: {ex.Message}");
        }
    }

    private static BookLookupResult Result(HardcoverLookup book, string matchedBy) =>
        new(BookLookup.Hardcover, matchedBy, book.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            Url = book.Url,
            PublishedYear = book.ReleaseYear,
            Pages = book.Pages,
            Isbn = book.Isbn,
            Description = book.Description,
            Series = book.Series.Select(s => new LookupSeries(s.Name, s.Position, s.Details)).ToList(),
            Genres = book.Genres,
            Compilation = book.Compilation,
        };
}

/// <summary>
/// Open Library, without a key: the edition with the book's ISBN and its work's first publication year; else a search by
/// title and first author, taking the first result whose title and an author match. Only the year, pages and ISBN are
/// taken: its series, descriptions and subjects are too uneven.
/// </summary>
public sealed class OpenLibraryLookupSource(OpenLibraryBooksClient client) : IBookLookupSource
{
    public bool CanFind(CoverQuery book) => book.Isbn is not null || (book.Title.Length > 0 && book.Authors.Count > 0);

    public async Task<BookLookupResult?> FindAsync(CoverQuery book, CancellationToken cancellationToken = default)
    {
        try
        {
            if (book.Isbn is { } isbn && await client.GetEditionByIsbnAsync(isbn, cancellationToken) is { WorkKey: { } work } edition)
            {
                return new BookLookupResult(BookLookup.OpenLibrary, BookLookup.ByIsbn, work)
                {
                    Url = BookLookup.OpenLibraryUrl(work),
                    PublishedYear = await client.GetWorkFirstPublishYearAsync(work, cancellationToken),
                    Pages = edition.Pages,
                    Isbn = edition.Isbn13 ?? edition.Isbn10,
                };
            }

            if (book.Title.Length == 0 || book.Authors.Count == 0)
            {
                return null;
            }

            var results = await client.SearchAsync(book.Title, book.Authors[0], cancellationToken);
            return results.FirstOrDefault(result => BookLookup.IsTheBook(result.Title, result.Authors, book)) is { } match
                ? new BookLookupResult(BookLookup.OpenLibrary, BookLookup.ByTitle, match.Key)
                {
                    Url = BookLookup.OpenLibraryUrl(match.Key),
                    PublishedYear = match.FirstPublishYear,
                    Pages = match.Pages,
                    Isbn = match.Isbns.FirstOrDefault(i => i.Length == 13) ?? match.Isbns.FirstOrDefault(i => i.Length == 10),
                }
                : null;
        }
        catch (CoverServiceRefusedException ex)
        {
            throw new CoverSourceRefusedException(ex.Message);
        }
    }
}

/// <summary>
/// The lookup sources in order (Hardcover, then Open Library), the first that finds the book winning. When the one that
/// finds it has no year, or one that fails the sanity check (<see cref="PublishedYears"/>), the later ones are asked for
/// the year alone: an impossible year is replaced by theirs, and a doubtful one (before printing) is kept only when a
/// later source finds the book that old too. A year no source backs is left out. A source that refuses is left out for
/// the rest of the run (one instance per Link run); a book only a refused source could look for waits, and when every
/// source has refused, the run's lookups end.
/// </summary>
public sealed class ChainedBookLookupSource(
    IReadOnlyList<IBookLookupSource> sources, ILogger<ChainedBookLookupSource>? logger = null, TimeProvider? timeProvider = null) : IBookLookupSource
{
    private readonly ILogger<ChainedBookLookupSource> _logger = logger ?? NullLogger<ChainedBookLookupSource>.Instance;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly HashSet<IBookLookupSource> _refused = [];

    public bool CanFind(CoverQuery book) => sources.Any(source => source.CanFind(book));

    public async Task<BookLookupResult?> FindAsync(CoverQuery book, CancellationToken cancellationToken = default)
    {
        var skipped = false;
        for (var i = 0; i < sources.Count; i++)
        {
            if (await TryAsync(sources[i], book, cancellationToken) is not var (found, refused))
            {
                continue;
            }

            skipped |= refused;
            if (found is null)
            {
                continue;
            }

            var currentYear = _time.GetUtcNow().Year;
            var check = found.PublishedYear is { } foundYear ? PublishedYears.Check(foundYear, currentYear) : PublishedYearCheck.Impossible;
            if (check == PublishedYearCheck.Plausible)
            {
                return found;
            }

            foreach (var later in sources.Skip(i + 1))
            {
                if (await TryAsync(later, book, cancellationToken) is ({ PublishedYear: { } year } other, _))
                {
                    var otherCheck = PublishedYears.Check(year, currentYear);
                    if (otherCheck == PublishedYearCheck.Plausible)
                    {
                        return found with { PublishedYear = year, YearSource = other.Source };
                    }

                    if (otherCheck == PublishedYearCheck.Doubtful && check == PublishedYearCheck.Doubtful)
                    {
                        // Both find the book that old: an old text, not a slip.
                        return found;
                    }
                }
            }

            if (found.PublishedYear is { } setAside)
            {
                _logger.LogInformation(
                    "{Source} gave {Title} the first published year {Year}, which no other source backs; it is left out", found.Source, book.Title, setAside);
            }

            return found with { PublishedYear = null, YearSource = null };
        }

        if (_refused.Count == sources.Count)
        {
            throw new CoverSourceRefusedException("Every book lookup source refused.");
        }

        return skipped ? throw new CoverSourceDeferredException("A book lookup source that could find it refused in this run.") : null;
    }

    /// <summary>The source's result, and whether it was skipped as refused; null when it can't look for the book.</summary>
    private async Task<(BookLookupResult? Found, bool Refused)?> TryAsync(IBookLookupSource source, CoverQuery book, CancellationToken cancellationToken)
    {
        if (!source.CanFind(book))
        {
            return null;
        }

        if (_refused.Contains(source))
        {
            return (null, true);
        }

        try
        {
            return (await source.FindAsync(book, cancellationToken), false);
        }
        catch (CoverSourceRefusedException ex)
        {
            _refused.Add(source);
            _logger.LogWarning("Book lookups: {Error} Nothing more is asked of it in this run", ex.Message);
            return (null, true);
        }
    }
}

/// <summary>The book lookup sources in the order they are tried.</summary>
public sealed record BookLookupSourceList(IReadOnlyList<IBookLookupSource> Sources);
