namespace Fetchshelf.Data.Entities;

/// <summary>
/// What a lookup of a linked book at Hardcover or Open Library found, apart from MAM's metadata
/// (<see cref="TorrentEntity.MetadataJson"/>), which Refresh rewrites. One row per torrent, deleted with it. A row with no
/// <see cref="Source"/> is a book looked up and not found. Refresh deletes the row, so the book is looked up again.
/// </summary>
public sealed class BookLookupEntity
{
    public required string TorrentId { get; set; }

    /// <summary>`Hardcover` or `Open Library`; null when the book wasn't found.</summary>
    public string? Source { get; set; }

    /// <summary>How it was matched: `isbn`, `asin` or `title`.</summary>
    public string? MatchedBy { get; set; }

    /// <summary>The book's id at the source: Hardcover's book id, or Open Library's work key such as <c>/works/OL27448W</c>.</summary>
    public string? ExternalId { get; set; }

    /// <summary>The book's page at the source.</summary>
    public string? Url { get; set; }

    /// <summary>The year the book (the work, not the edition) was first published.</summary>
    public int? PublishedYear { get; set; }

    /// <summary>Which source gave <see cref="PublishedYear"/>: Open Library when Hardcover found the book without one.</summary>
    public string? PublishedYearSource { get; set; }

    /// <summary>The matched edition's pages, else the book's.</summary>
    public int? Pages { get; set; }

    /// <summary>The matched edition's ISBN-13, else its ISBN-10.</summary>
    public string? Isbn { get; set; }

    public string? Description { get; set; }

    /// <summary>JSON array of <c>{ "name": ..., "position": ..., "details": ... }</c>, as Hardcover gives them.</summary>
    public string? SeriesJson { get; set; }

    /// <summary>JSON array of genre names, the most used first.</summary>
    public string? GenresJson { get; set; }

    /// <summary>Hardcover's <c>compilation</c>: an anthology or an omnibus; null from Open Library.</summary>
    public bool? Compilation { get; set; }

    /// <summary>When the book was looked up, found or not.</summary>
    public required DateTimeOffset CheckedAt { get; set; }
}
