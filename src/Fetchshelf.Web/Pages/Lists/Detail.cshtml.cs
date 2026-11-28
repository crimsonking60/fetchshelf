using System.Globalization;
using System.Text.Json;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Web.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Lists;

/// <summary>
/// One list's books in the list's own order, with what was found for each format, a filter for books still missing
/// a format, and Mark done / Undo. A format in the library links to the book on the Books page.
/// </summary>
public class DetailModel(FetchshelfDbContext dbContext, FetchshelfSettings settings, BookCatalogCache catalogCache) : PageModel
{
    /// <summary>"any", "audio" or "ebook" to show only books still missing that format; empty for all.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Show { get; set; }

    /// <summary>Also show books that are no longer on the list at its source.</summary>
    [BindProperty(SupportsGet = true)]
    public bool Removed { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    public int PageSize { get; set; } = Paging.DefaultPageSize;

    public string ListId { get; private set; } = string.Empty;

    public string ListName { get; private set; } = string.Empty;

    public DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>Whether the list's books come from a file rather than Hardcover.</summary>
    public bool IsFile { get; private set; }

    /// <summary>Whether the list is the MAM bookmarks, whose books are torrents: never searched for, looked at on every run.</summary>
    public bool IsBookmarks { get; private set; }

    /// <summary>A configured file list's `path`.</summary>
    public string? FilePath { get; private set; }

    public IReadOnlyList<ListItemViewModel> Items { get; private set; } = [];

    public int TotalCount { get; private set; }

    public int TotalPages { get; private set; } = 1;

    public PagerViewModel Pager =>
        new("/Lists/Detail", RouteValues(), PageNumber, TotalPages, Items.Count, TotalCount, PageSize, "list-pager", "List pages");

    public async Task<IActionResult> OnGetAsync(string id)
    {
        id = ListIdOf(id);
        var list = await dbContext.Lists.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id);
        // A configured list has no stored row until its first real (not dry) run; show it as not read yet.
        var configured = ListDefinition.AllOf(settings).FirstOrDefault(l => l.ListId == id);
        if (list is null && configured is null)
        {
            return NotFound();
        }

        (ListId, ListName, UpdatedAt) = list is not null
            ? (list.Id, list.Name, list.UpdatedAt)
            : (id, configured!.DisplayName, (DateTimeOffset?)null);
        var listType = list?.ListType ?? configured!.ListType;
        IsFile = listType == "File";
        IsBookmarks = listType == ListDefinition.BookmarksListType;
        FilePath = configured?.FilePath;
        PageSize = PageSizeCookie.Apply(HttpContext, "lists", PageSize);

        var entities = await dbContext.ListItems.AsNoTracking().Where(i => i.ListId == id).ToListAsync();
        var shown = entities
            .Where(i => Removed || i.RemovedAt is null)
            .Where(i => Show switch
            {
                "any" => Missing(i.AllowAudio, i.AudioStatus, i) || Missing(i.AllowEbook, i.EbookStatus, i),
                "audio" => Missing(i.AllowAudio, i.AudioStatus, i),
                "ebook" => Missing(i.AllowEbook, i.EbookStatus, i),
                _ => true,
            })
            .OrderBy(i => i.RemovedAt is not null)
            .ThenBy(i => i.Position)
            .ToList();

        TotalCount = shown.Count;
        (var page, PageNumber, TotalPages) = Paging.Slice(shown, TotalCount, PageNumber, PageSize);
        var torrentIds = await TorrentIdsByMamIdAsync(page);
        var books = await BooksByItemAsync(id);
        Items = page.Select(i => ToViewModel(i, torrentIds, books.GetValueOrDefault(i.ExternalId) ?? [], IsBookmarks)).ToList();
        return Page();
    }

    public Task<IActionResult> OnPostMarkDoneAsync(string id, string externalId) => SetDoneAsync(id, externalId, DateTimeOffset.UtcNow);

    public Task<IActionResult> OnPostUndoDoneAsync(string id, string externalId) => SetDoneAsync(id, externalId, null);

    /// <summary>Has the list's next run search MAM for the book, whenever it was last searched.</summary>
    public Task<IActionResult> OnPostSearchAgainAsync(string id, string externalId) => ChangeAsync(id, externalId, item => item.LastSearchedAt = null);

    private Task<IActionResult> SetDoneAsync(string id, string externalId, DateTimeOffset? doneAt) => ChangeAsync(id, externalId, item =>
    {
        item.MarkedDoneAt = doneAt;
        // A book marked done is no longer missing; undone, it starts again at daily searches.
        item.MissingSince = null;
    });

