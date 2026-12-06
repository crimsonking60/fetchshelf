using Fetchshelf.Core.Catalog;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>
/// Keeps a renamed list's past with it. A list's job runs and selections are stored under its job name, which is its
/// name, and a file list's rows under an id made from its name; each list's row records the job name and file it was
/// last seen with, so a rename is found by comparing them with the lists as they are now. Events keep the name they were
/// written with: they are a record of what happened.
/// </summary>
public static class ListRenames
{
    /// <summary>
    /// Moves what a renamed list left under its old name to its new one, and records each list's job name and file. Returns
    /// a line for each list it moved, for the log.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ReconcileAsync(
        FetchshelfDbContext dbContext, IReadOnlyList<ListDefinition> lists, CancellationToken cancellationToken = default)
    {
        var moved = new List<string>();
        var rows = await dbContext.Lists.ToListAsync(cancellationToken);
        var byId = rows.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var listIds = lists.Select(list => list.ListId).ToHashSet(StringComparer.Ordinal);
        var jobNames = lists.Select(list => list.JobName).ToHashSet(StringComparer.Ordinal);

        foreach (var list in lists)
        {
            if (!byId.TryGetValue(list.ListId, out var row))
            {
                // A file list renamed in config.toml: its rows are under the id made from its old name, which no list has now.
                var old = list.Source is null
                    ? null
                    : rows.FirstOrDefault(r => r.ListType == list.ListType && r.Source == list.Source && !listIds.Contains(r.Id));
                if (old is null)
                {
                    continue;
                }

                row = await MoveRowsAsync(dbContext, old, list.ListId, cancellationToken);
                rows.Remove(old);
                rows.Add(row);
                byId[row.Id] = row;
                moved.Add($"The list '{old.Name}' is now '{list.DisplayName}': its books moved with it");
            }

            // Only when no list has the old name now: two lists that swapped names keep their own histories.
            if (row.JobName is { } previous && previous != list.JobName && !jobNames.Contains(previous))
            {
                await MoveJobAsync(dbContext, previous, list.JobName, cancellationToken);
                moved.Add($"The list '{previous}' is now '{list.JobName}': its job history and selections moved with it");
            }

            row.JobName = list.JobName;
            row.Source = list.Source;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return moved;
    }

    /// <summary>Puts <paramref name="old"/>'s books, their errors and the shelf rules naming it under <paramref name="newId"/>.</summary>
    private static async Task<ListEntity> MoveRowsAsync(FetchshelfDbContext dbContext, ListEntity old, string newId, CancellationToken cancellationToken)
    {
        var row = new ListEntity
        {
            Id = newId,
            Name = old.Name,
            ListType = old.ListType,
            CreatedAt = old.CreatedAt,
            UpdatedAt = old.UpdatedAt,
            JobName = old.JobName,
            Source = old.Source,
        };
        dbContext.Lists.Remove(old);
        dbContext.Lists.Add(row);
        await dbContext.SaveChangesAsync(cancellationToken);

        var oldId = old.Id;
        await dbContext.ListItems.Where(item => item.ListId == oldId)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.ListId, newId), cancellationToken);

        var oldKey = ErrorLog.ListItemKey(oldId, string.Empty);
        var newKey = ErrorLog.ListItemKey(newId, string.Empty);
        await dbContext.ErroredTorrents
            .Where(error => (error.Stage == ErrorStage.HardcoverList || error.Stage == ErrorStage.FileList || error.Stage == ErrorStage.BookmarksList)
                && error.Key.StartsWith(oldKey))
            .ExecuteUpdateAsync(set => set.SetProperty(error => error.Key, error => newKey + error.Key.Substring(oldKey.Length)), cancellationToken);

        foreach (var shelf in await dbContext.Shelves.Where(shelf => shelf.RulesJson != null && shelf.RulesJson.Contains(oldId)).ToListAsync(cancellationToken))
        {
            shelf.RulesJson = ShelfRulesJson.Write(RenameList(ShelfRulesJson.Read(shelf.RulesJson!), oldId, newId));
        }

        return row;
    }

    private static async Task MoveJobAsync(FetchshelfDbContext dbContext, string oldName, string newName, CancellationToken cancellationToken)
    {
        await dbContext.JobRuns.Where(run => run.JobName == oldName)
            .ExecuteUpdateAsync(set => set.SetProperty(run => run.JobName, newName), cancellationToken);
        await dbContext.SelectedTorrents.Where(selection => selection.GrabberName == oldName)
            .ExecuteUpdateAsync(set => set.SetProperty(selection => selection.GrabberName, newName), cancellationToken);
    }

    /// <summary>The rules with every list rule's value <paramref name="oldId"/> made <paramref name="newId"/>.</summary>
    public static ShelfRuleGroup RenameList(ShelfRuleGroup group, string oldId, string newId) =>
        group with
        {
            Rules = group.Rules.Select(node => node switch
            {
                ShelfRuleGroup nested => RenameList(nested, oldId, newId),
                ShelfRule { Field: ShelfRuleFields.List } rule =>
                    rule with { Values = rule.Values.Select(value => value == oldId ? newId : value).ToList() },
                _ => node,
            }).ToList(),
        };
}
