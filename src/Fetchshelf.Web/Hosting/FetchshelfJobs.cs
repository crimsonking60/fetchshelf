using Fetchshelf.Clients.Mam;
using Fetchshelf.Clients.QBittorrent;
using Fetchshelf.Core.Jobs;
using Fetchshelf.Core.Notifications;
using Fetchshelf.Data;
using Fetchshelf.Data.Account;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.MamCalls;
using Fetchshelf.Data.Notifications;
using Fetchshelf.Data.Opds;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Web.Jobs;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Hosting;

/// <summary>
/// The jobs Fetchshelf runs, registered by name in <see cref="IJobRegistry"/>, and which jobs start which: Link starts
/// Clean, and a run that selects something starts Download. The names are <see cref="JobNames"/> and
/// <see cref="AutoDownloaderJobNames"/>; <see cref="JobServices"/> schedules them.
/// </summary>
public static class FetchshelfJobs
{
    public static void RegisterOrganizerJobs(IServiceProvider services, FetchshelfSettings settings, string dataFilePath, string? backupFolder)
    {
        var jobRegistry = services.GetRequiredService<IJobRegistry>();
        var scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        var qbittorrentFactory = services.GetRequiredService<QBittorrentClientFactory>();

        jobRegistry.Register(JobNames.Link, async ct =>
        {
            using var scope = scopeFactory.CreateScope();
            var linkRunner = scope.ServiceProvider.GetRequiredService<LinkRunner>();
            var total = new LinkRunSummary(0, 0);
            foreach (var (connection, client) in QBittorrentConnections.Build(settings, qbittorrentFactory))
            {
                var summary = await linkRunner.RunAsync(connection, client, ct);
                total = new LinkRunSummary(
                    total.Linked + summary.Linked, total.Failed + summary.Failed,
                    total.WaitingForLookup + summary.WaitingForLookup, total.WaitingForMam + summary.WaitingForMam);
            }

            var covers = settings.CoversPerRun > 0 ? await scope.ServiceProvider.GetRequiredService<CoverWriter>().RunAsync(ct) : null;
            var lookups = settings.MetadataLookups > 0 ? await scope.ServiceProvider.GetRequiredService<BookLookupWriter>().RunAsync(ct) : null;

            // Clean is a run of its own, so cancelling this one doesn't cancel it; this run only stops waiting for it.
            await jobRegistry.TriggerAsync(JobNames.Clean, JobTrigger.Chained).WaitAsync(ct);

            return JobOutcomes.Link(total, covers, lookups);
        }, "Moves finished downloads from qBittorrent into your library folders.");

        jobRegistry.Register(JobNames.LibraryCheck, async ct =>
        {
            using var scope = scopeFactory.CreateScope();
            return JobOutcomes.LibraryCheck(await scope.ServiceProvider.GetRequiredService<LibraryChecker>()
                .RunAsync(QBittorrentConnections.Build(settings, qbittorrentFactory), ct));
        }, "Compares the library folders with Fetchshelf's records: folders no book points at, and books whose folder or files are gone.");

        jobRegistry.Register(JobNames.Clean, async ct =>
        {
            using var scope = scopeFactory.CreateScope();
            var cleaner = scope.ServiceProvider.GetRequiredService<Cleaner>();
            var summary = await cleaner.RunAsync(QBittorrentConnections.Build(settings, qbittorrentFactory), ct);

            // Once a week: the cached covers of books that have left the library.
            var linkedIds = await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().Torrents
                .Where(t => t.LibraryPath != null).Select(t => t.Id).ToListAsync(ct);
            var prunedCovers = scope.ServiceProvider.GetRequiredService<OpdsCoverCache>()
                .PruneIfDue(linkedIds, scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow());
            return JobOutcomes.Clean(summary, prunedCovers);
        }, "Retires superseded duplicate torrents once a newer copy is linked, and once a week removes the cached covers of books no longer in the library.");

        if (settings.Audiobookshelf is not null)
        {
            jobRegistry.Register(JobNames.Audiobookshelf, async ct =>
            {
                using var scope = scopeFactory.CreateScope();
                var matcher = scope.ServiceProvider.GetRequiredService<AbsMatcher>();
                var matched = await matcher.RunAsync(ct);
                // Then the shelves kept in Audiobookshelf, with the books matched so far.
                var collections = await scope.ServiceProvider.GetRequiredService<AbsCollectionSync>().RunAsync(ct);
                return JobOutcomes.Audiobookshelf(matched, collections);
            }, "Matches linked torrents to their Audiobookshelf library item, and keeps the shelves marked Show in Audiobookshelf as collections there.");
        }

        if (settings.Seeding is not null)
        {
            jobRegistry.Register(JobNames.Seeding, async ct =>
            {
                using var scope = scopeFactory.CreateScope();
                var seeding = scope.ServiceProvider.GetRequiredService<SeedingRunner>();
                return JobOutcomes.Seeding(await seeding.RunAsync(QBittorrentConnections.Build(settings, qbittorrentFactory), ct));
            }, "Estimates from qBittorrent's seeding time which torrents still need seeding to satisfy MAM.");
        }

        if (settings.ReadStatusFromHardcover)
        {
            jobRegistry.Register(JobNames.HardcoverRead, async ct =>
            {
                using var scope = scopeFactory.CreateScope();
                return JobOutcomes.HardcoverRead(await scope.ServiceProvider.GetRequiredService<Fetchshelf.Data.Catalog.HardcoverReadRunner>().RunAsync(ct));
            }, "Marks the books on your Hardcover Read status as read. It only marks books, and changes nothing on Hardcover.");
        }

        if (settings.Backup is { } backupSettings && backupFolder is not null)
        {
            var timeProvider = services.GetRequiredService<TimeProvider>();
            jobRegistry.Register(JobNames.Backup, ct => Task.Run(
                () => (JobOutcome?)JobOutcomes.Backup(DatabaseBackup.RunScheduled(dataFilePath, backupFolder, backupSettings.Keep, timeProvider.GetUtcNow())), ct),
                "Copies the database into the [backup] folder while Fetchshelf runs, and keeps the newest ones.");
        }
    }

