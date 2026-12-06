using Fetchshelf.Core.Jobs;
using Microsoft.Extensions.Hosting;

namespace Fetchshelf.Web.Jobs;

/// <summary>
/// Triggers a registered job on its configured interval. An interval of 0 means the job only runs when
/// triggered from the UI. On-demand triggering (the Jobs page's "Run now") calls
/// <see cref="IJobRegistry.TriggerAsync"/> directly and needs no part of this class.
/// </summary>
/// <param name="jobRegistry">The registry the job is registered in, with its last run already loaded.</param>
/// <param name="jobName">The job to trigger.</param>
/// <param name="interval">How long after one run ends the next one starts.</param>
/// <param name="startupDelay">
/// How long after start a job that is due, or has never run, first runs. Each job gets its own, so they start one
/// after another. See <see cref="FirstRunPlanner"/>.
/// </param>
/// <param name="timeProvider">The clock; the system clock if null.</param>
public sealed class IntervalJobScheduler(
    IJobRegistry jobRegistry, string jobName, TimeSpan interval, TimeSpan startupDelay, TimeProvider? timeProvider = null) : BackgroundService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        RunAsync(jobRegistry, jobName, interval, startupDelay, _timeProvider, stoppingToken);

    /// <summary>
    /// Triggers <paramref name="jobName"/> every <paramref name="interval"/> until <paramref name="stoppingToken"/> is
    /// cancelled, its first run planned from its last one as <see cref="FirstRunPlanner"/> does. Also used for jobs that
    /// come and go while Fetchshelf runs, such as lists set on the Lists page, whose soon first run isn't a start-up's:
    /// <paramref name="soonTrigger"/> says what it is recorded as.
    /// </summary>
    public static async Task RunAsync(
        IJobRegistry jobRegistry, string jobName, TimeSpan interval, TimeSpan startupDelay, TimeProvider timeProvider, CancellationToken stoppingToken,
        JobTrigger soonTrigger = JobTrigger.Startup)
    {
        if (interval <= TimeSpan.Zero)
        {
            return;
        }

        var first = FirstRunPlanner.Plan(timeProvider.GetUtcNow(), jobRegistry.Get(jobName)?.LastRun, interval, startupDelay);
        var nextRun = first.At;
        var trigger = first.IsStartup ? soonTrigger : JobTrigger.Schedule;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                jobRegistry.SetNextScheduledRun(jobName, nextRun);
                var delay = nextRun - timeProvider.GetUtcNow();
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, timeProvider, stoppingToken);
                }

                await jobRegistry.TriggerAsync(jobName, trigger, stoppingToken);
                trigger = JobTrigger.Schedule;
                nextRun = timeProvider.GetUtcNow() + interval;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
