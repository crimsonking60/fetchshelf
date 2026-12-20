using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Fetchshelf.Core.Metadata;

/// <summary>How much a finding of the epub check matters.</summary>
public enum EpubSeverity
{
    /// <summary>The book won't read properly.</summary>
    Error,

    /// <summary>It may not read properly, or something is unusual.</summary>
    Warning,

    /// <summary>Worth knowing.</summary>
    Note,
}

/// <summary>What part of the epub a finding is about.</summary>
public enum EpubArea
{
    Structure,
    Metadata,
    Content,
}

/// <summary>One finding of the epub check, with the files it is about (perhaps only the first few of them).</summary>
public sealed record EpubFinding(EpubSeverity Severity, EpubArea Area, string Text, IReadOnlyList<string> Files)
{
    public EpubFinding(EpubSeverity severity, EpubArea area, string text)
        : this(severity, area, text, [])
    {
    }
}

/// <summary>The book as Fetchshelf knows it, which the epub's own metadata is compared with.</summary>
public sealed record EpubBookFacts(string Title, IReadOnlyList<string> Authors, Language Language);

/// <summary>What the epub check found, and the package the reader shows when it could be read.</summary>
/// <param name="Summary">Details shown as they are, such as the publisher, not findings.</param>
public sealed record EpubReport(
    IReadOnlyList<EpubFinding> Findings,
    EpubPackage? Package,
    IReadOnlyList<(string Label, string Value)> Summary,
    int Chapters,
    int Images,
    long Size)
{
    /// <summary>The most serious finding's severity; null when there are none.</summary>
    public EpubSeverity? Worst => Findings.Count == 0 ? null : Findings.Min(f => f.Severity);

    /// <summary>Whether the reader can show the book: its package was read and it has chapters.</summary>
    public bool Readable => Package is not null && Package.Spine.Any(s => s.Item is not null);
}

/// <summary>
/// The epub check of the Books page's reader: the file's structure, its metadata compared with the book's, and content
/// a book doesn't need, such as scripts and remote resources. It reads the zip's entries and never writes anything.
/// </summary>
public static partial class EpubInspector
{
    /// <summary>An XHTML, SVG or CSS file is scanned up to this much.</summary>
    public const long DefaultEntryScanLimit = 10L * 1024 * 1024;

    /// <summary>The scan stops after this much in all.</summary>
    public const long DefaultTotalScanLimit = 200L * 1024 * 1024;

    /// <summary>An entry larger than this, uncompressed, is unusual, and the reader doesn't serve it.</summary>
    public const long LargeEntry = 50L * 1024 * 1024;

    private const int ListedFiles = 5;

    private static readonly XNamespace Opf = EpubZip.Opf;
    private static readonly XNamespace Enc = "http://www.w3.org/2001/04/xmlenc#";

    private static readonly HashSet<string> FontObfuscation = new(StringComparer.Ordinal)
    {
        "http://www.idpf.org/2008/embedding",
        "http://ns.adobe.com/pdf/enc#RC",
    };

