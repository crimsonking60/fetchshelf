using System.Text.Json;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Pages.Account;
using Fetchshelf.Web.Pages.Statistics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Queue;

/// <summary>The Queue page: the download queue.</summary>
public class IndexModel(
    FetchshelfDbContext dbContext, MamClientOptions mamOptions, FetchshelfSettings settings, ListCatalog listCatalog,
    AccountSummaryBuilder accountSummaryBuilder) : PageModel
{
    /// <summary>
    /// "Queue" (the default: the queue's order, the downloading ones first, then those waiting in the order the Download
    /// job starts them), "Title", "MediaType", "Size", "Cost" or "Wait" (by why each waits).
    /// </summary>
    [BindProperty(SupportsGet = true)]
    public string Sort { get; set; } = QueueSort;

    public const string QueueSort = "Queue";

    [BindProperty(SupportsGet = true)]
    public string Dir { get; set; } = SortState.Ascending;

    /// <summary>Words to find in the title or the authors, matched as the Books page's filter box matches them.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    /// <summary>Only the selections of one grabber, by its name; null or empty for every one.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Source { get; set; }

    /// <summary>"waiting", "paused" or "downloading"; null or empty for every state.</summary>
    [BindProperty(SupportsGet = true)]
    public string? State { get; set; }

    /// <summary>Only the selections of this media type, by its enum name (<c>ComicBook</c>); null or empty for every one.</summary>
    [BindProperty(SupportsGet = true)]
    public string? MediaType { get; set; }

    /// <summary>Only the selections with this cost (<c>Ratio</c>, <c>UseWedge</c>...); null or empty for every cost.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Cost { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    public int PageSize { get; set; } = DefaultPageSize;

    /// <summary>A long list can fill the queue, so the page shows 100 rows at a time unless another size is chosen.</summary>
    public const int DefaultPageSize = 100;

    public int TotalPages { get; private set; } = 1;

    /// <summary>The selections matching the filters, on every page.</summary>
    public int TotalCount { get; private set; }

    public SortState SortState => SortState.From(Sort, Dir);

    public bool InQueueOrder => Sort == QueueSort;

    /// <summary>The selections on this page.</summary>
    public IReadOnlyList<SelectedTorrentViewModel> Selections { get; private set; } = [];

    /// <summary>The grabbers with selections in the queue, as (name, label), for the Grabbed by filter.</summary>
    public IReadOnlyList<(string Name, string Label)> SourceOptions { get; private set; } = [];

    public static readonly IReadOnlyList<(string Value, string Label)> StateOptions =
        [("waiting", "Waiting"), ("paused", "Paused"), ("downloading", "Downloading")];

    /// <summary>The media types of the selections in the queue, and the chosen one, for the Media type filter, by label.</summary>
    public IReadOnlyList<string> MediaTypeOptions { get; private set; } = [];

    /// <summary>The costs of the selections in the queue, for the Cost filter, in the order of <see cref="SelectedTorrentCost"/>.</summary>
    public IReadOnlyList<string> CostOptions { get; private set; } = [];

    private IReadOnlyList<string> SearchWords => CatalogSearch.Words(Q ?? string.Empty);

    /// <summary>Whether a filter or the search narrows the queue, so <b>All … matching the filters</b> isn't all of it.</summary>
    public bool IsFiltered => ClearFilters.Narrowed;

    public ClearFiltersViewModel ClearFilters =>
        new("/Queue/Index", ClearFiltersViewModel.Without(RouteValues(), nameof(Source), nameof(State), nameof(MediaType), nameof(Cost)),
            !string.IsNullOrEmpty(Source) || !string.IsNullOrEmpty(State) || !string.IsNullOrEmpty(MediaType) || !string.IsNullOrEmpty(Cost), SearchWords.Count > 0);

    /// <summary>The numbers above the table.</summary>
    public QueueSummary? Summary { get; private set; }

    /// <summary>The account as MAM last gave it, with what the Download job could start; null without MAM.</summary>
    public AccountSummary? Account { get; private set; }

    /// <summary>MAM's address, for the link each title carries to its torrent there.</summary>
    public string MamBaseUrl => mamOptions.BaseUrl;

    /// <summary>The selection an Update just saved, marked as saved on its row.</summary>
    public int? UpdatedId { get; private set; }

    /// <summary>The filters, sort and page, which every link, form and action on the page keeps.</summary>
    public Dictionary<string, string> RouteValues()
    {
        // The defaults are left out, so the page's own address stays plain.
        var values = new Dictionary<string, string>();
        if (Sort != QueueSort)
        {
            values[nameof(Sort)] = Sort;
        }

        if (Dir != SortState.Ascending)
        {
            values[nameof(Dir)] = Dir;
        }

        if (PageSize != DefaultPageSize)
        {
            values[nameof(PageSize)] = PageSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (!string.IsNullOrWhiteSpace(Q))
        {
            values[nameof(Q)] = Q;
        }

        if (!string.IsNullOrEmpty(Source))
        {
            values[nameof(Source)] = Source;
        }

        if (!string.IsNullOrEmpty(State))
        {
            values[nameof(State)] = State;
        }

        if (!string.IsNullOrEmpty(MediaType))
        {
            values[nameof(MediaType)] = MediaType;
        }

        if (!string.IsNullOrEmpty(Cost))
        {
            values[nameof(Cost)] = Cost;
        }

        return values;
    }

    /// <summary>The route values for the sortable headers: the filters, without the sort itself.</summary>
    public Dictionary<string, string> SortRouteValues()
    {
        var values = RouteValues();
        values.Remove(nameof(Sort));
        values.Remove(nameof(Dir));
        return values;
    }

    public PagerViewModel Pager =>
        new("/Queue/Index", new Dictionary<string, string>(RouteValues()), PageNumber, TotalPages, Selections.Count, TotalCount, PageSize, "queue-pager", "Queue pages");

    /// <summary>Whether the page says why each waiting row waits: with the background jobs, whose Download job it is about.</summary>
    public bool ShowsWhy => Account is not null;

    /// <summary>
    /// What stands for every row's reason when the account's numbers can't give one: no account read yet, or MAM calls
    /// paused (then <see cref="AccountSummary.Pause"/> says until when); null when they can.
    /// </summary>
    public string? WhyUnknown => Account switch
    {
        null => null,
        { Pause: not null } => "paused",
        { Snapshot: null } => "No account read yet: the reasons follow the next Download run",
        _ => null,
    };

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        PageSize = PageSizeCookie.Apply(HttpContext, "queue", PageSize);
        // Read from what MAM last said, never asking it again.
        Account = settings.BackgroundJobsEnabled ? await accountSummaryBuilder.BuildAsync(cancellationToken) : null;
        var rows = WithReasons(await RowsAsync(cancellationToken));
        var kindOf = StatisticsView.GrabberKinds(listCatalog.Settings);
        SourceOptions = rows
            .Where(r => !string.IsNullOrEmpty(r.GrabberName))
            .GroupBy(r => r.GrabberName!)
            .Select(g => (g.Key, g.First().GrabberLabel ?? g.Key))
            .OrderBy(o => o.Item2, StringComparer.OrdinalIgnoreCase)
            .ToList();

        MediaTypeOptions = rows
            .Select(r => r.MediaType?.ToString())
            .Append(MediaType)
            .Where(type => !string.IsNullOrEmpty(type))
            .Select(type => type!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(MediaTypeLabels.OfName, StringComparer.Ordinal)
            .ToList();

        CostOptions = rows
            .Select(r => r.CostDecision)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(cost => Enum.TryParse<SelectedTorrentCost>(cost, out var known) ? (int)known : int.MaxValue)
            .ThenBy(cost => cost, StringComparer.Ordinal)
            .ToList();

        var matching = Filter(rows).ToList();
        TotalCount = matching.Count;
        var inQueueOrder = matching.OrderBy(r => r.StartedAt is null).ThenBy(r => r.StartedAt).ThenBy(r => r.QueueNumber);
        var ordered = Sort switch
        {
            "Title" => SortState.Apply(inQueueOrder, r => r.Title),
            "MediaType" => SortState.Apply(inQueueOrder, r => r.MediaTypeLabel),
            "Size" => SortState.Apply(inQueueOrder, r => r.SizeBytes),
            "Cost" => SortState.Apply(inQueueOrder, r => CostLabels.Of(r.CostDecision)),
            "Wait" => SortState.Apply(inQueueOrder, r => r.WaitOrder),
            _ => SortState.Descending ? inQueueOrder.Reverse() : inQueueOrder,
        };
        if (Sort is not ("Title" or "MediaType" or "Size" or "Cost" or "Wait"))
        {
            Sort = QueueSort;
        }

        int pageNumber, totalPages;
        (var page, pageNumber, totalPages) = Paging.Slice(ordered, TotalCount, PageNumber, PageSize);
        (Selections, PageNumber, TotalPages) = (page, pageNumber, totalPages);
        if (rows.Count > 0)
        {
            Summary = QueueSummary.Of(rows, kindOf);
        }
    }

    /// <summary>
    /// The rows with what the next Download run would do with each waiting one (<see cref="AccountSummary.Forecast"/>),
    /// and how many ahead of it start, for one that waits only behind them.
    /// </summary>
    private List<SelectedTorrentViewModel> WithReasons(List<SelectedTorrentViewModel> rows)
    {
        if (Account is not { } account)
        {
            return rows;
        }

        var lines = new Dictionary<long, (string Line, int Order)>();
        var starting = 0;
        foreach (var entry in account.Forecast)
        {
            lines[entry.Torrent.MamId] = (QueueWaitText.Line(entry, starting, settings.MinRatio), (int)entry.Wait + 1);
            starting += entry.Wait == QueueWait.Starts ? 1 : 0;
        }

        return rows.Select(r => r switch
        {
            { StartedAt: not null } => r,
            { IsPaused: true } => r with { WaitLine = "Paused: the Download job leaves it until it is resumed", WaitOrder = 10 },
            _ when lines.TryGetValue(r.MamId, out var line) => r with { WaitLine = line.Line, WaitOrder = line.Order },
            _ => r with { WaitOrder = 9 },
        }).ToList();
    }

    /// <summary>Every selection in the queue, with the waiting ones numbered in the queue's order.</summary>
    private async Task<List<SelectedTorrentViewModel>> RowsAsync(CancellationToken cancellationToken)
    {
        var entities = await dbContext.SelectedTorrents.AsNoTracking().Where(s => s.RemovedAt == null).ToListAsync(cancellationToken);
        var numbers = SelectionQueue.InQueueOrder(entities.Where(e => e.StartedAt is null))
            .Select((e, i) => (e.Id, Number: i + 1))
            .ToDictionary(x => x.Id, x => x.Number);
        var kindOf = StatisticsView.GrabberKinds(listCatalog.Settings);
        return entities
            .Select(entity => SelectedTorrentViewModel.From(entity, kindOf) with { QueueNumber = numbers.TryGetValue(entity.Id, out var n) ? n : null })
            .ToList();
    }

    private IEnumerable<SelectedTorrentViewModel> Filter(IEnumerable<SelectedTorrentViewModel> rows)
    {
        var words = SearchWords;
        if (words.Count > 0)
        {
            rows = rows.Where(r => CatalogSearch.Matches(string.Join(' ', [r.Title, .. r.Authors]), words));
        }

        if (!string.IsNullOrEmpty(Source))
        {
            rows = rows.Where(r => r.GrabberName == Source);
        }

        if (!string.IsNullOrEmpty(MediaType))
        {
            rows = rows.Where(r => r.MediaType?.ToString() == MediaType);
        }

        if (!string.IsNullOrEmpty(Cost))
        {
            rows = rows.Where(r => r.CostDecision == Cost);
        }

        return State switch
        {
            "waiting" => rows.Where(r => r.StartedAt is null && r.PausedAt is null),
            "paused" => rows.Where(r => r.StartedAt is null && r.PausedAt is not null),
            "downloading" => rows.Where(r => r.StartedAt is not null),
            _ => rows,
        };
    }

    /// <summary>
    /// The selections a bulk action applies to: the ticked ones, or with <paramref name="allMatching"/> every one the
    /// filters match, on every page.
    /// </summary>
    private async Task<List<int>> TargetsAsync(List<int> selectedIds, bool allMatching)
    {
        if (!allMatching)
        {
            return selectedIds;
        }

        return Filter(await RowsAsync(HttpContext.RequestAborted)).Select(r => r.Id).ToList();
    }

    /// <summary>One row's Top, Up, Down, Bottom, Pause or Resume.</summary>
    public async Task<IActionResult> OnPostRowAsync(int id, string rowAction)
    {
        if (!await ApplyAsync([id], rowAction))
        {
            return BadRequest();
        }

        // From htmx, the page as it now is, of which the list and the numbers above are swapped in.
        if (Request.Headers.ContainsKey("HX-Request"))
        {
            await OnGetAsync(HttpContext.RequestAborted);
            return Page();
        }

        return RedirectToPage(null, null, RouteValues(), $"selection-{id}");
    }

    /// <summary>The bulk bar's Move to top, Move to bottom, Pause and Resume, for the ticked rows or every matching one.</summary>
    public async Task<IActionResult> OnPostBulkAsync(List<int> selectedIds, string bulkAction, bool allMatching)
    {
        if (!await ApplyAsync(await TargetsAsync(selectedIds, allMatching), bulkAction))
        {
            return BadRequest();
        }

        return RedirectToPage(null, null, RouteValues());
    }

    private async Task<bool> ApplyAsync(List<int> ids, string action)
    {
        var cancellationToken = HttpContext.RequestAborted;
        switch (action)
        {
            case "pause":
                await SelectionQueue.SetPausedAsync(dbContext, ids, paused: true, DateTimeOffset.UtcNow, cancellationToken);
                return true;
            case "resume":
                await SelectionQueue.SetPausedAsync(dbContext, ids, paused: false, DateTimeOffset.UtcNow, cancellationToken);
                return true;
            default:
                if (!Enum.TryParse<QueueMove>(action, ignoreCase: true, out var move) || !Enum.IsDefined(move))
                {
                    return false;
                }

                await SelectionQueue.MoveAsync(dbContext, ids, move, cancellationToken);
                return true;
        }
    }

    /// <summary>
    /// One selection's details, for the dialog its title opens: what was stored when it was picked, with a link to its
    /// MAM page. Nothing is asked of MAM.
    /// </summary>
    public async Task<IActionResult> OnGetDetailsAsync(int id)
    {
        var entity = await dbContext.SelectedTorrents.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id);
        return entity is null
            ? NotFound()
            : Partial("_SelectionDetailsPartial", SelectionDetailsViewModel.From(entity, mamOptions.BaseUrl, settings.Genres, StatisticsView.GrabberKinds(listCatalog.Settings)));
    }

    /// <summary>Takes the ticked selections, or every matching one, out of the queue; ones already removed keep their original removal time.</summary>
    public async Task<IActionResult> OnPostRemoveSelectedAsync(List<int> selectedIds, bool allMatching = false)
    {
        var targets = await TargetsAsync(selectedIds, allMatching);
        var entities = await dbContext.SelectedTorrents
            .Where(s => targets.Contains(s.Id) && s.RemovedAt == null)
            .ToListAsync();
        var removedAt = DateTimeOffset.UtcNow;
        foreach (var entity in entities)
        {
            entity.RemovedAt = removedAt;
        }

        await dbContext.SaveChangesAsync();
        return RedirectToPage(null, null, RouteValues());
    }

    /// <summary>The costs a selection can be changed to, as stored (see <see cref="SelectedTorrentCosts.ChangeableByHand"/>).</summary>
    public static readonly IReadOnlyList<string> ChangeableCosts =
        SelectedTorrentCosts.ChangeableByHand.Select(c => c.ToString()).ToList();

    /// <summary>The cost choices for one selection: its current cost first, then the changeable ones.</summary>
    public static IEnumerable<string> CostChoicesFor(SelectedTorrentViewModel selection) =>
        ChangeableCosts.Contains(selection.CostDecision) ? ChangeableCosts : [selection.CostDecision, .. ChangeableCosts];

    /// <summary>
    /// Saves the category, tags (and cost, if given) of a selection that is still waiting to download. Once a selection
    /// has started its category and tags have already gone to qBittorrent and nothing reads them again, and its cost
    /// feeds the in-flight budget, so a started or removed selection is left as it is.
    /// </summary>
    public async Task<IActionResult> OnPostUpdateAsync(int id, string? category, string? tags, string? cost)
    {
        var entity = await dbContext.SelectedTorrents.FindAsync(id);
        if (entity is { StartedAt: null, RemovedAt: null })
        {
            if (!string.IsNullOrWhiteSpace(cost) && cost != entity.CostDecision && !ChangeableCosts.Contains(cost))
            {
                return BadRequest();
            }

            entity.Category = string.IsNullOrWhiteSpace(category) ? null : category;
            entity.TagsJson = JsonSerializer.Serialize(
                (tags ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            if (!string.IsNullOrWhiteSpace(cost))
            {
                entity.CostDecision = cost;
            }

            SelectionQueue.ForgetLastOutcome(entity);

            await dbContext.SaveChangesAsync();
        }

        // From htmx, the page as it now is, of which the row and the numbers above are swapped in; otherwise back to the
        // page, sorted as it was, at the row.
        if (Request.Headers.ContainsKey("HX-Request"))
        {
            UpdatedId = id;
            await OnGetAsync(HttpContext.RequestAborted);
            return Page();
        }

        return RedirectToPage(null, null, RouteValues(), $"selection-{id}");
    }
}
