namespace Fetchshelf.Data.Configuration;

/// <summary>The optional `[audiobookshelf]` section. Absent entirely (null
/// on <see cref="FetchshelfSettings.Audiobookshelf"/>) means the integration is off.</summary>
public sealed class AudiobookshelfSettings
{
    public string Url { get; set; } = string.Empty;

    public string Token { get; set; } = string.Empty;

    public int Interval { get; set; } = 10;

    /// <summary>
    /// `media_type`: the media types kept in step with Audiobookshelf (<c>MediaType</c> names, any case); empty for every
    /// type.
    /// </summary>
    public List<string> MediaType { get; set; } = [];

    /// <summary>
    /// Maps a path prefix as seen by Audiobookshelf to a path prefix as seen by Fetchshelf: the same order as
    /// qBittorrent's `path_mapping`.
    /// </summary>
    public Dictionary<string, string> PathMapping { get; set; } = [];

    /// <summary>
    /// <see cref="MediaType"/> as the media types' own names (as <c>Torrents.MediaType</c> holds them); null for every type.
    /// The names are checked when the configuration is loaded.
    /// </summary>
    public IReadOnlySet<string>? MediaTypeNames() =>
        MediaType.Count == 0
            ? null
            : MediaType.Select(name => SharedFilterConfigMapper.ParseMediaType(name).ToString()).ToHashSet(StringComparer.Ordinal);

    /// <summary><see cref="PathMapping"/> turned around, for translating Fetchshelf's paths into Audiobookshelf's.</summary>
    public Dictionary<string, string> FetchshelfToAbsMapping() =>
        PathMapping.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
}
