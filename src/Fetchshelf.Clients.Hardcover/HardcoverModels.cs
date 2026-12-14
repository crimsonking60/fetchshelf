namespace Fetchshelf.Clients.Hardcover;

/// <summary>The Hardcover user a token belongs to.</summary>
public sealed record HardcoverUser(long Id, string Username);

/// <summary>What a Hardcover follow is of.</summary>
public enum HardcoverFollowKind
{
    Author,
    Series,
}

/// <summary>An author or series the user follows on Hardcover: its Hardcover id and name.</summary>
public sealed record HardcoverFollow(HardcoverFollowKind Kind, long Id, string Name);

/// <summary>A book's place in one of its series; the position is null for unnumbered entries.</summary>
public sealed record HardcoverSeriesEntry(string Name, double? Position);

/// <summary>A book on one of the user's shelves or lists, with what Fetchshelf needs to find it on MAM.</summary>
public sealed record HardcoverBook
{
    public required long Id { get; init; }

    public required string Title { get; init; }

    /// <summary>The book's page is https://hardcover.app/books/{Slug}.</summary>
    public string? Slug { get; init; }

    /// <summary>The writers only: narrators, illustrators, translators and the like are left out.</summary>
    public required IReadOnlyList<string> Authors { get; init; }

    public required IReadOnlyList<HardcoverSeriesEntry> Series { get; init; }

    public string? CoverUrl { get; init; }

    /// <summary>
    /// The ISBN-13s, ISBN-10s and ASINs of the book's most read editions and its default ones, as Hardcover writes them.
    /// </summary>
    public IReadOnlyList<string> Identifiers { get; init; } = [];

    public string? Url => Slug is null ? null : $"https://hardcover.app/books/{Uri.EscapeDataString(Slug)}";
}

/// <summary>Hardcover's reading statuses, with the ids its API uses.</summary>
public enum HardcoverReadingStatus
{
    WantToRead = 1,
    CurrentlyReading = 2,
    Read = 3,
    Paused = 4,
    DidNotFinish = 5,
}

/// <summary>
/// One hit of Hardcover's book search: its title, authors and cover address, if any, and what a book lookup reads from it
/// (<see cref="Lookup"/>), when the hit has it.
/// </summary>
public sealed record HardcoverSearchHit(string Title, IReadOnlyList<string> Authors, string? ImageUrl)
{
    /// <summary>The hit as a lookup result; null when it lacks its book id.</summary>
    public HardcoverLookup? Lookup { get; init; }
}

/// <summary>One of a book's series as Hardcover gives it: the position a number (2.5), the details its text form ("0-3").</summary>
public sealed record HardcoverLookupSeries(string Name, double? Position, string? Details);

/// <summary>
/// What Hardcover has about one book, for a book lookup: the book's (the work's) first publication year, description,
/// series and genres, and the matched edition's pages and ISBN.
/// </summary>
public sealed record HardcoverLookup
{
    public required long Id { get; init; }

    public required string Title { get; init; }

    public string? Slug { get; init; }

    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>The book's <c>release_year</c>: its first publication, not the edition's.</summary>
    public int? ReleaseYear { get; init; }

    public string? Description { get; init; }

    /// <summary>An anthology or an omnibus, as Hardcover marks it.</summary>
    public bool? Compilation { get; init; }

    /// <summary>The featured series, or the first when none is featured.</summary>
    public IReadOnlyList<HardcoverLookupSeries> Series { get; init; } = [];

    /// <summary>Hardcover's genres, the most used first.</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>The matched edition's pages, else the book's.</summary>
    public int? Pages { get; init; }

    /// <summary>The matched edition's ISBN-13, else its ISBN-10.</summary>
    public string? Isbn { get; init; }

    public string? Url => Slug is null ? null : $"https://hardcover.app/books/{Uri.EscapeDataString(Slug)}";
}
