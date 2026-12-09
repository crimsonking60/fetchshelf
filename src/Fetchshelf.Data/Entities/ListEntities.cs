namespace Fetchshelf.Data.Entities;

/// <summary>A shelf or list of wanted books from another service, such as a Hardcover reading status or list.</summary>
public sealed class ListEntity
{
    /// <summary>E.g. "hardcover:status:want_to_read" or "hardcover:list:books-to-fetch".</summary>
    public required string Id { get; set; }

    public required string Name { get; set; }

    /// <summary>The service the list comes from, e.g. "Hardcover".</summary>
    public required string ListType { get; set; }

    public required DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the list was last read from its service.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>
    /// The list's job name when last seen, so a renamed list keeps its job history and queued selections. Null for a row
    /// written before it was kept.
    /// </summary>
    public string? JobName { get; set; }

    /// <summary>
    /// Where the books come from when last seen: a file list's full path. Finds the rows of a file list that was renamed,
    /// as its id is made from its name. Null for other lists and for rows written before it was kept.
    /// </summary>
    public string? Source { get; set; }
}

/// <summary>
/// A list set on the Lists page rather than in config.toml: its block, kept as the TOML it would be in the file, so it is
/// read and checked exactly as the file's lists are.
/// </summary>
public sealed class PageListEntity
{
    /// <summary>The list's id (<see cref="ListEntity.Id"/>), given when it is made and kept through every change.</summary>
    public required string ListId { get; set; }

    /// <summary>The block's section: `hardcover_list`, `file_list` or `bookmarks_list`.</summary>
    public required string Kind { get; set; }

    /// <summary>The block, from its <c>[[kind]]</c> line on, grab blocks included.</summary>
    public required string Toml { get; set; }

    public required DateTimeOffset CreatedAt { get; set; }

    public required DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>What Fetchshelf found for one format (audiobook or ebook) of a book on a list.</summary>
public static class ListItemSideStatus
{
    /// <summary>A MAM torrent was selected for download.</summary>
    public const string Selected = "Selected";

    /// <summary>A MAM torrent matches, but costs more than the list's grab blocks allow.</summary>
    public const string Wanted = "Wanted";

    /// <summary>Found, but left out because the list prefers the other format.</summary>
    public const string NotWanted = "NotWanted";

    /// <summary>The library already has the book in this format.</summary>
    public const string Existing = "Existing";

    /// <summary>MAM had nothing that matched when last searched.</summary>
    public const string NotFound = "NotFound";

    /// <summary>A known torrent, such as a bookmark, that none of the list's grab blocks' filters takes.</summary>
    public const string NoGrabBlock = "NoGrabBlock";

    /// <summary>
    /// A followed list's match, or a match by hand on any list, waiting to be downloaded or dismissed on the list's page.
    /// Not resolved: a later search may replace a followed list's match with a better torrent, and a list switched to
    /// `mode = "auto"` selects it on its next run. A match by hand is never replaced or selected by a run.
    /// </summary>
    public const string Found = "Found";

    /// <summary>Put aside on the list's page: never searched for again, unless the dismissal is undone.</summary>
    public const string Dismissed = "Dismissed";

    /// <summary>Statuses after which the format is never searched for again.</summary>
    public static bool IsResolved(string? status) => status is Selected or Existing or NotWanted or Dismissed;

    /// <summary>
    /// Whether a format with <paramref name="status"/> is the book had in its preferred format (<paramref name="preferFormat"/>,
    /// as <see cref="ListItemEntity.PreferFormat"/> holds it): selected, in the library, or found by a followed list.
    /// Such a book is marked done, as nothing more is searched for it.
    /// </summary>
    public static bool IsHadInPreferredFormat(string? preferFormat, string side, string? status) =>
        preferFormat is not null && preferFormat == side && status is Selected or Existing or Found;

    /// <summary>
    /// Statuses a format can be matched to a MAM torrent by hand from: not looked for yet, not found, found, too dear or
    /// dismissed, so that a torrent a run matched wrongly can be put right before anything is downloaded.
    /// </summary>
    public static bool CanMatchByHand(string? status) => status is null or NotFound or Found or Wanted or Dismissed;

