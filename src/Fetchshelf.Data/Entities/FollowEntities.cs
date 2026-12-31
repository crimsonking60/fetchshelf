using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Data.Entities;

/// <summary>What a follow is of.</summary>
public enum FollowKind
{
    Series = 0,
    Author = 1,
}

/// <summary>What the Follow job does for a followed series or author.</summary>
public enum FollowMode
{
    /// <summary>What is found is selected, through the usual selection rules and budgets. Shown as *Auto*.</summary>
    Download = 0,

    /// <summary>What is found is listed on the Following page, with a Download button; nothing is selected. Shown as *Follow*.</summary>
    Watch = 1,

    /// <summary>Series only: left out of the series with missing books, and never searched.</summary>
    Ignore = 2,
}

/// <summary>Which formats the Follow job looks for, for one followed series or author.</summary>
public enum FollowFormats
{
    /// <summary>Audiobooks and ebooks, as far as the `[[follow.grab]]` blocks take them.</summary>
    Both = 0,

    /// <summary>Only audiobooks (with periodical audiobooks).</summary>
    Audiobooks = 1,

    /// <summary>Only ebooks (with comics, manga and periodicals).</summary>
    Ebooks = 2,
}

/// <summary>Where a follow came from.</summary>
public enum FollowSource
{
    /// <summary>Followed from a page of Fetchshelf's.</summary>
    Manual = 0,

    /// <summary>Added by the Follow job for a series in Audiobookshelf (`[follow] audiobookshelf_series`).</summary>
    Audiobookshelf = 1,

    /// <summary>Added by the Follow job for an author or series followed on Hardcover (`[follow] hardcover_authors`, `hardcover_series`).</summary>
    Hardcover = 2,
}

/// <summary>What became of a torrent a follow's search found.</summary>
public enum FollowFindStatus
{
    /// <summary>Found for a watched series or author, waiting to be looked at.</summary>
    New = 0,

    /// <summary>Selected for download, by the Follow job or from the Following page.</summary>
    Selected = 1,

    /// <summary>A match none of the `[[follow.grab]]` blocks' costs accepts, such as a torrent that isn't free.</summary>
    Wanted = 2,

    /// <summary>The library has the book by now.</summary>
    Owned = 3,

    /// <summary>Put aside on the Following page; never shown as new again.</summary>
    Dismissed = 4,
}

/// <summary>A series or author followed from the Series page, a torrent's page or the Torrents page's filters.</summary>
public sealed class FollowEntity
{
    public int Id { get; set; }

    public required FollowKind Kind { get; set; }

    /// <summary>The series' <c>SeriesNameKey</c> or the author's <c>PersonNameKey</c>, as in the series and people rows.</summary>
    public required string NameKey { get; set; }

    /// <summary>The name as shown, and as searched for on MAM.</summary>
    public required string DisplayName { get; set; }

    public required FollowMode Mode { get; set; }

    public FollowSource Source { get; set; } = FollowSource.Manual;

    /// <summary>
    /// The Hardcover author's or series' id, on a follow the Follow job added for one followed there: it finds its own
    /// follow again when `[[follow.hardcover_name]]` changes the name it should have.
    /// </summary>
    public long? HardcoverId { get; set; }

    /// <summary>
    /// When a search that read every page found nothing on MAM under the follow's name; cleared by a search that finds
    /// something. Null until then. The Following page says so, as the name may be written otherwise on MAM.
    /// </summary>
    public DateTimeOffset? NothingOnMamAt { get; set; }

    /// <summary>
    /// The formats looked for. A find in another format isn't listed, counted or selected, and the next search removes
    /// one still waiting to be looked at.
    /// </summary>
    public FollowFormats Formats { get; set; } = FollowFormats.Both;

    /// <summary>Whether <see cref="Formats"/> takes a find's <see cref="FollowFindEntity.MediaSide"/> ("Audio" or "Ebook").</summary>
    public bool TakesSide(string mediaSide) => Formats switch
    {
        FollowFormats.Audiobooks => mediaSide == "Audio",
        FollowFormats.Ebooks => mediaSide == "Ebook",
        _ => true,
    };

    /// <summary>
    /// The languages looked for, in place of those of the `[[follow.grab]]` blocks: null for the blocks' own, empty for any,
    /// else <c>Language</c> enum names, each with a comma before and after it (",English,Hungarian,"), so a query can look
    /// one up. Read with <see cref="GetLanguages"/>, written with <see cref="SetLanguages"/>.
    /// </summary>
    public string? Languages { get; set; }

    /// <summary>The languages chosen for this follow; empty for any language, null when the grab blocks' languages apply.</summary>
    public IReadOnlyList<Language>? GetLanguages() =>
        Languages?.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Where(name => Enum.TryParse<Language>(name, out var language) && Enum.IsDefined(language))
            .Select(Enum.Parse<Language>)
            .ToList();

    /// <summary>Sets <see cref="Languages"/>, in the order of their names; empty for any language, null for the grab blocks' own.</summary>
    public void SetLanguages(IReadOnlyCollection<Language>? languages) =>
        Languages = languages switch
        {
            null => null,
            { Count: 0 } => string.Empty,
            _ => $",{string.Join(',', languages.Select(l => l.ToString()).Distinct().Order(StringComparer.Ordinal))},",
        };

