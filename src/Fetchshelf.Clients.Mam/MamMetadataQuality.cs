using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Clients.Mam;

/// <summary>Rates the metadata MAM returned for a torrent, for the Quality pill on the Search page and a follow's finds.</summary>
public static class MamMetadataQuality
{
    /// <summary>See <see cref="MetadataQuality"/>.</summary>
    public static MetadataQualityRating Rate(MamTorrentRecord record) => MetadataQuality.Rate(new MetadataQualityFacts(
        HasAuthor: record.Authors.Values.Any(author => !string.IsNullOrWhiteSpace(author)),
        Description: record.Description,
        HasCover: !string.IsNullOrWhiteSpace(record.PosterType),
        HasGenres: record.GenreCategoryIds.Count > 0,
        IsAudio: MamTorrentMapper.EffectiveMediaTypeId(record) is 1 or 8,
        HasNarrator: record.Narrators.Values.Any(narrator => !string.IsNullOrWhiteSpace(narrator)),
        HasIdentifier: !string.IsNullOrWhiteSpace(record.Isbn),
        HasFileTypes: !string.IsNullOrWhiteSpace(record.FileTypesRaw)));
}
