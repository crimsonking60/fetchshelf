namespace Fetchshelf.Core.Metadata;

/// <summary>How far a first published year a book lookup found can be trusted.</summary>
public enum PublishedYearCheck
{
    /// <summary>A year a book can have been first published in.</summary>
    Plausible,

    /// <summary>
    /// Before printing (<see cref="PublishedYears.Printing"/>): true of a few old texts, but more often a source's slip,
    /// such as Hardcover's 19 for a novel of 1889. Kept only when another source finds the book that old too.
    /// </summary>
    Doubtful,

    /// <summary>Not a year a book can have: none, or after next year.</summary>
    Impossible,
}

/// <summary>The sanity check on first published years from the book lookups.</summary>
public static class PublishedYears
{
    /// <summary>The year printing came to Europe: a book first published before it is doubtful.</summary>
    public const int Printing = 1450;

    public static PublishedYearCheck Check(int year, int currentYear) =>
        year <= 0 || year > currentYear + 1 ? PublishedYearCheck.Impossible
        : year < Printing ? PublishedYearCheck.Doubtful
        : PublishedYearCheck.Plausible;
}
