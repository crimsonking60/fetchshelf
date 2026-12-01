namespace Fetchshelf.Data.Configuration;

/// <summary>
/// A list's `mode`: what its runs do with a torrent found for a book. Set on `[[hardcover_list]]`, `[[file_list]]` and
/// `[[bookmarks_list]]`.
/// </summary>
public enum ListMode
{
    /// <summary>`"auto"`: what is found is selected, through the usual selection rules and budgets.</summary>
    Auto,

    /// <summary>`"follow"`: what is found is listed on the list's page to be downloaded or dismissed by hand; nothing is selected.</summary>
    Follow,
}