    public static void RegisterAutoDownloaderJobs(IServiceProvider services, FetchshelfSettings settings)
    {
        var jobRegistry = services.GetRequiredService<IJobRegistry>();
        var scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        var ignoreTorrents = settings.IgnoreTorrents.Select(long.Parse).ToList();

        for (var i = 0; i < settings.Autograb.Count; i++)
        {
            var entry = settings.Autograb[i];
            var jobName = AutoDownloaderJobNames.Autograb(entry, i);
            RegisterSelecting(jobRegistry, scopeFactory, settings, jobName, entry.DryRun, async (scope, dryRun, ct) =>
            {
                var summary = await scope.ServiceProvider.GetRequiredService<AutograbberRunner>()
                    .RunAsync(entry, ignoreTorrents, ct, dryRun);
                return (summary.SelectedForDownload, () => JobOutcomes.Autograb(summary));
            }, "Searches MAM for new matches and queues them for download.");
        }

        // The lists in config.toml; those set on the Lists page are registered by PageListJobs, which follows them as they change.
        foreach (var list in ListDefinition.AllOf(settings))
        {
            var job = ListJob(services, settings, list);
            jobRegistry.Register(list.JobName, job.RunAsync, job.Description, job.DryRunAsync);
        }

        if (settings.Follow is { } follow)
        {
            RegisterSelecting(jobRegistry, scopeFactory, settings, JobNames.Follow, follow.DryRun, async (scope, dryRun, ct) =>
            {
                var summary = await scope.ServiceProvider.GetRequiredService<FollowRunner>().RunAsync(ignoreTorrents, ct, dryRun);
                return (summary.SelectedForDownload, () => JobOutcomes.Follow(summary));
            }, "Searches MAM for the followed series and authors, and selects or lists the books the library is missing.");
        }

        if (settings.Upgrade is not null)
        {
            RegisterSelecting(jobRegistry, scopeFactory, settings, JobNames.Upgrade, settings.Upgrade.DryRun, async (scope, dryRun, ct) =>
            {
                var summary = await scope.ServiceProvider.GetRequiredService<UpgradeRunner>().RunAsync(ignoreTorrents, ct, dryRun);
                return (summary.SelectedForDownload, () => JobOutcomes.Upgrade(summary));
            }, "Searches MAM for better formats of books in the library, such as m4b for an mp3 copy, and selects them when a grab block's cost allows.");
        }

        if (settings.Bonus is not null)
        {
            jobRegistry.Register(JobNames.Bonus, async ct =>
            {
                using var scope = scopeFactory.CreateScope();
                var summary = await scope.ServiceProvider.GetRequiredService<BonusRunner>().RunAsync(ct);
                return JobOutcomes.Bonus(summary);
            }, "Spends bonus points as the [bonus] section says: a wedge when one is due, a VIP top-up, then upload credit, keeping keep_points back.");
        }

        var budgetSpent = services.GetRequiredService<BudgetSpentWatcher>();
        jobRegistry.Register(JobNames.Download, async ct =>
        {
            using var scope = scopeFactory.CreateScope();
            var downloadRunner = scope.ServiceProvider.GetRequiredService<DownloadRunner>();
            var summary = await downloadRunner.RunAsync(ct);

            // Told once when selections start waiting for budget, not on every run they keep waiting. A run MAM stopped
            // didn't try them all, so it says nothing about how many wait.
            if (!summary.StoppedByMam)
            {
                await budgetSpent.CheckAsync(summary.LeftQueued, summary.LimitedBy);
            }

            return JobOutcomes.Download(summary);
        }, "Sends queued, selected torrents to qBittorrent.");
    }

