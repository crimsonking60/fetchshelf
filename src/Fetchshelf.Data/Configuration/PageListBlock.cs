namespace Fetchshelf.Data.Configuration;

/// <summary>
/// A list set on the Lists page, kept as the TOML block it would be in config.toml: one <c>[[hardcover_list]]</c>,
/// <c>[[file_list]]</c> or <c>[[bookmarks_list]]</c> with its grab blocks, and nothing else.
/// </summary>
public static class PageListBlock
{
    public const string HardcoverList = "hardcover_list";
    public const string FileList = "file_list";
    public const string BookmarksList = "bookmarks_list";

    public static IReadOnlyList<string> Kinds { get; } = [HardcoverList, FileList, BookmarksList];

    /// <summary>
    /// The block's kind, once it is made sure that <paramref name="toml"/> is one list block and nothing else, so adding
    /// it after the file can't change any other setting.
    /// </summary>
    /// <exception cref="ConfigurationException">It isn't TOML, or it isn't one list block.</exception>
    public static string KindOf(string toml)
    {
        var sections = ConfigLoader.SectionsOf(toml);
        if (sections.Count == 1 && sections.First() is var (kind, count) && Kinds.Contains(kind) && count == 1)
        {
            return kind;
        }

        throw new ConfigurationException(
            "Invalid configuration: a list set on the Lists page must be one [[hardcover_list]], [[file_list]] or "
            + "[[bookmarks_list]] block, with its grab blocks, and nothing else.");
    }
}
