using Fetchshelf.Clients.Hardcover;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>Where the authors and series followed on Hardcover come from: the token's user, through <see cref="HardcoverClient"/>.</summary>
public interface IHardcoverFollowSource
{
    Task<IReadOnlyList<HardcoverFollow>> GetFollowedAsync(CancellationToken cancellationToken = default);
}

/// <summary>The token's user's follows, read from Hardcover: who the user is, then what they follow.</summary>
public sealed class HardcoverFollowSource(HardcoverClient client) : IHardcoverFollowSource
{
    public async Task<IReadOnlyList<HardcoverFollow>> GetFollowedAsync(CancellationToken cancellationToken = default)
    {
        var me = await client.GetMeAsync(cancellationToken);
        return await client.GetFollowedAsync(me.Id, cancellationToken);
    }
}

/// <summary>What one sync with Hardcover's follows did.</summary>
/// <param name="Read">Authors and series read from Hardcover, of the kinds whose setting is on.</param>
/// <param name="Added">Followed for the first time; in a dry run, those that would have been.</param>
/// <param name="Renamed">Follows from Hardcover moved to another name by `[[follow.hardcover_name]]`.</param>
public sealed record HardcoverFollowSyncSummary(int Read, int Added, int Renamed);

/// <summary>
/// Follows the authors and series the user follows on Hardcover (`[follow] hardcover_authors`, `hardcover_series`), at
/// the start of each Follow run. Each is followed under the name MAM has: a `[[follow.hardcover_name]]` block's, else the
/// library's spelling of the same name, else Hardcover's own. One already followed, in any mode and from anywhere,
/// keeps its mode; one stopped by hand isn't followed again; one no longer followed on Hardcover stays followed. A follow
/// this sync added is found again by its Hardcover id, so a name block added later renames it. A dry run writes nothing.
/// </summary>
public sealed class HardcoverFollowSync(
    FetchshelfDbContext dbContext,
    IHardcoverFollowSource source,
    FollowSettings settings,
    TimeProvider? timeProvider = null,
    ILogger<HardcoverFollowSync>? logger = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ILogger<HardcoverFollowSync> _logger = logger ?? NullLogger<HardcoverFollowSync>.Instance;

    public async Task<HardcoverFollowSyncSummary> SyncAsync(bool dryRun, CancellationToken cancellationToken = default)
    {
        var followed = (await source.GetFollowedAsync(cancellationToken))
            .Where(f => ModeFor(f.Kind) != FollowSyncMode.Off)
            .ToList();
        WarnAboutUnusedNames(followed);

        var follows = await dbContext.Follows.ToListAsync(cancellationToken);
        var stopped = (await dbContext.StoppedFollows.Select(s => new { s.Kind, s.NameKey }).ToListAsync(cancellationToken))
            .Select(s => (s.Kind, s.NameKey))
            .ToHashSet();
        var libraryNames = await LibraryNamesAsync(cancellationToken);
        var now = _time.GetUtcNow();
        var (added, renamed) = (0, 0);
        foreach (var follow in followed)
        {
            var kind = follow.Kind == HardcoverFollowKind.Author ? FollowKind.Author : FollowKind.Series;
            if (MamName(follow, libraryNames) is not { } name)
            {
                continue;
            }

            var key = Key(kind, name);
            if (key.Length == 0)
            {
                continue;
            }

            var existing = follows.FirstOrDefault(f => f.Kind == kind && f.NameKey == key);
            var own = follows.FirstOrDefault(f => f.Kind == kind && f.Source == FollowSource.Hardcover && f.HardcoverId == follow.Id);
            if (own is not null && own != existing)
            {
                // The name it should have changed. When another follow has that name already, that one stays, in its mode.
                renamed++;
                if (!dryRun)
                {
                    if (existing is null)
                    {
                        await RenameAsync(own, key, name, cancellationToken);
                    }
                    else
                    {
                        dbContext.Follows.Remove(own);
                        follows.Remove(own);
                    }
                }

                continue;
            }

            if (existing is not null || stopped.Contains((kind, key)))
            {
                continue;
            }

            added++;
            if (!dryRun)
            {
                var created = new FollowEntity
                {
                    Kind = kind,
                    NameKey = key,
                    DisplayName = name,
                    Mode = ModeFor(follow.Kind) == FollowSyncMode.Auto ? FollowMode.Download : FollowMode.Watch,
                    Source = FollowSource.Hardcover,
                    HardcoverId = follow.Id,
                    CreatedAt = now,
                };
                dbContext.Follows.Add(created);
                follows.Add(created);
            }
        }

        if (!dryRun)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        _logger.LogInformation(
            "{Read} authors and series read from Hardcover, {Added} {Verb}{Renamed}",
            followed.Count, added, dryRun ? "would have been followed (dry run)" : "followed for the first time",
            renamed > 0 ? $", {renamed} {(dryRun ? "would have been" : "")} moved to the name a [[follow.hardcover_name]] block gives" : string.Empty);
        return new HardcoverFollowSyncSummary(followed.Count, added, renamed);
    }

    private FollowSyncMode ModeFor(HardcoverFollowKind kind) =>
        kind == HardcoverFollowKind.Author ? settings.HardcoverAuthors : settings.HardcoverSeries;

    private static string Key(FollowKind kind, string name) =>
        kind == FollowKind.Author ? PersonNameKey.Of(name) : SeriesNameKey.Of(name);

    /// <summary>
    /// The name to follow on MAM: a `[[follow.hardcover_name]]` block's (null for one with <c>mam = ""</c>), else the
    /// library's spelling of the same name (for an author, also with the middle initials left out), else Hardcover's.
    /// </summary>
    private string? MamName(HardcoverFollow follow, LibraryNames libraryNames)
    {
        var isAuthor = follow.Kind == HardcoverFollowKind.Author;
        var key = isAuthor ? PersonNameKey.Of(follow.Name) : SeriesNameKey.Of(follow.Name);
        foreach (var entry in settings.HardcoverName)
        {
            var named = isAuthor ? entry.Author : entry.Series;
            if (named is not null && (isAuthor ? PersonNameKey.Of(named) : SeriesNameKey.Of(named)) == key)
            {
                return string.IsNullOrWhiteSpace(entry.Mam) ? null : entry.Mam.Trim();
            }
        }

        if (isAuthor)
        {
            return libraryNames.Authors.GetValueOrDefault(key)
                ?? libraryNames.AuthorsWithoutMiddleInitials.GetValueOrDefault(PersonNameKey.WithoutMiddleInitials(follow.Name))
                ?? follow.Name;
        }

        return libraryNames.Series.GetValueOrDefault(key) ?? follow.Name;
    }

    private sealed record LibraryNames(
        Dictionary<string, string> Authors, Dictionary<string, string> AuthorsWithoutMiddleInitials, Dictionary<string, string> Series);

    /// <summary>The library's authors and series by key, each written as most of its torrents write it, which is MAM's spelling.</summary>
    private async Task<LibraryNames> LibraryNamesAsync(CancellationToken cancellationToken)
    {
        var authors = await dbContext.TorrentPeople.AsNoTracking()
            .Where(p => p.Role == PersonRole.Author)
            .Select(p => new { p.NameKey, p.Name })
            .ToListAsync(cancellationToken);
        var series = await dbContext.TorrentSeries.AsNoTracking()
            .Select(s => new { s.NameKey, s.Name })
            .ToListAsync(cancellationToken);
        var authorNames = authors
            .GroupBy(a => a.NameKey)
            .ToDictionary(g => g.Key, g => MostUsed(g.Select(a => a.Name)), StringComparer.Ordinal);
        var withoutInitials = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in authorNames.Values)
        {
            withoutInitials.TryAdd(PersonNameKey.WithoutMiddleInitials(name), name);
        }

        return new LibraryNames(
            authorNames,
            withoutInitials,
            series.GroupBy(s => s.NameKey).ToDictionary(g => g.Key, g => MostUsed(g.Select(s => s.Name)), StringComparer.Ordinal));

        static string MostUsed(IEnumerable<string> names) =>
            names.GroupBy(n => n, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
    }

    /// <summary>
    /// Moves a follow from Hardcover to the name it should now have. Its finds still to look at were found under the old
    /// name, so they go, and its next search, soon, reads every page under the new one.
    /// </summary>
    private async Task RenameAsync(FollowEntity follow, string key, string name, CancellationToken cancellationToken)
    {
        (follow.NameKey, follow.DisplayName) = (key, name);
        (follow.LastSearchedAt, follow.FullySearchedAt, follow.NothingOnMamAt) = (null, null, null);
        await dbContext.FollowFinds
            .Where(f => f.FollowId == follow.Id && (f.Status == FollowFindStatus.New || f.Status == FollowFindStatus.Wanted))
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>A `[[follow.hardcover_name]]` block for a name no Hardcover follow has is likely a typo: said once a run.</summary>
    private void WarnAboutUnusedNames(IReadOnlyList<HardcoverFollow> followed)
    {
        foreach (var entry in settings.HardcoverName)
        {
            var (kind, named) = entry.Author is not null ? (HardcoverFollowKind.Author, entry.Author) : (HardcoverFollowKind.Series, entry.Series!);
            var key = kind == HardcoverFollowKind.Author ? PersonNameKey.Of(named) : SeriesNameKey.Of(named);
            if (!followed.Any(f => f.Kind == kind && (kind == HardcoverFollowKind.Author ? PersonNameKey.Of(f.Name) : SeriesNameKey.Of(f.Name)) == key))
            {
                _logger.LogWarning(
                    "[[follow.hardcover_name]] names the {Kind} {Name}, which isn't followed on Hardcover (or its setting is off)",
                    kind == HardcoverFollowKind.Author ? "author" : "series", named);
            }
        }
    }
}
