namespace Fetchshelf.Data.Entities;

/// <summary>A torrent that has passed filters and is queued for download.</summary>
public sealed class SelectedTorrentEntity
{
    public int Id { get; set; }

    public required long MamId { get; set; }

    public required string DownloadLink { get; set; }

    public required string CostDecision { get; set; }

    public string? Category { get; set; }

    /// <summary>The `name` of the `[[qbittorrent]]` the Download job adds it to; null means the first one.</summary>
    public string? ClientName { get; set; }

    /// <summary>The folder qBittorrent saves it in, as qBittorrent sees it; null leaves it to qBittorrent.</summary>
    public string? SavePath { get; set; }

    public string? TagsJson { get; set; }

    public string? GrabberName { get; set; }

    public required string MetadataJson { get; set; }

    public required string NormalizedTitleKey { get; set; }

    public required DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    /// <summary>Whether the Download job started it with a freeleech wedge, so it costs no ratio while it downloads.</summary>
    public bool StartedWithWedge { get; set; }

    public DateTimeOffset? RemovedAt { get; set; }

    /// <summary>
    /// The place in the queue: the Download job starts waiting selections from the lowest. Selections by hand go in
    /// at the top, a job's at the bottom, and the Queue page moves them.
    /// </summary>
    public double Position { get; set; }

    /// <summary>
    /// Whether it was selected by hand (the Search, Following or Lists page, or put back from the Errors page) rather than
    /// by a job. A job's selection for a free cost leaves the queue once it is no longer free; one by hand waits.
    /// </summary>
    public bool ByHand { get; set; }

    /// <summary>When it was paused on the Queue page: the Download job leaves it until it is resumed. Null when not paused.</summary>
    public DateTimeOffset? PausedAt { get; set; }

    /// <summary>
    /// What the last Download run that looked at it and didn't start it found: a <c>DownloadOutcome</c> name, or
    /// <see cref="FailedOutcome"/> or <see cref="NotReachedOutcome"/>. Null until then, once started, and after a move,
    /// a resume or an Update on the Queue page, which may change what the next run finds.
    /// </summary>
    public string? LastOutcome { get; set; }

    /// <summary>The failure's message, or for <see cref="NotReachedOutcome"/> where and why the run stopped.</summary>
    public string? LastOutcomeDetail { get; set; }

    public DateTimeOffset? LastOutcomeAt { get; set; }

    /// <summary><see cref="LastOutcome"/> for a selection whose download failed and stays queued.</summary>
    public const string FailedOutcome = "Failed";

    /// <summary><see cref="LastOutcome"/> for a selection after the one where MAM stopped the run.</summary>
    public const string NotReachedOutcome = "NotReached";
}
