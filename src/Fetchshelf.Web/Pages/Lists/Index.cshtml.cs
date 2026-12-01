using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Lists;

/// <summary>One row on the Lists page.</summary>
/// <param name="Source">Where the books come from: "Hardcover", or "File" and the file's path.</param>
/// <param name="ToLookAt">Books with a format found and waiting to be downloaded or dismissed, as a followed list leaves them.</param>
/// <param name="Followed">Whether the list is configured with `mode = "follow"`.</param>
public sealed record ListSummaryViewModel(
    string Id, string Name, string Source, int Books, int Missing, DateTimeOffset? UpdatedAt, int ToLookAt = 0, bool Followed = false);

/// <summary>
/// The Lists page: every configured `[[hardcover_list]]`, `[[file_list]]` and `[[bookmarks_list]]` with how many of its books still miss a format, plus any
/// list in the database whose entry has been removed from the config, shown separately.
/// </summary>
public class IndexModel(FetchshelfDbContext dbContext, FetchshelfSettings settings) : PageModel
{
    public IReadOnlyList<ListSummaryViewModel> ConfiguredLists { get; private set; } = [];

    public IReadOnlyList<ListSummaryViewModel> InactiveLists { get; private set; } = [];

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
                ToLookAt: g.Count(i => i.MarkedDoneAt == null
                    && ((i.AllowAudio && i.AudioStatus == ListItemSideStatus.Found) || (i.AllowEbook && i.EbookStatus == ListItemSideStatus.Found)))));

        ListSummaryViewModel Summary(string id, string name, string source, bool followed = false)
        {
            var (books, missing, toLookAt) = counts.GetValueOrDefault(id);
            return new ListSummaryViewModel(id, name, source, books, missing, stored.GetValueOrDefault(id)?.UpdatedAt, toLookAt, followed);
        }

        var configured = ListDefinition.AllOf(settings);
        var configuredIds = configured.Select(l => l.ListId).ToHashSet(StringComparer.Ordinal);
        ConfiguredLists = configured
            .Select(list => Summary(list.ListId, list.DisplayName, list.FilePath is { } path ? $"{list.ListType} {path}" : list.ListType, list.Followed))
            .DistinctBy(l => l.Id)
            .ToList();
        InactiveLists = stored.Values
            .Where(l => !configuredIds.Contains(l.Id))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(l => Summary(l.Id, l.Name, l.ListType))
            .ToList();
    }
}
