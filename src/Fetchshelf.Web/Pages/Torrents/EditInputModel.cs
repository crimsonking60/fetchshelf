using System.ComponentModel.DataAnnotations;
using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Web.Pages.Torrents;

/// <summary>Bound form fields for the manual metadata edit page.</summary>
public sealed class EditInputModel
{
    public string Title { get; set; } = string.Empty;

    public string Authors { get; set; } = string.Empty;

    public string Narrators { get; set; } = string.Empty;

    public string Series { get; set; } = string.Empty;

    /// <summary>
    /// The description as plain text: MAM's HTML is shown as the Books page shows it. Empty clears it; null, when the
    /// form didn't send it, keeps it.
    /// </summary>
    [DisplayFormat(ConvertEmptyStringToNull = false)]
    public string? Description { get; set; }

    /// <summary>The ISBN. Empty clears it; null, when the form didn't send it, keeps it.</summary>
    [DisplayFormat(ConvertEmptyStringToNull = false)]
    public string? Isbn { get; set; }

    public Language Language { get; set; } = Language.English;

    public LegacyCategory Category { get; set; } = LegacyCategory.AudiobookGeneralFiction;

    public List<string> Flags { get; set; } = [];

    /// <summary>
    /// Whether the form had the main category and genres (`genres = true`). Without them the stored ones are kept, so
    /// saving the form with the switch off never clears what MAM gave.
    /// </summary>
    public bool GenresShown { get; set; }

    /// <summary>"Fiction", "Nonfiction", or empty for neither.</summary>
    public string? Fiction { get; set; }

    /// <summary>The genres ticked, by MAM's ids.</summary>
    public List<int> Genres { get; set; } = [];

    public static EditInputModel From(TorrentMetadata metadata) => new()
    {
        Title = metadata.Title,
        Authors = string.Join('\n', metadata.Authors),
        Narrators = string.Join('\n', metadata.Narrators),
        Series = string.Join('\n', metadata.Series.Select(SeriesParser.FormatLine)),
        Description = DescriptionText.From(metadata.Description) ?? string.Empty,
        Isbn = metadata.Isbn ?? string.Empty,
        Language = metadata.Language,
        Category = metadata.LegacyCategory,
        Flags = Enum.GetValues<BookFlags>().Where(f => f != BookFlags.None && metadata.Flags.HasFlag(f)).Select(f => f.ToString()).ToList(),
        Fiction = metadata.FictionCategory?.ToString(),
        Genres = (metadata.GenreCategories ?? new HashSet<GenreCategory>()).Select(genre => (int)genre).ToList(),
    };

    /// <summary>
    /// Why the ISBN can't be saved, or null when it can: a changed ISBN must be a valid ISBN-10 or ISBN-13, or empty. One
    /// left as it was is kept, even when it isn't valid, as MAM's ISBN field sometimes holds something else.
    /// </summary>
    public string? IsbnError(TorrentMetadata? original) =>
        IsbnChanged(original) && !string.IsNullOrWhiteSpace(Isbn) && BookIdentifiers.Isbn(Isbn) is null
            ? "ISBN must be a valid ISBN-10 or ISBN-13 (hyphens and spaces are fine), or empty."
            : null;

    /// <summary>
    /// The form's values applied onto <paramref name="original"/>, the metadata the form was opened with, so the fields
    /// it doesn't show (MAM id, ASIN, file types, size, edition and more) survive the edit. Without original metadata,
    /// the rest is left empty. A description left as it was keeps MAM's HTML; a changed one is stored as HTML made from
    /// the text, marked as written by hand.
    /// </summary>
    public TorrentMetadata ToMetadata(TorrentMetadata? original)
    {
        var flags = Flags.Aggregate(BookFlags.None, (acc, f) => acc | Enum.Parse<BookFlags>(f));
        var baseline = original ?? new TorrentMetadata
        {
            MamId = 0,
            VipStatus = VipStatus.NotVip,
            MediaType = LegacyCategoryGroups.MediaTypeOf(Category),
            LegacyCategory = Category,
            Language = Language,
            Title = Title,
            MetadataSource = MetadataSource.Manual,
            UploadTime = DateTimeOffset.UtcNow,
        };

        var edited = baseline with
        {
            MediaType = LegacyCategoryGroups.MediaTypeOf(Category),
            LegacyCategory = Category,
            Language = Language,
            Flags = flags,
            Title = Title,
            Authors = SplitLines(Authors),
            Narrators = SplitLines(Narrators),
            Series = SplitLines(Series).Select(SeriesParser.ParseLine).ToList(),
            MetadataSource = MetadataSource.Manual,
        };

        if (DescriptionChanged(original))
        {
            var html = DescriptionText.ToHtml(Description);
            edited = edited with { Description = html, DescriptionEditedByHand = html is not null };
        }

        if (IsbnChanged(original))
        {
            edited = edited with { Isbn = string.IsNullOrWhiteSpace(Isbn) ? null : BookIdentifiers.Isbn(Isbn) ?? Isbn.Trim() };
        }

        return GenresShown
            ? edited with
            {
                FictionCategory = Enum.TryParse<FictionCategory>(Fiction, out var fiction) ? fiction : null,
                GenreCategories = Genres.Select(id => (GenreCategory)id).ToHashSet(),
            }
            : edited;
    }

    /// <summary>
    /// Whether the description differs from the one the form was opened with, as text: the line breaks a browser sends
    /// and spaces at the ends of lines don't count.
    /// </summary>
    private bool DescriptionChanged(TorrentMetadata? original) =>
        Description is not null && !string.Equals(Lines(Description), Lines(DescriptionText.From(original?.Description)), StringComparison.Ordinal);

    private static string Lines(string? text) =>
        string.Join('\n', (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => line.TrimEnd())).Trim();

    private bool IsbnChanged(TorrentMetadata? original) =>
        Isbn is not null && !string.Equals(Isbn.Trim(), (original?.Isbn ?? string.Empty).Trim(), StringComparison.Ordinal);

    private static List<string> SplitLines(string? text) => (text ?? string.Empty)
        .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .ToList();
}
