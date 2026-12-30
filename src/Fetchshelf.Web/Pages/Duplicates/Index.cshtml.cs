using System.Globalization;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Duplicates;

/// <summary>The Duplicates page: torrents skipped because an equal or better copy exists.</summary>
public class IndexModel(FetchshelfDbContext dbContext, MamClientOptions mamOptions) : PageModel
{
    public const string SkippedSort = "Skipped";

    /// <summary>Words to find in the title or the authors, matched as the Books page's filter box matches them.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    /// <summary><see cref="SkippedSort"/> (the default: when it was skipped, newest first) or "Title".</summary>
    [BindProperty(SupportsGet = true)]
    public string Sort { get; set; } = SkippedSort;

    /// <summary>"asc" or "desc"; unset for the sort's own direction: newest first, or A-Z.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Dir { get; set; }

    public SortState SortState => string.IsNullOrEmpty(Dir) ? new SortState(Sort, Sort == SkippedSort) : SortState.From(Sort, Dir);

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    public int PageSize { get; set; } = Paging.DefaultPageSize;

    public int TotalCount { get; private set; }

    public int TotalPages { get; private set; } = 1;

    /// <summary>Whether there are duplicates at all, found by the search or not.</summary>
    public bool AnyDuplicates { get; private set; }

    /// <summary>The duplicates on this page.</summary>
    public IReadOnlyList<DuplicateViewModel> Duplicates { get; private set; } = [];

    /// <summary>The search, sort and page size, which every link and form on the page keeps.</summary>
    public Dictionary<string, string> RouteValues()
    {
        var values = new Dictionary<string, string>
        {
            [nameof(Sort)] = Sort,
            [nameof(Dir)] = SortState.Direction,
            [nameof(PageSize)] = PageSize.ToString(CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrWhiteSpace(Q))
        {
            values[nameof(Q)] = Q;
        }

        return values;
    }

    public PagerViewModel Pager =>
        new("/Duplicates/Index", RouteValues(), PageNumber, TotalPages, Duplicates.Count, TotalCount, PageSize, "duplicates-pager", "Duplicate pages");

    /// <summary>There are no filters here, only the search, which the message of an empty list offers to clear.</summary>
    public ClearFiltersViewModel ClearFilters => new("/Duplicates/Index", RouteValues(), FiltersInUse: false, Searched: !string.IsNullOrWhiteSpace(Q));

    public async Task OnGetAsync()
    {
        PageSize = PageSizeCookie.Apply(HttpContext, "duplicates", PageSize);
        if (Sort != "Title")
        {
            Sort = SkippedSort;
        }

        var words = CatalogSearch.Words(Q ?? string.Empty);
        var all = (await dbContext.DuplicateTorrents.AsNoTracking().ToListAsync())
            .Select(e => (Entity: e, Metadata: TorrentMetadataSerializer.Deserialize(e.MetadataJson)))
            .ToList();
        AnyDuplicates = all.Count > 0;
        var matching = all
            .Where(d => words.Count == 0 || CatalogSearch.Matches(string.Join(' ', [d.Metadata.Title, .. d.Metadata.Authors]), words))
            .OrderByDescending(d => d.Entity.CreatedAt)
            .ToList();
        TotalCount = matching.Count;
        var ordered = Sort == "Title" ? SortState.Apply(matching, d => d.Metadata.Title) : SortState.Apply(matching, d => d.Entity.CreatedAt);
        (var page, PageNumber, TotalPages) = Paging.Slice(ordered, TotalCount, PageNumber, PageSize);
        var entities = page.Select(d => d.Entity).ToList();

        // A duplicate of a library torrent stores that torrent's hash; a duplicate of a selection stores its MAM id.
        var keys = entities.Select(e => e.DuplicateOfTorrentId).Distinct().ToList();
        var mamIds = keys.Select(k => long.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id > 0).ToList();
        var torrentsById = await dbContext.Torrents.AsNoTracking()
            .Where(t => keys.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.Title);
        var torrentsByMamId = (await dbContext.Torrents.AsNoTracking()
                .Where(t => mamIds.Contains(t.MamId))
                .Select(t => new { t.MamId, t.Id, t.Title })
                .ToListAsync())
            .DistinctBy(t => t.MamId)
            .ToDictionary(t => t.MamId);
        var selectionTitles = (await dbContext.SelectedTorrents.AsNoTracking()
                .Where(s => mamIds.Contains(s.MamId))
                .Select(s => new { s.MamId, s.MetadataJson })
                .ToListAsync())
            .DistinctBy(s => s.MamId)
            .ToDictionary(s => s.MamId, s => TorrentMetadataSerializer.Deserialize(s.MetadataJson).Title);

        DuplicateOfViewModel Resolve(string key)
        {
            if (torrentsById.TryGetValue(key, out var title))
            {
                return new DuplicateOfViewModel(title, key, null);
            }

            if (!long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var mamId))
            {
                return new DuplicateOfViewModel(key, null, null);
            }

            var mamLink = DuplicateViewModel.MamTorrentLink(mamOptions.BaseUrl, mamId);
            if (torrentsByMamId.TryGetValue(mamId, out var torrent))
            {
                return new DuplicateOfViewModel(torrent.Title, torrent.Id, mamLink);
            }

            return selectionTitles.TryGetValue(mamId, out var selectionTitle)
                ? new DuplicateOfViewModel($"{selectionTitle} (selected)", null, mamLink)
                : new DuplicateOfViewModel($"MAM torrent {mamId}", null, mamLink);
        }

        Duplicates = page
            .Select(d => DuplicateViewModel.From(d.Entity, d.Metadata, Resolve(d.Entity.DuplicateOfTorrentId)))
            .ToList();
    }

    public async Task<IActionResult> OnPostRemoveSelectedAsync(List<int> selectedIds)
    {
        await dbContext.DuplicateTorrents.Where(d => selectedIds.Contains(d.Id)).ExecuteDeleteAsync();
        return RedirectToPage(Pager.RouteValuesFor(PageNumber));
    }
}
