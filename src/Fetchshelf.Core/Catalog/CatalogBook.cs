using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;

namespace Fetchshelf.Core.Catalog;

/// <summary>One file of a book in the catalog, relative to the book's folder.</summary>
public sealed record CatalogFile(string RelativePath, long SizeBytes, string Extension);

/// <summary>One series a book is in, with its number for sorting and its entry as shown ("1", "1-3", "2p1").</summary>
/// <param name="Covers">The book numbers each of its entries covers, first and last ("1-3" is 1 to 3), to find a series' gaps.</param>
public sealed record CatalogSeries(string Name, decimal? Number, string? Entry, IReadOnlyList<(decimal First, decimal Last)>? Covers = null)
{
    /// <summary>Equal by name, number and entry: <see cref="Covers"/> follows from the entry, and a list compares by reference.</summary>
    public bool Equals(CatalogSeries? other) =>
        other is not null && Name == other.Name && Number == other.Number && Entry == other.Entry;

    public override int GetHashCode() => HashCode.Combine(Name, Number, Entry);
}

/// <summary>
/// A linked book in the catalog: its metadata, where it is, and the audio and ebook files Fetchshelf placed for it. A
/// book can have both, such as an audiobook with its companion PDF.
/// </summary>
public sealed record CatalogBook
{
    /// <summary>The torrent's info hash, or for a book of a split collection its own record's id.</summary>
    public required string Id { get; init; }

    /// <summary>The torrent's id on MAM; null for a book without one.</summary>
    public long? MamId { get; init; }

    public required string Title { get; init; }

    public required IReadOnlyList<string> Authors { get; init; }

    /// <summary>The narrators of an audiobook; empty when the metadata names none.</summary>
    public IReadOnlyList<string> Narrators { get; init; } = [];

    public required IReadOnlyList<CatalogSeries> Series { get; init; }

    public string? Description { get; init; }

    public required MediaType MediaType { get; init; }

    public required Language Language { get; init; }

    public required IReadOnlyList<string> Genres { get; init; }

    /// <summary>The genres by MAM's ids, for the Books page's Genre filter.</summary>
    public IReadOnlySet<GenreCategory> GenreCategories { get; init; } = new HashSet<GenreCategory>();

    /// <summary>The main category on MAM, fiction or nonfiction; null when MAM gave neither.</summary>
    public FictionCategory? FictionCategory { get; init; }

    public required DateTimeOffset AddedAt { get; init; }

    /// <summary>
    /// The name it was grabbed by, as its Grabbed event has it: an autograb's or a list's name, <c>Follow: …</c>,
    /// <c>Upgrade</c> or <c>Manual search</c>; null when Fetchshelf didn't grab it.
    /// </summary>
    public string? GrabbedBy { get; init; }

    /// <summary>The year the book was first published, as a lookup at Hardcover or Open Library found it; null when none did.</summary>
    public int? PublishedYear { get; init; }

    /// <summary>The book's pages, as a lookup at Hardcover or Open Library found them; null when none did.</summary>
    public int? Pages { get; init; }

    /// <summary>
    /// The book's ISBN: MAM's when it is a valid one, else the one a lookup found for an edition of the book's format
    /// (<see cref="Metadata.LookedUpIsbn"/>); null when there is neither.
    /// </summary>
    public string? Isbn { get; init; }

    /// <summary>The book's folder in its library.</summary>
    public required string Folder { get; init; }

    /// <summary>The index of the book's `[[library]]` in the configuration.</summary>
    public required int LibraryIndex { get; init; }

    /// <summary>The audio files, in play order (by path, numbers compared as numbers).</summary>
    public required IReadOnlyList<CatalogFile> AudioFiles { get; init; }

    /// <summary>The ebook files, in the same order.</summary>
    public required IReadOnlyList<CatalogFile> EbookFiles { get; init; }

    /// <summary>The matched Audiobookshelf item's id, or null when the book isn't matched.</summary>
    public string? AbsId { get; init; }

    /// <summary>
    /// Whether the folder is the book's own, so an image in it is the book's cover. Not so in a series-layout library,
    /// where a series' books share one folder.
    /// </summary>
    public bool HasOwnFolder { get; init; } = true;

