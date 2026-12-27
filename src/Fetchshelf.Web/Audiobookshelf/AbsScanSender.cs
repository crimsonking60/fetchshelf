using System.Net;
using Fetchshelf.Clients.Abs;
using Fetchshelf.Data.Organizer;
using Microsoft.Extensions.Hosting;

namespace Fetchshelf.Web.Audiobookshelf;

/// <summary>
/// Asks Audiobookshelf to scan the libraries whose folders changed (`[audiobookshelf] scan_library`), for libraries on a
/// network share, where Audiobookshelf's folder watcher sees nothing. It waits until no folder has changed for
/// <see cref="QuietFor"/>, so a run's links share one scan per library. Audiobookshelf being unreachable, or refusing a
/// token that isn't an admin's, is only logged: the changes it was told of are dropped, and the next change asks again.
/// </summary>
public sealed class AbsScanSender(
    AbsScanQueue queue, AbsClient absClient, AbsMatcherOptions options, TimeProvider timeProvider, ILogger<AbsScanSender> logger)
    : BackgroundService
{
    /// <summary>How long no folder may change before the scans are asked for.</summary>
    public static readonly TimeSpan QuietFor = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await queue.WaitAsync(stoppingToken);
                await WaitForQuietAsync(stoppingToken);
                await ScanAsync(queue.Take(), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Fetchshelf is stopping; changes not yet scanned for are left to Audiobookshelf's own schedule.
        }
    }

    /// <summary>Returns once <see cref="QuietFor"/> has passed since the latest folder was added.</summary>
    public async Task WaitForQuietAsync(CancellationToken cancellationToken)
    {
        while (queue.LastAddedAt is { } last && last + QuietFor - timeProvider.GetUtcNow() is var wait && wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, timeProvider, cancellationToken);
        }
    }

    /// <summary>Asks for one scan of each Audiobookshelf library holding one of <paramref name="paths"/>; returns how many were asked for.</summary>
    public async Task<int> ScanAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (paths.Count == 0)
        {
            return 0;
        }

        IReadOnlyList<AbsLibrary> libraries;
        try
        {
            libraries = await absClient.ListLibrariesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
            && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Could not ask Audiobookshelf to scan for {Count} changed folders: {Error}", paths.Count, ex.Message);
            return 0;
        }

        var changes = new Dictionary<string, (AbsLibrary Library, int Count)>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var (absPath, holding) = AbsLibraryFolders.Holding(libraries, options.FetchshelfToAbsPaths, path);
            if (holding.Count == 0)
            {
                // A library Audiobookshelf doesn't show, such as ebooks kept out of it.
                logger.LogDebug("No Audiobookshelf library has a folder holding {AbsPath}; no scan for it", absPath);
            }

            foreach (var library in holding)
            {
                changes[library.Id] = changes.TryGetValue(library.Id, out var seen) ? seen with { Count = seen.Count + 1 } : (library, 1);
            }
        }

        var asked = 0;
        foreach (var (library, count) in changes.Values)
        {
            try
            {
                await absClient.ScanLibraryAsync(library.Id, cancellationToken);
                asked++;
                logger.LogInformation(
                    "Asked Audiobookshelf to scan the library {Library}, for {Count} changed {Folders}",
                    library.Name, count, count == 1 ? "folder" : "folders");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
            {
                logger.LogWarning(
                    "Audiobookshelf refused to scan the library {Library}: a scan needs the token of an admin user. Use an admin "
                    + "user's token in [audiobookshelf], or turn scan_library off", library.Name);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Could not ask Audiobookshelf to scan the library {Library}: {Error}", library.Name, ex.Message);
            }
        }

        return asked;
    }
}
