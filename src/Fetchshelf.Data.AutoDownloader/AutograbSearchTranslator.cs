using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>
/// Translates an `[[autograb]]` entry's `type`/`search_in`/`sort_by`/shared filter into a
/// `MamSearchQuery`. The server-side translation is a best-effort narrowing
/// of what MAM returns - the full shared filter is always re-applied locally afterward (see
/// `AutograbberRunner`), so an imperfect translation here cannot produce an incorrect selection.
/// </summary>
public static class AutograbSearchTranslator
{
    // Old main-category ids
    private const int AudioMainCategoryId = 13;
    private const int EbookMainCategoryId = 14;
    private const int MusicologyMainCategoryId = 15;
    private const int RadioMainCategoryId = 16;

    public static MamSearchQuery ToSearchQuery(AutograbEntry entry, TorrentFilter filter, long pageOffset, long perPage = MamSearchQuery.PerPageDefault)
    {
        var (target, kind) = ToTargetAndKind(entry.Type!);

        return new MamSearchQuery
        {
            Text = entry.Query,
            SearchFields = entry.SearchIn.Select(ParseSearchField).ToList(),
            Target = target,
            Kind = kind,
            SortOrder = ToSortOrder(entry),
            LanguageIds = filter.Languages?.Select(l => (int)l).ToList() ?? [],
            MainCategoryIds = ToMainCategoryIds(filter.Categories),
            CategoryIds = ToCategoryIds(filter.Categories),
            StartDate = filter.UploadedAfter,
            EndDate = filter.UploadedBefore,
            MinSizeBytes = filter.MinSizeBytes,
            MaxSizeBytes = filter.MaxSizeBytes,
            MinSeeders = filter.MinSeeders,
            MaxSeeders = filter.MaxSeeders,
            MinLeechers = filter.MinLeechers,
            MaxLeechers = filter.MaxLeechers,
            MinSnatched = filter.MinSnatched,
            MaxSnatched = filter.MaxSnatched,
            ShowFlags = ToShowFlags(filter.Flags),
            Flags = filter.Flags?.Keys.Select(f => (int)f).ToList() ?? [],
            PageOffset = pageOffset,
            PerPage = perPage,
            ReturnDownloadLink = true,
        };
    }

    private static (MamSearchTarget Target, MamSearchKind? Kind) ToTargetAndKind(AutograbType type) => type.Kind switch
    {
        "bookmarks" => (MamSearchTarget.Bookmarks, null),
        "new" => (MamSearchTarget.New, null),
        "mine" => (MamSearchTarget.Mine, null),
        "uploader" => (MamSearchTarget.Uploader(type.UploaderId!.Value), null),
        // "freeleech" means the global freeleech list layered on top of the general torrent list -
        // there is no dedicated freeleech search target
        "freeleech" => (MamSearchTarget.New, MamSearchKind.Freeleech),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static MamSearchField ParseSearchField(string name) =>
        AutograbSearchOptions.TryParseSearchField(name, out var field)
            ? field
            : throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown search_in field.");

    /// <summary>
    /// Newest first (`newest_first`, or no `sort_by`) is MAM's own order, which with search text is by relevance; with a
    /// `query` it is asked for by date, so the setting means what it says. A bookmarks block keeps MAM's own order,
    /// which for bookmarks is the order they were bookmarked in.
    /// </summary>
    // ConfigLoader rejects unknown values at startup, so the throw only guards entries built in code.
    private static MamSortOrder ToSortOrder(AutograbEntry entry)
    {
        if (!AutograbSearchOptions.TryParseSortBy(entry.SortBy, out var sortOrder))
        {
            throw new ArgumentOutOfRangeException(nameof(entry), entry.SortBy, "Unknown sort_by value.");
        }

        return sortOrder == MamSortOrder.NewestFirst && !string.IsNullOrWhiteSpace(entry.Query) && entry.Type?.Kind != "bookmarks"
            ? MamSortOrder.NewestByDate
            : sortOrder;
    }

    internal static bool? ToShowFlags(IReadOnlyDictionary<BookFlags, bool>? flags)
    {
        if (flags is null || flags.Count == 0)
        {
            return null;
        }

        var showCount = flags.Values.Count(v => v);
        var hideCount = flags.Values.Count(v => !v);
        return hideCount <= showCount;
    }

    /// <summary>
    /// MAM's main category ids for the search. Used only when no main type has an explicit non-empty
    /// category list (otherwise specific category ids carry the filter instead, see
    /// <see cref="ToCategoryIds"/>), and only for the main types set to "all" - unless every type is
    /// "all", in which case no filter is needed.
    /// </summary>
    internal static List<int> ToMainCategoryIds(CategoryFilter categories)
    {
        if (HasAnyExplicitList(categories))
        {
            return [];
        }

        var mainCats = new List<int>();
        if (categories.Audio.Allowed is null)
        {
            mainCats.Add(AudioMainCategoryId);
        }

        if (categories.Ebook.Allowed is null)
        {
            mainCats.Add(EbookMainCategoryId);
        }

        if (categories.Musicology.Allowed is null)
        {
            mainCats.Add(MusicologyMainCategoryId);
        }

        if (categories.Radio.Allowed is null)
        {
            mainCats.Add(RadioMainCategoryId);
        }

        return mainCats.Count == 4 ? [] : mainCats;
    }

    /// <summary>
    /// MAM's specific category ids for the search. Used only when some main type has an explicit
    /// category list; a main type set to "all" then contributes every one of its categories.
    /// </summary>
    internal static List<int> ToCategoryIds(CategoryFilter categories)
    {
        if (!HasAnyExplicitList(categories))
        {
            return [];
        }

        return Expand(categories.Audio, LegacyCategoryGroups.Audiobook)
            .Concat(Expand(categories.Ebook, LegacyCategoryGroups.Ebook))
            .Concat(Expand(categories.Musicology, LegacyCategoryGroups.Musicology))
            .Concat(Expand(categories.Radio, LegacyCategoryGroups.Radio))
            .Select(c => (int)c)
            .ToList();

        static IEnumerable<LegacyCategory> Expand(MainTypeCategoryFilter filter, IReadOnlySet<LegacyCategory> all) =>
            filter.Allowed ?? all;
    }

    private static bool HasAnyExplicitList(CategoryFilter categories) =>
        HasExplicitList(categories.Audio) || HasExplicitList(categories.Ebook)
        || HasExplicitList(categories.Musicology) || HasExplicitList(categories.Radio);

    private static bool HasExplicitList(MainTypeCategoryFilter filter) => filter.Allowed is { Count: > 0 };
}
