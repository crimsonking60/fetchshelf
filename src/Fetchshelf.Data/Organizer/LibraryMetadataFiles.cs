using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Data.Organizer;

/// <summary>The `metadata.json` and `metadata.opf` a book-layout library asks for, written into a book's folder.</summary>
public static class LibraryMetadataFiles
{
    /// <summary>Whether the library writes either file: a book-layout library with a link method and the files asked for.</summary>
    public static bool AreWritten(Library library) =>
        !library.IsSeriesLayout && library.Method != LibraryLinkMethod.NoLink && (library.MetadataJson || library.MetadataOpf);

    /// <param name="mamGenreNames">`genres = true`.</param>
    /// <param name="lookedUp">What the book lookups found, and a year set by hand.</param>
    public static void Write(Library library, string folder, TorrentMetadata metadata, bool mamGenreNames, LookedUpDetails lookedUp)
    {
        if (library.MetadataJson)
        {
            File.WriteAllText(Path.Combine(folder, "metadata.json"), LibraryMetadataJsonBuilder.Build(metadata, mamGenreNames, lookedUp));
        }

        if (library.MetadataOpf)
        {
            File.WriteAllText(Path.Combine(folder, "metadata.opf"), LibraryMetadataOpfBuilder.Build(metadata, mamGenreNames, lookedUp));
        }
    }
}