    /// <summary>Statuses whose torrent can be downloaded by hand on the list's page: a match found, or one too dear for the grab blocks.</summary>
    public static bool CanDownload(string? status) => status is Found or Wanted;
}

/// <summary>
/// One book on a list, with what was found for each format. Keyed by the list plus the book's id at its service, so
/// reading the list again updates the same row. Each format has its own MAM id, status and time columns.
/// </summary>
public sealed class ListItemEntity
{
    public required string ListId { get; set; }

    /// <summary>The book's id at the list's service, e.g. the Hardcover book id.</summary>
    public required string ExternalId { get; set; }

    /// <summary>The book's place in the list as last read, for showing the books in the list's own order.</summary>
    public int Position { get; set; }

    public required string BookTitle { get; set; }

    /// <summary>JSON array of author names.</summary>
    public required string AuthorsJson { get; set; }

    public string? SeriesName { get; set; }

    public double? SeriesNumber { get; set; }

    public string? CoverUrl { get; set; }

    /// <summary>The book's page at the list's service.</summary>
    public string? BookUrl { get; set; }

    /// <summary>"Audio" or "Ebook" when the list configures a preferred format, else null.</summary>
    public string? PreferFormat { get; set; }

    public bool AllowAudio { get; set; }

    public bool AllowEbook { get; set; }

    public long? AudioMamId { get; set; }

    /// <summary>One of the <see cref="ListItemSideStatus"/> values; null when the audiobook has not been looked for yet.</summary>
    public string? AudioStatus { get; set; }

    public DateTimeOffset? AudioAt { get; set; }

    /// <summary>
    /// The size of the audiobook torrent last seen (<see cref="AudioMamId"/>), from MAM's listing; null when MAM gave none,
    /// or it was seen before sizes were kept.
    /// </summary>
    public long? AudioSizeBytes { get; set; }

    public long? EbookMamId { get; set; }

    public string? EbookStatus { get; set; }

    public DateTimeOffset? EbookAt { get; set; }

    /// <summary>The size of the ebook torrent last seen (<see cref="EbookMamId"/>), as <see cref="AudioSizeBytes"/>.</summary>
    public long? EbookSizeBytes { get; set; }

    /// <summary>
    /// When the audiobook was matched by hand on the list's page to <see cref="AudioMamId"/>; null when it wasn't. While
    /// set, the list's runs neither search for the audiobook nor replace or select its torrent: it waits for a download
    /// by hand.
    /// </summary>
    public DateTimeOffset? AudioMatchedByHandAt { get; set; }

    /// <summary>When the ebook was matched by hand, as <see cref="AudioMatchedByHandAt"/>.</summary>
    public DateTimeOffset? EbookMatchedByHandAt { get; set; }

    /// <summary>
    /// The book's ISBNs and ASINs at the list's service, as a JSON array of <c>BookIdentifiers</c> keys; null when it has
    /// none, or the list was last read before they were kept. A MAM upload with one of them is the book for certain.
    /// </summary>
    public string? IdentifiersJson { get; set; }

    /// <summary>When MAM was last searched for this book, so a book that wasn't found is not searched again too soon.</summary>
    public DateTimeOffset? LastSearchedAt { get; set; }

    /// <summary>
    /// Since when every search found nothing for any format the book still needs; null once one found something. A book
    /// missing for a week is searched only weekly (<c>ListSearchSchedule</c>).
    /// </summary>
    public DateTimeOffset? MissingSince { get; set; }

    public required DateTimeOffset CreatedAt { get; set; }

    /// <summary>Set by the user on the Lists page: the book is no longer searched for.</summary>
    public DateTimeOffset? MarkedDoneAt { get; set; }

    /// <summary>When the book was no longer on the list at its service; cleared if it comes back.</summary>
    public DateTimeOffset? RemovedAt { get; set; }
}
