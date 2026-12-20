namespace Fetchshelf.Data.Entities;

/// <summary>
/// A folder or file the Library check leaves out, ticked under <b>Unknown folders and files</b> and <b>Ignore
/// selected</b>: content there on purpose, such as books placed by hand. Kept until <b>Stop ignoring selected</b>, also
/// when its path is gone, as a library folder may only be missing for a while.
/// </summary>
public sealed class LibraryCheckIgnoreEntity
{
    public int Id { get; set; }

    /// <summary>The full path, as the check showed it; unique.</summary>
    public required string Path { get; set; }

    /// <summary>A folder, which leaves out everything below it too, or a file.</summary>
    public required bool IsFolder { get; set; }

    /// <summary>The library the finding named, for the list of ignored paths and its Library filter.</summary>
    public string? LibraryName { get; set; }

    public required DateTimeOffset IgnoredAt { get; set; }
}
