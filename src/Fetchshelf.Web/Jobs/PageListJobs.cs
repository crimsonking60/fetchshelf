using Fetchshelf.Core.Jobs;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Hosting;

namespace Fetchshelf.Web.Jobs;

/// <summary>
/// The jobs of the lists set on the Lists page, which come, change and go while Fetchshelf runs: each <see cref="ListCatalog.Changed"/>
/// registers a new list's job, renames a renamed list's, gives a changed list's job its new settings, removes a removed
/// list's, and keeps each one's timer. The lists in config.toml are registered and timed at start-up, as every other job.
/// </summary>
/// <param name="firstStartupDelay">How long after start the first of these lists that is due runs; the others follow a stagger apart.</param>
public sealed class PageListJobs(
    ListCatalog catalog, IJobRegistry jobRegistry, IServiceProvider services, FetchshelfSettings settings, TimeProvider timeProvider,
    ILogger<PageListJobs> logger, TimeSpan firstStartupDelay) : IHostedService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Registered> _registered = new(StringComparer.Ordinal);
    private CancellationTokenSource _stopping = new();
    private bool _started;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _started = true;
            _stopping = new CancellationTokenSource();
        }

        catalog.Changed += Sync;
        Sync(startup: true);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        catalog.Changed -= Sync;
        lock (_gate)
        {
            _started = false;
            _stopping.Cancel();
        }

        return Task.CompletedTask;
    }

    private void Sync() => Sync(startup: false);

    private void Sync(bool startup)
    {
        lock (_gate)
        {
            if (!_started)
            {
                return;
            }

            var lists = catalog.Lists.Where(list => list.FromPage).ToList();
            var listIds = lists.Select(list => list.ListId).ToHashSet(StringComparer.Ordinal);
            foreach (var (listId, gone) in _registered.Where(entry => !listIds.Contains(entry.Key)).ToList())
            {
                gone.Timer?.Cancel();
                jobRegistry.Unregister(gone.JobName);
                _registered.Remove(listId);
                logger.LogInformation("The list {List} was removed on the Lists page; its job is gone", gone.JobName);
            }

            var position = 0;
            foreach (var list in lists)
            {
                try
                {
                    SyncOne(list, startup, ref position);
                }
                catch (InvalidOperationException ex)
                {
                    // Such as two lists that swapped names: each is right again after the next restart.
                    logger.LogWarning(ex, "The job of the list {List} could not be updated: {Error}", list.JobName, ex.Message);
                }
            }
        }
    }

    /// <summary>Registers or updates one list's job and its timer.</summary>
    private void SyncOne(ListDefinition list, bool startup, ref int position)
    {
        var job = FetchshelfJobs.ListJob(services, settings, list);
        var interval = TimeSpan.FromMinutes(list.SearchInterval ?? settings.SearchInterval);
        _registered.TryGetValue(list.ListId, out var known);
        if (known is null)
        {
            jobRegistry.Register(list.JobName, job.RunAsync, job.Description, job.DryRunAsync);
        }
        else
        {
            if (known.JobName != list.JobName)
            {
                jobRegistry.Rename(known.JobName, list.JobName);
            }

            jobRegistry.Replace(list.JobName, job.RunAsync, job.Description, job.DryRunAsync);
        }

        // The timer starts again when the job is new, renamed or runs at another interval; otherwise it keeps its rhythm.
        var timer = known?.Timer;
        if (known is null || known.JobName != list.JobName || known.Interval != interval)
        {
            timer?.Cancel();
            timer = null;
            if (interval > TimeSpan.Zero)
            {
                timer = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                var delay = startup ? firstStartupDelay + (JobServices.StartupStagger * position++) : JobServices.StartupStagger;
                _ = IntervalJobScheduler.RunAsync(
                    jobRegistry, list.JobName, interval, delay, timeProvider, timer.Token,
                    startup ? JobTrigger.Startup : JobTrigger.Schedule);
            }
            else
            {
                jobRegistry.SetNextScheduledRun(list.JobName, null);
            }
        }

        _registered[list.ListId] = new Registered(list.JobName, interval, timer);
    }

    private sealed record Registered(string JobName, TimeSpan Interval, CancellationTokenSource? Timer);
}
