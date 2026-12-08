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
    long SizeBytes = 0)
{
    /// <summary>The media type as the Search page names it; empty when not known.</summary>
    public string MediaTypeLabel => MediaType is { } mediaType ? MediaTypeLabels.Of(mediaType) : string.Empty;

    /// <summary>Whether a block or a tag rule chose the qBittorrent or the folder, which the page then shows.</summary>
    public bool HasPlacement => ClientName is not null || SavePath is not null;

    public static SelectedTorrentViewModel From(SelectedTorrentEntity entity)
    {
        var metadata = TorrentMetadataSerializer.Deserialize(entity.MetadataJson);
        var tags = entity.TagsJson is null ? [] : JsonSerializer.Deserialize<List<string>>(entity.TagsJson) ?? [];
        return new SelectedTorrentViewModel(
            entity.Id, entity.MamId, metadata.Title, entity.CostDecision, entity.Category, tags,
            entity.GrabberName, entity.CreatedAt, entity.StartedAt, entity.ClientName, entity.SavePath, metadata.MediaType, metadata.TotalSizeBytes);
    }
}
