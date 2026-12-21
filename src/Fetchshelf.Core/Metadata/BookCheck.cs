using System.Globalization;

namespace Fetchshelf.Core.Metadata;

/// <summary>How much a finding of a book file's check (an epub's or a comic's) matters.</summary>
public enum BookCheckSeverity
{
    /// <summary>The book won't read properly.</summary>
    Error,

    /// <summary>It may not read properly, or something is unusual.</summary>
    Warning,

    /// <summary>Worth knowing.</summary>
    Note,
}

/// <summary>What part of the file a finding is about.</summary>
public enum BookCheckArea
{
    Structure,

    /// <summary>A comic's pages.</summary>
    Pages,
    Metadata,
    Content,
}

/// <summary>One finding of a book file's check, with the files it is about (perhaps only the first few of them).</summary>
public sealed record BookCheckFinding(BookCheckSeverity Severity, BookCheckArea Area, string Text, IReadOnlyList<string> Files)
{
    public BookCheckFinding(BookCheckSeverity severity, BookCheckArea area, string text)
        : this(severity, area, text, [])
    {
    }
}

/// <summary>The checks the epub and comic checks share, and how both word their findings.</summary>
public static class BookCheckRules
{
    /// <summary>A finding lists this many of its files at most.</summary>
    public const int ListedFiles = 5;

    /// <summary>An entry larger than this, uncompressed, is unusual, and the readers don't serve it.</summary>
    public const long LargeEntry = 50L * 1024 * 1024;

    private static readonly HashSet<string> Executables = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".sh", ".ps1", ".vbs", ".jar", ".apk", ".scr", ".lnk", ".msi", ".com",
    };

    private static readonly HashSet<string> Archives = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".gz", ".tgz", ".tar", ".bz2", ".xz", ".epub", ".cbz", ".cbr",
    };

    /// <summary>Whether a file in a book's archive is a program or another archive, which a book doesn't need.</summary>
    public static bool IsProgramOrArchive(string name) =>
        Executables.Contains(Path.GetExtension(name)) || Archives.Contains(Path.GetExtension(name));

    /// <summary>Whether an entry's name could reach outside the folder it is unpacked into, or can't be shown as it is.</summary>
    public static bool UnsafeName(string name) =>
        name.StartsWith('/') || name.Contains('\\', StringComparison.Ordinal) || name.Split('/').Contains("..")
        || (name.Length > 1 && name[1] == ':' && char.IsAsciiLetter(name[0])) || name.Any(char.IsControl);

    /// <summary>A name with its control characters shown as "?".</summary>
    public static string Printable(string name) => string.Concat(name.Select(c => char.IsControl(c) ? '?' : c));

    /// <summary>Whether an entry is very large, or compressed over 100 to 1 as a zip bomb is.</summary>
    public static bool SuspiciousSize(long length, long compressedLength) =>
        length > LargeEntry || (length > 1024 * 1024 && compressedLength > 0 && length / compressedLength > 100);

    /// <summary>A finding about files, listing the first <see cref="ListedFiles"/> and saying how many there are past that.</summary>
    public static BookCheckFinding Listed(BookCheckSeverity severity, BookCheckArea area, string text, IReadOnlyCollection<string> files) =>
        new(severity, area, files.Count > ListedFiles ? $"{text} ({files.Count} files, the first {ListedFiles} listed)." : $"{text}.", files.Take(ListedFiles).ToList());

    /// <summary>Whether a file's title is the book's, with the library's normalization; a subtitle on either side doesn't count.</summary>
    public static bool SameTitle(string fileTitle, string bookTitle)
    {
        var file = TitleNormalizer.Normalize(fileTitle);
        var known = TitleNormalizer.Normalize(bookTitle);
        return file.Length == 0 || known.Length == 0 || file.StartsWith(known, StringComparison.Ordinal) || known.StartsWith(file, StringComparison.Ordinal);
    }

    /// <summary>Whether one of a file's creators is one of the book's authors, also in "Last, First" order.</summary>
    public static bool SameAuthors(IEnumerable<string> creators, IEnumerable<string> authors)
    {
        var keys = authors.SelectMany(a => new[] { PersonNameKey.Of(a), PersonNameKey.WithoutMiddleInitials(a) }).Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
        return creators.Any(creator =>
        {
            // "Herbert, Frank" is the file-as order some files use as the name.
            var forms = creator.Split(',') is [var last, var first] ? new[] { creator, $"{first.Trim()} {last.Trim()}" } : [creator];
            return forms.Any(form => keys.Contains(PersonNameKey.Of(form)) || keys.Contains(PersonNameKey.WithoutMiddleInitials(form)));
        });
    }

    /// <summary>A count with the word that goes with it: "1 file", "3 files".</summary>
    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count} {many}";

    /// <summary>A size as people read it: "812 KB", "1.4 MB".</summary>
    public static string SizeText(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} bytes" : string.Create(CultureInfo.InvariantCulture, $"{size:0.#} {units[unit]}");
    }

    /// <summary>A severity as the check names it.</summary>
    public static string SeverityName(BookCheckSeverity severity) => severity switch
    {
        BookCheckSeverity.Error => "Error",
        BookCheckSeverity.Warning => "Warning",
        _ => "Note",
    };

    /// <summary>The findings counted, such as "1 warning, 4 notes", or "nothing found".</summary>
    public static string Summary(IReadOnlyCollection<BookCheckFinding> findings)
    {
        var parts = new[] { BookCheckSeverity.Error, BookCheckSeverity.Warning, BookCheckSeverity.Note }
            .Select(severity => (severity, count: findings.Count(f => f.Severity == severity)))
            .Where(c => c.count > 0)
            .Select(c => $"{c.count} {SeverityName(c.severity).ToLowerInvariant()}{(c.count == 1 ? "" : "s")}")
            .ToList();
        return parts.Count == 0 ? "nothing found" : string.Join(", ", parts);
    }
}