    private static readonly HashSet<string> Executables = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".sh", ".ps1", ".vbs", ".jar", ".apk", ".scr", ".lnk", ".msi", ".com",
    };

    private static readonly HashSet<string> Archives = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".gz", ".tgz", ".tar", ".bz2", ".xz", ".epub", ".cbz", ".cbr",
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".svg", ".avif", ".bmp",
    };

    private static readonly HashSet<string> PlaceholderTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "unknown", "untitled", "no title", "title", "new book",
    };

    private static readonly HashSet<string> PlaceholderAuthors = new(StringComparer.OrdinalIgnoreCase)
    {
        "unknown", "unknown author", "author", "no author", "various",
    };

    private static readonly string[] FileNameEndings = [".epub", ".doc", ".docx", ".rtf", ".txt", ".pdf", ".htm", ".html", ".xhtml", ".mobi", ".odt", ".indd"];

    /// <summary>
    /// Checks the epub in <paramref name="epub"/>; <paramref name="book"/> is the book as Fetchshelf knows it, compared
    /// with the epub's metadata when given. Never throws for a damaged file: that is a finding.
    /// </summary>
    public static EpubReport Inspect(
        Stream epub, EpubBookFacts? book, long entryScanLimit = DefaultEntryScanLimit, long totalScanLimit = DefaultTotalScanLimit)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(epub, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException)
        {
            return new EpubReport(
                [new EpubFinding(EpubSeverity.Error, EpubArea.Structure, "The file isn't a zip, or is a damaged one: it isn't an epub that can be opened.")],
                null, [], 0, 0, epub.CanSeek ? epub.Length : 0);
        }

        using (zip)
        {
            return new Inspection(zip, book, entryScanLimit, totalScanLimit).Run();
        }
    }

    /// <summary>Whether an epub's <c>dc:language</c> (such as "en", "en-US", "eng" or "English") names the language.</summary>
    public static bool SameLanguage(string code, Language language)
    {
        if (LanguageCodes.For(language) is not { } expected)
        {
            return true;
        }

        var trimmed = code.Trim();
        if (string.Equals(trimmed, language.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var primary = trimmed.Split('-', '_')[0].ToLowerInvariant();
        var three = primary.Length switch
        {
            2 => TwoLetter.GetValueOrDefault(primary),
            3 => Bibliographic.GetValueOrDefault(primary, primary),
            _ => null,
        };

        // A code not known here can't be told apart, so it isn't called different.
        return three is null || three == expected;
    }

    private static readonly Dictionary<string, string> TwoLetter = new(StringComparer.Ordinal)
    {
        ["en"] = "eng",
        ["zh"] = "zho",
        ["gu"] = "guj",
        ["es"] = "spa",
        ["kn"] = "kan",
        ["my"] = "mya",
        ["th"] = "tha",
        ["hi"] = "hin",
        ["mr"] = "mar",
        ["te"] = "tel",
        ["ta"] = "tam",
        ["jv"] = "jav",
        ["vi"] = "vie",
        ["pa"] = "pan",
        ["ur"] = "urd",
        ["ru"] = "rus",
        ["af"] = "afr",
        ["bg"] = "bul",
        ["ca"] = "cat",
        ["cs"] = "ces",
        ["da"] = "dan",
        ["nl"] = "nld",
        ["fi"] = "fin",
        ["gd"] = "gla",
        ["uk"] = "ukr",
        ["el"] = "ell",
        ["he"] = "heb",
        ["iw"] = "heb",
        ["hu"] = "hun",
        ["tl"] = "tgl",
        ["ro"] = "ron",
        ["sr"] = "srp",
        ["ar"] = "ara",
        ["ms"] = "msa",
        ["pt"] = "por",
        ["bn"] = "ben",
        ["fr"] = "fra",
        ["de"] = "deu",
        ["ja"] = "jpn",
        ["fa"] = "fas",
        ["sv"] = "swe",
        ["ko"] = "kor",
        ["tr"] = "tur",
        ["it"] = "ita",
        ["pl"] = "pol",
        ["la"] = "lat",
        ["no"] = "nor",
        ["nb"] = "nor",
        ["nn"] = "nor",
        ["hr"] = "hrv",
        ["lt"] = "lit",
        ["bs"] = "bos",
        ["id"] = "ind",
        ["sl"] = "slv",
        ["ga"] = "gle",
        ["gv"] = "glv",
        ["ml"] = "mal",
        ["sa"] = "san",
        ["et"] = "est",
        ["lv"] = "lav",
        ["is"] = "isl",
    };

    /// <summary>ISO 639-2 bibliographic codes, and Norwegian's written forms, as the codes Fetchshelf uses.</summary>
    private static readonly Dictionary<string, string> Bibliographic = new(StringComparer.Ordinal)
    {
        ["chi"] = "zho",
        ["cze"] = "ces",
        ["dut"] = "nld",
        ["gre"] = "ell",
        ["rum"] = "ron",
        ["may"] = "msa",
        ["per"] = "fas",
        ["fre"] = "fra",
        ["ger"] = "deu",
        ["ice"] = "isl",
        ["bur"] = "mya",
        ["nob"] = "nor",
        ["nno"] = "nor",
    };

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

    [GeneratedRegex(@"<(?:[\w-]+:)?script\b", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex ScriptElement();

    [GeneratedRegex(@"<[A-Za-z][^<>]*\son[a-z]+\s*=", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex EventAttribute();

    [GeneratedRegex(@"(?:href|src|action|formaction|data)\s*=\s*[""']?\s*javascript:", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex JavascriptUrl();

    [GeneratedRegex(
        @"<(?:[\w-]+:)?(?:img|image|script|link|source|audio|video|track|input|iframe|embed|object|use|feImage)\b[^<>]*\s(?:src|poster|href|xlink:href|data|srcset)\s*=\s*[""']?\s*(?:https?:)?//",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex RemoteAttribute();

    [GeneratedRegex(@"(?:url\(\s*[""']?\s*(?:https?:)?//|@import\s+(?:url\(\s*)?[""']?\s*(?:https?:)?//)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex RemoteCss();

    [GeneratedRegex(@"<(?:[\w-]+:)?(?:iframe|object|embed|form)\b", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex EmbeddedElement();

    [GeneratedRegex(@"<meta\b[^<>]*http-equiv\s*=\s*[""']?\s*refresh", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex MetaRefresh();

    private static EpubFinding Listed(EpubSeverity severity, EpubArea area, string text, IReadOnlyCollection<string> files) =>
        new(severity, area, files.Count > ListedFiles ? $"{text} ({files.Count} files, the first {ListedFiles} listed)." : $"{text}.", files.Take(ListedFiles).ToList());

    private static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count} {many}";

    private sealed class Inspection(ZipArchive zip, EpubBookFacts? book, long entryScanLimit, long totalScanLimit)
    {
        private readonly List<EpubFinding> _findings = [];
        private readonly List<(string, string)> _summary = [];
        private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
        private readonly HashSet<string> _cutShort = new(StringComparer.Ordinal);
        private readonly List<string> _damaged = [];
        private EpubPackage? _package;

        public EpubReport Run()
        {
            var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
            var names = entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
            CheckMimetype();
            try
            {
                _package = EpubPackage.Read(zip, out var problem);
                if (problem is not null)
                {
                    _findings.Add(new EpubFinding(EpubSeverity.Error, EpubArea.Structure, problem));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Error, EpubArea.Structure, "The package document can't be read from the zip: the file is damaged."));
            }

            ScanTexts(entries);
            if (_package is { } package)
            {
                CheckPackage(package, names);
                CheckChapters(package);
                CheckDrm(names);
                CheckToc(package, names);
                CheckUnlisted(package, entries);
                CheckMetadata(package, names);
            }
            else
            {
                CheckDrm(names);
            }

            CheckContent(entries);
            if (_damaged.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Error, EpubArea.Structure, "Files in the zip are damaged and can't be read", _damaged));
            }

            var size = entries.Sum(e => e.Length);
            CheckSizes(entries, size);
            var images = _package?.Manifest.Count(i => i.IsImage)
                ?? entries.Count(e => ImageExtensions.Contains(Path.GetExtension(e.FullName)));
            return new EpubReport(
                _findings.OrderBy(f => f.Severity).ThenBy(f => f.Area).ToList(),
                _package,
                _summary,
                _package?.Spine.Count ?? 0,
                images,
                size);
        }

        private void CheckMimetype()
        {
            var entries = zip.Entries;
            if (zip.GetEntry("mimetype") is not { } mimetype)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Structure, "There is no mimetype file, which marks the zip as an epub; some e-readers refuse it."));
                return;
            }

            var problems = new List<string>();
            if (entries.Count > 0 && entries[0] != mimetype)
            {
                problems.Add("isn't the zip's first file");
            }

            if (mimetype.CompressedLength != mimetype.Length)
            {
                problems.Add("is compressed");
            }

            if (ReadSmall(mimetype) is { } text && text.Trim() != "application/epub+zip")
            {
                problems.Add($"says \"{Shorten(text.Trim(), 40)}\", not application/epub+zip");
            }

            if (problems.Count > 0)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Structure, $"The mimetype file {string.Join(" and ", problems)}; some e-readers refuse such a file."));
            }
        }

        private string? ReadSmall(ZipArchiveEntry entry)
        {
            if (entry.Length > 1024)
            {
                return null;
            }

            try
            {
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                _damaged.Add(entry.FullName);
                return null;
            }
        }

        private void CheckPackage(EpubPackage package, HashSet<string> names)
        {
            if (package.Spine.Count == 0)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Error, EpubArea.Structure, "The reading order (spine) is empty: the book has no chapters to show."));
            }

            var unknown = package.Spine.Where(s => s.Item is null).Select(s => s.IdRef).Distinct().ToList();
            if (unknown.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Error, EpubArea.Structure, "The reading order names items the manifest doesn't have", unknown));
            }

            var spinePaths = package.Spine.Where(s => s.Item is not null).Select(s => s.Item!.Path).ToHashSet(StringComparer.Ordinal);
            var missing = package.Manifest.Where(i => !names.Contains(i.Path)).Select(i => i.Path).Distinct().ToList();
            var missingChapters = missing.Where(spinePaths.Contains).ToList();
            var missingOthers = missing.Where(p => !spinePaths.Contains(p)).ToList();
            if (missingChapters.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Error, EpubArea.Structure, "Chapters the package lists aren't in the zip", missingChapters));
            }

            if (missingOthers.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Warning, EpubArea.Structure, "Files the package lists aren't in the zip", missingOthers));
            }

            var details = new List<string>();
            if (package.Version is { Length: > 0 } version)
            {
                details.Add($"EPUB {version}");
            }

            if (package.FixedLayout)
            {
                details.Add("fixed layout");
            }

            if (details.Count > 0)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Note, EpubArea.Structure, string.Join(", ", details) + "."));
            }
        }

        private void CheckChapters(EpubPackage package)
        {
            var broken = new List<string>();
            foreach (var path in package.Spine.Where(s => s.Item is not null).Select(s => s.Item!.Path).Distinct())
            {
                if (!_texts.TryGetValue(path, out var text) || _cutShort.Contains(path))
                {
                    continue;
                }

                if (WellFormedProblem(text) is { } line)
                {
                    broken.Add($"{path} (line {line})");
                }
            }

            if (broken.Count > 0)
            {
                _findings.Add(Listed(
                    EpubSeverity.Warning, EpubArea.Structure,
                    "Chapters aren't well-formed XHTML: browsers and the reader here show them, some e-readers may not", broken));
            }
        }

        private void CheckDrm(HashSet<string> names)
        {
            var drm = new List<string>();
            if (names.Contains("META-INF/rights.xml"))
            {
                drm.Add("Adobe ADEPT (META-INF/rights.xml)");
            }

            if (names.Contains("META-INF/license.lcpl"))
            {
                drm.Add("Readium LCP (META-INF/license.lcpl)");
            }

            if (names.Contains("META-INF/sinf.xml"))
            {
                drm.Add("Apple FairPlay (META-INF/sinf.xml)");
            }

            var fontsOnly = false;
            if (zip.GetEntry("META-INF/encryption.xml") is { } encryption)
            {
                try
                {
                    XDocument document;
                    using (var stream = encryption.Open())
                    {
                        document = EpubZip.Load(stream);
                    }

                    var algorithms = document.Descendants(Enc + "EncryptedData")
                        .Select(data => (string?)data.Element(Enc + "EncryptionMethod")?.Attribute("Algorithm") ?? string.Empty)
                        .ToList();
                    if (algorithms.Any(a => !FontObfuscation.Contains(a)))
                    {
                        if (drm.Count == 0)
                        {
                            drm.Add("META-INF/encryption.xml encrypts the content");
                        }
                    }
                    else if (algorithms.Count > 0)
                    {
                        fontsOnly = true;
                    }
                }
                catch (XmlException)
                {
                    _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Structure, "META-INF/encryption.xml isn't well-formed XML, so what it encrypts can't be told."));
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    _damaged.Add(encryption.FullName);
                }
            }

            if (drm.Count > 0)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Error, EpubArea.Structure, $"DRM-protected: the text can't be read. {string.Join("; ", drm)}."));
            }
            else if (fontsOnly)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Note, EpubArea.Structure, "Embedded fonts are obfuscated, as publishers do to protect them; the text isn't affected, though the reader here shows the fonts as missing."));
            }
        }

        private void CheckToc(EpubPackage package, HashSet<string> names)
        {
            if (package.TocProblem is { } problem)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Structure, problem));
                return;
            }

            if (package.TocPath is null)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Structure, "There is no table of contents (neither a nav document nor toc.ncx)."));
                return;
            }

            var missing = package.TocTargets.Where(t => !names.Contains(t)).Distinct().ToList();
            if (missing.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Warning, EpubArea.Structure, "The table of contents points at files that aren't in the zip", missing));
            }
        }

        private void CheckUnlisted(EpubPackage package, List<ZipArchiveEntry> entries)
        {
            var listed = package.Manifest.Select(i => i.Path).ToHashSet(StringComparer.Ordinal);
            var unlisted = entries.Select(e => e.FullName)
                .Where(n => n != "mimetype" && n != package.OpfPath && !n.StartsWith("META-INF/", StringComparison.Ordinal) && !listed.Contains(n))
                .ToList();
            if (unlisted.Count > 0)
            {
                _findings.Add(Listed(
                    EpubSeverity.Note, EpubArea.Structure, $"{Count(unlisted.Count, "file in the zip isn't", "files in the zip aren't")} listed in the package", unlisted));
            }
        }

        private void CheckMetadata(EpubPackage package, HashSet<string> names)
        {
            var metadata = package.Metadata;
            var title = metadata.Titles.FirstOrDefault(t => t.Length > 0);
            var creators = metadata.Creators.Where(c => c.Length > 0).ToList();
            if (title is null)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Metadata, "The epub gives no title."));
            }
            else if (PlaceholderTitles.Contains(title))
            {
                _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Metadata, $"The epub's title is a placeholder: \"{title}\"."));
            }
            else if (FileNameEndings.Any(ending => title.EndsWith(ending, StringComparison.OrdinalIgnoreCase)))
            {
                _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Metadata, $"The epub's title is a file name: \"{title}\"."));
            }
            else if (book is not null && !SameTitle(title, book.Title))
            {
                _findings.Add(new EpubFinding(EpubSeverity.Note, EpubArea.Metadata, $"The epub's title is \"{title}\"; the book's is \"{book.Title}\"."));
            }

            if (creators.Count == 0)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Metadata, "The epub names no author."));
            }
            else if (creators.FirstOrDefault(PlaceholderAuthors.Contains) is { } placeholder)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Warning, EpubArea.Metadata, $"The epub's author is a placeholder: \"{placeholder}\"."));
            }
            else if (book is { Authors.Count: > 0 } && !SameAuthors(creators, book.Authors))
            {
                _findings.Add(new EpubFinding(
                    EpubSeverity.Note, EpubArea.Metadata,
                    $"The epub's authors are {string.Join(", ", creators.Select(c => $"\"{c}\""))}; the book's are {string.Join(", ", book.Authors.Select(a => $"\"{a}\""))}."));
            }

            var language = metadata.Languages.FirstOrDefault(l => l.Length > 0);
            if (language is null)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Note, EpubArea.Metadata, "The epub gives no language."));
            }
            else if (book is not null && !SameLanguage(language, book.Language))
            {
                _findings.Add(new EpubFinding(
                    EpubSeverity.Note, EpubArea.Metadata, $"The epub's language is \"{language}\"; the book's is {LanguageNameResolver.DisplayName(book.Language)}."));
            }

            var identifiers = metadata.Identifiers.Where(i => i.Value.Length > 0).ToList();
            if (identifiers.Count == 0)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Note, EpubArea.Metadata, "The epub has no identifier."));
            }
            else
            {
                var badIsbns = identifiers
                    .Where(i => string.Equals(i.Scheme, "ISBN", StringComparison.OrdinalIgnoreCase)
                        || i.Value.StartsWith("urn:isbn:", StringComparison.OrdinalIgnoreCase)
                        || i.Value.StartsWith("isbn:", StringComparison.OrdinalIgnoreCase))
                    .Select(i => i.Value)
                    .Where(v => BookIdentifiers.Isbn(v.Split(':')[^1]) is null)
                    .ToList();
                if (badIsbns.Count > 0)
                {
                    _findings.Add(new EpubFinding(EpubSeverity.Note, EpubArea.Metadata, $"The epub's ISBN fails its checksum: {string.Join(", ", badIsbns)}."));
                }
            }

            var coverId = (string?)package.Document.Descendants(Opf + "meta").FirstOrDefault(m => (string?)m.Attribute("name") == "cover")?.Attribute("content");
            var cover = package.Manifest.FirstOrDefault(i => i.Properties.Contains("cover-image"))
                ?? package.Manifest.FirstOrDefault(i => coverId is not null && i.Id == coverId);
            if (cover is null)
            {
                _findings.Add(new EpubFinding(EpubSeverity.Note, EpubArea.Metadata, "The epub declares no cover image."));
            }
            else if (!names.Contains(cover.Path))
            {
                _findings.Add(new EpubFinding(EpubSeverity.Note, EpubArea.Metadata, $"The cover the epub declares, {cover.Path}, isn't in the zip."));
            }

            if (metadata.Publisher is { } publisher)
            {
                _summary.Add(("Publisher", publisher));
            }

            if (metadata.Date is { } date)
            {
                _summary.Add(("Date", date));
            }

            if (metadata.Info.SeriesName is { } series)
            {
                _summary.Add(("Series", metadata.Info.SeriesNumber is { } number ? $"{series} #{number.ToString("0.##", CultureInfo.InvariantCulture)}" : series));
            }

            if (DescriptionText.From(metadata.Info.Description) is { } description)
            {
                _summary.Add(("Description", Count(description.Length, "character", "characters")));
            }
        }

        private static bool SameTitle(string epubTitle, string bookTitle)
        {
            var epub = TitleNormalizer.Normalize(epubTitle);
            var known = TitleNormalizer.Normalize(bookTitle);
            // A subtitle on either side doesn't count.
            return epub.Length == 0 || known.Length == 0 || epub.StartsWith(known, StringComparison.Ordinal) || known.StartsWith(epub, StringComparison.Ordinal);
        }

        private static bool SameAuthors(IEnumerable<string> creators, IEnumerable<string> authors)
        {
            var keys = authors.SelectMany(a => new[] { PersonNameKey.Of(a), PersonNameKey.WithoutMiddleInitials(a) }).Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
            return creators.Any(creator =>
            {
                // "Herbert, Frank" is the file-as order some epubs use as the name.
                var forms = creator.Split(',') is [var last, var first] ? new[] { creator, $"{first.Trim()} {last.Trim()}" } : [creator];
                return forms.Any(form => keys.Contains(PersonNameKey.Of(form)) || keys.Contains(PersonNameKey.WithoutMiddleInitials(form)));
            });
        }

        private void ScanTexts(List<ZipArchiveEntry> entries)
        {
            long total = 0;
            var skipped = 0;
            foreach (var entry in entries.Where(IsScanned))
            {
                if (total >= totalScanLimit)
                {
                    skipped++;
                    continue;
                }

                var limit = Math.Min(entryScanLimit, totalScanLimit - total);
                try
                {
                    using var stream = entry.Open();
                    using var buffer = new MemoryStream();
                    var chunk = new byte[81920];
                    int read;
                    while (buffer.Length < limit && (read = stream.Read(chunk, 0, (int)Math.Min(chunk.Length, limit - buffer.Length))) > 0)
                    {
                        buffer.Write(chunk, 0, read);
                    }

                    if (buffer.Length >= limit && stream.Read(chunk, 0, 1) > 0)
                    {
                        _cutShort.Add(entry.FullName);
                    }

                    total += buffer.Length;
                    buffer.Position = 0;
                    using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    _texts[entry.FullName] = reader.ReadToEnd();
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    _damaged.Add(entry.FullName);
                }
            }

            if (_cutShort.Count > 0 || skipped > 0)
            {
                var parts = new List<string>();
                if (_cutShort.Count > 0)
                {
                    parts.Add($"only the first {SizeText(entryScanLimit)} of {string.Join(", ", _cutShort.Take(ListedFiles))} {(_cutShort.Count > ListedFiles ? $"and {_cutShort.Count - ListedFiles} more " : "")}was checked");
                }

                if (skipped > 0)
                {
                    parts.Add($"the check stopped after {SizeText(totalScanLimit)}, leaving {Count(skipped, "file", "files")} unchecked");
                }

                _findings.Add(new EpubFinding(EpubSeverity.Note, EpubArea.Content, $"Not everything was checked for scripts and remote content: {string.Join("; ", parts)}."));
            }
        }

        private bool IsScanned(ZipArchiveEntry entry)
        {
            var extension = Path.GetExtension(entry.FullName).ToLowerInvariant();
            if (extension is ".xhtml" or ".html" or ".htm" or ".svg" or ".css")
            {
                return !entry.FullName.StartsWith("META-INF/", StringComparison.Ordinal);
            }

            return _package?.ItemAt(entry.FullName) is { } item
                && (item.MediaType.Contains("html", StringComparison.OrdinalIgnoreCase)
                    || item.MediaType.Contains("svg", StringComparison.OrdinalIgnoreCase)
                    || item.MediaType.Equals("text/css", StringComparison.OrdinalIgnoreCase));
        }

        private void CheckContent(List<ZipArchiveEntry> entries)
        {
            var scripts = new List<string>();
            var remote = new List<string>();
            var embedded = new List<string>();
            foreach (var (name, text) in _texts.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                var isCss = name.EndsWith(".css", StringComparison.OrdinalIgnoreCase);
                if (!isCss && (ScriptElement().IsMatch(text) || EventAttribute().IsMatch(text) || JavascriptUrl().IsMatch(text)))
                {
                    scripts.Add(name);
                }

                if ((!isCss && RemoteAttribute().IsMatch(text)) || RemoteCss().IsMatch(text))
                {
                    remote.Add(name);
                }

                if (!isCss && (EmbeddedElement().IsMatch(text) || MetaRefresh().IsMatch(text)))
                {
                    embedded.Add(name);
                }
            }

            if (scripts.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Warning, EpubArea.Content, "Scripts: script elements, event attributes or javascript: links. They never run here", scripts));
            }

            var jsFiles = entries.Select(e => e.FullName)
                .Where(n => n.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                    || _package?.ItemAt(n) is { } item && (item.MediaType.Contains("javascript", StringComparison.OrdinalIgnoreCase) || item.MediaType.Contains("ecmascript", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (jsFiles.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Warning, EpubArea.Content, "JavaScript files in the zip", jsFiles));
            }

            var scripted = _package?.Manifest.Where(i => i.Properties.Contains("scripted")).Select(i => i.Path).ToList() ?? [];
            if (scripted.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Warning, EpubArea.Content, $"The package marks {Count(scripted.Count, "file", "files")} as scripted", scripted));
            }

            if (remote.Count > 0)
            {
                _findings.Add(Listed(
                    EpubSeverity.Warning, EpubArea.Content,
                    "Remote resources: images, stylesheets or fonts from the internet, which can track the reader and are missing offline. They never load here",
                    remote));
            }

            if (embedded.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Warning, EpubArea.Content, "Embedded content: frames, objects, forms or a page refresh", embedded));
            }

            var unexpected = entries.Select(e => e.FullName)
                .Where(n => Executables.Contains(Path.GetExtension(n)) || Archives.Contains(Path.GetExtension(n)))
                .ToList();
            if (unexpected.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Warning, EpubArea.Content, "Programs or archives inside the epub", unexpected));
            }

            var unsafeNames = zip.Entries.Select(e => e.FullName).Where(UnsafeName).ToList();
            if (unsafeNames.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Warning, EpubArea.Content, "Unsafe file names in the zip: \"..\", absolute paths, backslashes or control characters", unsafeNames.Select(Printable).ToList()));
            }
        }

        private void CheckSizes(List<ZipArchiveEntry> entries, long size)
        {
            var suspicious = entries
                .Where(e => e.Length > LargeEntry || (e.Length > 1024 * 1024 && e.CompressedLength > 0 && e.Length / e.CompressedLength > 100))
                .Select(e => $"{e.FullName} ({SizeText(e.Length)})")
                .ToList();
            if (suspicious.Count > 0)
            {
                _findings.Add(Listed(EpubSeverity.Warning, EpubArea.Content, "Files that are very large, or compressed over 100 to 1, as a zip bomb is", suspicious));
            }

            if (entries.MaxBy(e => e.Length) is { } largest)
            {
                _findings.Add(new EpubFinding(
                    EpubSeverity.Note, EpubArea.Structure,
                    $"{SizeText(size)} in {Count(entries.Count, "file", "files")} unpacked; the largest is {largest.FullName} ({SizeText(largest.Length)})."));
            }
        }

        private static bool UnsafeName(string name) =>
            name.StartsWith('/') || name.Contains('\\', StringComparison.Ordinal) || name.Split('/').Contains("..")
            || (name.Length > 1 && name[1] == ':' && char.IsAsciiLetter(name[0])) || name.Any(char.IsControl);

        private static string Printable(string name) => string.Concat(name.Select(c => char.IsControl(c) ? '?' : c));

        private static string Shorten(string text, int length) => text.Length <= length ? text : text[..length] + "…";
    }

    /// <summary>
    /// The line where the text stops being well-formed XML; null when it is well-formed. Unless <paramref name="strict"/>,
    /// HTML's named entities and an XML 1.1 declaration are taken as browsers and e-readers take them (<see cref="EpubZip.Tolerant"/>).
    /// </summary>
    public static int? WellFormedProblem(string text, bool strict = false)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(strict ? text : EpubZip.Tolerant(text)), EpubZip.ReaderSettings);
            while (reader.Read())
            {
            }

            return null;
        }
        catch (XmlException ex)
        {
            return Math.Max(ex.LineNumber, 1);
        }
    }
}
