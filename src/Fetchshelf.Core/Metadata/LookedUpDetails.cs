namespace Fetchshelf.Core.Metadata;

/// <summary>
/// What a book has besides MAM's metadata: what a lookup at Hardcover or Open Library found, and a first published year
/// set by hand, as `metadata.json`, `metadata.opf`, Audiobookshelf and OPDS use it. Built by the data layer, which
/// decides what goes in: the description only when `description = "lookup"`, the genres as found.
/// </summary>
public sealed record LookedUpDetails
{
    /// <summary>Nothing looked up.</summary>
    public static readonly LookedUpDetails None = new();

    /// <summary>The year the book was first published: set by hand, else looked up.</summary>
    public int? PublishedYear { get; init; }

    public int? Pages { get; init; }

    /// <summary>The looked-up genres, the most used first; added to MAM's with `genres = true`.</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>The looked-up description, used in place of MAM's; null to keep MAM's.</summary>
    public string? Description { get; init; }

    /// <summary>An ISBN for a book MAM gives none (<see cref="LookedUpIsbn"/>), for covers and list matching.</summary>
    public string? Isbn { get; init; }

    public bool Equals(LookedUpDetails? other) =>
        other is not null && PublishedYear == other.PublishedYear && Pages == other.Pages && Description == other.Description
        && Isbn == other.Isbn && Genres.SequenceEqual(other.Genres, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(PublishedYear, Pages, Description, Isbn, Genres.Count);
}

/// <summary>When a looked-up ISBN fills in one MAM's metadata lacks.</summary>
public static class LookedUpIsbn
{
    /// <summary>
    /// The looked-up ISBN, for a book MAM gives no valid ISBN, when the edition it comes from is of the book's format: an
    /// audiobook matched by its ASIN (that edition is the audiobook), or an ebook matched by its title (the sources' print
    /// and ebook editions share a cover and are the same text). Null otherwise: a book matched by its ISBN has one, an
    /// audiobook matched by title would get a printed edition's, and a comic is only ever matched by its ISBN.
    /// </summary>
    /// <param name="mamIsbn">MAM's ISBN field, which may hold an ASIN or nothing valid.</param>
    /// <param name="matchedBy">How the lookup matched the book: <c>isbn</c>, <c>asin</c> or <c>title</c>.</param>
    public static string? Fill(MediaType mediaType, string? mamIsbn, string? matchedBy, string? lookedUpIsbn)
    {
        if (string.IsNullOrWhiteSpace(lookedUpIsbn) || BookIdentifiers.Keys(mamIsbn).Any(key => !key.StartsWith('B')))
        {
            return null;
        }

        var ofFormat = matchedBy switch
        {
            "asin" => mediaType is MediaType.Audiobook or MediaType.PeriodicalAudiobook,
            "title" => mediaType is MediaType.Ebook,
            _ => false,
        };
        return ofFormat ? lookedUpIsbn.Trim() : null;
    }
}
