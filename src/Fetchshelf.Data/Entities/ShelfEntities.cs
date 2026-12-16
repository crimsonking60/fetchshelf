namespace Fetchshelf.Data.Entities;

/// <summary>What a shelf holds: books put on it by hand, or (later) those its rules select.</summary>
public static class ShelfKind
{
    /// <summary>Books put on it by hand.</summary>
    public const string Manual = "Manual";

    /// <summary>Books chosen by its rules each time it is opened; not yet made.</summary>
    public const string Magic = "Magic";
}

/// <summary>
/// A shelf of books chosen by hand on the Books page, such as "Read next". The user's own content, like follows: kept in
/// the database, not in `config.toml`. Its books are <see cref="ShelfItemEntity"/> rows.
/// </summary>
public sealed class ShelfEntity
{
    public int Id { get; set; }

    /// <summary>Unique among all shelves, ignoring case.</summary>
    public required string Name { get; set; }

    /// <summary>A <see cref="ShelfKind"/> value.</summary>
    public string Kind { get; set; } = ShelfKind.Manual;

    /// <summary>A magic shelf's rules, as JSON; null for a manual shelf.</summary>
    public string? RulesJson { get; set; }

    /// <summary>How the shelf's books are ordered, a <c>ShelfSort</c> value; null for the default, newest put on first.</summary>
    public string? Sort { get; set; }

    /// <summary>The shelf's place among the shelves, as they are listed.</summary>
    public int Position { get; set; }

    /// <summary>
    /// Whether the Audiobookshelf job keeps the shelf as a collection in each Audiobookshelf library holding its books
    /// (<see cref="ShelfAbsCollectionEntity"/>).
    /// </summary>
    public bool InAudiobookshelf { get; set; }

    public required DateTimeOffset CreatedAt { get; set; }

    public required DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A book on a shelf: one format of one copy, by its record (a torrent, or a split collection's book). Deleted with the
/// shelf, and with the record (<b>Remove record</b> takes it off its shelves).
/// </summary>
public sealed class ShelfItemEntity
{
    public required int ShelfId { get; set; }

    public required string TorrentId { get; set; }

    public required DateTimeOffset AddedAt { get; set; }
}

/// <summary>
/// An Audiobookshelf collection made for a shelf: one per Audiobookshelf library its books are in, as a collection holds
/// one library's books. Not deleted with the shelf: the Audiobookshelf job deletes the collection first, then the row.
/// </summary>
public sealed class ShelfAbsCollectionEntity
{
    public int Id { get; set; }

    public required int ShelfId { get; set; }

    public required string AbsLibraryId { get; set; }

    public required string CollectionId { get; set; }

    /// <summary>
    /// The shelf's books (Audiobookshelf item ids, as a JSON array) the last sync left in the collection: what was added
    /// or taken out in Audiobookshelf since is found against it. Null for a collection made before it was kept.
    /// </summary>
    public string? LastBooksJson { get; set; }
}

/// <summary>
/// A book marked as read on its details (with `read_status = true`): one format of one copy, by its record, as a shelf
/// item is. A copy that replaced it counts as read too. Deleted with the record.
/// </summary>
public sealed class ReadBookEntity
{
    public required string TorrentId { get; set; }

    public required DateTimeOffset ReadAt { get; set; }
}
