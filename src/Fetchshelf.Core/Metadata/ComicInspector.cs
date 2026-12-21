using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Fetchshelf.Core.Metadata;

/// <summary>What a comic file is inside: a zip or a RAR archive.</summary>
public enum ComicArchiveKind
{
    Zip,
    Rar,
}

/// <summary>One file in a comic's archive, as its headers describe it.</summary>
/// <param name="Name">The full name, with "/" between folders.</param>
public sealed record ComicEntry(string Name, long Size, long CompressedSize, bool Encrypted = false);

/// <summary>
/// A comic's archive as read from its headers: what it is and what it holds. <see cref="Problem"/> says why it couldn't
/// be read at all; then <see cref="Kind"/> is null for a file that is neither a zip nor a RAR archive.
/// </summary>
/// <param name="Extension">The file's extension, without the dot.</param>
/// <param name="Complete">False for one part of a multi-volume RAR set.</param>
public sealed record ComicListing(
    string Extension,
    ComicArchiveKind? Kind,
    IReadOnlyList<ComicEntry> Entries,
    bool Solid = false,
    bool Encrypted = false,
    bool Complete = true,
    string? Problem = null)
{
    /// <summary>The pages, in reading order (<see cref="ComicPageOrder"/>).</summary>
    public IReadOnlyList<string> Pages { get; } = ComicPageOrder.Pages(Entries.Select(e => e.Name));

    /// <summary>The <c>ComicInfo.xml</c> entry, at the top or in a folder; null when there is none.</summary>
    public string? ComicInfo => Entries
        .Select(e => e.Name)
        .Where(n => Path.GetFileName(n).Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase))
        .OrderBy(n => n.Count(c => c == '/'))
        .FirstOrDefault();

    /// <summary>Whether the reader can show the pages: the archive was read, isn't encrypted or a part, and has pages.</summary>
    public bool Readable => Problem is null && Kind is not null && !Encrypted && Complete && !Entries.Any(e => e.Encrypted) && Pages.Count > 0;
}

/// <summary>The first bytes of an entry, or why it couldn't be read.</summary>
public sealed record ComicEntryHead(string Name, byte[]? Bytes, string? Error);

/// <summary>
/// Reads the first <paramref name="maxBytes"/> of each entry named, in the archive's order (a solid archive is read in
/// one pass), and stops once all of them are read.
/// </summary>
public delegate IEnumerable<ComicEntryHead> ComicHeadReader(IReadOnlyCollection<string> names, int maxBytes);

/// <summary>The book as Fetchshelf knows it, which <c>ComicInfo.xml</c> is compared with.</summary>
public sealed record ComicBookFacts(string Title, IReadOnlyList<string> Authors, IReadOnlyList<(string Name, string? Entry)> Series);

/// <summary>What the comic check found, and the pages the reader shows.</summary>
/// <param name="Summary">Details from <c>ComicInfo.xml</c>, shown as they are.</param>
/// <param name="RightToLeft">Whether <c>ComicInfo.xml</c> says the comic reads right to left (manga).</param>
public sealed record ComicReport(
    IReadOnlyList<BookCheckFinding> Findings,
    IReadOnlyList<string> Pages,
    IReadOnlyList<(string Label, string Value)> Summary,
    long Size,
    bool RightToLeft,
    bool Readable)
{
    public BookCheckSeverity? Worst => Findings.Count == 0 ? null : Findings.Min(f => f.Severity);
}

/// <summary>
/// The comic check of the Books page's comic reader: the archive's structure, its pages, its <c>ComicInfo.xml</c>
/// compared with the book, and content a comic doesn't need. It reads the archive's headers and the first bytes of each
/// page, and never writes anything.
/// </summary>
public static partial class ComicInspector
{
    /// <summary>Each page's header is read up to this much.</summary>
    public const int HeadBytes = 256 * 1024;

