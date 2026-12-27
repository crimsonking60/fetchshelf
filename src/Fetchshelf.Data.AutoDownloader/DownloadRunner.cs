using Fetchshelf.Clients.Mam;
using Fetchshelf.Clients.QBittorrent;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>What one download run did: torrents started in qBittorrent, torrents that failed, and how many were queued.</summary>
/// <param name="Started">Torrents added to qBittorrent.</param>
/// <param name="Failed">Torrents that couldn't be downloaded.</param>
/// <param name="Queued">Selections waiting when the run began.</param>
/// <param name="LeftQueued">
/// Selections the run left queued to wait: for the ratio budget, an unsatisfied-snatch slot or a freeleech wedge, or
/// for a torrent that should be free to be free again. A download that failed and stays queued is counted in
/// <paramref name="Failed"/> instead.
/// </param>
/// <param name="LimitedBy">
/// Why they wait, and what it comes to, such as "the ratio budget is 0 B (ratio 2.01, min_ratio 2)"; with several
/// reasons, each with how many it held back ("45 because …; 64 because …"). Null when <paramref name="LeftQueued"/> is 0.
/// </param>
/// <param name="StoppedByMam">
/// Whether MAM refused a request and ended the run before every selection was tried, so how many are left waiting for
/// budget isn't known: <paramref name="LeftQueued"/> counts only those tried before.
/// </param>
/// <param name="StopReason">What MAM answered when it stopped the run (<paramref name="StoppedByMam"/>).</param>
/// <param name="Paused">Selections paused on the Queue page, which the run left; not counted in <paramref name="Queued"/>.</param>
/// <param name="AlreadyInLibrary">
/// Selections taken off the queue before anything was asked of MAM, as the library came to have the book meanwhile; not
/// counted in <paramref name="Queued"/>.
/// </param>
/// <param name="RemovedNoLongerFree">
/// Selections a job made for a free cost that were no longer free, taken out of the queue (counted in
/// <paramref name="Queued"/>).
/// </param>
public sealed record DownloadRunSummary(
    int Started, int Failed, int Queued = 0, int LeftQueued = 0, string? LimitedBy = null, bool StoppedByMam = false, string? StopReason = null,
    int Paused = 0, int AlreadyInLibrary = 0, int RemovedNoLongerFree = 0);

/// <summary>The settings the Download job runs by.</summary>
/// <param name="MinRatio">`min_ratio`: no download may take the account's ratio below it.</param>
/// <param name="AddTorrentsStopped">`add_torrents_stopped`: torrents are added to qBittorrent stopped.</param>
/// <param name="FinishAfterCancel">
/// How long a torrent being added gets to finish once the run is cancelled; null is
/// <see cref="DownloadRunner.DefaultFinishAfterCancel"/>. Set by tests only.
/// </param>
public sealed record DownloadRunnerOptions(double MinRatio, bool AddTorrentsStopped, TimeSpan? FinishAfterCancel = null);

