using System.Text.Json;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Entities;

namespace Fetchshelf.Web.Pages.Queue;

/// <summary>Display model for one row on the Queue page.</summary>
public sealed record SelectedTorrentViewModel(
    int Id,
    long MamId,
    string Title,
    string CostDecision,
    string? Category,
    IReadOnlyList<string> Tags,
    string? GrabberName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    string? ClientName = null,
    string? SavePath = null,
    MediaType? MediaType = null,
    long SizeBytes = 0,
    DateTimeOffset? PausedAt = null)
{
    /// <summary>The authors, which the search box finds a row by; the row itself shows only the title.</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>The place among the waiting selections, paused ones too, from 1; null once it has started.</summary>
    public int? QueueNumber { get; init; }

    /// <summary>What the next Download run would do with it, by the account's numbers (<see cref="QueueWaitText.Line"/>); null when not known.</summary>
    public string? WaitLine { get; init; }

    /// <summary>Sorts the rows by <see cref="WaitLine"/>'s kind: those that start first, then each reason, paused last.</summary>
    public int WaitOrder { get; init; }

    /// <summary>What the last Download run found that the forecast can't see (<see cref="QueueWaitText.LastRun"/>).</summary>
    public string? LastRunLine { get; init; }

    public DateTimeOffset? LastRunAt { get; init; }

    /// <summary>Whether the last run failed it, so the row links the Errors page.</summary>
    public bool LastRunFailed { get; init; }

    /// <summary>Paused on the Queue page: waiting, but left by the Download job.</summary>
    public bool IsPaused => StartedAt is null && PausedAt is not null;

    /// <summary>The media type as the Search page names it; empty when not known.</summary>
    public string MediaTypeLabel => MediaType is { } mediaType ? MediaTypeLabels.Of(mediaType) : string.Empty;

    /// <summary>What kind of block the grabber is (<see cref="Statistics.StatisticsView.GrabberKinds"/>); null when not known.</summary>
    public string? GrabberKind { get; init; }

    /// <summary>
    /// Who selected it, as the page shows it: a list's name after "List: ", as the Follow job's names start with
    /// "Follow: "; other names as they are.
    /// </summary>
    public string? GrabberLabel => GrabberKind == "List" && GrabberName is { } name ? $"List: {name}" : GrabberName;

    /// <summary>Whether a block or a tag rule chose the qBittorrent or the folder, which the page then shows.</summary>
    public bool HasPlacement => ClientName is not null || SavePath is not null;

    /// <param name="entity">The selection.</param>
    /// <param name="kindOf">What kind of block a grabber name is, for <see cref="GrabberLabel"/>.</param>
    public static SelectedTorrentViewModel From(SelectedTorrentEntity entity, Func<string, string>? kindOf = null)
    {
        var metadata = TorrentMetadataSerializer.Deserialize(entity.MetadataJson);
        var tags = entity.TagsJson is null ? [] : JsonSerializer.Deserialize<List<string>>(entity.TagsJson) ?? [];
        var lastRun = entity.StartedAt is null ? QueueWaitText.LastRun(entity.LastOutcome, entity.LastOutcomeDetail) : null;
        return new SelectedTorrentViewModel(
            entity.Id, entity.MamId, metadata.Title, entity.CostDecision, entity.Category, tags,
            entity.GrabberName, entity.CreatedAt, entity.StartedAt, entity.ClientName, entity.SavePath, metadata.MediaType, metadata.TotalSizeBytes,
            entity.PausedAt)
        {
            Authors = metadata.Authors,
            GrabberKind = entity.GrabberName is { } name ? kindOf?.Invoke(name) : null,
            LastRunLine = lastRun,
            LastRunAt = lastRun is null ? null : entity.LastOutcomeAt,
            LastRunFailed = lastRun is not null && entity.LastOutcome == SelectedTorrentEntity.FailedOutcome,
        };
    }
}
