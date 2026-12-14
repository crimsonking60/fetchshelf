using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Web.Pages;

/// <summary>
/// The Quality pill (<c>Shared/_QualityPill.cshtml</c>) of a search result or a follow's find: the worse of the metadata's
/// grade and the formats', with what is wrong in its tooltip.
/// </summary>
/// <param name="Format">How the formats fit the format list for the media type; null when no list applies.</param>
public sealed record QualityPillViewModel(MetadataQualityRating Metadata, FormatQualityRating? Format)
{
    public MetadataQualityGrade Grade => Format is { } format ? FormatQuality.Worse(Metadata.Grade, format.Grade) : Metadata.Grade;

    /// <summary>The pill's word for <see cref="Grade"/>.</summary>
    public string Label => Grade switch
    {
        MetadataQualityGrade.Good => "Good",
        MetadataQualityGrade.Lacking => "Lacking",
        _ => "Poor",
    };

    /// <summary>The tooltip's first line, what is wrong with the formats; null when nothing is.</summary>
    public string? FormatDetail => Format?.Issue;

    /// <summary>The tooltip's metadata line: what is missing, or that nothing is.</summary>
    public string MetadataDetail => Metadata.Missing.Count == 0
        ? "Author, file types, description, cover, genres and ISBN or ASIN are all there."
        : $"Missing: {string.Join(", ", Metadata.Missing)}.";
}
