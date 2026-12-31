using System.Globalization;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Following;

/// <summary>
/// A followed series' or author's own page: its mode, when it was searched, its buttons, and what the Follow job found
/// for it, filtered, sorted and paged.
/// </summary>
public class DetailModel(FetchshelfSettings settings, FetchshelfDbContext dbContext) : FindListPageModel
{
    public FollowEntity? Follow { get; private set; }

    /// <summary>Its finds counted by state; null for an ignored series.</summary>
    public FollowSummary? Summary { get; private set; }

    /// <summary>When the Follow job searches it again, at the earliest; as on the Following page.</summary>
    public DateTimeOffset SearchAgainAfter(DateTimeOffset lastSearched) =>
        lastSearched + TimeSpan.FromHours(settings.Follow?.SearchAgainAfter ?? FollowSettings.DefaultSearchAgainAfterHours);

    public FollowActionsViewModel? Actions { get; private set; }

    /// <summary>The languages searched while the follow has none of its own: "English", or "any language".</summary>
    public string DefaultLanguagesLabel =>
        IndexModel.LanguagesLabel(FollowQueries.DefaultLanguages(settings.Follow?.Grab ?? []));

    /// <summary>Every language there is, by the name shown.</summary>
    public static IReadOnlyList<(Language Language, string Name)> AllLanguages { get; } =
        [.. Enum.GetValues<Language>().Select(l => (l, LanguageNameResolver.DisplayName(l))).OrderBy(l => l.Item2, StringComparer.Ordinal)];

    /// <summary>A link to this page showing other finds, keeping the format, sort and page size.</summary>
    public Dictionary<string, string> RouteValuesFor(FindShow show) => List!.RouteValuesFor(List.Query with { Show = show });

    public async Task<IActionResult> OnGetAsync(int id)
    {
        if (settings.Follow is not { } followSettings)
        {
            return RedirectToPage("/Following/Index");
        }

        Follow = await dbContext.Follows.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, HttpContext.RequestAborted);
        if (Follow is null)
        {
            return NotFound();
        }

        if (Follow.Mode == FollowMode.Ignore)
        {
            // Never searched, so nothing to list: the page only says so.
            return Page();
        }

        var wantedSides = FollowQueries.WantedSides(followSettings.Grab);
        Summary = (await FollowQueries.SummariesAsync(dbContext, wantedSides, HttpContext.RequestAborted)).FirstOrDefault(s => s.Follow.Id == id);
        Actions = new FollowActionsViewModel(Follow, ReturnUrl, Url.Page("/Following/Index")!);
        List = await FindListViewModel.LoadAsync(
            dbContext, "/Following/Detail", new Dictionary<string, string> { ["id"] = id.ToString(CultureInfo.InvariantCulture) }, id,
            // All of what was found for it, unless the address asks for some: the To look at page is for what waits. A
            // series' books in their order, an author's newest found first.
            ReadQuery(FindShow.All, Follow.Kind == FollowKind.Series ? FindListQuery.BookSort : FindListQuery.DefaultSort), PageNumber, wantedSides, showsFollow: false, showsBook: Follow.Kind == FollowKind.Series, showsShowFilter: true,
            FollowQueries.CanBeNotFree(followSettings.Grab), ReturnUrl, HttpContext.RequestAborted);
        List.BothFormats = Follow.Formats == FollowFormats.Both;
        return Page();
    }
}
