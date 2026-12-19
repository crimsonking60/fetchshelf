namespace Fetchshelf.Core.Metadata;

/// <summary>Where a torrent's metadata came from.</summary>
public enum MetadataSource
{
    Mam,
    Manual,
}

/// <summary>
/// The metadata fields shared by every torrent Fetchshelf knows about. This is
/// a plain value object with no persistence or I/O dependency, used by the metadata-normalization
/// domain logic (title normalization, same-book test, cleaning) and mapped to/from storage by
/// Fetchshelf.Data.
/// </summary>
public sealed record TorrentMetadata
{
    public required long MamId { get; init; }

    public required VipStatus VipStatus { get; init; }

    public required MediaType MediaType { get; init; }

    public FictionCategory? FictionCategory { get; init; }

    public required LegacyCategory LegacyCategory { get; init; }

    public IReadOnlySet<GenreCategory> GenreCategories { get; init; } = new HashSet<GenreCategory>();

    public required Language Language { get; init; }

    public BookFlags Flags { get; init; } = BookFlags.None;

    public IReadOnlyList<string> FileTypes { get; init; } = [];

    public int FileCount { get; init; }

    public long TotalSizeBytes { get; init; }

    public required string Title { get; init; }

    public Edition? Edition { get; init; }

    public IReadOnlyList<string> Authors { get; init; } = [];

    public IReadOnlyList<string> Narrators { get; init; } = [];

    public IReadOnlyList<Series> Series { get; init; } = [];

    public required MetadataSource MetadataSource { get; init; }

    public required DateTimeOffset UploadTime { get; init; }

    /// <summary>
    /// The description as HTML, as MAM sends it; one written on the Edit page is stored the same way. Absent when MAM has
    /// none.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Whether <see cref="Description"/> was written on the Edit page: it is then used in place of a looked-up
    /// description, even with `description = "lookup"`. Left out of the stored JSON when false.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool DescriptionEditedByHand { get; init; }

    public string? Isbn { get; init; }

    public string? Asin { get; init; }
}
