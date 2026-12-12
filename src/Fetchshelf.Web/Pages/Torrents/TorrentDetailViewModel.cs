using Fetchshelf.Clients.QBittorrent;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;

namespace Fetchshelf.Web.Pages.Torrents;

/// <summary>Display model for the Torrent detail page.</summary>
public sealed record TorrentDetailViewModel(
    string Id,
    TorrentMetadata Metadata,
    string? LibraryPath,
    IReadOnlyList<LinkedFileRecord> LinkedFiles,
    string? LibraryMismatchState,
    string? ReplacedWithTorrentId,
    DateTimeOffset? UnlinkedAt,
    DateTimeOffset? RemovedFromMamAt,
    IReadOnlyList<EventEntity> Events,
    QBittorrentTorrent? ClientState,
    string? AbsLink,
    string? MamLink)
{
    /// <param name="abs">The `[audiobookshelf]` section, for the link to the book there; null when not configured.</param>
    /// <param name="mamBaseUrl">MAM's base URL; torrents without a MAM id (0) get no MAM link.</param>
    public static TorrentDetailViewModel From(
        TorrentEntity entity, IReadOnlyList<EventEntity> events, QBittorrentTorrent? clientState, AudiobookshelfSettings? abs, string mamBaseUrl) => new(
        entity.Id,
        TorrentMetadataSerializer.Deserialize(entity.MetadataJson),
        entity.LibraryPath,
        DeserializeLinkedFiles(entity.LinkedFilesJson),
        entity.LibraryMismatchState,
        entity.ReplacedWithTorrentId,
        entity.UnlinkedAt,
        entity.RemovedFromMamAt,
        events,
        clientState,
        entity.AbsId is not null && abs is not null ? abs.ItemLink(entity.AbsId) : null,
        entity.MamId > 0 ? $"{mamBaseUrl.TrimEnd('/')}/t/{entity.MamId}" : null);

    private static IReadOnlyList<LinkedFileRecord> DeserializeLinkedFiles(string? json) =>
        json is null ? [] : System.Text.Json.JsonSerializer.Deserialize<List<LinkedFileRecord>>(json) ?? [];
}
