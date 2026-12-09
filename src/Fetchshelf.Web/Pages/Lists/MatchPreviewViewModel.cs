using Fetchshelf.Data.AutoDownloader;

namespace Fetchshelf.Web.Pages.Lists;

/// <summary>The dialog that confirms a match by hand: the torrent looked up, or why it can't be the book's.</summary>
public sealed record MatchPreviewViewModel
{
    public required string ListId { get; init; }

    public required string ExternalId { get; init; }

    public required string BookTitle { get; init; }

    /// <summary>What was entered: a MAM id or link.</summary>
    public required string Entered { get; init; }

    public long? MamId { get; init; }

    /// <summary>The torrent's page on MAM.</summary>
    public string? MamLink { get; init; }

    /// <summary>The torrent as looked up; null when nothing could be.</summary>
    public HandMatchResult? Result { get; init; }

    /// <summary>Why the match can't be made; null when it can.</summary>
    public string? Problem { get; init; }
}