    /// <summary>
    /// The list id from the address. Another user's Hardcover list has a <c>/</c> in its id, which the page's links
    /// write as is (<c>{**id}</c>); an address that escapes it as <c>%2F</c>, as links did before, reaches the page with
    /// the <c>%2F</c> left in, as ASP.NET Core doesn't decode it in a path.
    /// </summary>
    internal static string ListIdOf(string id) => id.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);

    private async Task<IActionResult> ChangeAsync(string id, string externalId, Action<ListItemEntity> change)
    {
        id = ListIdOf(id);
        var item = await dbContext.ListItems.FindAsync(id, externalId);
        if (item is null)
        {
            return NotFound();
        }

        change(item);
        await dbContext.SaveChangesAsync();
        var values = RouteValues();
        values["id"] = id;
        values[nameof(PageNumber)] = PageNumber.ToString(CultureInfo.InvariantCulture);
        return RedirectToPage(values.ToDictionary(v => v.Key, v => (object?)v.Value));
    }

    /// <summary>The filters and page size, for links and redirects that should keep them.</summary>
    public Dictionary<string, string> RouteValues()
    {
        var values = new Dictionary<string, string> { ["id"] = ListId, [nameof(PageSize)] = PageSize.ToString(CultureInfo.InvariantCulture) };
        if (!string.IsNullOrEmpty(Show))
        {
            values[nameof(Show)] = Show;
        }

        if (Removed)
        {
            values[nameof(Removed)] = "true";
        }

        return values;
    }

    private static bool Missing(bool allowed, string? status, ListItemEntity item) =>
        allowed && item.MarkedDoneAt is null && !ListItemSideStatus.IsResolved(status);

    private async Task<Dictionary<long, string>> TorrentIdsByMamIdAsync(IEnumerable<ListItemEntity> items)
    {
        var mamIds = items.SelectMany(i => new[] { i.AudioMamId, i.EbookMamId }).OfType<long>().Distinct().ToList();
        var torrents = await dbContext.Torrents.AsNoTracking()
            .Where(t => mamIds.Contains(t.MamId))
            .Select(t => new { t.MamId, t.Id })
            .ToListAsync();
        return torrents.GroupBy(t => t.MamId).ToDictionary(g => g.Key, g => g.First().Id);
    }

    /// <summary>The list's books in the library, by the list item they are for, as the Books page's Lists view finds them.</summary>
    private async Task<Dictionary<string, List<CatalogBook>>> BooksByItemAsync(string id)
    {
        var catalog = await catalogCache.GetAsync(HttpContext.RequestAborted);
        return catalog.FindList(id) is { } list
            ? list.Books.GroupBy(book => book.ItemId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(book => catalog.Find(book.BookId)).OfType<CatalogBook>().ToList(), StringComparer.Ordinal)
            : [];
    }

    /// <param name="books">The item's books in the library, which its formats link to.</param>
    /// <param name="isBookmark">A bookmark is a torrent: its link is the torrent's details, and it has no search schedule.</param>
    private static ListItemViewModel ToViewModel(ListItemEntity entity, Dictionary<long, string> torrentIds, List<CatalogBook> books, bool isBookmark)
    {
        string? BookLink(FilterMainType side) =>
            books.FirstOrDefault(book => FilterMainTypeMapper.FromMediaType(book.MediaType) == side) is { } book
                ? $"/books/{Uri.EscapeDataString(book.Id)}"
                : null;

        var authors = JsonSerializer.Deserialize<List<string>>(entity.AuthorsJson) ?? [];
        return new ListItemViewModel
        {
            ExternalId = entity.ExternalId,
            Title = entity.BookTitle,
            Authors = authors,
            SeriesText = entity.SeriesName is null
                ? null
                : entity.SeriesNumber is { } number ? $"{entity.SeriesName} #{number.ToString(CultureInfo.InvariantCulture)}" : entity.SeriesName,
            CoverUrl = entity.CoverUrl,
            BookUrl = entity.BookUrl,
            MamSearchUrl = $"/?Q={Uri.EscapeDataString(ListMamQueryBuilder.Build(entity.BookTitle, authors))}",
            TorrentDetailsUrl = isBookmark ? $"/search/{Uri.EscapeDataString(entity.ExternalId)}" : null,
            Audio = entity.AllowAudio ? Side(entity.AudioStatus, entity.AudioMamId, "audiobook", torrentIds, BookLink(FilterMainType.Audio)) : null,
            Ebook = entity.AllowEbook ? Side(entity.EbookStatus, entity.EbookMamId, "ebook", torrentIds, BookLink(FilterMainType.Ebook)) : null,
            MarkedDone = entity.MarkedDoneAt is not null,
            Removed = entity.RemovedAt is not null,
            CanSearchAgain = !isBookmark && entity.LastSearchedAt is not null && entity.RemovedAt is null
                && (Missing(entity.AllowAudio, entity.AudioStatus, entity) || Missing(entity.AllowEbook, entity.EbookStatus, entity)),
            NextSearch = !isBookmark && entity.RemovedAt is null && entity.MarkedDoneAt is null
                ? ListSearchSchedule.NextSearch(entity.LastSearchedAt, entity.MissingSince, DateTimeOffset.UtcNow)
                : null,
            MissingSince = entity.MissingSince,
        };
    }

    /// <param name="bookLink">The book's page on the Books page, when the format is in the library; else its torrent's page is linked.</param>
    private static ListItemSideViewModel Side(string? status, long? mamId, string format, Dictionary<long, string> torrentIds, string? bookLink)
    {
        var torrentLink = bookLink
            ?? (mamId is { } id && torrentIds.TryGetValue(id, out var torrentId) ? $"/torrents/{Uri.EscapeDataString(torrentId)}" : null);
        return status switch
        {
            null => new("Not searched for yet", null),
            ListItemSideStatus.Existing => new("In the library", torrentLink),
            ListItemSideStatus.Selected => torrentLink is null ? new("Selected for download", "/Queue") : new("In the library", torrentLink),
            ListItemSideStatus.Wanted => new("On MAM, but it costs more than the list's grab blocks allow", null),
            ListItemSideStatus.NotWanted => new($"Not wanted: the list prefers the other format to the {format}", null),
            ListItemSideStatus.NotFound => new("Not found on MAM", null),
            ListItemSideStatus.NoGrabBlock => new("On MAM, but none of the list's grab blocks' filters takes it", null),
            _ => new(status, null),
        };
    }
}