    /// <summary>Headers are read for this many pages at most.</summary>
    public const int DefaultPageLimit = 2000;

    /// <summary>Headers are read until the pages before them add up to this much.</summary>
    public const long DefaultByteLimit = 2L * 1024 * 1024 * 1024;

    private const long LargePageBytes = 20L * 1024 * 1024;
    private const long LargePagePixels = 30_000_000;

    private static readonly Dictionary<string, string> TypeOfExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".avif"] = "image/avif",
    };

    /// <summary>
    /// Checks the comic <paramref name="listing"/> describes, reading the entries' first bytes through
    /// <paramref name="read"/>; <paramref name="book"/> is the book as Fetchshelf knows it. Never throws for a damaged file:
    /// that is a finding.
    /// </summary>
    public static ComicReport Inspect(
        ComicListing listing, ComicHeadReader read, ComicBookFacts? book, int pageLimit = DefaultPageLimit, long byteLimit = DefaultByteLimit) =>
        new Inspection(listing, read, book, pageLimit, byteLimit).Run();

    /// <summary>A page's trailing number, with the one before it for a spread named like "p004-005".</summary>
    [GeneratedRegex(@"(?:(\d+)\s*[-_]\s*)?(\d+)$")]
    private static partial Regex TrailingNumber();

    private sealed class Inspection(ComicListing listing, ComicHeadReader read, ComicBookFacts? book, int pageLimit, long byteLimit)
    {
        private readonly List<BookCheckFinding> _findings = [];
        private readonly List<(string, string)> _summary = [];
        private readonly Dictionary<string, ComicEntry> _entries = listing.Entries.GroupBy(e => e.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        private bool _rightToLeft;

        public ComicReport Run()
        {
            var size = listing.Entries.Sum(e => e.Size);
            if (listing.Problem is not null || listing.Kind is null)
            {
                Add(BookCheckSeverity.Error, BookCheckArea.Structure, $"The file is neither a zip nor a RAR archive, or is a damaged one: it can't be opened ({listing.Problem ?? "unknown format"}).");
                return Report(size);
            }

            var pages = listing.Pages;
            if (listing.Encrypted || listing.Entries.Any(e => e.Encrypted))
            {
                Add(BookCheckSeverity.Error, BookCheckArea.Structure, "The comic is encrypted: the pages can't be read.");
            }

            if (!listing.Complete)
            {
                Add(BookCheckSeverity.Error, BookCheckArea.Structure, "The file is one part of a multi-volume RAR set: the other parts are needed to read it.");
            }

            if (pages.Count == 0)
            {
                Add(BookCheckSeverity.Error, BookCheckArea.Structure, "The file holds no images: there are no pages to show.");
            }

            CheckStructure(pages, size);
            CheckContent(pages);
            if (listing.Readable)
            {
                CheckPagesAndMetadata(pages);
            }
            else if (listing.ComicInfo is null)
            {
                Add(BookCheckSeverity.Note, BookCheckArea.Metadata, "No ComicInfo.xml: readers know the comic only by its file name.");
            }

            return Report(size);
        }

        private ComicReport Report(long size) =>
            new(_findings, listing.Readable ? listing.Pages : [], _summary, size, _rightToLeft, listing.Readable);

        private void Add(BookCheckSeverity severity, BookCheckArea area, string text) => _findings.Add(new BookCheckFinding(severity, area, text));

        private void CheckStructure(IReadOnlyList<string> pages, long size)
        {
            var extension = listing.Extension.ToLowerInvariant();
            if (extension == "cbr" && listing.Kind == ComicArchiveKind.Zip)
            {
                Add(BookCheckSeverity.Note, BookCheckArea.Structure, "The file is named .cbr but is a zip (a .cbz): readers that go by the extension may refuse it.");
            }
            else if (extension == "cbz" && listing.Kind == ComicArchiveKind.Rar)
            {
                Add(BookCheckSeverity.Note, BookCheckArea.Structure, "The file is named .cbz but is a RAR archive (a .cbr): readers that go by the extension may refuse it.");
            }

            if (listing.Solid)
            {
                Add(BookCheckSeverity.Note, BookCheckArea.Structure, "A solid RAR archive: pages further in take longer to show, as everything before them is unpacked first.");
            }

            var folders = pages.Select(p => p.Contains('/', StringComparison.Ordinal) ? p[..p.LastIndexOf('/')] : "(the top)").Distinct(StringComparer.Ordinal).ToList();
            if (folders.Count > 1)
            {
                _findings.Add(new BookCheckFinding(
                    BookCheckSeverity.Note, BookCheckArea.Structure,
                    $"Pages in {folders.Count} folders: readers order folders differently, so the pages may come in another order elsewhere"
                    + (folders.Count > BookCheckRules.ListedFiles ? $" (the first {BookCheckRules.ListedFiles} listed)." : "."),
                    folders.Take(BookCheckRules.ListedFiles).ToList()));
            }

            var largest = pages.Select(p => _entries[p]).MaxBy(e => e.Size);
            Add(
                BookCheckSeverity.Note, BookCheckArea.Structure,
                $"{BookCheckRules.SizeText(size)} unpacked, {BookCheckRules.Count(pages.Count, "page", "pages")}"
                + (largest is null ? "." : $"; the largest page is {largest.Name} ({BookCheckRules.SizeText(largest.Size)})."));
        }

        private void CheckContent(IReadOnlyList<string> pages)
        {
            var names = listing.Entries.Select(e => e.Name).ToList();
            var programs = names.Where(BookCheckRules.IsProgramOrArchive).ToList();
            if (programs.Count > 0)
            {
                _findings.Add(BookCheckRules.Listed(BookCheckSeverity.Warning, BookCheckArea.Content, "Programs or archives inside the comic", programs));
            }

            var unsafeNames = names.Where(BookCheckRules.UnsafeName).Select(BookCheckRules.Printable).ToList();
            if (unsafeNames.Count > 0)
            {
                _findings.Add(BookCheckRules.Listed(BookCheckSeverity.Warning, BookCheckArea.Content, "Unsafe file names in the archive: \"..\", absolute paths, backslashes or control characters", unsafeNames));
            }

            var suspicious = listing.Entries
                .Where(e => BookCheckRules.SuspiciousSize(e.Size, e.CompressedSize))
                .Select(e => $"{e.Name} ({BookCheckRules.SizeText(e.Size)})")
                .ToList();
            if (suspicious.Count > 0)
            {
                _findings.Add(BookCheckRules.Listed(BookCheckSeverity.Warning, BookCheckArea.Content, "Files that are very large, or compressed over 100 to 1, as a zip bomb is", suspicious));
            }

            var pageSet = pages.ToHashSet(StringComparer.Ordinal);
            var comicInfo = listing.ComicInfo;
            var others = names.Where(n => !pageSet.Contains(n) && n != comicInfo).ToList();
            if (others.Count > 0)
            {
                _findings.Add(BookCheckRules.Listed(BookCheckSeverity.Note, BookCheckArea.Content, "Other files besides the pages and ComicInfo.xml", others));
            }
        }

        private void CheckPagesAndMetadata(IReadOnlyList<string> pages)
        {
            // The pages whose headers are read: the first ones, up to the limits.
            var checkedPages = new List<string>();
            long bytes = 0;
            foreach (var page in pages)
            {
                if (checkedPages.Count >= pageLimit || bytes >= byteLimit)
                {
                    break;
                }

                checkedPages.Add(page);
                bytes += _entries[page].Size;
            }

            var wanted = new List<string>(checkedPages);
            if (listing.ComicInfo is { } info)
            {
                wanted.Add(info);
            }

            var heads = new Dictionary<string, ComicEntryHead>(StringComparer.Ordinal);
            try
            {
                foreach (var head in read(wanted, HeadBytes))
                {
                    heads[head.Name] = head;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                Add(BookCheckSeverity.Error, BookCheckArea.Structure, $"Reading the archive stopped part way: the file is damaged ({ex.Message}).");
            }

            CheckPages(pages, checkedPages, heads);
            CheckMetadata(pages, heads);
        }

        private void CheckPages(IReadOnlyList<string> pages, List<string> checkedPages, Dictionary<string, ComicEntryHead> heads)
        {
            var damaged = new List<string>();
            var wrongType = new List<string>();
            var sizes = new Dictionary<string, (int Width, int Height)>(StringComparer.Ordinal);
            foreach (var page in checkedPages)
            {
                if (!heads.TryGetValue(page, out var head) || head.Bytes is null)
                {
                    damaged.Add(head?.Error is { } error ? $"{page} ({error})" : page);
                    continue;
                }

                var type = ImageHeader.TypeOf(head.Bytes);
                if (type is null)
                {
                    wrongType.Add($"{page} (not an image)");
                }
                else if (type != TypeOfExtension[Path.GetExtension(page)])
                {
                    wrongType.Add($"{page} (is {type["image/".Length..].ToUpperInvariant()})");
                }

                if (ImageHeader.SizeOf(head.Bytes) is { } size)
                {
                    sizes[page] = size;
                }
            }

            if (damaged.Count > 0)
            {
                _findings.Add(BookCheckRules.Listed(BookCheckSeverity.Error, BookCheckArea.Structure, "Pages that can't be read from the archive: the file is damaged", damaged));
            }

            if (wrongType.Count > 0)
            {
                _findings.Add(BookCheckRules.Listed(BookCheckSeverity.Warning, BookCheckArea.Pages, "Pages whose bytes aren't the image their names say", wrongType));
            }

            CheckNumbering(pages);
            CheckPlainOrder(pages);
            CheckDimensions(checkedPages, sizes);

            if (checkedPages.Count < pages.Count)
            {
                Add(
                    BookCheckSeverity.Note, BookCheckArea.Pages,
                    $"Only the first {BookCheckRules.Count(checkedPages.Count, "page was", "pages were")} checked for their type and size, leaving {pages.Count - checkedPages.Count} unchecked.");
            }
        }

        private void CheckNumbering(IReadOnlyList<string> pages)
        {
            // The part all names share, such as the series and issue in "Saga 012-003", is left out first, as far back
            // as the digits it ends in, so only the page's own number is read.
            var names = pages.Select(p => Path.GetFileNameWithoutExtension(p)).ToList();
            var shared = names.Aggregate((a, b) => a[..CommonLength(a, b)]).TrimEnd("0123456789".ToCharArray()).Length;
            var numbers = new List<(long First, long Last)>();
            foreach (var name in names)
            {
                var match = TrailingNumber().Match(name[shared..]);
                if (!match.Success || !long.TryParse(match.Groups[2].Value, CultureInfo.InvariantCulture, out var last))
                {
                    return;
                }

                // A spread named for both its pages, such as "004-005", covers both.
                var first = match.Groups[1].Success && long.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var start) && start < last && last - start < 10
                    ? start
                    : last;
                numbers.Add((first, last));
            }

            if (numbers.Count < 2)
            {
                return;
            }

            var min = numbers.Min(n => n.First);
            var max = numbers.Max(n => n.Last);
            if (max - min > 10_000)
            {
                return;
            }

            var present = numbers.SelectMany(n => Enumerable.Range(0, (int)(n.Last - n.First + 1)).Select(i => n.First + i)).ToHashSet();
            var missing = Enumerable.Range(0, (int)(max - min + 1)).Select(i => min + i).Where(n => !present.Contains(n)).ToList();
            // More numbers missing than there are pages: the names are numbered some other way.
            if (missing.Count > 0 && missing.Count <= pages.Count)
            {
                var shown = string.Join(", ", missing.Take(10).Select(n => n.ToString(CultureInfo.InvariantCulture)));
                Add(
                    BookCheckSeverity.Note, BookCheckArea.Pages,
                    $"Gaps in the page numbering: {BookCheckRules.Count(missing.Count, "number is", "numbers are")} missing ({shown}{(missing.Count > 10 ? ", …" : "")}). Pages may be left out, or only ads.");
            }
        }

        private static int CommonLength(string a, string b)
        {
            var length = 0;
            while (length < a.Length && length < b.Length && char.ToUpperInvariant(a[length]) == char.ToUpperInvariant(b[length]))
            {
                length++;
            }

            return length;
        }

        private void CheckPlainOrder(IReadOnlyList<string> pages)
        {
            var plain = pages.Order(StringComparer.OrdinalIgnoreCase).ToList();
            for (var i = 0; i < pages.Count; i++)
            {
                if (pages[i] != plain[i])
                {
                    Add(
                        BookCheckSeverity.Note, BookCheckArea.Pages,
                        $"The page names sort differently by plain name than by number: readers that sort plainly put {plain[i]} where {pages[i]} belongs.");
                    return;
                }
            }
        }

        private void CheckDimensions(List<string> checkedPages, Dictionary<string, (int Width, int Height)> sizes)
        {
            var large = checkedPages
                .Where(p => _entries[p].Size > LargePageBytes || (sizes.TryGetValue(p, out var s) && (long)s.Width * s.Height > LargePagePixels))
                .Select(p => sizes.TryGetValue(p, out var s) ? $"{p} ({s.Width} × {s.Height}, {BookCheckRules.SizeText(_entries[p].Size)})" : $"{p} ({BookCheckRules.SizeText(_entries[p].Size)})")
                .ToList();
            if (large.Count > 0)
            {
                _findings.Add(BookCheckRules.Listed(BookCheckSeverity.Note, BookCheckArea.Pages, "Very large pages, over 30 megapixels or 20 MB: slow to show on an e-reader", large));
            }

            if (sizes.Count < 3)
            {
                return;
            }

            var widths = sizes.Values.Select(s => s.Width).Order().ToList();
            var areas = sizes.Values.Select(s => (long)s.Width * s.Height).Order().ToList();
            var medianWidth = widths[widths.Count / 2];
            var medianArea = areas[areas.Count / 2];
            var spreads = checkedPages
                .Where(p => sizes.TryGetValue(p, out var s) && s.Width > s.Height && s.Width >= medianWidth * 1.5)
                .ToList();
            if (spreads.Count > 0 && spreads.Count < sizes.Count / 2)
            {
                _findings.Add(BookCheckRules.Listed(
                    BookCheckSeverity.Note, BookCheckArea.Pages,
                    $"{BookCheckRules.Count(spreads.Count, "double-page spread", "double-page spreads")}, pages much wider than the rest",
                    spreads));
            }

            var small = checkedPages
                .Where(p => sizes.TryGetValue(p, out var s) && (long)s.Width * s.Height * 4 < medianArea)
                .Select(p => $"{p} ({sizes[p].Width} × {sizes[p].Height})")
                .ToList();
            if (small.Count > 0)
            {
                _findings.Add(BookCheckRules.Listed(
                    BookCheckSeverity.Note, BookCheckArea.Pages,
                    $"Pages much smaller than the rest (the usual page is {widths[widths.Count / 2]} wide), such as stray thumbnails or scanners' credits",
                    small));
            }
        }

        private void CheckMetadata(IReadOnlyList<string> pages, Dictionary<string, ComicEntryHead> heads)
        {
            if (listing.ComicInfo is not { } name)
            {
                Add(BookCheckSeverity.Note, BookCheckArea.Metadata, "No ComicInfo.xml: readers know the comic only by its file name.");
                return;
            }

            if (!heads.TryGetValue(name, out var head) || head.Bytes is null)
            {
                Add(BookCheckSeverity.Warning, BookCheckArea.Metadata, "ComicInfo.xml can't be read from the archive.");
                return;
            }

            XElement root;
            try
            {
                using var stream = new MemoryStream(head.Bytes);
                using var reader = XmlReader.Create(stream, EpubZip.ReaderSettings);
                root = XDocument.Load(reader).Root!;
            }
            catch (XmlException ex)
            {
                Add(BookCheckSeverity.Warning, BookCheckArea.Metadata, $"ComicInfo.xml isn't well-formed XML (line {ex.LineNumber}): readers ignore it.");
                return;
            }

            string? Value(string element) =>
                root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(element, StringComparison.OrdinalIgnoreCase))?.Value.Trim() is { Length: > 0 } value ? value : null;

            var title = Value("Title");
            var series = Value("Series");
            var number = Value("Number");
            var writers = (Value("Writer") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var manga = Value("Manga");
            _rightToLeft = string.Equals(manga, "YesAndRightToLeft", StringComparison.OrdinalIgnoreCase);

            if (series is not null)
            {
                _summary.Add(("Series", number is null ? series : $"{series} #{number}"));
            }

            if (title is not null)
            {
                _summary.Add(("Title", title));
            }

            if (writers.Length > 0)
            {
                _summary.Add(("Writer", string.Join(", ", writers)));
            }

            foreach (var label in new[] { "Volume", "Year", "Publisher" })
            {
                if (Value(label) is { } value)
                {
                    _summary.Add((label, value));
                }
            }

            if (manga is not null)
            {
                _summary.Add(("Manga", _rightToLeft ? "yes, right to left" : manga));
            }

            if (Value("PageCount") is { } pageCount && int.TryParse(pageCount, CultureInfo.InvariantCulture, out var count) && count != pages.Count)
            {
                Add(BookCheckSeverity.Warning, BookCheckArea.Metadata, $"ComicInfo.xml says {BookCheckRules.Count(count, "page", "pages")}, and the archive holds {pages.Count}.");
            }

            if (book is null)
            {
                return;
            }

            if ((title is not null || series is not null)
                && !(title is not null && BookCheckRules.SameTitle(title, book.Title))
                && !(series is not null && (BookCheckRules.SameTitle(series, book.Title) || book.Series.Any(s => BookCheckRules.SameTitle(series, s.Name)))))
            {
                var named = string.Join(", ", new[] { title is null ? null : $"the title \"{title}\"", series is null ? null : $"the series \"{series}\"" }.OfType<string>());
                Add(BookCheckSeverity.Note, BookCheckArea.Metadata, $"ComicInfo.xml gives {named}, unlike the book's \"{book.Title}\".");
            }

            if (writers.Length > 0 && book.Authors.Count > 0 && !BookCheckRules.SameAuthors(writers, book.Authors))
            {
                Add(BookCheckSeverity.Note, BookCheckArea.Metadata, $"ComicInfo.xml names the writer {string.Join(", ", writers)}, and the book {string.Join(", ", book.Authors)}.");
            }

            if (number is not null && series is not null
                && book.Series.FirstOrDefault(s => BookCheckRules.SameTitle(series, s.Name)) is { Entry: { } entry }
                && !SameNumber(number, entry))
            {
                Add(BookCheckSeverity.Note, BookCheckArea.Metadata, $"ComicInfo.xml numbers it {number} in {series}, and the book is {entry}.");
            }
        }

        private static bool SameNumber(string a, string b) =>
            decimal.TryParse(a, NumberStyles.Number, CultureInfo.InvariantCulture, out var x) && decimal.TryParse(b, NumberStyles.Number, CultureInfo.InvariantCulture, out var y)
                ? x == y
                : string.Equals(a.Trim().TrimStart('0'), b.Trim().TrimStart('0'), StringComparison.OrdinalIgnoreCase);
    }
}
