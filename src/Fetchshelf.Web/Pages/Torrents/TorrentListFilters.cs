using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Torrents;

/// <summary>Where a tracked torrent stands with the library, as the Torrents page's Status filter sees it.</summary>
public enum TorrentLinkStatus
{
    Linked,
    Waiting,
    Replaced,
    Unlinked,
    MetadataOnly,
}

/// <summary>
/// The Torrents page's Status and Problems filters: their values as they appear in the address, their labels, and
/// which torrents they let through. An unknown value lets everything through, like an empty one.
/// </summary>
public static class TorrentListFilters
{
    public static readonly IReadOnlyList<(string Value, string Label)> StatusOptions =
    [
        ("linked", "Linked"),
        ("not-linked", "Not linked"),
        ("waiting", "Waiting to be linked"),
        ("replaced", "Replaced"),
        ("unlinked", "Unlinked by hand"),
        ("metadata-only", "Metadata only"),
    ];

    public static readonly IReadOnlyList<(string Value, string Label)> ProblemOptions =
    [
        ("any", "Any problem"),
        ("mismatch", "Library mismatch"),
        ("not-in-client", "Not in qBittorrent"),
        ("removed-from-mam", "Removed from MAM"),
        (Upgradable, "Could be upgraded"),
        (SeriesSuggestion, "Series suggestions"),
    ];

    /// <summary>The Seeding filter: "looks unsatisfied" (seeding or not), or one state as the Seeding job stores it.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> SeedingOptions =
    [
        (LooksUnsatisfied, "Looks unsatisfied"),
        (nameof(SeedingState.NotSeedingUnsatisfied), "Not seeding, unsatisfied"),
        (nameof(SeedingState.PastThePeriod), "Past the period"),
        (nameof(SeedingState.Satisfied), "Satisfied"),
    ];

    /// <summary>
    /// The Split choice filter, on collections' own choices (<see cref="TorrentEntity.SplitCollection"/>, set on a
    /// torrent's page or with <b>Split collections</b>) and on what is linked as its books.
    /// </summary>
    public static readonly IReadOnlyList<(string Value, string Label)> SplitOptions =
    [
        (SplitOwnChoice, "Override in the torrent"),
        (SplitChosenSplit, "Override: Split"),
        (SplitChosenWhole, "Override: Don't split"),
        (SplitLinkedAsBooks, "Linked as split collection"),
    ];

    public const string SplitOwnChoice = "own";

    public const string SplitChosenSplit = "split";

    public const string SplitChosenWhole = "whole";

    public const string SplitLinkedAsBooks = "books";

    /// <summary>The torrents the Split choice filter lets through; an unknown or empty value lets everything through.</summary>
    public static IQueryable<TorrentEntity> ApplySplit(IQueryable<TorrentEntity> torrents, string? split) => split switch
    {
        SplitOwnChoice => torrents.Where(t => t.SplitCollection != null),
        SplitChosenSplit => torrents.Where(t => t.SplitCollection == true),
        SplitChosenWhole => torrents.Where(t => t.SplitCollection == false),
        SplitLinkedAsBooks => torrents.Where(t => t.CollectionBookCount != null),
        _ => torrents,
    };

    /// <summary>The Seeding choice for both unsatisfied states, seeding and not seeding.</summary>
    public const string LooksUnsatisfied = "unsatisfied";

    /// <summary>
    /// The Problems choice for copies a better format is possible for (<see cref="LibraryCopyRank.CouldBeUpgraded"/>).
    /// Not a problem as such, so "any problem" leaves it out.
    /// </summary>
    public const string Upgradable = "upgradable";

    /// <summary>
    /// The Problems choice for linked books whose lookup suggests a series MAM's metadata lacks or numbers otherwise
    /// (<see cref="Core.Metadata.SeriesSuggestions"/>), to look through together. Not a problem as such either.
    /// </summary>
    public const string SeriesSuggestion = "series-suggestion";

