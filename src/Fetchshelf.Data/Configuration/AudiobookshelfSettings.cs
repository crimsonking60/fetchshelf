namespace Fetchshelf.Data.Configuration;

/// <summary>The optional `[audiobookshelf]` section. Absent entirely (null
/// on <see cref="FetchshelfSettings.Audiobookshelf"/>) means the integration is off.</summary>
public sealed class AudiobookshelfSettings
{
    public string Url { get; set; } = string.Empty;

    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// `browser_url`: the address Audiobookshelf is opened at in a browser, for the links to it, when that isn't
    /// <see cref="Url"/> (a Docker service name, say); null or empty for <see cref="Url"/>.
    /// </summary>
    public string? BrowserUrl { get; set; }

    /// <summary>The address of an Audiobookshelf item's page, for a link a browser follows.</summary>
    public string ItemLink(string absId) =>
        $"{(string.IsNullOrWhiteSpace(BrowserUrl) ? Url : BrowserUrl).TrimEnd('/')}/audiobookshelf/item/{absId}";

    public int Interval { get; set; } = 10;

    /// <summary>
    /// `scan_library`: asks Audiobookshelf to scan a library once its folders' files change, for libraries on a network
    /// share where its folder watcher sees nothing. Needs an admin user's token.
    /// </summary>
    public bool ScanLibrary { get; set; }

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
