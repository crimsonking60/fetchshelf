using Fetchshelf.Clients.Abs;
using Fetchshelf.Core.Organizer;

namespace Fetchshelf.Data.Organizer;

/// <summary>Which Audiobookshelf libraries hold a folder of Fetchshelf's, by where Audiobookshelf sees it.</summary>
public static class AbsLibraryFolders
{
    /// <summary>
    /// The libraries with a folder that holds <paramref name="fetchshelfPath"/>, once the path is translated through
    /// `[audiobookshelf] path_mapping` (<paramref name="fetchshelfToAbsPaths"/>); with the translated path.
    /// </summary>
    public static (string AbsPath, List<AbsLibrary> Libraries) Holding(
        IReadOnlyList<AbsLibrary> libraries, IReadOnlyDictionary<string, string> fetchshelfToAbsPaths, string fetchshelfPath)
    {
        var absPath = PathMapper.Translate(fetchshelfToAbsPaths, fetchshelfPath);
        return (absPath, libraries.Where(library => library.Folders.Any(folder => PathPrefix.IsSameOrUnder(absPath, folder.FullPath))).ToList());
    }
}