    /// <summary>
    /// Whether <see cref="Languages"/> takes a find's <see cref="FollowFindEntity.Language"/>. One recorded before
    /// languages were kept is taken, as is every find while the grab blocks' languages apply.
    /// </summary>
    public bool TakesLanguage(string? language) =>
        string.IsNullOrEmpty(Languages) || language is null || Languages.Contains($",{language},", StringComparison.Ordinal);

    public required DateTimeOffset CreatedAt { get; set; }

    /// <summary>When the Follow job last searched MAM for it; null until then, or when a search was asked for by hand.</summary>
    public DateTimeOffset? LastSearchedAt { get; set; }

    /// <summary>When a search last found something new for it.</summary>
    public DateTimeOffset? LastFoundAt { get; set; }

    /// <summary>
    /// When a search last read every page MAM had for it, not only those uploaded since the search before; null until
    /// the first such search.
    /// </summary>
    public DateTimeOffset? FullySearchedAt { get; set; }
}

/// <summary>One torrent a follow's search found, and what became of it. One row per follow and MAM torrent.</summary>
public sealed class FollowFindEntity
{
    public int Id { get; set; }

    public required int FollowId { get; set; }

    public required long MamId { get; set; }

    public required string Title { get; set; }

    /// <summary>The entry in the followed series, such as "5"; null for an author's book or an unnumbered one.</summary>
    public string? SeriesDisplay { get; set; }

    /// <summary>"Audio" or "Ebook".</summary>
    /// <summary>
    /// The torrent's language (<c>Language</c> enum name): a book in two languages is two finds. Null for a find recorded
    /// before languages were kept, until a search finds it again.
    /// </summary>
    public string? Language { get; set; }

    public required string MediaSide { get; set; }

    /// <summary>
    /// The torrent's media type (<c>MediaType</c> enum name), such as "ComicBook", as shown in the Format column; null for
    /// a find recorded before media types were kept, until a search finds it again. <see cref="MediaSide"/> is what the
    /// Follow job matches by.
    /// </summary>
    public string? MediaType { get; set; }

    /// <summary>The torrent's size as MAM gave it when last found; null for finds recorded before sizes were kept.</summary>
    public long? SizeBytes { get; set; }

    /// <summary>
    /// The torrent's file types, space-separated as MAM lists them, rated against the format lists for the Quality pill;
    /// null for a find recorded before they were kept, until a search finds it again.
    /// </summary>
    public string? FileTypes { get; set; }

    /// <summary>
    /// How complete the torrent's metadata on MAM was when last found (<c>MetadataQualityGrade</c> enum name); null for a
    /// find recorded before it was kept, until a search finds it again.
    /// </summary>
    public string? MetadataQuality { get; set; }

    /// <summary>What the metadata was missing then, one item per line; empty when nothing was.</summary>
    public string? MetadataMissing { get; set; }

    public required FollowFindStatus Status { get; set; }

    public required DateTimeOffset FoundAt { get; set; }

    public required DateTimeOffset StatusAt { get; set; }
}

/// <summary>
/// One book of a series in Audiobookshelf, in one format, as the Follow job last read it there
/// (`[follow] audiobookshelf_series`). The library counts it as owned, so a book Audiobookshelf has from before Fetchshelf
/// isn't searched for or downloaded again. Books Fetchshelf linked itself are left out: their torrents count already.
/// Every sync replaces the rows.
/// </summary>
public sealed class AudiobookshelfSeriesBookEntity
{
    public long Id { get; set; }

    /// <summary>The Audiobookshelf library item.</summary>
    public required string ItemId { get; set; }

    public required string Name { get; set; }

    /// <summary><c>SeriesNameKey</c> of the name, as the series rows of torrents have it.</summary>
    public required string NameKey { get; set; }

    public required string Title { get; set; }

    /// <summary>The book's place as shown: "3", "1-3"; null when it has none.</summary>
    public string? Display { get; set; }

    public double? FirstNumber { get; set; }

    public double? LastNumber { get; set; }

    /// <summary>"Audiobook" or "Ebook", as a torrent's media type is stored: the format Audiobookshelf has.</summary>
    public required string MediaType { get; set; }

    /// <summary>
    /// The book's language in Audiobookshelf (<c>Language</c> enum name); null when it has none Fetchshelf knows, and then
    /// it counts as owned in every language.
    /// </summary>
    public string? Language { get; set; }

    public required DateTimeOffset SyncedAt { get; set; }
}

/// <summary>
/// A series or author someone stopped following, so `[follow] audiobookshelf_series`, `hardcover_authors` and
/// `hardcover_series` don't follow it again on the next run. Following it again removes the row.
/// </summary>
public sealed class StoppedFollowEntity
{
    public required FollowKind Kind { get; set; }

    /// <summary>The series' <c>SeriesNameKey</c> or the author's <c>PersonNameKey</c>.</summary>
    public required string NameKey { get; set; }

    public required DateTimeOffset StoppedAt { get; set; }
}
