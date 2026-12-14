using System.Globalization;
using System.Text.RegularExpressions;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Web.Pages.Account;

/// <summary>One number Fetchshelf works out from the account, with the formula it came from in words.</summary>
/// <param name="Label">What the number is for: "Everything else", or an autograb with buffers of its own.</param>
/// <param name="Value">The number, as shown.</param>
/// <param name="Formula">How it was worked out.</param>
public sealed record DerivedNumber(string Label, string Value, string Formula);

/// <summary>One kind of snatch from MAM's snatch summary, as the page lists it.</summary>
public sealed record SnatchRow(string Key, string Label, long Count, string Size);

/// <summary>Why MAM calls are paused, until when, and what to do about it.</summary>
public sealed record PauseNotice(DateTimeOffset Until, string Reason, string Advice);

/// <summary>Everything the Account page and the Jobs page's strip show, from the last account read and the settings.</summary>
public sealed record AccountSummary
{
    /// <summary>The last account read, or null when nothing has been read since Fetchshelf started.</summary>
    public MamAccountSnapshot? Snapshot { get; init; }

    /// <summary>Where the account's snatch lists are on MAM; null without a read.</summary>
    public string? MamProfileUrl { get; init; }

    public IReadOnlyList<SnatchRow> Snatches { get; init; } = [];

    /// <summary>The snatch kinds that need attention and have any: hit-and-runs, unsatisfied ones not seeding, tracker errors.</summary>
    public IReadOnlyList<SnatchRow> Warnings { get; init; } = [];

    public DerivedNumber? RatioBudget { get; init; }

    /// <summary>The unsatisfied-snatch slots the Download job may still fill, for everything and per `unsat_buffer`.</summary>
    public IReadOnlyList<DerivedNumber> SelectionSlots { get; init; } = [];

    /// <summary>How many more each block with a `max_active_downloads` (every autograb) may queue.</summary>
    public IReadOnlyList<DerivedNumber> QueueRoom { get; init; } = [];

    public IReadOnlyList<DerivedNumber> Wedges { get; init; } = [];

    /// <summary>Selections waiting in the Queue.</summary>
    public int Queued { get; init; }

    /// <summary>How many of <see cref="Queued"/> the current numbers would let the Download job start.</summary>
    public int Startable { get; init; }

    /// <summary>What the current numbers would have the Download job do with each waiting selection, in queue order.</summary>
    public IReadOnlyList<QueueForecastEntry> Forecast { get; init; } = [];

    public DateTimeOffset? LastSuccessAt { get; init; }

    public PauseNotice? Pause { get; init; }

    public MamRefusal? LastRefusal { get; init; }

    /// <summary>Why the numbers Fetchshelf works out couldn't be, such as a queued selection that can't be read; null when they were.</summary>
    public string? DerivedError { get; init; }
}

