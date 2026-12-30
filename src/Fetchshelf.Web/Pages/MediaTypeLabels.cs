using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Web.Pages;

/// <summary>
/// A media type as every page names it. Settings, addresses and exports use the enum's own names (<c>ComicBook</c>);
/// only what is shown comes from here.
/// </summary>
public static class MediaTypeLabels
{
    public static string Of(MediaType mediaType) => mediaType switch
    {
        MediaType.Audiobook => "Audiobook",
        MediaType.Ebook => "Ebook",
        MediaType.Musicology => "Musicology",
        MediaType.Radio => "Radio",
        MediaType.Manga => "Manga",
        MediaType.ComicBook => "Comic book",
        MediaType.PeriodicalEbook => "Periodical (ebook)",
        MediaType.PeriodicalAudiobook => "Periodical (audiobook)",
        _ => "Unknown",
    };

    /// <summary>The label of a media type stored by its name; a name that isn't one is shown as it is.</summary>
    public static string OfName(string name) =>
        Enum.TryParse<MediaType>(name, out var known) && Enum.IsDefined(known) ? Of(known) : name;

    /// <summary>A follow find's: its media type when recorded, else its side, as finds recorded before media types were kept have only that.</summary>
    public static string OfFind(string? mediaType, string mediaSide) =>
        Enum.TryParse<MediaType>(mediaType, out var known) && Enum.IsDefined(known) ? Of(known)
        : mediaSide == "Audio" ? "Audiobook" : "Ebook";
}