    /// <summary>
    /// What a list's job does with what it finds, for its description: queued for download, or, in follow mode, listed on
    /// the list's page.
    /// </summary>
    private static string ListOutcome(ListDefinition list, string what) =>
        list.Followed ? $"lists {what} on the list's page, to download by hand" : $"queues {what} for download";

    /// <summary>A list's job: what it runs, its description and its dry run, for a list from the file or the Lists page.</summary>
    public static SelectingJob ListJob(IServiceProvider services, FetchshelfSettings settings, ListDefinition list)
    {
        var jobRegistry = services.GetRequiredService<IJobRegistry>();
        var scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        var ignoreTorrents = settings.IgnoreTorrents.Select(long.Parse).ToList();
        var (source, description) = list.Entry switch
        {
            HardcoverListEntry entry => (
                (Func<IServiceScope, IListBookSource>)(scope => new HardcoverListSource(scope.ServiceProvider.GetRequiredService<HardcoverBookSource>(), entry)),
                $"Searches MAM for the books on a Hardcover shelf or list and {ListOutcome(list, "them")}."),
            FileListEntry entry => (
                scope => new FileListSource(entry, scope.ServiceProvider.GetRequiredService<ILogger<FileListSource>>()),
                $"Searches MAM for the books in a list file and {ListOutcome(list, "them")}."),
            BookmarksListEntry => (
                scope => new MamBookmarksSource(
                    scope.ServiceProvider.GetRequiredService<MamClient>(), scope.ServiceProvider.GetRequiredService<MamAccessGate>(),
                    list.DisplayName, logger: scope.ServiceProvider.GetRequiredService<ILogger<MamBookmarksSource>>()),
                $"Reads the torrents bookmarked on MAM and {ListOutcome(list, "those its grab blocks take")}."),
            _ => throw new ArgumentException($"The list '{list.DisplayName}' has no block to read its books with.", nameof(list)),
        };

        return Selecting(jobRegistry, scopeFactory, settings, list.DryRun, async (scope, dryRun, ct) =>
        {
            var summary = await scope.ServiceProvider.GetRequiredService<ListImporter>()
                .RunAsync(list, source(scope), ignoreTorrents, ct, dryRun);
            return (summary.SelectedForDownload, () => JobOutcomes.List(summary));
        }, list.FromPage ? $"{description} Set on the Lists page." : description);
    }

    /// <summary>
    /// Registers a job that selects torrents: an autograb, a list, Follow or Upgrade. <paramref name="run"/> runs
    /// it in a scope of its own, as a dry run when told to, and returns how many it selected for download and its outcome.
    /// Each run's outcome lists what <see cref="SelectionRunner"/> selected, or would have, and turned down. A real run that
    /// selected something starts a Download run when `download_after_selection` is on. A block configured with
    /// `dry_run = true` dry-runs every time, so it gets no separate dry run.
    /// </summary>
    private static void RegisterSelecting(
        IJobRegistry jobRegistry, IServiceScopeFactory scopeFactory, FetchshelfSettings settings, string jobName, bool configuredDryRun,
        Func<IServiceScope, bool?, CancellationToken, Task<(int SelectedForDownload, Func<JobOutcome> Outcome)>> run, string description)
    {
        var job = Selecting(jobRegistry, scopeFactory, settings, configuredDryRun, run, description);
        jobRegistry.Register(jobName, job.RunAsync, job.Description, job.DryRunAsync);
    }

