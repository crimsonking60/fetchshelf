using Fetchshelf.Core.Jobs;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>What saving a list on the Lists page did: the list's id, or why it wasn't saved.</summary>
public sealed record PageListSaved(string? ListId, string? Problem = null)
{
    public bool Saved => Problem is null;

    public static PageListSaved Refused(string problem) => new(null, problem);
}

/// <summary>
/// Adds, changes and removes the lists set on the Lists page, each kept as its TOML block (<see cref="PageListEntity"/>)
/// and checked with config.toml by <see cref="ListCatalog.Check"/> before it is saved. Every change has the catalog read
/// the lists again, which updates their jobs. A list whose job is running isn't renamed or removed until the run ends.
/// </summary>
public sealed class PageListStore(
    FetchshelfDbContext dbContext, ListCatalog catalog, FetchshelfSettings settings, IJobRegistry jobRegistry, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>
    /// The settings a list's books are searched with: changing one has its books searched again soon, as <b>Schedule search</b>
    /// does for one book. Its name, downloads, limits and schedule don't.
    /// </summary>
    private static readonly string[] SearchKeys = ["status", "list", "path", "shelf", "prefer_format", "grab"];

    /// <summary>The block of a list on the page, as saved; null when there is none.</summary>
    public async Task<PageListEntity?> FindAsync(string listId, CancellationToken cancellationToken = default) =>
        await dbContext.PageLists.AsNoTracking().FirstOrDefaultAsync(page => page.ListId == listId, cancellationToken);

    /// <summary>
    /// Adds a list. Its id is the one the file would give the same block, such as <c>hardcover:list:&lt;slug&gt;</c>, so a
    /// list once in the file and since removed has its books back; numbered when another list has it.
    /// </summary>
    public async Task<PageListSaved> AddAsync(string toml, CancellationToken cancellationToken = default)
    {
        if ((catalog.Check(toml) ?? await FileProblemAsync(toml, cancellationToken)) is { } problem)
        {
            return PageListSaved.Refused(problem);
        }

        var kind = PageListBlock.KindOf(toml);
        var listId = await FreeIdAsync(IdOf(kind, toml), cancellationToken);
        var now = _time.GetUtcNow();
        dbContext.PageLists.Add(new PageListEntity { ListId = listId, Kind = kind, Toml = toml, CreatedAt = now, UpdatedAt = now });
        await dbContext.SaveChangesAsync(cancellationToken);
        await catalog.LoadAsync(cancellationToken);
        return new PageListSaved(listId);
    }

    /// <summary>
    /// Changes a list. A change to what its books are searched with (its source or grab blocks) has them searched again,
    /// and its job run, soon.
    /// </summary>
    public async Task<PageListSaved> UpdateAsync(string listId, string toml, CancellationToken cancellationToken = default)
    {
        var page = await dbContext.PageLists.FirstOrDefaultAsync(p => p.ListId == listId, cancellationToken);
        if (page is null)
        {
            return PageListSaved.Refused("The list is no longer there.");
        }

        if (catalog.Problems.Any(p => p.ListId == listId && p.WaitingForFile))
        {
            return PageListSaved.Refused("config.toml has this list too: remove its block from the file and restart Fetchshelf, then change it here.");
        }

        if ((catalog.Check(toml, listId) ?? await FileProblemAsync(toml, cancellationToken)) is { } problem)
        {
            return PageListSaved.Refused(problem);
        }

        if (RunningJob(listId) is { } running)
        {
            return PageListSaved.Refused($"The list's job {running} is running; save once it has finished.");
        }

        var searchChanged = SearchPart(page.Kind, page.Toml) != SearchPart(page.Kind, toml);
        page.Toml = toml;
        page.UpdatedAt = _time.GetUtcNow();
        await dbContext.SaveChangesAsync(cancellationToken);
        if (searchChanged)
        {
            await dbContext.ListItems.Where(item => item.ListId == listId)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.LastSearchedAt, (DateTimeOffset?)null).SetProperty(item => item.MissingSince, (DateTimeOffset?)null), cancellationToken);
        }

        await catalog.LoadAsync(cancellationToken);
        if (searchChanged && catalog.Lists.FirstOrDefault(list => list.ListId == listId) is { } list
            && (list.SearchInterval ?? settings.SearchInterval) > 0 && jobRegistry.Get(list.JobName) is not null)
        {
            // Not waited for: the run takes its turn at MAM, and the page shouldn't wait for it.
            _ = jobRegistry.TriggerAsync(list.JobName, JobTrigger.Schedule);
        }

        return new PageListSaved(listId);
    }

    /// <summary>
    /// Removes a list with its books, their errors and its job history. A copy of a list in config.toml takes only itself
    /// away: the books are the file's list's. Torrents it selected are left as they are.
    /// </summary>
    public async Task<string?> RemoveAsync(string listId, CancellationToken cancellationToken = default)
    {
        var page = await dbContext.PageLists.FirstOrDefaultAsync(p => p.ListId == listId, cancellationToken);
        if (page is null)
        {
            return "The list is no longer there.";
        }

        if (RunningJob(listId) is { } running)
        {
            return $"The list's job {running} is running; remove it once that has finished.";
        }

        var copyOfFileList = catalog.Lists.Any(list => list.ListId == listId && !list.FromPage);
        var jobName = catalog.Lists.FirstOrDefault(list => list.ListId == listId)?.JobName
            ?? (await dbContext.Lists.AsNoTracking().FirstOrDefaultAsync(row => row.Id == listId, cancellationToken))?.JobName;
        dbContext.PageLists.Remove(page);
        await dbContext.SaveChangesAsync(cancellationToken);
        if (!copyOfFileList)
        {
            var errorKeys = ErrorLog.ListItemKey(listId, string.Empty);
            await dbContext.ListItems.Where(item => item.ListId == listId).ExecuteDeleteAsync(cancellationToken);
            await dbContext.ErroredTorrents
                .Where(error => (error.Stage == ErrorStage.HardcoverList || error.Stage == ErrorStage.FileList || error.Stage == ErrorStage.BookmarksList)
                    && error.Key.StartsWith(errorKeys))
                .ExecuteDeleteAsync(cancellationToken);
            await dbContext.Lists.Where(row => row.Id == listId).ExecuteDeleteAsync(cancellationToken);
            if (jobName is not null && !catalog.Lists.Any(list => list.JobName == jobName && list.ListId != listId))
            {
                await dbContext.JobRuns.Where(run => run.JobName == jobName).ExecuteDeleteAsync(cancellationToken);
            }
        }

        await catalog.LoadAsync(cancellationToken);
        return null;
    }

    /// <summary>
    /// Copies a list from config.toml to the page, as its block is written there: it keeps the list's id, so its books,
    /// and it is run from the page once the block is removed from the file and Fetchshelf restarted. An unnamed list is
    /// given the name it is shown with.
    /// </summary>
    public async Task<PageListSaved> CopyFromFileAsync(string listId, CancellationToken cancellationToken = default)
    {
        var list = catalog.Lists.FirstOrDefault(l => l.ListId == listId && !l.FromPage);
        if (list is null)
        {
            return PageListSaved.Refused("config.toml has no such list.");
        }

        if (await dbContext.PageLists.AnyAsync(page => page.ListId == listId, cancellationToken))
        {
            return PageListSaved.Refused("The list has been copied to the page already.");
        }

        var (kind, index) = list.Entry switch
        {
            HardcoverListEntry entry => (PageListBlock.HardcoverList, settings.HardcoverList.IndexOf(entry)),
            FileListEntry entry => (PageListBlock.FileList, settings.FileList.IndexOf(entry)),
            BookmarksListEntry entry => (PageListBlock.BookmarksList, settings.BookmarksList.IndexOf(entry)),
            _ => (string.Empty, -1),
        };
        var tables = settings.Source is { } source && index >= 0 ? ConfigLoader.TablesOf(source.Text, kind) : [];
        if (index < 0 || index >= tables.Count)
        {
            return PageListSaved.Refused("The list's block couldn't be found in config.toml.");
        }

        var table = tables[index];
        if (table.GetValueOrDefault("name") is not string { Length: > 0 })
        {
            table = new Dictionary<string, object?> { ["name"] = list.DisplayName }
                .Concat(table.Where(entry => entry.Key != "name"))
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        }

        var now = _time.GetUtcNow();
        dbContext.PageLists.Add(new PageListEntity
        {
            ListId = listId,
            Kind = kind,
            Toml = TomlBlockWriter.Write(kind, table),
            CreatedAt = now,
            UpdatedAt = now,
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        await catalog.LoadAsync(cancellationToken);
        return new PageListSaved(listId);
    }

    /// <summary>
    /// Why a list file's file can't be read, such as when it isn't there; null for a file that can, and for other lists.
    /// The file may still be put there later for a list in config.toml, but one set on the page is saved with its file at hand.
    /// </summary>
    private async Task<string?> FileProblemAsync(string toml, CancellationToken cancellationToken)
    {
        if (PageListBlock.KindOf(toml) != PageListBlock.FileList)
        {
            return null;
        }

        var entry = ConfigLoader.LoadWith(settings, [toml]).FileList[^1];
        try
        {
            await FileListSource.ReadTextAsync(entry, cancellationToken);
            return null;
        }
        catch (ListFileException ex)
        {
            return $"The 'path' {entry.Path} can't be read: {ex.Message} ({entry.FullPath}).";
        }
    }

    /// <summary>The name of the list's job while a run of it is going; null otherwise.</summary>
    private string? RunningJob(string listId) =>
        catalog.Lists.FirstOrDefault(list => list.ListId == listId)?.JobName is { } jobName && jobRegistry.Get(jobName) is { IsRunning: true }
            ? jobName
            : null;

    /// <summary>The id the file would give the block.</summary>
    private string IdOf(string kind, string toml)
    {
        var withBlock = ConfigLoader.LoadWith(settings, [toml]);
        return kind switch
        {
            PageListBlock.HardcoverList => ListDefinition.ForHardcover(withBlock.HardcoverList[^1], withBlock.HardcoverList.Count - 1).ListId,
            PageListBlock.FileList => ListDefinition.ForFile(withBlock.FileList[^1], withBlock.FileList.Count - 1).ListId,
            _ => ListDefinition.ForBookmarks(withBlock.BookmarksList[^1]).ListId,
        };
    }

    /// <summary><paramref name="listId"/>, or it numbered when a list that is run or set on the page has it already.</summary>
    private async Task<string> FreeIdAsync(string listId, CancellationToken cancellationToken)
    {
        var taken = catalog.Lists.Select(list => list.ListId)
            .Concat(await dbContext.PageLists.Select(page => page.ListId).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var id = listId;
        for (var n = 2; taken.Contains(id); n++)
        {
            id = $"{listId}#{n}";
        }

        return id;
    }

    /// <summary>The part of a block its books are searched with, to compare.</summary>
    private static string SearchPart(string kind, string toml)
    {
        var table = ConfigLoader.TablesOf(toml, kind).FirstOrDefault() ?? new Dictionary<string, object?>();
        return TomlBlockWriter.Write(kind, table.Where(entry => SearchKeys.Contains(entry.Key)).OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(entry => entry.Key, entry => entry.Value));
    }
}