    /// <summary>
    /// The file whose embedded cover Fetchshelf can read: the first ebook file when it is an EPUB, CBZ, CBR, AZW3, AZW or
    /// MOBI, else the first
    /// audio file when it is an m4b, m4a or mp3, else the first ebook file when it is a PDF (last, as an audiobook's PDF is
    /// usually a companion booklet); null when there is none.
    /// </summary>
    public CatalogFile? EmbeddedCoverFile =>
        EbookFiles.Count > 0 && EbookFiles[0].Extension is "epub" or "cbz" or "cbr" or "azw3" or "azw" or "mobi" ? EbookFiles[0]
        : AudioFiles.Count > 0 && AudioFiles[0].Extension is "m4b" or "m4a" or "mp3" ? AudioFiles[0]
        : EbookFiles.Count > 0 && EbookFiles[0].Extension is "pdf" ? EbookFiles[0]
        : null;

    /// <summary>Whether a cover may be found: an image in the book's own folder, or one embedded in its file.</summary>
    public bool MayHaveCover => HasOwnFolder || EmbeddedCoverFile is not null;
}

/// <summary>Turns a linked torrent into a <see cref="CatalogBook"/>, or leaves it out of the catalog.</summary>
public static class CatalogBooks
{
    /// <param name="id">The torrent's info hash.</param>
    /// <param name="metadata">The torrent's stored metadata.</param>
    /// <param name="folder">The torrent's library folder.</param>
    /// <param name="addedAt">When Fetchshelf first recorded the torrent.</param>
    /// <param name="libraryIndex">The index of the `[[library]]` holding the folder.</param>
    /// <param name="audioExtension">The audio format that was linked, if any.</param>
    /// <param name="ebookExtension">The ebook format that was linked, if any.</param>
    /// <param name="linkedFiles">Every file placed in the folder, relative path and size.</param>
    /// <returns>The book, or null when none of its files is of a linked format.</returns>
    public static CatalogBook? From(
        string id, TorrentMetadata metadata, string folder, DateTimeOffset addedAt, int libraryIndex,
        string? audioExtension, string? ebookExtension, IEnumerable<(string RelativePath, long SizeBytes)> linkedFiles,
        bool mamGenreNames = false)
    {
        var files = linkedFiles.ToList();
        var audio = FilesOf(files, audioExtension);
        var ebook = FilesOf(files, ebookExtension);
        if (audio.Count == 0 && ebook.Count == 0)
        {
            return null;
        }

        return new CatalogBook
        {
            Id = id,
            MamId = metadata.MamId > 0 ? metadata.MamId : null,
            Title = metadata.Title,
            Authors = metadata.Authors,
            Narrators = metadata.Narrators,
            Series = metadata.Series
                .Select(series => new CatalogSeries(
                    series.Name,
                    series.Entries.Count > 0 ? series.SortedEntries[0].FirstNumber : null,
                    LibraryMetadataJsonBuilder.FormatSequence(series),
                    series.Entries.Select(entry => (entry.FirstNumber, entry.LastNumber)).ToList()))
                .ToList(),
            Description = string.IsNullOrWhiteSpace(metadata.Description) ? null : metadata.Description,
            MediaType = metadata.MediaType,
            Language = metadata.Language,
            Genres = LibraryMetadataJsonBuilder.BuildGenres(metadata, mamGenreNames),
            GenreCategories = metadata.GenreCategories ?? new HashSet<GenreCategory>(),
            FictionCategory = metadata.FictionCategory,
            AddedAt = addedAt,
            Folder = folder,
            LibraryIndex = libraryIndex,
            AudioFiles = audio,
            EbookFiles = ebook,
        };
    }

    private static List<CatalogFile> FilesOf(List<(string RelativePath, long SizeBytes)> files, string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return [];
        }

        var wanted = extension.TrimStart('.').ToLowerInvariant();
        return files
            .Where(file => string.Equals(Path.GetExtension(file.RelativePath).TrimStart('.'), wanted, StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.RelativePath, NumberAwareComparer.Instance)
            .Select(file => new CatalogFile(file.RelativePath, file.SizeBytes, wanted))
            .ToList();
    }
}
