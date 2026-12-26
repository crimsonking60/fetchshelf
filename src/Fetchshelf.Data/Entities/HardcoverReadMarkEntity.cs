namespace Fetchshelf.Data.Entities;

/// <summary>
/// A record the Hardcover read job (`read_status_from_hardcover`) has marked as read for one book on the Hardcover Read
/// status. A pair is marked once: a mark taken off by hand stays off, and a copy recorded later is a new pair. Deleted
/// with the record.
/// </summary>
public sealed class HardcoverReadMarkEntity
{
    public required long HardcoverBookId { get; set; }

    public required string TorrentId { get; set; }

    public required DateTimeOffset MarkedAt { get; set; }
}
