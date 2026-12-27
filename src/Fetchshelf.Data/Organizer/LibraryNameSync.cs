using Fetchshelf.Data.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Organizer;

/// <summary>
/// Keeps each linked book's library name (<c>Torrents.LinkerName</c>) in step with the configured libraries. The name is
/// written when a book is linked, so renaming a <c>[[library]]</c>, or moving its folder under another one, would
/// otherwise leave the old name on its books: the Statistics and Torrents pages, the metrics, and the settings looked up
/// by library name (format preferences, Upgrade's <c>libraries</c>) would go on using it.
/// </summary>
public static class LibraryNameSync
{
    /// <summary>
    /// Gives every linked book the name of the library whose folder holds it now (the deepest, if folders nest), and
    /// returns how many changed. A book in no configured library's folder keeps its name: the Library check reports it.
    /// Books no longer linked keep theirs too, as the name they were linked under. The events keep the names they were
    /// written with.
    /// </summary>
    public static int Sync(FetchshelfDbContext dbContext, IReadOnlyList<Library> libraries)
    {
        if (libraries.Count == 0)
        {
            return 0;
        }

        var linked = dbContext.Torrents.AsNoTracking()
            .Where(t => t.LibraryPath != null)
            .Select(t => new { t.Id, t.LibraryPath, t.LinkerName })
            .ToList();

        var changes = linked
            .Select(t => (t.Id, t.LinkerName, Index: LibraryFolders.IndexContaining(libraries, t.LibraryPath!)))
            .Where(t => t.Index is not null && libraries[t.Index.Value].Name != t.LinkerName)
            .GroupBy(t => libraries[t.Index!.Value].Name);

        var changed = 0;
        foreach (var group in changes)
        {
            var name = group.Key;
            // Updated in place: saving the entities would rewrite their derived tables for nothing.
            foreach (var ids in group.Select(t => t.Id).Chunk(500))
            {
                changed += dbContext.Torrents.Where(t => ids.Contains(t.Id)).ExecuteUpdate(set => set.SetProperty(t => t.LinkerName, name));
            }
        }

        return changed;
    }
}
