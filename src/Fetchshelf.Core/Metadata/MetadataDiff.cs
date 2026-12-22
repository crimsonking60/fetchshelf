namespace Fetchshelf.Core.Metadata;

/// <summary>One changed field in an Updated event, with its old and new value as shown to the user.</summary>
public sealed record FieldChange(string Field, string From, string To);

/// <summary>The fields an Updated event records when a torrent's metadata changes.</summary>
public static class MetadataDiff
{
    /// <summary>
    /// Every field an Updated event can record, in the order <see cref="ByHand"/> records them, and last
    /// <see cref="FirstPublished"/>, which the Edit page records on its own.
    /// </summary>
    public static readonly IReadOnlyList<string> Fields =
        ["Title", "Authors", "Narrators", "Series", "Language", "LegacyCategory", "MainCategory", "Genres", "Flags", "Description", "Isbn", FirstPublished];

    /// <summary>How much of a description an Updated event shows, before an ellipsis.</summary>
    private const int DescriptionShown = 60;

    /// <summary>The first published year set by hand, which isn't part of the metadata.</summary>
    public const string FirstPublished = "FirstPublished";

    /// <summary>The recorded fields that differ, in a fixed order; empty when none does.</summary>
    public static List<FieldChange> Between(TorrentMetadata from, TorrentMetadata to)
    {
        var changes = new List<FieldChange>();
        AddIfChanged(changes, "Title", from.Title, to.Title);
        AddIfChanged(changes, "Authors", string.Join(", ", from.Authors), string.Join(", ", to.Authors));
        AddIfChanged(changes, "Narrators", string.Join(", ", from.Narrators), string.Join(", ", to.Narrators));
        AddIfChanged(changes, "Series", SeriesText(from), SeriesText(to));
        AddIfChanged(changes, "Language", from.Language.ToString(), to.Language.ToString());
        AddIfChanged(changes, "LegacyCategory", from.LegacyCategory.ToString(), to.LegacyCategory.ToString());
        AddIfChanged(changes, "MainCategory", MainCategoryText(from), MainCategoryText(to));
        AddIfChanged(changes, "Genres", GenresText(from), GenresText(to));
        AddIfChanged(changes, "Flags", from.Flags.ToString(), to.Flags.ToString());
        return changes;
    }

    /// <summary>
    /// The fields an edit by hand changed: those of <see cref="Between"/>, and the description and ISBN, which only the
    /// Edit page changes. MAM's own changes to them aren't recorded, as they are kept with the rest of MAM's details
    /// only when another field changes as well.
    /// </summary>
    public static List<FieldChange> ByHand(TorrentMetadata from, TorrentMetadata to)
    {
        var changes = Between(from, to);
        var fromText = DescriptionText.From(from.Description) ?? string.Empty;
        var toText = DescriptionText.From(to.Description) ?? string.Empty;
        if (!string.Equals(fromText, toText, StringComparison.Ordinal))
        {
            changes.Add(new FieldChange("Description", Shortened(fromText), Shortened(toText)));
        }

        AddIfChanged(changes, "Isbn", from.Isbn ?? string.Empty, to.Isbn ?? string.Empty);
        return changes;
    }

    /// <summary>A description's start, on one line.</summary>
    private static string Shortened(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= DescriptionShown ? line : line[..DescriptionShown].TrimEnd() + "…";
    }

    /// <summary>Every series on one line, as the edit page writes them: <c>Name #1,2; Other</c>.</summary>
    private static string MainCategoryText(TorrentMetadata metadata) =>
        metadata.FictionCategory is { } main ? GenreLabels.FictionLabel(main) : string.Empty;

    private static string GenresText(TorrentMetadata metadata) =>
        string.Join(", ", (metadata.GenreCategories ?? new HashSet<GenreCategory>()).Order().Select(GenreLabels.Label));

    private static string SeriesText(TorrentMetadata metadata) => string.Join("; ", metadata.Series.Select(SeriesParser.FormatLine));

    private static void AddIfChanged(List<FieldChange> changes, string field, string from, string to)
    {
        if (!string.Equals(from, to, StringComparison.Ordinal))
        {
            changes.Add(new FieldChange(field, from, to));
        }
    }
}
