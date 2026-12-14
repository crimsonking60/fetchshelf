namespace Fetchshelf.Web.Pages.Lists;

/// <summary>What was found for one format of a book, as shown on the list page.</summary>
public sealed record ListItemSideViewModel(string Text, string? Link)
{
    /// <summary>More about the status, shown when the pointer rests on it: why a queued torrent waits.</summary>
    public string? Hint { get; init; }

    /// <summary>"audio" or "ebook", as the buttons post it.</summary>
    public string Side { get; init; } = string.Empty;

    /// <summary>The format's id for the tick box (<c>ListItemsBulkRunner.ItemId</c>).</summary>
    public string ItemId { get; init; } = string.Empty;

    /// <summary>Whether <b>Download</b> and <b>Wedge download</b> are offered: a torrent found, or one too dear for the grab blocks.</summary>
    public bool CanDownload { get; init; }

    /// <summary>Whether <b>Dismiss</b> is offered: a followed list's find.</summary>
    public bool CanDismiss { get; init; }

    public bool CanUndoDismiss { get; init; }

    /// <summary>Whether <b>Match by hand</b> is offered: not looked for yet, not found, found, too dear or dismissed.</summary>
    public bool CanMatchByHand { get; init; }

    /// <summary>Whether the format's torrent was matched by hand, shown beside it.</summary>
    public bool MatchedByHand { get; init; }

    /// <summary>Whether <b>Clear match</b> is offered: matched by hand, and not yet selected.</summary>
    public bool CanClearMatch { get; init; }

    /// <summary>The found torrent's details on the Search page.</summary>
    public string? DetailsLink { get; init; }
}

/// <summary>One book on a list page.</summary>
public sealed record ListItemViewModel
{
    public required string ExternalId { get; init; }

    public required string Title { get; init; }

    public required IReadOnlyList<string> Authors { get; init; }

    public string? SeriesText { get; init; }

    public string? CoverUrl { get; init; }

    public string? BookUrl { get; init; }

    public required string MamSearchUrl { get; init; }

    /// <summary>For a bookmark, the torrent's details on the Search page, shown instead of a MAM search.</summary>
    public string? TorrentDetailsUrl { get; init; }

    /// <summary>Null when the list's grab blocks never look for audiobooks.</summary>
    public ListItemSideViewModel? Audio { get; init; }

    /// <summary>Null when the list's grab blocks never look for ebooks.</summary>
    public ListItemSideViewModel? Ebook { get; init; }

    public bool MarkedDone { get; init; }

    public bool Removed { get; init; }

    /// <summary>Whether **Schedule search** is offered: the book was searched before, and a format is still missing.</summary>
    public bool CanSearchAgain { get; init; }

    /// <summary>When the list's runs next search MAM for the book, if a format is still missing and it was searched before.</summary>
    public DateTimeOffset? NextSearch { get; init; }

    /// <summary>Since when MAM has had nothing for the book; null when the last search found something.</summary>
    public DateTimeOffset? MissingSince { get; init; }
}