/// <summary>
/// Runs the downloader: ratio/unsat/wedge safety checks, dedup against every configured client and
/// the library, and handing an approved grab to qBittorrent.
/// </summary>
public sealed class DownloadRunner(
    FetchshelfDbContext dbContext,
    EventStore eventStore,
    MamClient mamClient,
    MamAccessGate accessGate,
    IReadOnlyList<QBittorrentClient> qbClients,
    DownloadRunnerOptions options,
    SafetyBuffers safetyBuffers,
    ILogger<DownloadRunner>? logger = null,
    SelectionRunner? libraryCheck = null)
{
    private readonly ILogger<DownloadRunner> _logger = logger ?? NullLogger<DownloadRunner>.Instance;

    /// <summary>
    /// How long a torrent that is being added gets to finish once the run is cancelled or Fetchshelf stops. Short enough
    /// to end inside a container's stop grace period, so a call that hangs can't keep the process alive until it is
    /// killed mid-torrent.
    /// </summary>
    public static readonly TimeSpan DefaultFinishAfterCancel = TimeSpan.FromSeconds(5);

    private readonly TimeSpan _finishAfterCancel = options.FinishAfterCancel ?? DefaultFinishAfterCancel;

    /// <summary>
    /// Starts queued selections within the account's limits. A failure on one torrent is logged and the run
    /// continues; MAM refusing the account (rate limit, block, 403) ends the run, since every later request would fail too.
    /// A cancellation stops the run before a torrent's file is in hand, when nothing has been spent. Once the file is
    /// fetched, possibly with a wedge, the torrent is added to qBittorrent before the run stops, unless that takes longer
    /// than <see cref="DefaultFinishAfterCancel"/> after the cancellation. Once qBittorrent has it, it is recorded.
    /// </summary>
    public async Task<DownloadRunSummary> RunAsync(CancellationToken cancellationToken = default)
    {
        using var _ = await accessGate.AcquireAsync("Download", cancellationToken);

        var inLibrary = await RetireWhatTheLibraryHasAsync(cancellationToken);
        var pending = await SelectionQueue.PendingAsync(dbContext, cancellationToken);
        var paused = await SelectionQueue.PausedCountAsync(dbContext, cancellationToken);

        if (pending.Count == 0)
        {
            _logger.LogInformation(
                "No selected torrents are waiting to be downloaded{Paused}", paused > 0 ? $"; {paused} paused on the Queue page" : string.Empty);
            return new DownloadRunSummary(0, 0, Paused: paused, AlreadyInLibrary: inLibrary);
        }

        if (paused > 0)
        {
            _logger.LogInformation("{Paused} paused on the Queue page are left until they are resumed", paused);
        }

        var account = await mamClient.GetAccountStateAsync(cancellationToken);
        var bytesInFlight = await SelectionQueue.InFlightBytesAsync(dbContext, cancellationToken);
        var budget = new DownloadRunBudget(
            account.UnsatLimit, account.UnsatCount, account.Wedges,
            DownloadBudget.ComputeRatioBudgetBytes(account.UploadedBytes, account.DownloadedBytes, bytesInFlight, options.MinRatio));
        _logger.LogInformation(
            "{RatioBudget}", DownloadBudget.DescribeRatioBudget(account.UploadedBytes, account.DownloadedBytes, bytesInFlight, options.MinRatio));

        var (startedCount, failedCount, removedNoLongerFree) = (0, 0, 0);
        var stoppedByMam = false;
        string? stopReason = null;
        // Why selections stay queued, by kind in the order first met, each as it stood when the first of its kind was
        // held back (later torrents change the budget), with how many it held back.
        var waits = new List<(DownloadOutcome Kind, string Reason, int Count)>();
        void Wait(DownloadOutcome kind, Func<string> reason)
        {
            var index = waits.FindIndex(w => w.Kind == kind);
            if (index < 0)
            {
                waits.Add((kind, reason(), 1));
            }
            else
            {
                waits[index] = waits[index] with { Count = waits[index].Count + 1 };
            }
        }

        // What each selection came to, for the Queue page; written once the run is through (WriteOutcomesAsync).
        var outcomes = new Dictionary<int, (string? Outcome, string? Detail)>();
        foreach (var selected in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = TorrentMetadataSerializer.Deserialize(selected.MetadataJson).DisplayName();
            DownloadOutcome outcome;
            bool wedgeSpent;
            try
            {
                (outcome, wedgeSpent) = await ProcessOneAsync(selected, budget, cancellationToken);
            }
            catch (Exception ex) when (ex is MamAccountBlockedException or MamRateLimitedException or MamForbiddenException)
            {
                _logger.LogError("Stopped downloading at {Torrent}: {Error} The rest stay queued for the next run", name, ex.Message);
                failedCount++;
                stoppedByMam = true;
                stopReason = ex.Message;
                outcomes[selected.Id] = (SelectedTorrentEntity.FailedOutcome, ex.Message);
                foreach (var after in pending.SkipWhile(p => p.Id != selected.Id).Skip(1))
                {
                    outcomes[after.Id] = (SelectedTorrentEntity.NotReachedOutcome, $"the run stopped at {name}: {ex.Message}");
                }

                break;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("Run stopped at {Torrent}; it stays queued for the next run", name);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Could not download {Torrent}: {Error} It stays queued for the next run", name, ex.Message);
                failedCount++;
                if (Enum.TryParse<SelectedTorrentCost>(selected.CostDecision, out var failedCost))
                {
                    budget.Failed(failedCost);
                }

                dbContext.DiscardPendingChanges();
                await RecordFailureAsync(selected, name, $"{ex.Message} It stays queued for the next run.", cancellationToken);
                outcomes[selected.Id] = (SelectedTorrentEntity.FailedOutcome, ex.Message);
                continue;
            }

            LogOutcome(selected, name, outcome, wedgeSpent);
            outcomes[selected.Id] = outcome is DownloadOutcome.Started or DownloadOutcome.AlreadyDownloadingInClient
                ? (null, null)
                : (outcome.ToString(), null);
            if (outcome is DownloadOutcome.LinkStillStaleAfterRefresh or DownloadOutcome.NoLongerOnMam)
            {
                failedCount++;
            }

            switch (outcome)
            {
                case DownloadOutcome.OverRatioBudget:
                    Wait(outcome, () => string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"the ratio budget left is {DownloadBudget.FormatBytes(budget.RatioBudgetBytes)}, less than the "
                        + $"{DownloadBudget.FormatBytes(TorrentMetadataSerializer.Deserialize(selected.MetadataJson).TotalSizeBytes)} the first of them needs (min_ratio {options.MinRatio})"));
                    break;
                case DownloadOutcome.NoUnsatSlot:
                    Wait(outcome, () => $"no unsatisfied-snatch slot is free ({budget.UnsatCount} of {budget.UnsatLimit} in use, "
                        + $"unsat_buffer {safetyBuffers.UnsatBufferFor(selected.GrabberName)})");
                    break;
                case DownloadOutcome.WedgeUnavailable:
                    Wait(outcome, () => $"no freeleech wedge is left to spare ({budget.WedgesAvailable} left, "
                        + $"wedge_buffer {safetyBuffers.WedgeBufferFor(selected.GrabberName)})");
                    break;
                case DownloadOutcome.NoLongerFree:
                    Wait(outcome, () => "no longer free on MAM");
                    break;
                case DownloadOutcome.RemovedNoLongerFree:
                    removedNoLongerFree++;
                    break;
            }

            if (wedgeSpent)
            {
                budget.WedgeSpent();
            }

            if (outcome == DownloadOutcome.Started)
            {
                startedCount++;
                budget.Started(
                    Enum.Parse<SelectedTorrentCost>(selected.CostDecision),
                    TorrentMetadataSerializer.Deserialize(selected.MetadataJson).TotalSizeBytes,
                    withWedge: wedgeSpent);
            }
        }

        await WriteOutcomesAsync(outcomes);
        // One reason alone needs no count; several each say how many they held back.
        var limitedBy = waits.Count switch
        {
            0 => null,
            1 => waits[0].Reason,
            _ => string.Join("; ", waits.Select(w => $"{w.Count} because {w.Reason}")),
        };
        return new DownloadRunSummary(
            startedCount, failedCount, pending.Count, waits.Sum(w => w.Count), limitedBy, stoppedByMam, stopReason, paused, inLibrary,
            removedNoLongerFree);
    }

    /// <summary>
    /// Takes off the queue, before anything is asked of MAM, every waiting selection (paused ones too) whose book the
    /// library came to have while it waited: its own torrent recorded since, or another copy as good or better, by the
    /// rule the selection used (<see cref="SelectionRunner.LibraryHasAsync"/>, which also records it on the Duplicates
    /// page). A list book whose format waited on it is then *in the library*. Returns how many were taken off.
    /// </summary>
    private async Task<int> RetireWhatTheLibraryHasAsync(CancellationToken cancellationToken)
    {
        var waiting = await SelectionQueue.WaitingAsync(dbContext, cancellationToken);
        if (waiting.Count == 0)
        {
            return 0;
        }

        var mamIds = waiting.Select(s => s.MamId).ToList();
        var recorded = (await dbContext.Torrents.Where(t => mamIds.Contains(t.MamId)).Select(t => t.MamId).ToListAsync(cancellationToken)).ToHashSet();
        var retired = new List<SelectedTorrentEntity>();
        foreach (var selection in waiting)
        {
            bool inLibrary;
            try
            {
                inLibrary = recorded.Contains(selection.MamId)
                    || (libraryCheck is not null && await libraryCheck.LibraryHasAsync(selection, cancellationToken));
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
            {
                // A row that can't be read is left for the run, which records its failure as it would.
                _logger.LogDebug("Could not check whether the library has selection {Id}: {Error}", selection.Id, ex.Message);
                continue;
            }

            if (!inLibrary)
            {
                continue;
            }

            selection.RemovedAt = DateTimeOffset.UtcNow;
            retired.Add(selection);
            _logger.LogInformation(
                "{Torrent} is already in your library; removed from the queue without downloading it",
                TorrentMetadataSerializer.Deserialize(selection.MetadataJson).DisplayName());
        }

        if (retired.Count == 0)
        {
            return 0;
        }

        var retiredIds = retired.Select(s => s.MamId).ToList();
        foreach (var item in await dbContext.ListItems
            .Where(i => (i.AudioStatus == ListItemSideStatus.Selected && i.AudioMamId != null && retiredIds.Contains(i.AudioMamId.Value))
                || (i.EbookStatus == ListItemSideStatus.Selected && i.EbookMamId != null && retiredIds.Contains(i.EbookMamId.Value)))
            .ToListAsync(cancellationToken))
        {
            var now = DateTimeOffset.UtcNow;
            if (item.AudioStatus == ListItemSideStatus.Selected && item.AudioMamId is { } audio && retiredIds.Contains(audio))
            {
                (item.AudioStatus, item.AudioAt) = (ListItemSideStatus.Existing, now);
            }

            if (item.EbookStatus == ListItemSideStatus.Selected && item.EbookMamId is { } ebook && retiredIds.Contains(ebook))
            {
                (item.EbookStatus, item.EbookAt) = (ListItemSideStatus.Existing, now);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return retired.Count;
    }

    /// <summary>
    /// Keeps what each selection came to, which the Queue page shows for what only this run could find out (no longer
    /// free, a failure, not reached). Written apart from the run's own changes, which a failure may have discarded, and
    /// not to be lost to a cancellation; a selection removed meanwhile is left alone.
    /// </summary>
    private async Task WriteOutcomesAsync(Dictionary<int, (string? Outcome, string? Detail)> outcomes)
    {
        var at = DateTimeOffset.UtcNow;
        try
        {
            foreach (var (id, (outcome, detail)) in outcomes)
            {
                await dbContext.SelectedTorrents
                    .Where(s => s.Id == id && s.RemovedAt == null)
                    .ExecuteUpdateAsync(
                        u => u.SetProperty(s => s.LastOutcome, outcome)
                            .SetProperty(s => s.LastOutcomeDetail, detail)
                            .SetProperty(s => s.LastOutcomeAt, outcome == null ? null : at),
                        CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            _logger.LogWarning("Could not keep what the run found for the Queue page: {Error}", ex.Message);
        }
    }

    private void LogOutcome(SelectedTorrentEntity selected, string name, DownloadOutcome outcome, bool wedgeSpent)
    {
        switch (outcome)
        {
            case DownloadOutcome.Started:
                _logger.LogInformation(
                    "Added {Torrent} to qBittorrent{Client} (cost {Cost}{Wedge}, category {Category}{SavePath})",
                    name, qbClients.Count > 1 ? $" {ClientFor(selected).Options.Name ?? "(the first, unnamed)"}" : string.Empty,
                    selected.CostDecision, wedgeSpent ? ", wedge used" : string.Empty,
                    string.IsNullOrEmpty(selected.Category) ? "none" : selected.Category,
                    selected.SavePath is { } savePath ? $", save path {savePath}" : string.Empty);
                break;
            case DownloadOutcome.NoUnsatSlot:
                _logger.LogInformation("{Torrent} stays queued: no unsatisfied-snatch slot is free beyond unsat_buffer", name);
                break;
            case DownloadOutcome.OverRatioBudget:
                _logger.LogInformation("{Torrent} stays queued: downloading it would take the ratio below min_ratio", name);
                break;
            case DownloadOutcome.WedgeUnavailable:
                _logger.LogInformation("{Torrent} stays queued: no freeleech wedge to spare beyond wedge_buffer", name);
                break;
            case DownloadOutcome.NoLongerFree:
                _logger.LogInformation("{Torrent} stays queued: it is no longer free on MAM, and was selected by hand", name);
                break;
            case DownloadOutcome.RemovedNoLongerFree:
                _logger.LogInformation(
                    "{Torrent} removed from the queue: it is no longer free on MAM. {Grabber} can select it again if it turns free",
                    name, selected.GrabberName ?? "Its autograb");
                break;
            case DownloadOutcome.LinkStillStaleAfterRefresh:
                _logger.LogError("Could not download {Torrent}: MAM gave no working download link. Removed from the queue; see the Errors page", name);
                break;
            case DownloadOutcome.NoLongerOnMam:
                _logger.LogWarning("Could not download {Torrent}: MAM no longer has it. Removed from the queue; see the Errors page", name);
                break;
            case DownloadOutcome.AlreadyFinishedInClient:
                _logger.LogInformation(
                    "{Torrent} is already finished in qBittorrent; recorded and removed from the queue, its category in qBittorrent left as it is", name);
                break;
            case DownloadOutcome.AlreadyDownloadingInClient:
                _logger.LogInformation(
                    "{Torrent} is already downloading in qBittorrent; recorded and marked as started, its category in qBittorrent left as it is", name);
                break;
            case DownloadOutcome.AlreadyLinked:
                _logger.LogInformation("{Torrent} is already in your library; removed from the queue", name);
                break;
            default:
                _logger.LogInformation("{Torrent}: {Outcome}", name, outcome);
                break;
        }
    }

    /// <summary>The outcome, and whether the torrent file was fetched with a wedge (which spends it on MAM).</summary>
    private async Task<(DownloadOutcome Outcome, bool WedgeSpent)> ProcessOneAsync(
        SelectedTorrentEntity selected, DownloadRunBudget budget, CancellationToken cancellationToken)
    {
        var metadata = TorrentMetadataSerializer.Deserialize(selected.MetadataJson);
        var cost = Enum.Parse<SelectedTorrentCost>(selected.CostDecision);

        if (!DownloadBudget.HasFreeUnsatSlot(budget.UnsatLimit, budget.UnsatCount, safetyBuffers.UnsatBufferFor(selected.GrabberName)))
        {
            return (DownloadOutcome.NoUnsatSlot, false);
        }

        return await ProcessWithinBudgetsAsync(selected, metadata, cost, budget.WedgesAvailable, budget.RatioBudgetBytes, cancellationToken);
    }

    private async Task<(DownloadOutcome Outcome, bool WedgeSpent)> ProcessWithinBudgetsAsync(
        SelectedTorrentEntity selected,
        Fetchshelf.Core.Metadata.TorrentMetadata metadata,
        SelectedTorrentCost cost,
        long wedgesAvailable,
        long ratioBudgetBytes,
        CancellationToken cancellationToken)
    {
        if (!DownloadBudget.FitsRatioBudget(cost, metadata.TotalSizeBytes, ratioBudgetBytes))
        {
            return (DownloadOutcome.OverRatioBudget, false);
        }

        var useWedge = false;
        if (cost is SelectedTorrentCost.UseWedge or SelectedTorrentCost.TryWedge)
        {
            var wedgeBuffer = safetyBuffers.WedgeBufferFor(selected.GrabberName);
            var decision = DownloadBudget.DecideWedge(cost, wedgesAvailable, wedgeBuffer, isAlreadyFree: false);

            // A torrent that turned free while it waited needs no wedge. MAM is asked only when one would be spent, so a
            // selection waiting at the wedge buffer costs no request on each run.
            if (decision == WedgeDecision.UseWedge && IsFreeNow(await FetchCurrentRecordAsync(selected.MamId, cancellationToken)))
            {
                decision = DownloadBudget.DecideWedge(cost, wedgesAvailable, wedgeBuffer, isAlreadyFree: true);
            }
            if (decision == WedgeDecision.Fail)
            {
                return (DownloadOutcome.WedgeUnavailable, false);
            }

            useWedge = decision == WedgeDecision.UseWedge;
        }

        // A free cost is checked before the torrent file is fetched, so a torrent no longer free costs MAM one search, not
        // a download as well. One MAM no longer finds is left to the fetch, which says so.
        var isFreeCost = cost is SelectedTorrentCost.Vip or SelectedTorrentCost.PersonalFreeleech or SelectedTorrentCost.GlobalFreeleech;
        var current = isFreeCost ? await FetchCurrentRecordAsync(selected.MamId, cancellationToken) : null;
        if (current is not null && !IsFreeNow(current))
        {
            return (await NoLongerFreeAsync(selected, cancellationToken), false);
        }

        // Fetched without the wedge first: MAM spends a wedge on every download that asks for one, and only the
        // file's info hash shows whether qBittorrent already has the torrent.
        var (torrentFile, removedAs) = await FetchTorrentFileAsync(selected, useWedge: false, cancellationToken);
        if (torrentFile is null)
        {
            return (removedAs!.Value, false);
        }

        var (torrentBytes, hash) = torrentFile.Value;

        var dedupOutcome = await CheckExistingAsync(selected, metadata, hash, cancellationToken);
        if (dedupOutcome is not null)
        {
            // Not added: it takes no new unsatisfied-snatch slot.
            mamClient.TorrentNotAdded(selected.MamId);
            return (dedupOutcome.Value, false);
        }

        // The search didn't find it, but the file came: whether it is still free can't be told, so it isn't taken as free.
        if (isFreeCost && current is null)
        {
            mamClient.TorrentNotAdded(selected.MamId);
            return (await NoLongerFreeAsync(selected, cancellationToken), useWedge);
        }

        // From here on the torrent is added once its file is in hand, even when the run is cancelled meanwhile: a wedge
        // spent on a file that is then dropped is lost. A cancellation only cuts this short once it is a few seconds old.
        using var finishing = new CancellationTokenSource();
        using var _ = cancellationToken.Register(() => finishing.CancelAfter(_finishAfterCancel));
        cancellationToken = finishing.Token;

        try
        {
            if (useWedge)
            {
                (torrentFile, removedAs) = await FetchTorrentFileAsync(selected, useWedge: true, cancellationToken);
                if (torrentFile is null)
                {
                    return (removedAs!.Value, false);
                }

                torrentBytes = torrentFile.Value.Bytes;
            }

            await AddToQBittorrentAsync(selected, metadata, hash, torrentBytes, cost, useWedge, cancellationToken);
        }
        catch (OperationCanceledException) when (finishing.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Adding {Torrent} was cut short {Seconds:0} s after the run was stopped; it stays queued for the next run{Wedge}",
                metadata.DisplayName(), _finishAfterCancel.TotalSeconds, useWedge ? ". A wedge may have been spent on it" : "");
            throw;
        }

        return (DownloadOutcome.Started, useWedge);
    }

    /// <summary>
    /// A selection for a free cost that is no longer free: one by hand stays queued; a job's is taken out of the queue, as
    /// waiting would hold a place under its block's `max_active_downloads` for a torrent the job can select again if it
    /// turns free.
    /// </summary>
    private async Task<DownloadOutcome> NoLongerFreeAsync(SelectedTorrentEntity selected, CancellationToken cancellationToken)
    {
        if (selected.ByHand)
        {
            return DownloadOutcome.NoLongerFree;
        }

        selected.RemovedAt = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);
        return DownloadOutcome.RemovedNoLongerFree;
    }

    private async Task<MamTorrentRecord?> FetchCurrentRecordAsync(long mamId, CancellationToken cancellationToken)
    {
        var result = await mamClient.SearchAsync(new MamSearchQuery { Id = mamId }, cancellationToken);
        return result.Data.FirstOrDefault();
    }

    /// <summary>
    /// Fetches the selection's torrent file. MAM answers a stale download link with something that isn't a torrent
    /// file, so only that refreshes the link, by looking the torrent up again; a lookup that finds nothing means MAM no
    /// longer has it. Either way the selection is then taken out of the queue, and the outcome says which. A failure
    /// that says nothing about the link, such as a dropped connection, is thrown as a
    /// <see cref="TorrentFileUnavailableException"/> and leaves the selection queued; an account-wide refusal (403, 406,
    /// 429) and cancellation are thrown as they are, and stop the run.
    /// </summary>
    private async Task<((byte[] Bytes, string Hash)? File, DownloadOutcome? RemovedAs)> FetchTorrentFileAsync(
        SelectedTorrentEntity selected, bool useWedge, CancellationToken cancellationToken)
    {
        try
        {
            if (await TryFetchTorrentFileAsync(selected.DownloadLink, selected.MamId, useWedge, cancellationToken) is { } file)
            {
                return (file, null);
            }

            var current = await FetchCurrentRecordAsync(selected.MamId, cancellationToken);
            if (current is null)
            {
                await RemoveSelectionAsync(selected, NoLongerOnMamError, restorable: false, cancellationToken);
                return (null, DownloadOutcome.NoLongerOnMam);
            }

            if (current.DownloadHash is not { } refreshedLink || refreshedLink == selected.DownloadLink)
            {
                await RemoveSelectionAsync(selected, StaleLinkError, restorable: true, cancellationToken);
                return (null, DownloadOutcome.LinkStillStaleAfterRefresh);
            }

            // Saved straight away, so a failure of the next fetch leaves the selection queued with the working link.
            selected.DownloadLink = refreshedLink;
            await dbContext.SaveChangesAsync(cancellationToken);

            if (await TryFetchTorrentFileAsync(refreshedLink, selected.MamId, useWedge, cancellationToken) is { } refreshed)
            {
                return (refreshed, null);
            }

            await RemoveSelectionAsync(selected, StaleLinkError, restorable: true, cancellationToken);
            return (null, DownloadOutcome.LinkStillStaleAfterRefresh);
        }
        catch (Exception ex) when (IsTemporaryFailure(ex, cancellationToken))
        {
            var wedgeNote = useWedge ? " A wedge may have been spent on the attempt." : "";
            throw new TorrentFileUnavailableException($"{DescribeTemporaryFailure(ex)}.{wedgeNote}", ex);
        }
    }

    /// <summary>The torrent file and its info-hash, or null when MAM answered with something else (a stale link).</summary>
    private async Task<(byte[] Bytes, string Hash)?> TryFetchTorrentFileAsync(
        string downloadLink, long mamId, bool useWedge, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            bytes = await mamClient.DownloadTorrentFileAsync(downloadLink, mamId, useWedge, cancellationToken);
        }
        catch (HttpRequestException ex) when ((int?)ex.StatusCode is >= 400 and < 500)
        {
            // 403, 406 and 429 are thrown as their own exceptions before this; any other refusal is about the link.
            return null;
        }

        return TorrentFileInfoHash.TryCompute(bytes, out var hash) ? (bytes, hash) : null;
    }

    /// <summary>A failure that says nothing about the torrent or its link: no answer from MAM, or a 5xx.</summary>
    private static bool IsTemporaryFailure(Exception ex, CancellationToken cancellationToken) =>
        MamClient.IsNoAnswer(ex, cancellationToken) || ex is HttpRequestException { StatusCode: not null };

    private static string DescribeTemporaryFailure(Exception ex) => ex is HttpRequestException { StatusCode: { } status }
        ? $"MAM answered HTTP {(int)status}"
        : MamClient.DescribeNoAnswer(ex);

    private const string StaleLinkError = "Download link is stale and could not be refreshed.";

    private const string NoLongerOnMamError = "MAM no longer has this torrent (it may have been deleted or merged).";

    /// <summary>
    /// Takes the selection out of the queue and records why on the Errors page; a restorable one keeps what
    /// **Retry download** needs to put it back.
    /// </summary>
    private async Task RemoveSelectionAsync(SelectedTorrentEntity selected, string errorText, bool restorable, CancellationToken cancellationToken)
    {
        selected.RemovedAt = DateTimeOffset.UtcNow;
        var restorePayload = restorable
            ? System.Text.Json.JsonSerializer.Serialize(new GrabberErrorRestorePayload
            {
                MamId = selected.MamId,
                DownloadLink = selected.DownloadLink,
                CostDecision = selected.CostDecision,
                Category = selected.Category,
                ClientName = selected.ClientName,
                SavePath = selected.SavePath,
                TagsJson = selected.TagsJson,
                GrabberName = selected.GrabberName,
                MetadataJson = selected.MetadataJson,
                NormalizedTitleKey = selected.NormalizedTitleKey,
            })
            : null;
        await ErrorLog.RecordAsync(
            dbContext,
            ErrorStage.Grabber,
            selected.MamId.ToString(),
            TorrentMetadataSerializer.Deserialize(selected.MetadataJson).Title,
            errorText,
            restorePayload,
            cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Whether qBittorrent or the library already has this torrent. A torrent qBittorrent has, in whatever category,
    /// is recorded if Fetchshelf did not know it, finished or not, so it shows on the Torrents page and can be linked
    /// once its category or save path matches a library.
    /// </summary>
    private async Task<DownloadOutcome?> CheckExistingAsync(
        SelectedTorrentEntity selected, Fetchshelf.Core.Metadata.TorrentMetadata metadata, string hash, CancellationToken cancellationToken)
    {
        var known = await dbContext.Torrents.AnyAsync(t => t.Id == hash, cancellationToken);
        foreach (var client in qbClients)
        {
            var match = await client.GetTorrentAsync(hash, cancellationToken);
            if (match is null)
            {
                continue;
            }

            if (!known)
            {
                CreateTorrentRecord(hash, metadata, match.State);
            }

            if (match.IsFinished)
            {
                selected.RemovedAt = DateTimeOffset.UtcNow;
                await dbContext.SaveChangesAsync(cancellationToken);
                return DownloadOutcome.AlreadyFinishedInClient;
            }

            selected.StartedAt = DateTimeOffset.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
            return DownloadOutcome.AlreadyDownloadingInClient;
        }

        if (known)
        {
            selected.RemovedAt = DateTimeOffset.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
            return DownloadOutcome.AlreadyLinked;
        }

        return null;
    }

    /// <summary>
    /// A selection that could not be downloaded for a reason the next run may not have, on the Errors page under its MAM
    /// id. It stays queued, so no restore is offered; starting it later clears the row. Recording it never stops the run.
    /// </summary>
    private async Task RecordFailureAsync(SelectedTorrentEntity selected, string name, string errorText, CancellationToken cancellationToken)
    {
        try
        {
            await ErrorLog.RecordAsync(
                dbContext, ErrorStage.Grabber, selected.MamId.ToString(), name, errorText, null, cancellationToken);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Could not record on the Errors page that {Torrent} failed: {Error}", name, ex.Message);
            dbContext.DiscardPendingChanges();
        }
    }

    private Task ClearGrabberErrorAsync(long mamId, CancellationToken cancellationToken) =>
        ErrorLog.ClearAsync(dbContext, ErrorStage.Grabber, mamId.ToString(), cancellationToken);

    /// <param name="hash">The torrent's info hash.</param>
    /// <param name="metadata">The torrent's metadata from MAM.</param>
    /// <param name="clientStatus">
    /// The torrent's state in qBittorrent when it already has it; null for a torrent just added, which hasn't finished.
    /// </param>
    private void CreateTorrentRecord(string hash, Fetchshelf.Core.Metadata.TorrentMetadata metadata, string? clientStatus = null) =>
        dbContext.Torrents.Add(new TorrentEntity
        {
            Id = hash,
            MamId = metadata.MamId,
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(metadata.Title),
            Title = metadata.Title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
            ClientStatus = clientStatus,
        });

    private async Task AddToQBittorrentAsync(
        SelectedTorrentEntity selected,
        Fetchshelf.Core.Metadata.TorrentMetadata metadata,
        string hash,
        byte[] torrentBytes,
        SelectedTorrentCost cost,
        bool wedgeUsed,
        CancellationToken cancellationToken)
    {
        var tags = selected.TagsJson is null
            ? []
            : System.Text.Json.JsonSerializer.Deserialize<List<string>>(selected.TagsJson) ?? [];

        var client = ClientFor(selected);
        if (selected.ClientName is { } wanted && !string.Equals(client.Options.Name, wanted, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "{Torrent} was selected for the qBittorrent named {Client}, which is no longer configured; it goes to the first, {First}",
                metadata.DisplayName(), wanted, client.Options.Name ?? "unnamed");
        }

        await client.AddTorrentAsync(
            torrentBytes, selected.Category ?? string.Empty, tags, options.AddTorrentsStopped, selected.SavePath, cancellationToken);

        // qBittorrent has it now, so it is recorded whatever the cancellation: the next run would find it there and
        // record it as already downloading, without the grab, its cost or its wedge.
        cancellationToken = CancellationToken.None;
        CreateTorrentRecord(hash, metadata);
        selected.StartedAt = DateTimeOffset.UtcNow;
        // Freeleech with the wedge, so it costs no ratio while it downloads either (SelectionQueue.InFlightBytesAsync).
        selected.StartedWithWedge = wedgeUsed;
        await ClearGrabberErrorAsync(selected.MamId, cancellationToken);

        await eventStore.AppendAsync(new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            TorrentId = hash,
            MamId = selected.MamId,
            Kind = EventKind.Grabbed,
            GrabberName = selected.GrabberName,
            Cost = cost.ToString(),
            WedgeUsed = wedgeUsed,
            ClientName = qbClients.Count > 1 ? client.Options.Name : null,
        }, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The qBittorrent a selection goes to: the one its `client` names, else the first. A name no longer configured (the
    /// config changed after it was selected) falls back to the first.
    /// </summary>
    private QBittorrentClient ClientFor(SelectedTorrentEntity selected) =>
        qbClients.FirstOrDefault(c => selected.ClientName is { } name && string.Equals(c.Options.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? qbClients[0];

    private static bool IsFreeNow(MamTorrentRecord? current) =>
        current is { } c && (c.IsVip || c.IsPersonalFreeleech || c.IsFree);
}

/// <summary>A torrent file could not be fetched for a reason that says nothing about the torrent; it stays queued.</summary>
public sealed class TorrentFileUnavailableException(string message, Exception innerException) : Exception(message, innerException);
