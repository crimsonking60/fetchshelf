using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Organizer;

/// <summary>Computes a torrent's destination library folder.</summary>
public static class FolderNameComputer
{
    /// <summary>
    /// Computes the full destination folder under <paramref name="libraryDir"/>, laid out by <paramref name="layout"/>
    /// (<see cref="FolderLayout.Default"/> when null) with names cleaned by <paramref name="rules"/>. With
    /// <paramref name="markLanguage"/>, the book's folder ends with its language (<see cref="LanguageMark"/>).
    /// <paramref name="directoryExists"/> is consulted only for the narrator-exclusion collision
    /// fallback, so this remains a pure function of its inputs (no direct file-system access).
    /// </summary>
    public static string Compute(
        string libraryDir,
        TorrentMetadata metadata,
        bool excludeNarratorInLibraryDir,
        Func<string, bool> directoryExists,
        FolderLayout? layout = null,
        FileNameRules rules = FileNameRules.Posix,
        bool markLanguage = false)
    {
        layout ??= FolderLayout.Default;
        var values = Values(metadata);
        var suffix = markLanguage ? LanguageMark(metadata.Language) : string.Empty;
        string Path(IReadOnlyDictionary<string, string> tokens) =>
            System.IO.Path.Combine([libraryDir, .. layout.Render(tokens, rules, suffix)]);

        if (excludeNarratorInLibraryDir && metadata.Narrators.Count > 0)
        {
            var narratorless = Path(new Dictionary<string, string>(values) { ["narrator"] = string.Empty });
            if (!directoryExists(narratorless))
            {
                return narratorless;
            }
        }

        return Path(values);
    }

    /// <summary>
    /// The book's edition as names show it: empty when it has none, or when its series already ends with it in brackets,
    /// as a split collection's books do (<c>Lantern (Deluxe Edition)</c>), so a name doesn't say it twice.
    /// </summary>
    public static string EditionLabel(TorrentMetadata metadata) =>
        metadata.Edition is { Label: { Length: > 0 } label }
            && !metadata.Series.Any(s => s.Name.EndsWith($"({label})", StringComparison.OrdinalIgnoreCase))
            ? label
            : string.Empty;

    /// <summary>Each <see cref="FolderLayout.Tokens"/> token's value for <paramref name="metadata"/>, empty when the book has none.</summary>
    public static Dictionary<string, string> Values(TorrentMetadata metadata)
    {
        var series = SelectSeries(metadata.Series);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["author"] = metadata.Authors.Count > 0 ? metadata.Authors[0] : string.Empty,
            ["authors"] = string.Join(", ", metadata.Authors),
            ["series"] = series?.Name ?? string.Empty,
            ["series_number"] = series is null ? string.Empty : string.Join(", ", series.SortedEntries.Select(e => e.Display)),
            ["title"] = metadata.Title,
            ["edition"] = EditionLabel(metadata),
            ["narrator"] = metadata.Narrators.Count > 0 ? metadata.Narrators[0] : string.Empty,
            ["language"] = LanguageNameResolver.DisplayName(metadata.Language),
            ["year"] = metadata.UploadTime.Year.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// What a book's folder or file name ends with when its language is marked (`language_in_folder`): <c> (Greek)</c>, so
    /// two editions with the same title don't share a folder.
    /// </summary>
    public static string LanguageMark(Language language) => $" ({LanguageNameResolver.DisplayName(language)})";

    /// <summary>The series a book is placed by: the first with entries, else the first; null without one.</summary>
    public static Series? SelectSeries(IReadOnlyList<Series> series) =>
        series.FirstOrDefault(s => s.Entries.Count > 0) ?? series.FirstOrDefault();
}