    /// <summary>
    /// A torrent with a library folder counts as linked whatever its markers say, since its files are in the library.
    /// A collection linked as its books has no folder of its own: it counts as linked while one of its books is, and as
    /// unlinked once none is. Any other torrent without a folder is a metadata-only record, unlinked by the user,
    /// replaced by a better copy, or still waiting.
    /// </summary>
    /// <param name="collectionsWithLinkedBooks">The ids of the collections with a book still linked.</param>
    public static TorrentLinkStatus StatusOf(TorrentEntity torrent, IReadOnlySet<string> collectionsWithLinkedBooks) =>
        MetadataOnlyTorrentId.IsMetadataOnly(torrent.Id) ? TorrentLinkStatus.MetadataOnly
        : torrent.LibraryPath is not null ? TorrentLinkStatus.Linked
        : torrent.CollectionBookCount is > 0
            ? collectionsWithLinkedBooks.Contains(torrent.Id) ? TorrentLinkStatus.Linked : TorrentLinkStatus.Unlinked
        : torrent.UnlinkedAt is not null ? TorrentLinkStatus.Unlinked
        : torrent.ReplacedWithTorrentId is not null ? TorrentLinkStatus.Replaced
        : TorrentLinkStatus.Waiting;

    /// <summary>A status as the Status filter's value names it (<c>linked</c>, <c>metadata-only</c>), as the export writes it.</summary>
    public static string StatusValue(TorrentLinkStatus status) => status switch
    {
        TorrentLinkStatus.Linked => "linked",
        TorrentLinkStatus.Waiting => "waiting",
        TorrentLinkStatus.Replaced => "replaced",
        TorrentLinkStatus.Unlinked => "unlinked",
        _ => "metadata-only",
    };

    /// <param name="collectionsWithLinkedBooks">As <see cref="StatusOf"/> takes it.</param>
    public static bool MatchesStatus(TorrentEntity torrent, string? status, IReadOnlySet<string> collectionsWithLinkedBooks) => status switch
    {
        "linked" => StatusOf(torrent, collectionsWithLinkedBooks) == TorrentLinkStatus.Linked,
        "not-linked" => StatusOf(torrent, collectionsWithLinkedBooks) != TorrentLinkStatus.Linked,
        "waiting" => StatusOf(torrent, collectionsWithLinkedBooks) == TorrentLinkStatus.Waiting,
        "replaced" => StatusOf(torrent, collectionsWithLinkedBooks) == TorrentLinkStatus.Replaced,
        "unlinked" => StatusOf(torrent, collectionsWithLinkedBooks) == TorrentLinkStatus.Unlinked,
        "metadata-only" => StatusOf(torrent, collectionsWithLinkedBooks) == TorrentLinkStatus.MetadataOnly,
        _ => true,
    };

    /// <summary>The ids of the collections linked as their books with a book still linked, for <see cref="StatusOf"/>.</summary>
    public static async Task<IReadOnlySet<string>> CollectionsWithLinkedBooksAsync(IQueryable<TorrentEntity> torrents, CancellationToken cancellationToken) =>
        (await torrents.Where(t => t.CollectionTorrentId != null && t.LibraryPath != null)
            .Select(t => t.CollectionTorrentId!)
            .Distinct()
            .ToListAsync(cancellationToken))
        .ToHashSet(StringComparer.Ordinal);

    /// <param name="preferenceLists">The format lists, which "could be upgraded" ranks copies by.</param>
    public static bool MatchesProblem(TorrentEntity torrent, string? problem, FormatPreferenceLists preferenceLists) => problem switch
    {
        Upgradable => LibraryCopyRank.CouldBeUpgraded(torrent, preferenceLists),
        SeriesSuggestion => true, // narrowed on the page, which reads the lookups
        "any" => HasMismatch(torrent) || IsNotInClient(torrent) || IsRemovedFromMam(torrent),
        "mismatch" => HasMismatch(torrent),
        "not-in-client" => IsNotInClient(torrent),
        "removed-from-mam" => IsRemovedFromMam(torrent),
        _ => true,
    };

    private static bool HasMismatch(TorrentEntity torrent) => torrent.LibraryMismatchState is not null;

    private static bool IsNotInClient(TorrentEntity torrent) => torrent.ClientStatus == ClientStatuses.NotInClient;

    private static bool IsRemovedFromMam(TorrentEntity torrent) => torrent.RemovedFromMamAt is not null;
}