/// <summary>Builds the <see cref="AccountSummary"/> without calling MAM: from what the jobs last read, the settings and the queue.</summary>
public sealed partial class AccountSummaryBuilder(
    MamClient mamClient,
    MamClientOptions mamOptions,
    FetchshelfSettings settings,
    ListCatalog listCatalog,
    SafetyBuffers safetyBuffers,
    FetchshelfDbContext dbContext,
    ILogger<AccountSummaryBuilder> logger)
{
    /// <summary>The kinds of snatch that need attention when there are any. Decided by key, so a reworded label doesn't silence one.</summary>
    public static readonly IReadOnlyList<string> AttentionKeys = ["inactHnr", "inactUnsat", "ite"];

    /// <summary>Everything the Account page shows.</summary>
    public async Task<AccountSummary> BuildAsync(CancellationToken cancellationToken = default)
    {
        var summary = BuildFromMam();
        if (summary.Snapshot?.State is not { } account)
        {
            return summary;
        }

        var snatches = account.SnatchKinds
            .Select(k => new SnatchRow(k.Key, CollapseSpaces(k.Name), k.Count, k.SizeBytes is { } size ? DownloadBudget.FormatBytes(size) : "-"))
            .ToList();
        summary = summary with
        {
            MamProfileUrl = $"{mamOptions.BaseUrl.TrimEnd('/')}/u/{account.Uid.ToString(CultureInfo.InvariantCulture)}",
            Snatches = snatches,
            Warnings = AttentionKeys.Select(key => snatches.FirstOrDefault(s => s.Key == key)).OfType<SnatchRow>().Where(s => s.Count > 0).ToList(),
        };

        return await WithDerivedAsync(summary, async () =>
        {
            var inFlight = await SelectionQueue.InFlightBytesAsync(dbContext, cancellationToken);
            var ratioBudgetBytes = DownloadBudget.ComputeRatioBudgetBytes(account.UploadedBytes, account.DownloadedBytes, inFlight, settings.MinRatio);
            var pending = await SelectionQueue.PendingAsync(dbContext, cancellationToken);
            var forecast = DownloadQueueForecast.Explain(
                ReadableQueue(pending), new DownloadRunBudget(account.UnsatLimit, account.UnsatCount, account.Wedges, ratioBudgetBytes), safetyBuffers);
            var startable = forecast.Count(e => e.Wait == QueueWait.Starts);
            return summary with
            {
                RatioBudget = DescribeRatioBudget(account, inFlight, ratioBudgetBytes),
                SelectionSlots = DescribeSelectionSlots(account),
                QueueRoom = await DescribeQueueRoomAsync(cancellationToken),
                Wedges = DescribeWedges(account),
                Queued = pending.Count,
                Startable = startable,
                Forecast = forecast,
            };
        });
    }

    /// <summary>
    /// What the next Download run would do with the waiting selection of <paramref name="mamId"/>, by the account as MAM
    /// last gave it and the queue ahead of it; nothing is asked of MAM. Null when no account read is at hand, when the
    /// torrent isn't waiting (the Download job may have started it already), or when the queue can't be read.
    /// </summary>
    public async Task<QueueForecastEntry?> ForecastAsync(long mamId, CancellationToken cancellationToken = default) =>
        (await ForecastQueueAsync(cancellationToken))?.FirstOrDefault(e => e.Torrent.MamId == mamId);

    /// <summary>
    /// What the next Download run would do with each waiting selection, in queue order, by the account as MAM last gave
    /// it; nothing is asked of MAM. Null when no account read is at hand or the queue can't be read.
    /// </summary>
    public async Task<IReadOnlyList<QueueForecastEntry>?> ForecastQueueAsync(CancellationToken cancellationToken = default)
    {
        if (mamClient.LastAccountState?.State is not { } account)
        {
            return null;
        }

        try
        {
            var inFlight = await SelectionQueue.InFlightBytesAsync(dbContext, cancellationToken);
            var ratioBudgetBytes = DownloadBudget.ComputeRatioBudgetBytes(account.UploadedBytes, account.DownloadedBytes, inFlight, settings.MinRatio);
            var pending = await SelectionQueue.PendingAsync(dbContext, cancellationToken);
            return DownloadQueueForecast.Explain(
                ReadableQueue(pending), new DownloadRunBudget(account.UnsatLimit, account.UnsatCount, account.Wedges, ratioBudgetBytes), safetyBuffers);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not work out what the Download job would start: {Error}", ex.Message);
            return null;
        }
    }

    /// <summary>What a page says after a Download of <paramref name="mamId"/>; null when the account doesn't say (no read yet).</summary>
    public async Task<DownloadForecast?> DownloadForecastAsync(long mamId, CancellationToken cancellationToken = default) =>
        await ForecastAsync(mamId, cancellationToken) is { } entry ? new DownloadForecast(WaitReason(entry)) : null;

    /// <summary>
    /// Why a selection waits, as the pages say it after a Download: "no unsatisfied-snatch slot is free (40 of 40 in
    /// use, unsat_buffer 10)". Null for one that would start.
    /// </summary>
    public string? WaitReason(QueueForecastEntry entry) => Queue.QueueWaitText.MessageReason(entry, settings.MinRatio);

    /// <summary>
    /// What the Jobs page's strip shows: the last read, the pause and the ratio budget. It leaves out the snatches, the
    /// slots and the queue, so a Jobs page load reads only the selections in flight.
    /// </summary>
    public async Task<AccountSummary> BuildStripAsync(CancellationToken cancellationToken = default)
    {
        var summary = BuildFromMam();
        if (summary.Snapshot?.State is not { } account)
        {
            return summary;
        }

        return await WithDerivedAsync(summary, async () =>
        {
            var inFlight = await SelectionQueue.InFlightBytesAsync(dbContext, cancellationToken);
            var ratioBudgetBytes = DownloadBudget.ComputeRatioBudgetBytes(account.UploadedBytes, account.DownloadedBytes, inFlight, settings.MinRatio);
            return summary with { RatioBudget = DescribeRatioBudget(account, inFlight, ratioBudgetBytes) };
        });
    }

    /// <summary>What <see cref="MamClient"/> knows, without calling MAM.</summary>
    private AccountSummary BuildFromMam() => new()
    {
        Snapshot = mamClient.LastAccountState,
        LastSuccessAt = mamClient.LastSuccessAt,
        Pause = DescribePause(mamClient.PausedUntil, mamClient.PauseReason),
        LastRefusal = mamClient.LastRefusal,
    };

    /// <summary>
    /// The summary with the numbers Fetchshelf works out from the queue. Those come from stored selections, and a row
    /// that can't be read must not take the page with it: the numbers are then left out and the page says why.
    /// </summary>
    private async Task<AccountSummary> WithDerivedAsync(AccountSummary summary, Func<Task<AccountSummary>> derive)
    {
        try
        {
            return await derive();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not work out the account's budgets from the queue: {Error}", ex.Message);
            return summary with { DerivedError = ex.Message };
        }
    }

    /// <summary>The queue as the forecast needs it. A selection whose cost or details can't be read is left out, as the Download job would fail it.</summary>
    private static IEnumerable<QueuedTorrent> ReadableQueue(IEnumerable<Data.Entities.SelectedTorrentEntity> pending)
    {
        foreach (var selection in pending)
        {
            if (!Enum.TryParse<SelectedTorrentCost>(selection.CostDecision, out var cost))
            {
                continue;
            }

            long size;
            try
            {
                size = TorrentMetadataSerializer.Deserialize(selection.MetadataJson).TotalSizeBytes;
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
            {
                continue;
            }

            yield return new QueuedTorrent(cost, size, selection.GrabberName, selection.MamId);
        }
    }

    private DerivedNumber DescribeRatioBudget(MamAccountState account, long inFlight, long budget)
    {
        var minRatio = settings.MinRatio.ToString(CultureInfo.InvariantCulture);
        var formula = $"uploaded {DownloadBudget.FormatBytes(account.UploadedBytes)} / min_ratio {minRatio} - downloaded "
            + $"{DownloadBudget.FormatBytes(account.DownloadedBytes)} - {DownloadBudget.FormatBytes(inFlight)} started but not finished";
        return budget == 0
            ? new DerivedNumber("Ratio budget", "0 B", $"The ratio is at or below min_ratio {minRatio}: {formula}")
            : new DerivedNumber("Ratio budget", DownloadBudget.FormatBytes(budget), formula);
    }

    /// <summary>A block with buffers or a cap of its own, and how its selections are told apart: by their grabber name.</summary>
    private sealed record OwnBudgets(string Label, string GrabberName, bool IsPrefix, int? UnsatBuffer, int? WedgeBuffer, int? MaxActiveDownloads, bool IsAutograb = false);

    /// <summary>
    /// Every block that can have buffers or a cap of its own. Only a named autograb can: the configuration requires the
    /// name, which is how its selections are told apart. A list's selections carry its job name, Follow's all
    /// start with "Follow: ", and Upgrade's are named after the job.
    /// </summary>
    private IEnumerable<OwnBudgets> BlocksWithOwnBudgets() =>
        settings.Autograb.Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .Select(a => new OwnBudgets($"Autograb {a.Name}", a.Name!, false, a.UnsatBuffer, a.WedgeBuffer, a.MaxActiveDownloads, IsAutograb: true))
            .Concat(listCatalog.Lists
                .Select(l => new OwnBudgets($"{l.ListType} list {l.JobName}", l.JobName, false, l.UnsatBuffer, l.WedgeBuffer, l.MaxActiveDownloads)))
            .Concat(settings.Follow is { } follow
                ? [new OwnBudgets("Follow", FollowRunner.GrabberPrefix, true, follow.UnsatBuffer, follow.WedgeBuffer, follow.MaxActiveDownloads)]
                : [])
            .Concat(settings.Upgrade is { } upgrade
                ? [new OwnBudgets("Upgrade", JobNames.Upgrade, false, upgrade.UnsatBuffer, upgrade.WedgeBuffer, upgrade.MaxActiveDownloads)]
                : []);

    /// <summary>
    /// The unsatisfied-snatch slots the Download job may still fill: for everything, and for each block with an
    /// `unsat_buffer` of its own. They limit when a torrent starts, not what is selected.
    /// </summary>
    private List<DerivedNumber> DescribeSelectionSlots(MamAccountState account)
    {
        var lines = new List<DerivedNumber> { Slots("Everything else", settings.UnsatBuffer) };
        lines.AddRange(BlocksWithOwnBudgets().Where(b => b.UnsatBuffer is not null).Select(b => Slots(b.Label, b.UnsatBuffer!.Value)));
        if (settings.Search.UnsatBuffer is { } searchBuffer)
        {
            lines.Add(Slots("Search page", searchBuffer));
        }

        return lines;

        DerivedNumber Slots(string label, int unsatBuffer) => new(
            label,
            SelectionBudget.FreeSlots(account.UnsatLimit, account.UnsatCount, unsatBuffer).ToString("N0", CultureInfo.InvariantCulture),
            SelectionBudget.ExplainFreeSlots(account.UnsatLimit, account.UnsatCount, unsatBuffer));
    }

    /// <summary>
    /// How many more each block may queue: its `max_active_downloads` less what it has waiting. Every autograb has one,
    /// 20 when it sets none; the unnamed autograbs share theirs. Read from the queue alone.
    /// </summary>
    private async Task<List<DerivedNumber>> DescribeQueueRoomAsync(CancellationToken cancellationToken)
    {
        var lines = new List<DerivedNumber>();
        foreach (var block in BlocksWithOwnBudgets().Where(b => b.MaxActiveDownloads is not null || b.IsAutograb))
        {
            var cap = block.MaxActiveDownloads ?? SelectionBudget.DefaultAutograbCap;
            var active = await SelectionQueue.ActiveForGrabberAsync(dbContext, block.GrabberName, block.IsPrefix, cancellationToken);
            lines.Add(Room(block.Label, cap, active, isDefault: block.MaxActiveDownloads is null));
        }

        if (settings.Autograb.Any(a => string.IsNullOrWhiteSpace(a.Name)))
        {
            var active = await SelectionQueue.ActiveForUnnamedAutograbsAsync(dbContext, cancellationToken);
            lines.Add(Room("Autograbs without a name", SelectionBudget.DefaultAutograbCap, active, isDefault: true));
        }

        return lines;

        static DerivedNumber Room(string label, int cap, int active, bool isDefault) => new(
            label,
            SelectionBudget.Compute(cap, active).ToString("N0", CultureInfo.InvariantCulture),
            SelectionBudget.Explain(cap, active, isDefault));
    }

    private List<DerivedNumber> DescribeWedges(MamAccountState account)
    {
        var lines = new List<DerivedNumber> { Wedges("Everything else", settings.WedgeBuffer) };
        lines.AddRange(BlocksWithOwnBudgets().Where(b => b.WedgeBuffer is not null).Select(b => Wedges(b.Label, b.WedgeBuffer!.Value)));
        if (settings.Search.WedgeBuffer is { } searchBuffer)
        {
            lines.Add(Wedges("Search page", searchBuffer));
        }

        return lines;

        DerivedNumber Wedges(string label, int buffer) => new(
            label,
            Math.Max(0, account.Wedges - buffer).ToString("N0", CultureInfo.InvariantCulture),
            $"{account.Wedges} wedges - wedge_buffer {buffer}");
    }

    private static PauseNotice? DescribePause(DateTimeOffset? until, MamPauseReason? reason) => (until, reason) switch
    {
        ({ } at, MamPauseReason.Forbidden) => new PauseNotice(
            at,
            "MAM refused mam_id (HTTP 403).",
            "The mam_id may have been invalidated or be locked to a different IP address, or the account may be blocked. "
                + "Fix mam_id in config.toml and restart Fetchshelf to resume sooner."),
        ({ } at, MamPauseReason.RateLimited) => new PauseNotice(
            at,
            "MAM asked Fetchshelf to slow down (HTTP 429).",
            "Calls resume by themselves when the pause ends."),
        _ => null,
    };

    /// <summary>MAM's labels sometimes hold runs of spaces ("Seeding -  Uploads").</summary>
    public static string CollapseSpaces(string label) => Spaces().Replace(label.Trim(), " ");

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();
}
