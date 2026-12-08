using Fetchshelf.Clients.Mam;
using Fetchshelf.Clients.QBittorrent;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Configuration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Unsatisfied;

/// <summary>
/// The Unsatisfied burndown: MAM's own count of unsatisfied torrents, as last read, going forward hour by hour until it
/// gets to 0, less what qBittorrent's numbers say is satisfied, or past its period, since
/// (<see cref="UnsatisfiedBurndown.ProjectFromReported"/>). Only with a `[seeding]` section.
/// </summary>
public class IndexModel(
    FetchshelfDbContext dbContext, FetchshelfSettings settings, IReadOnlyList<QBittorrentClient> qbittorrentClients, MamClient mamClient,
    TimeProvider timeProvider) : PageModel
{
    /// <summary>The projection, from when MAM was read; empty when MAM's count or qBittorrent couldn't be read.</summary>
    public IReadOnlyList<BurndownRow> Rows { get; private set; } = [];

    public SeedingEstimateView Estimate { get; private set; } = null!;

    /// <summary>When the Seeding job last estimated a torrent; null when it hasn't yet.</summary>
    public DateTimeOffset? CheckedAt { get; private set; }

    /// <summary>MAM's own count of unsatisfied torrents, with when it was read; null before the first read.</summary>
    public (long Count, DateTimeOffset ReadAt)? MamReported { get; private set; }

    /// <summary>Why qBittorrent couldn't be read, leaving the projection out; null when it was.</summary>
    public string? QBittorrentError { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (settings.Seeding is not { } seeding)
        {
            return NotFound();
        }

        var now = timeProvider.GetUtcNow();
        var requirement = seeding.Requirement;
        Estimate = await SeedingEstimateView.LoadAsync(dbContext, mamClient.LastAccountState?.State, cancellationToken);
        CheckedAt = await dbContext.Torrents.AsNoTracking()
            .Where(t => t.SeedingCheckedAt != null)
            .Select(t => t.SeedingCheckedAt)
            .ToListAsync(cancellationToken) is { Count: > 0 } checkedTimes ? checkedTimes.Max() : null;

        if (mamClient.LastAccountState is not { } account)
        {
            return Page();
        }

        MamReported = (account.State.UnsatCount, account.FetchedAt);
        if (await MamTorrentsAsync(now, requirement, cancellationToken) is { } mamTorrents)
        {
            Rows = UnsatisfiedBurndown.ProjectFromReported(account.State.UnsatCount, account.FetchedAt, mamTorrents, requirement);
        }

        return Page();
    }

    /// <summary>
    /// Every finished torrent in qBittorrent with MAM as its tracker, satisfied ones included, estimated from qBittorrent's
    /// numbers now; null, with
    /// <see cref="QBittorrentError"/> set, when a qBittorrent can't be read.
    /// </summary>
    private async Task<List<SeedingSnapshot>?> MamTorrentsAsync(DateTimeOffset now, SeedingRequirement requirement, CancellationToken cancellationToken)
    {
        var torrents = new Dictionary<string, QBittorrentTorrent>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var client in qbittorrentClients)
            {
                foreach (var torrent in await client.ListTorrentsAsync(cancellationToken))
                {
                    torrents.TryAdd(torrent.Hash, torrent);
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
            && !cancellationToken.IsCancellationRequested)
        {
            QBittorrentError = ex.Message;
            return null;
        }

        return torrents.Values
            .Where(t => t.IsMam && t.IsFinished)
            .Select(t =>
            {
                var seeded = TimeSpan.FromSeconds(t.SeedingTime);
                var since = DateTimeOffset.FromUnixTimeSeconds(t.AddedOn);
                var estimate = SeedingEstimator.Estimate(seeded, since, SeedingEstimator.IsSeeding(t.State), previous: null, now, requirement);
                return new SeedingSnapshot(estimate.State, seeded, since, now);
            })
            .ToList();
    }

    /// <summary>"2 satisfied, 1 past the period", for a count lower than the hour before.</summary>
    public static string Change(BurndownRow row) => string.Join(", ", new[]
    {
        row.Satisfied == 0 ? null : $"{row.Satisfied} satisfied",
        row.PastThePeriod == 0 ? null : $"{row.PastThePeriod} past the period",
        row.Unexplained == 0 ? null : $"{row.Unexplained} that qBittorrent's numbers don't explain, past the period by now at the latest",
    }.OfType<string>());
}
