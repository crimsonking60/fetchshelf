using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Jobs;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Pages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Jobs;

/// <summary>
/// The ticked books' <b>Download</b>, <b>Wedge download</b>, <b>Dismiss</b> and <b>Undo dismiss</b> of a list's page, run
/// by <see cref="BulkOperationWorker"/> as <see cref="FindsBulkRunner"/> runs a follow's: one format of one book at a
/// time, each as its own button does. A download waits for MAM while another job uses it, and a MAM failure stops the
/// rest. Once books are selected, the Download job is started, as after a single Download. The operation's
/// <see cref="BulkOperation.Origin"/> is the list's id.
/// </summary>
public sealed class ListItemsBulkRunner(
    FetchshelfDbContext dbContext,
    IServiceProvider services,
    FetchshelfSettings settings,
    IJobRegistry jobRegistry,
    FormatPreferenceLists formatPreferenceLists,
    MamClientOptions mamOptions,
    ILogger<ListItemsBulkRunner> logger)
{
    private const string AudioPrefix = "audio:";
    private const string EbookPrefix = "ebook:";

    /// <summary>A ticked format's id, as the page posts it: the format, then the book's id at the list's source.</summary>
    public static string ItemId(FilterMainType side, string externalId) => (side == FilterMainType.Audio ? AudioPrefix : EbookPrefix) + externalId;

    /// <summary>The format and book of <see cref="ItemId"/>; null for anything else.</summary>
    public static (FilterMainType Side, string ExternalId)? ParseItemId(string id) =>
        id.StartsWith(AudioPrefix, StringComparison.Ordinal) && id.Length > AudioPrefix.Length ? (FilterMainType.Audio, id[AudioPrefix.Length..])
        : id.StartsWith(EbookPrefix, StringComparison.Ordinal) && id.Length > EbookPrefix.Length ? (FilterMainType.Ebook, id[EbookPrefix.Length..])
        : null;

    public async Task RunAsync(BulkOperation operation, CancellationToken cancellationToken)
    {
        var verbs = BulkOperation.Verbs.For(operation.Action, operation.Category);
        var listId = operation.Origin ?? string.Empty;
        var items = operation.ItemIds.Select(id => (Id: id, Parsed: ParseItemId(id))).ToList();
        var externalIds = items.Where(i => i.Parsed is not null).Select(i => i.Parsed!.Value.ExternalId).Distinct().ToList();
        var titles = await dbContext.ListItems.AsNoTracking()
            .Where(i => i.ListId == listId && externalIds.Contains(i.ExternalId))
            .ToDictionaryAsync(i => i.ExternalId, i => i.BookTitle, StringComparer.Ordinal, cancellationToken);
        if (services.GetService<ListService>() is not { } listService)
        {
            operation.End(BulkOperationState.Finished, $"{operation.Describe()}: nothing was done, as no list is configured.", []);
            return;
        }

        var (handled, done) = (0, 0);
        var problems = new List<string>();
        var stopped = false;
        foreach (var (id, parsed) in items)
        {
            if (cancellationToken.IsCancellationRequested || stopped)
            {
                break;
            }

            var title = parsed is { } p ? titles.GetValueOrDefault(p.ExternalId) : null;
            operation.Report(handled, title);
            if (parsed is not { } item || title is null)
            {
                problems.Add($"{id}: no longer listed.");
                handled++;
                continue;
            }

            // "Dune (audiobook)": a book's two formats are ticked apart.
            var named = $"{title} ({(item.Side == FilterMainType.Audio ? "audiobook" : "ebook")})";
            operation.Handling();
            try
            {
                // Not cancellable, but for waiting for MAM: the format being handled is handled completely.
                var problem = operation.Action switch
                {
                    BulkAction.DismissListItems => await listService.DismissAsync(listId, item.ExternalId, item.Side, CancellationToken.None)
                        ? null : "there was nothing to dismiss.",
                    BulkAction.UndoDismissListItems => await listService.UndoDismissAsync(listId, item.ExternalId, item.Side, CancellationToken.None)
                        ? null : "it was not dismissed.",
                    _ => await DownloadAsync(listService, listId, item, operation.Action == BulkAction.WedgeDownloadListItems, cancellationToken),
                };
                if (problem is null)
                {
                    done++;
                }
                else
                {
                    problems.Add($"{named}: {problem}");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Bulk action on list {ListId} book {ExternalId} failed", listId, item.ExternalId);
                problems.Add($"{named}: {verbs.Failing.ToLowerInvariant()} failed: {MamErrorDescriber.Describe(ex, mamOptions.Timeout)}");
                // Most likely MAM: the rest would fail the same way.
                stopped = operation.Action is BulkAction.DownloadListItems or BulkAction.WedgeDownloadListItems;
            }

            dbContext.ChangeTracker.Clear();
            handled++;
        }

        var state = !cancellationToken.IsCancellationRequested ? BulkOperationState.Finished
            : operation.Cancellation.IsCancellationRequested ? BulkOperationState.Cancelled
            : BulkOperationState.Interrupted;
        var summary = BulkActionRunner.Summary(operation, verbs, items.Count, handled, done, problems.Count, state);
        if (stopped && handled < items.Count)
        {
            summary += $" The other {items.Count - handled} were left as they were.";
        }

        if (operation.Action is BulkAction.DownloadListItems or BulkAction.WedgeDownloadListItems && done > 0)
        {
            summary += StartDownload() ? " The Download job is starting them now." : " They start at the next Download run.";
        }

        operation.End(state, summary, problems);
        logger.LogInformation("Bulk action from list {ListId}: {Summary}", listId, operation.Summary);
    }

    /// <returns>Null when selected, else why not.</returns>
    private async Task<string?> DownloadAsync(
        ListService listService, string listId, (FilterMainType Side, string ExternalId) item, bool wedge, CancellationToken cancellationToken)
    {
        var result = await listService.DownloadAsync(listId, item.ExternalId, item.Side, wedge, cancellationToken, waitForMam: true);
        return result switch
        {
            { Outcome: { } outcome } when outcome.IsSelected() => null,
            { Outcome: { } other, Metadata: { } metadata } => SelectionOutcomeMessages.Describe(other, metadata, formatPreferenceLists, downloadStarted: false),
            _ => result.Problem ?? "not selected.",
        };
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
}
