using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Lists;

/// <summary>One row on the Lists page.</summary>
/// <param name="Source">Where the books come from: "Hardcover", or "File" and the file's path.</param>
/// <param name="ToLookAt">Books with a format found and waiting to be downloaded or dismissed, as a followed list leaves them.</param>
/// <param name="Followed">Whether the list is configured with `mode = "follow"`.</param>
/// <param name="FromPage">Whether the list is set on the Lists page rather than in config.toml.</param>
public sealed record ListSummaryViewModel(
    string Id, string Name, string Source, int Books, int Missing, DateTimeOffset? UpdatedAt, int ToLookAt = 0, bool Followed = false,
    bool FromPage = false);

/// <summary>
/// The Lists page: every configured `[[hardcover_list]]`, `[[file_list]]` and `[[bookmarks_list]]` with how many of its books still miss a format, plus any
/// list in the database whose entry has been removed from the config, shown separately.
/// </summary>
public class IndexModel(FetchshelfDbContext dbContext, ListCatalog listCatalog, FetchshelfSettings settings) : PageModel
{
    /// <summary>What the last action did, such as removing a list, shown once.</summary>
    [TempData]
    public string? Message { get; set; }

    /// <summary>The kinds of list that can be added here (<see cref="EditModel.CanAdd"/>).</summary>
    /// <summary>
    /// Why the bookmarks list can't be added here though the page's lists are on: a bookmarks autograb in config.toml.
    /// Null when it can, or when it isn't offered for another reason.
    /// </summary>
    public string? BookmarksBlocked =>
        settings.ListsInUi && ListCatalog.BookmarksAutograb(settings) is { } autograb
        && !listCatalog.Lists.Any(list => list.Entry is BookmarksListEntry)
            ? "The bookmarks list can't be added here: " + ListCatalog.BesideBookmarksAutograb(autograb)
            : null;

    public IReadOnlyList<string> KindsToAdd =>
        PageListBlock.Kinds.Where(kind => EditModel.CanAdd(kind, settings, listCatalog)).ToList();

    public IReadOnlyList<ListSummaryViewModel> ConfiguredLists { get; private set; } = [];

    public IReadOnlyList<ListSummaryViewModel> InactiveLists { get; private set; } = [];

    /// <summary>The lists set on the Lists page that aren't run, and why, by their names.</summary>
    public IReadOnlyList<(string Id, string Name, string Problem)> NotRun { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var stored = await dbContext.Lists.AsNoTracking().ToDictionaryAsync(l => l.Id);
        var items = await dbContext.ListItems.AsNoTracking()
            .Where(i => i.RemovedAt == null)
            .Select(i => new { i.ListId, i.AllowAudio, i.AudioStatus, i.AllowEbook, i.EbookStatus, i.MarkedDoneAt })
            .ToListAsync();
        var counts = items.GroupBy(i => i.ListId).ToDictionary(
            g => g.Key,
            g => (Books: g.Count(),
                Missing: g.Count(i => i.MarkedDoneAt == null
                    && ((i.AllowAudio && !ListItemSideStatus.IsResolved(i.AudioStatus)) || (i.AllowEbook && !ListItemSideStatus.IsResolved(i.EbookStatus)))),
                ToLookAt: g.Count(i => ((i.AllowAudio && i.AudioStatus == ListItemSideStatus.Found) || (i.AllowEbook && i.EbookStatus == ListItemSideStatus.Found)))));

        ListSummaryViewModel Summary(string id, string name, string source, bool followed = false, bool fromPage = false)
        {
            var (books, missing, toLookAt) = counts.GetValueOrDefault(id);
            return new ListSummaryViewModel(id, name, source, books, missing, stored.GetValueOrDefault(id)?.UpdatedAt, toLookAt, followed, fromPage);
        }

        var configured = listCatalog.Lists;
        // A list that isn't run keeps its books: it shows with the lists no longer configured, and why above them.
        NotRun = listCatalog.Problems.Where(problem => !problem.WaitingForFile)
            .Select(problem => (problem.ListId, stored.GetValueOrDefault(problem.ListId)?.Name ?? problem.ListId, problem.Problem))
            .ToList();
        var configuredIds = configured.Select(l => l.ListId).ToHashSet(StringComparer.Ordinal);
        ConfiguredLists = configured
            .Select(list => Summary(list.ListId, list.DisplayName, list.FilePath is { } path ? $"{list.ListType} {path}" : list.ListType, list.Followed, list.FromPage))
            .DistinctBy(l => l.Id)
            .ToList();
        InactiveLists = stored.Values
            .Where(l => !configuredIds.Contains(l.Id))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(l => Summary(l.Id, l.Name, l.ListType))
            .ToList();
    }
}
