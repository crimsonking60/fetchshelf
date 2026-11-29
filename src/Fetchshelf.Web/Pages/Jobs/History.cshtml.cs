using System.Globalization;
using Fetchshelf.Core.Jobs;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Jobs;

/// <summary>One job's runs, newest first.</summary>
public partial class HistoryModel(
    FetchshelfDbContext dbContext, Data.Configuration.FetchshelfSettings settings, Core.AutoDownloader.FormatPreferenceLists preferenceLists,
    IJobRegistry jobRegistry, TimeProvider timeProvider) : PageModel
{
    /// <summary>A run's detail line, and the MAM id at its end ("… - MAM 123456"), which the page links; null without one.</summary>
    public static (string Text, long? MamId) SplitDetail(string line) =>
        MamIdAtEnd().Match(line) is { Success: true } match
            ? (line[..match.Index], long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            : (line, null);

    [System.Text.RegularExpressions.GeneratedRegex(@" - MAM (\d+)$")]
    private static partial System.Text.RegularExpressions.Regex MamIdAtEnd();

    public const int DefaultPageSize = 50;

    [BindProperty(SupportsGet = true)]
    public string? Job { get; set; }

    /// <summary>Only the runs that didn't succeed: errors, runs finished with errors, cancelled and interrupted ones.</summary>
    [BindProperty(SupportsGet = true)]
    public bool Unsuccessful { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    [BindProperty(SupportsGet = true)]
    public int PageSize { get; set; } = DefaultPageSize;

    public IReadOnlyList<JobRunEntity> Runs { get; private set; } = [];

    public int TotalCount { get; private set; }

    /// <summary>For the Upgrade and Follow jobs: what they will search and when, and what they searched last; null for the others.</summary>
    public SearchSchedule? Schedule { get; private set; }

    public int TotalPages { get; private set; } = 1;

    public PagerViewModel Pager =>
        new("/Jobs/History", FilterRouteValues(), PageNumber, TotalPages, Runs.Count, TotalCount, PageSize, "job-run-pager", "Job run pages");

    public Dictionary<string, string> FilterRouteValues()
    {
        var values = new Dictionary<string, string>
        {
            [nameof(Job)] = Job ?? string.Empty,
            [nameof(Unsuccessful)] = Unsuccessful ? "true" : string.Empty,
            [nameof(PageSize)] = PageSize.ToString(CultureInfo.InvariantCulture),
        };
        return values.Where(pair => !string.IsNullOrEmpty(pair.Value)).ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    public async Task OnGetAsync()
    {
        PageSize = PageSizeCookie.Apply(HttpContext, "job-runs", PageSize);
        var query = dbContext.JobRuns.AsNoTracking().Where(r => r.JobName == Job);
        if (Unsuccessful)
        {
            query = query.Where(r => r.Result != JobRunResult.Success && r.Result != JobRunResult.Running);
        }

        // Paged in the database, which can sort on the id: ids grow with every run, so the highest is the newest. (It
        // can't sort on the DateTimeOffset start time.)
        TotalCount = await query.CountAsync();
        var window = Paging.Window(TotalCount, PageNumber, PageSize);
        (PageNumber, TotalPages) = (window.PageNumber, window.TotalPages);
        Runs = await query.OrderByDescending(r => r.Id).Skip(window.Skip).Take(window.Take).ToListAsync();
        Schedule = await SearchSchedule.ForAsync(Job, dbContext, settings, preferenceLists, jobRegistry, timeProvider.GetUtcNow());
    }

    public static string? Duration(JobRunEntity run) =>
        run.FinishedAt is { } finishedAt ? JobRunLabels.Duration(finishedAt - run.StartedAt) : null;

    public static string? Counts(JobRunEntity run) => JobRunLabels.Counts(JobRunStore.ReadCounts(run.CountsJson));
}
