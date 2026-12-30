using System.Globalization;
using System.Text.Json;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Jobs;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Web.Catalog;
using Fetchshelf.Web.Jobs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Lists;

/// <summary>
/// One list's books in the list's own order, with what was found for each format, a filter for books still missing
/// a format, and Stop searching / Enable search again (marking the book done, or not). A format in the library links to the book on the Books page. A format found by a
/// followed list, or too dear for its grab blocks, has <b>Download</b> and <b>Wedge download</b>, a found one
/// <b>Dismiss</b>, and the ticked formats get the same in the background (<see cref="ListItemsBulkRunner"/>).
/// </summary>
public class DetailModel(
    FetchshelfDbContext dbContext,
    FetchshelfSettings settings,
    ListCatalog listCatalog,
    PageListStore pageLists,
    BookCatalogCache catalogCache,
    IJobRegistry jobRegistry,
    FormatPreferenceLists formatPreferenceLists,
    MamClientOptions mamOptions,
    Account.AccountSummaryBuilder accountSummaryBuilder,
    ILogger<DetailModel> logger) : PageModel
{
    /// <summary><see cref="Show"/>'s value for the books with a format found, waiting to be downloaded or dismissed.</summary>
    public const string ShowFound = "found";

    [TempData]
    public string? Message { get; set; }

    [TempData]
    public bool MessageIsError { get; set; }

    /// <summary>
    /// "any", "audio" or "ebook" to show only books still missing that format, <see cref="ShowFound"/> for those with a
    /// format to look at; empty for all.
    /// </summary>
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

    /// <summary>Whether the list is configured with `mode = "follow"`: what it finds is listed here, not selected.</summary>
    public bool IsFollowed { get; private set; }

    /// <summary>Whether a book shown has a format that can be ticked: one to download, or a dismissed one.</summary>
    public bool AnyTickable => Items.Any(i => new[] { i.Audio, i.Ebook }.Any(side => side is { CanDownload: true } or { CanUndoDismiss: true }));

    /// <summary>The bulk operations this list's page queued, shown above the books while they run and until dismissed.</summary>
    public BulkOperationsViewModel BulkOperations => new(BulkQueue.ShownForList(ListId), "/Lists/Detail", ListId);

    private BulkOperationQueue BulkQueue => HttpContext.RequestServices.GetRequiredService<BulkOperationQueue>();

    private ListService? ListService => HttpContext.RequestServices.GetService<ListService>();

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
        var configured = listCatalog.Lists.FirstOrDefault(l => l.ListId == id);
        var pageProblem = listCatalog.Problems.FirstOrDefault(p => p.ListId == id);
        var pageList = pageProblem is null && configured is not { FromPage: true } ? null : await pageLists.FindAsync(id);
        if (list is null && configured is null && pageList is null)
        {
            return NotFound();
        }

        (ListId, ListName, UpdatedAt) = list is not null
            ? (list.Id, list.Name, list.UpdatedAt)
            : configured is not null
            ? (id, configured.DisplayName, (DateTimeOffset?)null)
            : (id, PageListName(pageList!) ?? id, (DateTimeOffset?)null);
        var listType = list?.ListType ?? configured?.ListType ?? (pageList!.Kind == PageListBlock.FileList ? "File" : pageList.Kind == PageListBlock.BookmarksList ? ListDefinition.BookmarksListType : "Hardcover");
        CopyWaiting = pageProblem is { WaitingForFile: true };
        NotRunProblem = pageProblem is { WaitingForFile: false } ? pageProblem.Problem : null;
        IsPageList = configured is { FromPage: true } || NotRunProblem is not null;
        Editable = settings.ListsInUi && IsPageList && pageList is not null;
        CanCopy = settings.ListsInUi && configured is { FromPage: false, Entry: not null } && !CopyWaiting;
        BlockKind = (configured?.Entry ?? (object?)null) switch
        {
            FileListEntry => PageListBlock.FileList,
            BookmarksListEntry => PageListBlock.BookmarksList,
            HardcoverListEntry => PageListBlock.HardcoverList,
            _ => pageList?.Kind ?? PageListBlock.HardcoverList,
        };
        IsFile = listType == "File";
        IsBookmarks = listType == ListDefinition.BookmarksListType;
        FilePath = configured?.FilePath;
        IsFollowed = configured?.Followed == true;
        PageSize = PageSizeCookie.Apply(HttpContext, "lists", PageSize);

        var entities = await dbContext.ListItems.AsNoTracking().Where(i => i.ListId == id).ToListAsync();
        var shown = entities
            .Where(i => Removed || i.RemovedAt is null)
            .Where(i => Show switch
            {
                "any" => Missing(i.AllowAudio, i.AudioStatus, i) || Missing(i.AllowEbook, i.EbookStatus, i),
                "audio" => Missing(i.AllowAudio, i.AudioStatus, i),
                "ebook" => Missing(i.AllowEbook, i.EbookStatus, i),
                ShowFound => HasFound(i),
                _ => true,
            })
            .OrderBy(i => i.RemovedAt is not null)
            .ThenBy(i => i.Position)
            .ToList();

        TotalCount = shown.Count;
        (var page, PageNumber, TotalPages) = Paging.Slice(shown, TotalCount, PageNumber, PageSize);
        var torrentIds = await TorrentIdsByMamIdAsync(page);
        var books = await BooksByItemAsync(id);
        var queue = await QueuePlacesAsync(HttpContext.RequestAborted);
        Items = page.Select(i => ToViewModel(i, torrentIds, books.GetValueOrDefault(i.ExternalId) ?? [], IsBookmarks, queue)).ToList();
        return Page();
    }

    /// <summary>
    /// Where each torrent in the queue stands, by MAM id: its number among those waiting, paused or not, or that it
    /// has started; with why it waits, from the account as MAM last gave it, when that is known.
    /// </summary>
    private async Task<Dictionary<long, QueuePlace>> QueuePlacesAsync(CancellationToken cancellationToken)
    {
        var places = new Dictionary<long, QueuePlace>();
        var waiting = await SelectionQueue.WaitingAsync(dbContext, cancellationToken);
        var reasons = new Dictionary<long, string>();
        if (await accountSummaryBuilder.ForecastQueueAsync(cancellationToken) is { } forecast)
        {
            var starting = 0;
            foreach (var entry in forecast)
            {
                reasons[entry.Torrent.MamId] = Queue.QueueWaitText.Line(entry, starting, settings.MinRatio);
                starting += entry.Wait == QueueWait.Starts ? 1 : 0;
            }
        }

        for (var i = 0; i < waiting.Count; i++)
        {
            var selection = waiting[i];
            places[selection.MamId] = new QueuePlace(
                selection.Id, selection.GrabberName, i + 1, waiting.Count, selection.PausedAt is not null, Started: false,
                selection.PausedAt is null ? reasons.GetValueOrDefault(selection.MamId) : null);
        }

        foreach (var started in await dbContext.SelectedTorrents.AsNoTracking()
            .Where(s => s.StartedAt != null && s.RemovedAt == null).Select(s => new { s.Id, s.MamId, s.GrabberName }).ToListAsync(cancellationToken))
        {
            places[started.MamId] = new QueuePlace(started.Id, started.GrabberName, null, waiting.Count, Paused: false, Started: true, null);
        }

        return places;
    }

    public Task<IActionResult> OnPostMarkDoneAsync(string id, string externalId) => SetDoneAsync(id, externalId, DateTimeOffset.UtcNow);

    public Task<IActionResult> OnPostUndoDoneAsync(string id, string externalId) => SetDoneAsync(id, externalId, null);

    /// <summary>
    /// Selects the torrent found for one format of the book (<paramref name="side"/>: "audio" or "ebook"), as a find's
    /// Download does, and starts the Download job when `download_after_selection` is on.
    /// </summary>
    public async Task<IActionResult> OnPostDownloadAsync(string id, string externalId, string side, bool wedge)
    {
        if (ListService is not { } listService || SideOf(side) is not { } format)
        {
            return NotFound();
        }

        id = ListIdOf(id);
        try
        {
            var result = await listService.DownloadAsync(id, externalId, format, wedge, HttpContext.RequestAborted);
            if (result.Outcome is { } outcome && result.Metadata is { } metadata)
            {
                var forecast = outcome.IsSelected() ? await accountSummaryBuilder.DownloadForecastAsync(metadata.MamId, HttpContext.RequestAborted) : null;
                var started = outcome.IsSelected() && StartDownload();
                var paused = outcome == SelectionOutcome.RefreshedSelected && await SelectionQueue.IsPausedAsync(dbContext, metadata.MamId, HttpContext.RequestAborted);
                Message = SelectionOutcomeMessages.Describe(outcome, metadata, formatPreferenceLists, started, forecast, paused);
                MessageIsError = !outcome.IsSelected();
            }
            else
            {
                (Message, MessageIsError) = (result.Problem, true);
            }
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && HttpContext.RequestAborted.IsCancellationRequested))
        {
            logger.LogWarning(ex, "Downloading list {ListId} book {ExternalId} failed", id, externalId);
            (Message, MessageIsError) = ($"Download failed: {MamErrorDescriber.Describe(ex, mamOptions.Timeout)}", true);
        }

        return Back(id);
    }

    /// <summary>
    /// The torrent a match by hand would set, for the dialog to confirm: <paramref name="mam"/> is a MAM id or a MAM torrent
    /// link. MAM is asked for it by id; nothing is saved.
    /// </summary>
    public async Task<IActionResult> OnGetMatchPreviewAsync(string id, string externalId, string? mam)
    {
        if (ListService is not { } listService)
        {
            return NotFound();
        }

        id = ListIdOf(id);
        var item = await dbContext.ListItems.AsNoTracking().FirstOrDefaultAsync(i => i.ListId == id && i.ExternalId == externalId);
        if (item is null)
        {
            return NotFound();
        }

        var preview = new MatchPreviewViewModel { ListId = id, ExternalId = externalId, BookTitle = item.BookTitle, Entered = mam ?? string.Empty };
        if (ListService.ParseMamId(mam) is not { } mamId)
        {
            return Partial("_MatchPreviewPartial", preview with { Problem = "Enter a MAM torrent id, such as 123456, or a link to the torrent on MAM." });
        }

        try
        {
            var result = await listService.PreviewMatchAsync(id, externalId, mamId, HttpContext.RequestAborted);
            return Partial("_MatchPreviewPartial", preview with
            {
                MamId = mamId,
                MamLink = Duplicates.DuplicateViewModel.MamTorrentLink(mamOptions.BaseUrl, mamId),
                Result = result,
                Problem = result.Problem,
            });
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && HttpContext.RequestAborted.IsCancellationRequested))
        {
            logger.LogWarning(ex, "Looking up MAM torrent {MamId} for list {ListId} book {ExternalId} failed", mamId, id, externalId);
            return Partial("_MatchPreviewPartial", preview with { MamId = mamId, Problem = $"Looking it up failed: {MamErrorDescriber.Describe(ex, mamOptions.Timeout)}" });
        }
    }

    /// <summary><b>This is the one</b>: matches the book to the MAM torrent by hand, for the torrent's format.</summary>
    public async Task<IActionResult> OnPostMatchAsync(string id, string externalId, long mamId)
    {
        if (ListService is not { } listService)
        {
            return NotFound();
        }

        id = ListIdOf(id);
        try
        {
            var result = await listService.MatchByHandAsync(id, externalId, mamId, HttpContext.RequestAborted);
            (Message, MessageIsError) = result.Problem is { } problem
                ? (problem, true)
                : ($"The {(result.Side == FilterMainType.Audio ? "audiobook" : "ebook")} of {result.Metadata?.Title ?? "the book"} is matched by hand to MAM torrent {mamId}"
                    + result.Status switch
                    {
                        ListItemSideStatus.Existing => ", which is in the library.",
                        ListItemSideStatus.Selected => ", which is already selected for download.",
                        _ => ". Download it here when ready.",
                    }, false);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && HttpContext.RequestAborted.IsCancellationRequested))
        {
            logger.LogWarning(ex, "Matching list {ListId} book {ExternalId} to MAM torrent {MamId} failed", id, externalId, mamId);
            (Message, MessageIsError) = ($"Matching failed: {MamErrorDescriber.Describe(ex, mamOptions.Timeout)}", true);
        }

        return Back(id);
    }

    /// <summary><b>Clear match</b>: undoes a match by hand, and the list's next run searches for the format again.</summary>
    public async Task<IActionResult> OnPostClearMatchAsync(string id, string externalId, string side)
    {
        if (ListService is not { } listService || SideOf(side) is not { } format)
        {
            return NotFound();
        }

        id = ListIdOf(id);
        if (await listService.ClearMatchAsync(id, externalId, format))
        {
            Message = $"The match by hand is cleared; the list's next run searches MAM for the {(format == FilterMainType.Audio ? "audiobook" : "ebook")} again.";
        }

        return Back(id);
    }

    /// <summary>Whether a book can be matched by hand here: MAM is set up.</summary>
    public bool CanMatch => ListService is not null;

    /// <summary>Puts a found format aside: the list's runs no longer search for it.</summary>
    public async Task<IActionResult> OnPostDismissAsync(string id, string externalId, string side)
    {
        if (ListService is not { } listService || SideOf(side) is not { } format)
        {
            return NotFound();
        }

        id = ListIdOf(id);
        await listService.DismissAsync(id, externalId, format);
        return Back(id);
    }

    /// <summary>Puts a dismissed format back, found again or to be searched for.</summary>
    public async Task<IActionResult> OnPostUndoDismissAsync(string id, string externalId, string side)
    {
        if (ListService is not { } listService || SideOf(side) is not { } format)
        {
            return NotFound();
        }

        id = ListIdOf(id);
        await listService.UndoDismissAsync(id, externalId, format);
        return Back(id);
    }

    /// <summary>
    /// <b>Download</b>, <b>Wedge download</b>, <b>Dismiss</b> or <b>Undo dismiss</b> for the ticked formats
    /// (<see cref="ListItemsBulkRunner.ItemId"/>), queued for <see cref="BulkOperationWorker"/>; the page comes back at
    /// once and shows how it goes.
    /// </summary>
    public IActionResult OnPostBulk(string id, string bulkAction, List<string> selectedIds)
    {
        if (ListService is null)
        {
            return NotFound();
        }

        BulkAction? action = bulkAction switch
        {
            "download" => BulkAction.DownloadListItems,
            "wedge" => BulkAction.WedgeDownloadListItems,
            "dismiss" => BulkAction.DismissListItems,
            "undo-dismiss" => BulkAction.UndoDismissListItems,
            _ => null,
        };
        if (action is not { } queued)
        {
            return BadRequest();
        }

        id = ListIdOf(id);
        var ids = selectedIds.Where(i => ListItemsBulkRunner.ParseItemId(i) is not null).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
        {
            (Message, MessageIsError) = ("Tick one or more books first.", true);
        }
        else
        {
            BulkQueue.Enqueue(queued, ids, origin: id);
        }

        return Back(id);
    }

    /// <summary>The panel of bulk operations, which polls itself here while one runs or waits.</summary>
    public PartialViewResult OnGetBulkOperations(string id)
    {
        ListId = ListIdOf(id);
        return Partial("_BulkOperationsPartial", BulkOperations);
    }

    /// <summary>Cancels a bulk operation: it stops after the book it is on.</summary>
    public IActionResult OnPostCancelBulk(string id, int operationId)
    {
        BulkQueue.Cancel(operationId);
        return BulkPanelOrPage(id);
    }

    /// <summary>Hides an ended bulk operation.</summary>
    public IActionResult OnPostDismissBulk(string id, int operationId)
    {
        BulkQueue.Dismiss(operationId);
        return BulkPanelOrPage(id);
    }

    private IActionResult BulkPanelOrPage(string id) => Request.Headers.ContainsKey("HX-Request") ? OnGetBulkOperations(id) : Back(ListIdOf(id));

    /// <summary>"audio" or "ebook" as the format; null for anything else.</summary>
    private static FilterMainType? SideOf(string? side) => side switch
    {
        "audio" => FilterMainType.Audio,
        "ebook" => FilterMainType.Ebook,
        _ => null,
    };

    /// <summary>Back to the list's page, with its filters and page.</summary>
    private RedirectToPageResult Back(string id)
    {
        var values = RouteValues();
        values["id"] = id;
        values[nameof(PageNumber)] = PageNumber.ToString(CultureInfo.InvariantCulture);
        return RedirectToPage(values.ToDictionary(v => v.Key, v => (object?)v.Value));
    }

    private bool StartDownload()
    {
        if (!settings.DownloadAfterSelection || jobRegistry.Get(JobNames.Download) is null)
        {
            return false;
        }

        _ = jobRegistry.TriggerOrQueueAsync(JobNames.Download, JobTrigger.Manual, CancellationToken.None);
        return true;
    }

    /// <summary>Has the list's next run search MAM for the book, whenever it was last searched.</summary>
    /// <summary>Whether the list is set on the Lists page (run or not), so it can be removed there.</summary>
    public bool IsPageList { get; private set; }

    /// <summary>The section of the list's block: `hardcover_list`, `file_list` or `bookmarks_list`.</summary>
    public string BlockKind { get; private set; } = PageListBlock.HardcoverList;

    /// <summary>Whether `lists_in_ui` is on, so a list set on the page can be changed and removed, and one in config.toml copied.</summary>
    public bool ListsInUi => settings.ListsInUi;

    /// <summary>Whether the list editor takes it: a list set on the page, with `lists_in_ui`.</summary>
    public bool Editable { get; private set; }

    /// <summary>Why a list set on the page isn't run; null when it is, or isn't set on the page.</summary>
    public string? NotRunProblem { get; private set; }

    /// <summary>Whether a Hardcover list in config.toml can be copied to the page.</summary>
    public bool CanCopy { get; private set; }

    /// <summary>Whether the list in config.toml has a copy on the page, waiting for its block to be removed from the file.</summary>
    public bool CopyWaiting { get; private set; }

    /// <summary><b>Copy to the Lists page</b>: the list's block from config.toml, kept on the page.</summary>
    public async Task<IActionResult> OnPostCopyAsync(string id, CancellationToken cancellationToken)
    {
        if (!settings.ListsInUi)
        {
            return NotFound();
        }

        id = ListIdOf(id);
        var copied = await pageLists.CopyFromFileAsync(id, cancellationToken);
        (Message, MessageIsError) = copied.Saved
            ? ($"Copied to the Lists page. Remove the list's [[{(await pageLists.FindAsync(id, cancellationToken))?.Kind}]] block from config.toml and restart Fetchshelf; it is then run from the page, with its books.", false)
            : (copied.Problem, true);
        return RedirectToPage(new { id });
    }

    /// <summary><b>Remove</b> a list set on the page, or a copy of a file's list waiting there.</summary>
    public async Task<IActionResult> OnPostRemoveAsync(string id, CancellationToken cancellationToken)
    {
        if (!settings.ListsInUi)
        {
            return NotFound();
        }

        id = ListIdOf(id);
        var copy = listCatalog.Problems.Any(p => p.ListId == id && p.WaitingForFile);
        var name = listCatalog.Lists.FirstOrDefault(l => l.ListId == id && l.FromPage)?.DisplayName
            ?? (await pageLists.FindAsync(id, cancellationToken) is { } page ? PageListName(page) : null) ?? id;
        if (await pageLists.RemoveAsync(id, cancellationToken) is { } problem)
        {
            (Message, MessageIsError) = (problem, true);
            return RedirectToPage(new { id });
        }

        if (copy)
        {
            Message = "The copy on the Lists page is removed; the list in config.toml is as it was.";
            return RedirectToPage(new { id });
        }

        TempData[nameof(IndexModel.Message)] = $"The list {name} is removed, with its books and its job's history.";
        return RedirectToPage("/Lists/Index");
    }

    private static string? PageListName(Data.Entities.PageListEntity page) =>
        ConfigLoader.TablesOf(page.Toml, page.Kind).FirstOrDefault()?.GetValueOrDefault("name") as string;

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

    public ClearFiltersViewModel ClearFilters =>
        new("/Lists/Detail", ClearFiltersViewModel.Without(RouteValues(), nameof(Show), nameof(Removed)), !string.IsNullOrEmpty(Show) || Removed);

    private static bool Missing(bool allowed, string? status, ListItemEntity item) =>
        allowed && item.MarkedDoneAt is null && !ListItemSideStatus.IsResolved(status);

    /// <summary>Whether a format of the book was found and waits to be downloaded or dismissed.</summary>
    internal static bool HasFound(ListItemEntity item) =>
        item.RemovedAt is null
        && ((item.AllowAudio && item.AudioStatus == ListItemSideStatus.Found) || (item.AllowEbook && item.EbookStatus == ListItemSideStatus.Found));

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
    private static ListItemViewModel ToViewModel(
        ListItemEntity entity, Dictionary<long, string> torrentIds, List<CatalogBook> books, bool isBookmark, Dictionary<long, QueuePlace> queue)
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
            MamSearchUrl = MamSearchUrl(entity, authors, queue),
            TorrentDetailsUrl = isBookmark ? $"/search/{Uri.EscapeDataString(entity.ExternalId)}" : null,
            Audio = entity.AllowAudio ? Side(entity, FilterMainType.Audio, entity.AudioStatus, entity.AudioMamId, entity.AudioSizeBytes, entity.AudioMatchedByHandAt, torrentIds, BookLink(FilterMainType.Audio), queue) : null,
            Ebook = entity.AllowEbook ? Side(entity, FilterMainType.Ebook, entity.EbookStatus, entity.EbookMamId, entity.EbookSizeBytes, entity.EbookMatchedByHandAt, torrentIds, BookLink(FilterMainType.Ebook), queue) : null,
            MarkedDone = entity.MarkedDoneAt is not null,
            Removed = entity.RemovedAt is not null,
            // A format matched by hand isn't searched for, so it alone gives the book no search to schedule.
            CanSearchAgain = !isBookmark && entity.LastSearchedAt is not null && entity.RemovedAt is null && SearchedFor(entity),
            NextSearch = !isBookmark && entity.RemovedAt is null && entity.MarkedDoneAt is null && SearchedFor(entity)
                ? ListSearchSchedule.NextSearch(entity.LastSearchedAt, entity.MissingSince, DateTimeOffset.UtcNow)
                : null,
            MissingSince = entity.MissingSince,
        };
    }

    /// <summary>
    /// The Search page with the query a run would use; while a format can still be matched by hand, with the book along,
    /// so that a result can be matched to it (<see cref="ListMatchTarget"/>).
    /// </summary>
    private static string MamSearchUrl(ListItemEntity entity, List<string> authors, Dictionary<long, QueuePlace> queue)
    {
        var url = $"/search?Q={Uri.EscapeDataString(ListMamQueryBuilder.Build(entity.BookTitle, authors))}";
        var matchable = entity.RemovedAt is null
            && ((entity.AllowAudio && OpenToMatch(entity.AudioStatus, entity.AudioMamId, queue))
                || (entity.AllowEbook && OpenToMatch(entity.EbookStatus, entity.EbookMamId, queue)));
        return matchable
            ? $"{url}&ForList={Uri.EscapeDataString(entity.ListId)}&ForBook={Uri.EscapeDataString(entity.ExternalId)}"
            : url;
    }

    /// <summary>
    /// Whether a format can be matched by hand (<see cref="ListService.IsOpenToMatchAsync"/>): as its status allows, or
    /// selected while its torrent still waits in the queue.
    /// </summary>
    private static bool OpenToMatch(string? status, long? mamId, Dictionary<long, QueuePlace> queue) =>
        ListItemSideStatus.CanMatchByHand(status)
        || (status == ListItemSideStatus.Selected && mamId is { } id && queue.TryGetValue(id, out var place) && !place.Started);

    /// <summary>Whether the list's runs still search MAM for a format of the book: one missing, and not matched by hand.</summary>
    private static bool SearchedFor(ListItemEntity entity) =>
        (entity.AudioMatchedByHandAt is null && Missing(entity.AllowAudio, entity.AudioStatus, entity))
        || (entity.EbookMatchedByHandAt is null && Missing(entity.AllowEbook, entity.EbookStatus, entity));

    /// <summary>", 1.2 GiB" after a torrent's status, or nothing when its size isn't known.</summary>
    private static string Size(long? sizeBytes) =>
        sizeBytes is { } bytes ? ", " + Fetchshelf.Core.AutoDownloader.DownloadBudget.FormatBytes(bytes) : string.Empty;

    /// <param name="entity">The book.</param>
    /// <param name="side">The format.</param>
    /// <param name="status">The format's status.</param>
    /// <param name="mamId">The torrent last seen for the format.</param>
    /// <param name="sizeBytes">That torrent's size, when known: shown with a torrent to download, to choose between Download and Wedge download.</param>
    /// <param name="matchedByHandAt">When the format was matched by hand, if it was.</param>
    /// <param name="torrentIds">Recorded torrents' ids by MAM id.</param>
    /// <param name="bookLink">The book's page on the Books page, when the format is in the library; else its torrent's page is linked.</param>
    private static ListItemSideViewModel Side(
        ListItemEntity entity, FilterMainType side, string? status, long? mamId, long? sizeBytes, DateTimeOffset? matchedByHandAt,
        Dictionary<long, string> torrentIds, string? bookLink, Dictionary<long, QueuePlace> queue)
    {
        var view = SideStatus(entity, side, status, mamId, sizeBytes, torrentIds, bookLink, queue);
        var open = entity.RemovedAt is null;
        return view with
        {
            Side = side == FilterMainType.Audio ? "audio" : "ebook",
            CanMatchByHand = open && OpenToMatch(status, mamId, queue),
            MatchedByHand = matchedByHandAt is not null,
            CanClearMatch = open && matchedByHandAt is not null && status != ListItemSideStatus.Selected,
        };
    }

    private static ListItemSideViewModel SideStatus(
        ListItemEntity entity, FilterMainType side, string? status, long? mamId, long? sizeBytes, Dictionary<long, string> torrentIds, string? bookLink,
        Dictionary<long, QueuePlace> queue)
    {
        var format = side == FilterMainType.Audio ? "audiobook" : "ebook";
        var torrentLink = bookLink
            ?? (mamId is { } id && torrentIds.TryGetValue(id, out var torrentId) ? $"/torrents/{Uri.EscapeDataString(torrentId)}" : null);
        // Download, Dismiss and Undo dismiss for a book still on the list, done or not: one done as it was found in its
        // preferred format is still to be downloaded.
        var open = entity.RemovedAt is null;
        var actions = new ListItemSideViewModel(string.Empty, null)
        {
            Side = side == FilterMainType.Audio ? "audio" : "ebook",
            ItemId = ListItemsBulkRunner.ItemId(side, entity.ExternalId),
            CanDownload = open && ListItemSideStatus.CanDownload(status) && mamId is not null,
            CanDismiss = open && status == ListItemSideStatus.Found,
            CanUndoDismiss = open && status == ListItemSideStatus.Dismissed,
            // The torrent's details on the Search page, for one to look at before downloading it.
            DetailsLink = ListItemSideStatus.CanDownload(status) && mamId is { } found ? $"/search/{found.ToString(CultureInfo.InvariantCulture)}" : null,
        };
        return status switch
        {
            ListItemSideStatus.Found => actions with { Text = "Found on MAM" + Size(sizeBytes) },
            ListItemSideStatus.Dismissed => actions with { Text = "Dismissed" + Size(sizeBytes) },
            ListItemSideStatus.Wanted => actions with { Text = "On MAM, but it costs more than the list's grab blocks allow" + Size(sizeBytes) },
            null => new("Not searched for yet", null),
            ListItemSideStatus.Existing => new("In the library", torrentLink),
            ListItemSideStatus.Selected when torrentLink is null && mamId is { } queued && queue.TryGetValue(queued, out var place) => place.Describe(),
            ListItemSideStatus.Selected => torrentLink is null ? new("Selected for download", "/Queue") : new("In the library", torrentLink),
            ListItemSideStatus.NotWanted => new($"Not wanted: the list prefers the other format to the {format}", null),
            ListItemSideStatus.NotFound => new("Not found on MAM", null),
            ListItemSideStatus.NoGrabBlock => new("On MAM, but none of the list's grab blocks' filters takes it", null),
            _ => new(status, null),
        };
    }
}
