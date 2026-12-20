namespace Fetchshelf.Core.Organizer;

/// <summary>A folder or file the Library check is told to leave out, by its full path.</summary>
public sealed record LibraryCheckIgnore(string Path, bool IsFolder);

/// <summary>
/// Leaves the ignored unknown folders and files out of the Library check's findings. A finding is ignored when its path is
/// an ignored path, or lies below an ignored folder, by whole folder names. Matching is by path only: an ignored folder
/// whose contents change stays ignored. Books' findings are never left out.
/// </summary>
public static class LibraryCheckIgnoreFilter
{
    /// <returns>The findings kept, in their order, and how many were left out.</returns>
    public static (List<LibraryFinding> Kept, int Ignored) Apply(IReadOnlyList<LibraryFinding> findings, IReadOnlyList<LibraryCheckIgnore> ignores)
    {
        if (ignores.Count == 0)
        {
            return (findings.ToList(), 0);
        }

        var paths = ignores.Select(i => i.Path).ToHashSet(StringComparer.Ordinal);
        var folders = ignores.Where(i => i.IsFolder).Select(i => i.Path).ToList();
        var kept = findings
            .Where(f => f.Kind is not (LibraryFindingKind.UnknownFolder or LibraryFindingKind.UnknownFile)
                || !(paths.Contains(f.Path) || folders.Any(folder => PathPrefix.IsSameOrUnder(f.Path, folder))))
            .ToList();
        return (kept, findings.Count - kept.Count);
    }
}