    private static SelectingJob Selecting(
        IJobRegistry jobRegistry, IServiceScopeFactory scopeFactory, FetchshelfSettings settings, bool configuredDryRun,
        Func<IServiceScope, bool?, CancellationToken, Task<(int SelectedForDownload, Func<JobOutcome> Outcome)>> run, string description)
    {
        async Task<JobOutcome?> RunAsync(bool? dryRun, CancellationToken ct)
        {
            using var scope = scopeFactory.CreateScope();
            var (selectedForDownload, outcome) = await run(scope, dryRun, ct);
            if (selectedForDownload > 0 && settings.DownloadAfterSelection)
            {
                await jobRegistry.TriggerOrQueueAsync(JobNames.Download, JobTrigger.Chained).WaitAsync(ct);
            }

            var details = scope.ServiceProvider.GetRequiredService<SelectionRunner>().Details;
            try
            {
                return outcome() with { Details = details };
            }
            catch (JobCompletedWithErrorsException ex)
            {
                throw new JobCompletedWithErrorsException(ex.Message, ex.Counts, details);
            }
        }

        return new SelectingJob(
            ct => RunAsync(null, ct),
            configuredDryRun ? $"{description} dry_run is set, so every run is a dry run." : description,
            configuredDryRun ? null : ct => RunAsync(true, ct));
    }

    /// <summary>
    /// Hands every account read to <see cref="AccountSnapshotRecorder"/>, which keeps the day's snapshot. The handler runs
    /// on the thread of the MAM call, so it only hands the read over.
    /// </summary>
    public static void ConnectAccountSnapshots(IServiceProvider services)
    {
        var recorder = services.GetRequiredService<AccountSnapshotRecorder>();
        services.GetRequiredService<MamClient>().AccountStateRead += (previous, current) => recorder.Enqueue(current);
    }

    /// <summary>
    /// Hands every call made to MAM to <see cref="MamCallRecorder"/>, naming who held the MAM gate at the time. The handler
    /// runs on the thread of the MAM call, so it only hands the call over.
    /// </summary>
    public static void ConnectMamCalls(IServiceProvider services)
    {
        var recorder = services.GetRequiredService<MamCallRecorder>();
        var gate = services.GetRequiredService<MamAccessGate>();
        services.GetRequiredService<MamClient>().CallCompleted += call => recorder.Enqueue(call, gate.Owner);
    }

    /// <summary>
    /// Connects what MAM answers to notifications: a refused `mam_id`, a rate limit, and each account read, which is checked
    /// for a new hit-and-run. The handlers run on the thread of the MAM call, so each only hands something over: a
    /// notification to the queue, an account read to <see cref="HitAndRunWatcher"/>'s background check.
    /// </summary>
    public static void ConnectMamNotifications(IServiceProvider services)
    {
        var notifier = services.GetRequiredService<Notifier>();
        var mam = services.GetRequiredService<MamClient>();
        var throttle = new NotificationThrottle();
        mam.Refused += refusal =>
        {
            // A 403 is raised once per pause. A 406 pauses nothing and comes with every call, and a 429 may come every minute,
            // so those are told at most once in a while.
            var (key, interval, notification) = refusal.Kind switch
            {
                MamRefusalKind.Forbidden => ("mam_refused.403", TimeSpan.FromMinutes(30), AccountNotificationRules.MamRefused(refusal.At, refusal.PausedUntil ?? refusal.At)),
                MamRefusalKind.Blocked => ("mam_refused.406", TimeSpan.FromMinutes(30), AccountNotificationRules.MamBlocked(refusal.At)),
                _ => ("rate_limited", TimeSpan.FromHours(1), AccountNotificationRules.RateLimited(refusal.At)),
            };
            if (throttle.Allow(key, interval, refusal.At))
            {
                notifier.Publish(notification);
            }
        };

        var hitAndRuns = services.GetRequiredService<HitAndRunWatcher>();
        mam.AccountStateRead += (previous, current) => hitAndRuns.Enqueue(current.State);
    }
}

/// <summary>A job that selects torrents, ready to register: its run, description and dry run (null when it has none).</summary>
public sealed record SelectingJob(
    Func<CancellationToken, Task<JobOutcome?>> RunAsync, string Description, Func<CancellationToken, Task<JobOutcome?>>? DryRunAsync);
