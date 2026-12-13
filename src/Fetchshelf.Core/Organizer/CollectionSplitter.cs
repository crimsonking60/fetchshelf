using System.Globalization;
using System.Text.RegularExpressions;
using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Organizer;

/// <summary>A file of a torrent: its path inside the torrent, and its size.</summary>
public sealed record TorrentFileEntry(string Path, long SizeBytes);

/// <summary>One book of a split collection.</summary>
/// <param name="Position">Its place in the collection, from 1, by its folder or file name: the end of its record's id.</param>
/// <param name="Metadata">The collection's details with the book's own title, series number, ISBN, description and format.</param>
/// <param name="Files">The book's files in its chosen format, as paths inside the torrent.</param>
/// <param name="Format">Its chosen format, such as <c>epub</c>.</param>
/// <param name="CoverFile">An image of the book's own folder, its cover, as a path inside the torrent; null when there is none.</param>
public sealed record CollectionBook(int Position, TorrentMetadata Metadata, IReadOnlyList<string> Files, string Format, string? CoverFile);

/// <summary>
/// Tells whether a torrent is a collection of books, and splits it into them (plan <c>collection-torrents.md</c>). Only
/// the ebook side is split: ebooks, comics, manga and periodicals. Pure: reading an epub is passed in.
/// </summary>
public static partial class CollectionSplitter
{
    /// <summary>The fewest books with one series name in their file names that make a torrent without MAM's range a collection.</summary>
    public const int MinimumNumberedBooks = 3;

    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];

    /// <summary>
    /// The books of a collection; null when the torrent isn't one. It is one when its files of a listed ebook format fall
    /// into at least two books, and they are a magazine's issues (<see cref="MagazineIssueName"/>), or MAM's series has a
    /// range such as <c>1-40</c>, or at least <see cref="MinimumNumberedBooks"/> of the books are named <c>&lt;series&gt;
    /// &lt;number&gt;</c> with one series name. A book is a sub-folder below the torrent's own folder, when every such
    /// file sits in one; else the files sharing a name, whatever their format. Each book takes its own best format by
    /// <paramref name="ebookTypes"/>.
    /// </summary>
    /// <param name="readEpub">Reads an epub inside the torrent, by its path there; null reads none.</param>
    /// <param name="seriesName">The name the main series gets, chosen on the torrent's page; null or empty for its own.</param>
    public static IReadOnlyList<CollectionBook>? Split(
        TorrentMetadata collection, IReadOnlyList<TorrentFileEntry> files, IReadOnlyList<string> ebookTypes,
        Func<string, EpubInfo?>? readEpub = null, string? seriesName = null) => Analyze(collection, files, ebookTypes, readEpub, seriesName).Books;

    /// <summary>
    /// <see cref="Split"/>, with how the books were read and what had to be guessed, for the Link job's log; or, for a
    /// torrent of several books left as one, why.
    /// </summary>
    /// <param name="seriesName">
    /// The name the main series (<see cref="MainSeries"/>) gets, chosen on the torrent's page; null or empty for its own,
    /// with the collection's edition when it has one (<see cref="WithSeriesName"/>).
    /// </param>
    public static CollectionSplit Analyze(
        TorrentMetadata collection, IReadOnlyList<TorrentFileEntry> files, IReadOnlyList<string> ebookTypes,
        Func<string, EpubInfo?>? readEpub = null, string? seriesName = null) =>
        WithSeriesName(Read(collection, files, ebookTypes, readEpub), collection, seriesName);

    /// <summary>
    /// The main series of a split's books: the series most of them are in (the first by name on a tie); null when none
    /// has a series.
    /// </summary>
    public static string? MainSeries(IEnumerable<TorrentMetadata> books) =>
        books
            .Select(b => b.Series.FirstOrDefault()?.Name)
            .OfType<string>()
            .GroupBy(n => n, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .FirstOrDefault()?.Key;

    /// <summary>
    /// The split with its main series given another name: <paramref name="byHand"/> when set, else, for a collection
    /// whose title names an edition, the series with the edition after it, <c>Lantern (Deluxe Edition)</c>, unless the
    /// name holds it already. A magazine run gets no edition: an edition there is more often a misreading than a reprint.
    /// Books of other series, and books without one, are left alone.
    /// </summary>
    private static CollectionSplit WithSeriesName(CollectionSplit split, TorrentMetadata collection, string? byHand)
    {
        if (split.Books is not { } books || MainSeries(books.Select(b => b.Metadata)) is not { } main)
        {
            return split;
        }

        string name;
        if (!string.IsNullOrWhiteSpace(byHand))
        {
            name = byHand.Trim();
        }
        else if (split.Strategy != SplitStrategy.MagazineRun && collection.Edition is { Label: { Length: > 0 } label }
            && !main.Contains(label, StringComparison.OrdinalIgnoreCase))
        {
            name = $"{main} ({label})";
        }
        else
        {
            return split;
        }

        if (string.Equals(name, main, StringComparison.Ordinal))
        {
            return split;
        }

        var renamed = books
            .Select(b => b.Metadata.Series is [{ } first, ..] && string.Equals(first.Name, main, StringComparison.Ordinal)
                ? b with { Metadata = b.Metadata with { Series = [first with { Name = name }, .. b.Metadata.Series.Skip(1)] } }
                : b)
            .ToList();
        return split with { Books = renamed, Renamed = new SeriesRename(main, name, !string.IsNullOrWhiteSpace(byHand)) };
    }

    /// <summary>What <see cref="Analyze"/> reads, before the main series is given another name.</summary>
    private static CollectionSplit Read(
        TorrentMetadata collection, IReadOnlyList<TorrentFileEntry> files, IReadOnlyList<string> ebookTypes, Func<string, EpubInfo?>? readEpub)
    {
        if (!IsEbookSide(collection.MediaType))
        {
            return CollectionSplit.Nothing;
        }

        var books = files.Where(f => ebookTypes.Contains(Extension(f.Path), StringComparer.OrdinalIgnoreCase)).ToList();
        var groups = Group(books.Select(f => f.Path).ToList(), collection.Authors);
        if (groups is null || groups.Count < 2)
        {
            return CollectionSplit.Nothing;
        }

        if (MagazineRun(collection, groups, files, ebookTypes, readEpub) is { } run)
        {
            return run;
        }

        var range = collection.Series.FirstOrDefault(s => s.Entries.Any(e => e.Kind == SeriesEntryKind.Range && e.LastNumber > e.FirstNumber));

        // A reading order across series starts each name with the book's place in it, which is no part of its name.
        var (positions, placeInName) = range is null ? ReadingOrder(groups) : (null, []);
        var names = groups.ToDictionary(
            g => g,
            g => Clean(placeInName.Contains(g) ? ReadingPosition().Replace(g.Name, "", 1) : g.Name, collection.Authors));
        var numbered = groups.ToDictionary(g => g, g => NumberedName(names[g]));
        var arcs = positions is null ? [] : StoryArcs(names, numbered);
        var seriesNames = numbered.Values.OfType<(string Series, decimal Number)>().Select(n => n.Series).Concat(arcs.Values.Select(a => a.Series)).ToList();
        var largestNamedSeries = seriesNames
            .GroupBy(TitleNormalizer.Normalize)
            .Select(g => g.Count())
            .DefaultIfEmpty(0)
            .Max();
        var bundle = range is null && largestNamedSeries < MinimumNumberedBooks ? Bundle(names, collection.Authors) : null;
        if (range is null && largestNamedSeries < MinimumNumberedBooks && bundle is null)
        {
            return CollectionSplit.Nothing with { NotSplitReason = "no series range, and no numbering shared by enough books" };
        }

        // One series spelled several ways in its file names, such as "Spider-man" and "Spider-Man", is named as most are.
        var spellings = seriesNames
            .GroupBy(TitleNormalizer.Normalize)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(n => n, StringComparer.Ordinal).OrderByDescending(s => s.Count()).ThenBy(s => s.Key, StringComparer.Ordinal).First().Key);
        var listed = range is null ? [] : NumberedList(collection.Description);
        var readingOrder = positions is null ? null : ReadingOrderName(collection);
        var sizes = files.ToDictionary(f => f.Path, f => f.SizeBytes, StringComparer.Ordinal);
        var result = new List<(CollectionBook Book, decimal? Position)>();
        foreach (var (group, index) in groups.OrderBy(g => g.Name, StringComparer.Ordinal).Select((g, i) => (g, i)))
        {
            var (format, chosen) = BestFormat(group, ebookTypes);
            var epub = string.Equals(format, "epub", StringComparison.OrdinalIgnoreCase) ? readEpub?.Invoke(chosen[0]) : null;
            var cleaned = names[group];

            string title;
            string? seriesName;
            decimal? number;
            var authors = collection.Authors;
            if (range is not null)
            {
                seriesName = range.Name;
                var leading = LeadingNumber(cleaned);
                title = (epub?.Title is { } epubTitle ? WithoutSeriesNote(epubTitle, range.Name) : null)
                    ?? leading?.Title ?? TitleAfterNumber(cleaned) ?? cleaned;
                number = epub is { SeriesName: { } epubSeries, SeriesNumber: { } epubNumber } && SameName(epubSeries, range.Name) ? epubNumber
                    : leading?.Number ?? numbered[group]?.Number ?? FromList(listed, title);
            }
            else if (readingOrder is not null && positions!.TryGetValue(group, out var position))
            {
                // The reading order is the series, numbered by the places in it, so a library shows the books in that
                // order; a series of the book's own, or a character, stays in its title: "Nightfall - Year Zero".
                var named = StoryArc().Match(cleaned) is { Success: true } part
                    ? $"{part.Groups["series"].Value.Trim()} - {part.Groups["title"].Value.Trim()}"
                    : cleaned;
                (title, seriesName, number) = (named, readingOrder, position);
            }
            else if (numbered[group] is var (series, issue))
            {
                // The folder may say which volume of the series its issues are; the torrent's title may name the series
                // better than its file names do.
                var better = BetterSeriesName(WithFolderVolume(spellings[TitleNormalizer.Normalize(series)], group.Files[0]), collection);
                (title, seriesName, number) = (
                    better != series && cleaned.StartsWith(series, StringComparison.Ordinal) ? better + cleaned[series.Length..] : cleaned,
                    better,
                    issue);
            }
            else if (arcs.TryGetValue(group, out var arc))
            {
                (title, seriesName, number) = (
                    arc.Title, BetterSeriesName(WithFolderVolume(spellings[TitleNormalizer.Normalize(arc.Series)], group.Files[0]), collection), null);
            }
            else if (bundle is not null && bundle.TryGetValue(group, out var book))
            {
                (title, seriesName, number) = (book.Title, null, null);
                authors = [book.Author];
            }
            else
            {
                (title, seriesName, number) = (epub?.Title ?? cleaned, null, null);
            }

            var entry = number is { } n ? SeriesEntry.ForNumber(n, n.ToString(CultureInfo.InvariantCulture)) : null;
            var metadata = BookMetadata(collection, title, authors, seriesName, entry, epub, format, chosen, sizes);
            result.Add((new CollectionBook(index + 1, metadata, chosen, format.ToLowerInvariant(), null), positions?.GetValueOrDefault(group)));
        }

        var split = WithCovers(WithoutRepeats(result, ebookTypes), files);
        var strategy = range is not null ? SplitStrategy.SeriesRange
            : readingOrder is not null ? SplitStrategy.ReadingOrder
            : bundle is not null ? SplitStrategy.Bundle
            : SplitStrategy.NumberedSeries;
        return new CollectionSplit(split, strategy, MagazineNumbering.None, null, UnnumberedWarnings(split, strategy));
    }

    /// <summary>
    /// A warning when some books of a range or a numbered series are left without a number while most of the others
    /// have one: their names didn't give it.
    /// </summary>
    private static List<SplitWarning> UnnumberedWarnings(IReadOnlyList<CollectionBook> books, SplitStrategy strategy)
    {
        if (strategy is not (SplitStrategy.SeriesRange or SplitStrategy.NumberedSeries))
        {
            return [];
        }

        var unnumbered = books.Where(b => b.Metadata.Series.FirstOrDefault()?.Entries is not { Count: > 0 }).ToList();
        return unnumbered.Count > 0 && books.Count - unnumbered.Count > unnumbered.Count
            ? [new SplitWarning(
                SplitWarningKind.BooksWithoutNumber,
                $"{unnumbered.Count} of {books.Count} books have no number in their series: their names give none",
                Examples(unnumbered.Select(b => b.Metadata.Title)))]
            : [];
    }

    /// <summary>A few names, as examples for a warning.</summary>
    private static List<string> Examples(IEnumerable<string> names) => names.Order(StringComparer.Ordinal).Take(3).ToList();

    /// <summary>A book's best format by <paramref name="ebookTypes"/>, and its files in it.</summary>
    private static (string Format, List<string> Files) BestFormat(FileGroup group, IReadOnlyList<string> ebookTypes)
    {
        var format = FormatRanker.SelectBestExtension(ebookTypes, group.Files.Select(System.IO.Path.GetExtension).OfType<string>().ToList())!;
        return (format, group.Files.Where(f => string.Equals(Extension(f), format, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    /// <summary>The collection's details with a book's own title, authors, series, number, epub details and format.</summary>
    private static TorrentMetadata BookMetadata(
        TorrentMetadata collection, string title, IReadOnlyList<string> authors, string? seriesName, SeriesEntry? entry, EpubInfo? epub,
        string format, List<string> chosen, Dictionary<string, long> sizes) => collection with
        {
            Title = title,
            Authors = authors,
            Series = seriesName is null ? [] : [new Series { Name = seriesName, Entries = entry is null ? [] : [entry] }],
            Isbn = epub?.Isbn,
            Asin = null,
            Description = epub?.Description,
            FileTypes = [format.ToLowerInvariant()],
            FileCount = chosen.Count,
            TotalSizeBytes = chosen.Sum(f => sizes.GetValueOrDefault(f)),
        };

    /// <summary>
    /// The books with one of each kept when the torrent holds a book twice, such as a series in two folders spelled
    /// differently: the same title, series and number, and in a reading order the same place in it. The one kept has
    /// the best format, then the most bytes; the rest are numbered again in order.
    /// </summary>
    private static List<CollectionBook> WithoutRepeats(List<(CollectionBook Book, decimal? Position)> books, IReadOnlyList<string> ebookTypes) =>
        books
            .GroupBy(b => (
                Title: b.Book.Metadata.Title.ToUpperInvariant(),
                Series: b.Book.Metadata.Series.FirstOrDefault()?.Name.ToUpperInvariant(),
                Number: b.Book.Metadata.Series.FirstOrDefault()?.Entries.FirstOrDefault()?.FirstNumber,
                b.Position))
            .Select(g => g
                .Select(b => b.Book)
                .OrderBy(b => FormatRank(ebookTypes, b.Format))
                .ThenByDescending(b => b.Metadata.TotalSizeBytes)
                .ThenBy(b => b.Position)
                .First())
            .OrderBy(b => b.Position)
            .Select((b, i) => b with { Position = i + 1 })
            .ToList();

    private static int FormatRank(IReadOnlyList<string> ebookTypes, string format)
    {
        var rank = ebookTypes.ToList().FindIndex(t => string.Equals(t, format, StringComparison.OrdinalIgnoreCase));
        return rank < 0 ? int.MaxValue : rank;
    }

    /// <summary>
    /// The books' places in a reading order, when their names give one: at least three quarters of them, and at least
    /// <see cref="MinimumNumberedBooks"/>, start with a number of one width and then a name (<c>001_Nightfall - Year Zero</c>,
    /// <c>04417 Hollow House 11</c>), and those numbers mostly differ. A book in a folder that has a place is at the
    /// folder's: the issues of <c>734_Lantern - The Long Winter/Lantern v2 #69.cbz</c> are all at 734, and a number starting
    /// such an issue's own name is its order there, <c>746_…/005 Nightwing 138.cbr</c> at 746.005. By book, with the books
    /// whose own names start with a number to leave out; null when there is no reading order.
    /// </summary>
    private static (Dictionary<FileGroup, decimal>? Positions, HashSet<FileGroup> InName) ReadingOrder(List<FileGroup> groups)
    {
        var widest = groups
            .Select(g => (
                Group: g,
                InName: ReadingPosition().Match(g.Name) is { Success: true } named ? named : null,
                Folder: FolderPosition(g.Files[0])))
            // A book's own folder, "010_Lantern - The Long Winter/010_Lantern - The Long Winter.cbr", gives no order within.
            .Select(x => (x.Group, x.InName, Place: x.Folder ?? x.InName,
                Within: x.Folder is null || x.InName?.Groups["position"].Value == x.Folder.Groups["position"].Value ? null : x.InName))
            .Where(x => x.Place is not null)
            .GroupBy(x => x.Place!.Groups["position"].Length)
            .MaxBy(g => g.Count())
            ?.ToList();
        if (widest is null || widest.Count < MinimumNumberedBooks || widest.Count * 4 < groups.Count * 3)
        {
            return (null, []);
        }

        static int Number(Match match) => int.Parse(match.Groups["position"].Value, CultureInfo.InvariantCulture);
        var positions = widest.ToDictionary(
            x => x.Group,
            x => Number(x.Place!) + (x.Within is { } within && Number(within) < 1000 ? Number(within) / 1000m : 0));
        return positions.Values.Distinct().Count() * 4 < positions.Count * 3
            ? (null, [])
            : (positions, widest.Where(x => x.InName is not null).Select(x => x.Group).ToHashSet());
    }

    /// <summary>The place in a reading order of the nearest folder above <paramref name="path"/> whose name starts with one.</summary>
    private static Match? FolderPosition(string path) =>
        path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)[..^1]
            .Reverse()
            .Select(folder => ReadingPosition().Match(folder))
            .FirstOrDefault(m => m.Success);

    /// <summary>
    /// The name of the series a reading order's books go into: the torrent's title, without its tags in brackets or a
    /// count of files at its end ("… Chronological Compilation 878 files").
    /// </summary>
    private static string ReadingOrderName(TorrentMetadata collection)
    {
        var title = Clean(collection.Title, collection.Authors);
        var withoutCount = TrailingFileCount().Replace(title, "").Trim();
        return withoutCount.Length > 0 ? withoutCount : title;
    }

    /// <summary>
    /// The books of a reading order named <c>&lt;series&gt; - &lt;title&gt;</c> (or <c>&lt;series&gt;_&lt;title&gt;</c>),
    /// such as a story arc, without a number of their own: their series and title, where another book has that series too.
    /// </summary>
    private static Dictionary<FileGroup, (string Series, string Title)> StoryArcs(
        Dictionary<FileGroup, string> names, Dictionary<FileGroup, (string Series, decimal Number)?> numbered)
    {
        var candidates = names
            .Where(n => numbered[n.Key] is null)
            .Select(n => (Group: n.Key, Match: StoryArc().Match(n.Value)))
            .Where(x => x.Match.Success)
            .ToDictionary(x => x.Group, x => (Series: x.Match.Groups["series"].Value.Trim(), Title: x.Match.Groups["title"].Value.Trim()));
        var books = numbered.Values.OfType<(string Series, decimal Number)>().Select(n => n.Series)
            .Concat(candidates.Values.Select(c => c.Series))
            .GroupBy(TitleNormalizer.Normalize)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return candidates.Where(c => books[TitleNormalizer.Normalize(c.Value.Series)] > 1).ToDictionary(c => c.Key, c => c.Value);
    }

    /// <summary>
    /// The books of a bundle of unrelated books: at least three quarters of them, and at least
    /// <see cref="MinimumNumberedBooks"/>, named <c>&lt;Last&gt;, &lt;First&gt; - &lt;Title&gt;</c> or <c>&lt;First&gt;
    /// &lt;Last&gt; - &lt;Title&gt;</c> by one of the torrent's authors, with two authors or more among them. Each with its
    /// title and author, as the torrent spells it; null when the torrent isn't such a bundle.
    /// </summary>
    private static Dictionary<FileGroup, (string Author, string Title)>? Bundle(Dictionary<FileGroup, string> names, IReadOnlyList<string> authors)
    {
        var byKey = authors.GroupBy(AuthorKey, StringComparer.Ordinal).Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var books = new Dictionary<FileGroup, (string Author, string Title)>();
        foreach (var (group, name) in names)
        {
            if (BundleName().Match(name) is not { Success: true } m)
            {
                continue;
            }

            var named = m.Groups["author"].Value.Trim();
            var comma = named.IndexOf(',', StringComparison.Ordinal);
            var author = comma < 0 ? named : $"{named[(comma + 1)..].Trim()} {named[..comma].Trim()}";
            if (byKey.TryGetValue(AuthorKey(author), out var listed))
            {
                books[group] = (listed, m.Groups["title"].Value.Trim());
            }
        }

        return books.Count >= MinimumNumberedBooks && books.Count * 4 >= names.Count * 3 && books.Values.Select(b => b.Author).Distinct(StringComparer.Ordinal).Count() > 1
            ? books
            : null;
    }

    /// <summary>An author's name to compare by: its letters and digits, folded and lower-cased.</summary>
    private static string AuthorKey(string author) =>
        string.Concat(WordPattern().Matches(TextFolding.Fold(author).ToLowerInvariant()).Select(m => m.Value));

    /// <summary>Whether a media type is on the ebook side, the one split.</summary>
    public static bool IsEbookSide(MediaType mediaType) =>
        mediaType is MediaType.Ebook or MediaType.ComicBook or MediaType.Manga or MediaType.PeriodicalEbook;

    private sealed record FileGroup(string Name, List<string> Files);

    /// <summary>
    /// The books: one per sub-folder below the torrent's own folder when every file sits in one and each folder's files
    /// share one name (one book in its formats, as a Calibre export has it); else one per file name in a folder, whatever
    /// its format, and with release tags in brackets left out, so <c>Saga 001 (Digital).cbz</c> and <c>Saga 001.cbr</c> are one
    /// book. Null when nothing can be told apart, or a disc folder says it is one book across discs.
    /// </summary>
    private static List<FileGroup>? Group(List<string> paths, IReadOnlyList<string> authors)
    {
        if (paths.Count == 0)
        {
            return null;
        }

        var segments = paths.Select(p => p.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)).ToList();
        var top = segments.All(s => s.Length > 1) && segments.All(s => s[0] == segments[0][0]) ? 1 : 0;
        if (segments.Any(s => s[..^1].Any(DiscFolder().IsMatch)))
        {
            return null; // one book across discs
        }

        string NameKey(string path) => BookFolder(path) + "/" + TitleNormalizer.Normalize(Clean(System.IO.Path.GetFileNameWithoutExtension(path), authors));
        List<FileGroup> ByName(IEnumerable<string> files) => files
            .GroupBy(NameKey, StringComparer.Ordinal)
            .Select(g => new FileGroup(g.Select(System.IO.Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.Ordinal).First(), g.ToList()))
            .ToList();

        var folders = segments.All(s => s.Length > top + 1)
            ? segments
                .Select((s, i) => (Folder: string.Join('/', s[..(top + 1)]), Name: s[top], Path: paths[i]))
                .GroupBy(x => x.Folder, StringComparer.Ordinal)
                .ToList()
            : null;

        // A folder of several books, such as a comic series' issues, means the folders aren't books.
        return folders is not null && folders.All(g => g.Select(x => NameKey(x.Path)).Distinct(StringComparer.Ordinal).Count() == 1)
            ? folders.Select(g => new FileGroup(g.First().Name, g.Select(x => x.Path).ToList())).ToList()
            : ByName(paths);
    }

    /// <summary>The folder a file's book is in: its own, or for a folder of variant covers, the one above.</summary>
    private static string BookFolder(string path)
    {
        var folder = System.IO.Path.GetDirectoryName(path.Replace('\\', '/'))?.Replace('\\', '/') ?? "";
        return VariantCoversFolder().IsMatch(System.IO.Path.GetFileName(folder)) ? System.IO.Path.GetDirectoryName(folder)?.Replace('\\', '/') ?? "" : folder;
    }

    /// <summary>
    /// A series with the volume its folder names, when the folder's name is the series' start and a volume such as
    /// <c>v2</c>: <c>Daredevil</c> in <c>Daredevil v2 ½-119+500-512 &amp;Extras</c> is <c>Daredevil v2</c>, and
    /// <c>Daredevil Annual</c> there <c>Daredevil v2 Annual</c>. Otherwise the series as it is.
    /// </summary>
    private static string WithFolderVolume(string series, string path)
    {
        var folder = System.IO.Path.GetFileName(BookFolder(path));
        if (FolderVolume().Match(folder) is not { Success: true } m || TrailingVolume().IsMatch(series) || series.Contains(m.Groups["volume"].Value, StringComparison.OrdinalIgnoreCase))
        {
            return series;
        }

        var start = m.Groups["start"].Value;
        return series.StartsWith(start, StringComparison.OrdinalIgnoreCase) && (series.Length == start.Length || series[start.Length] == ' ')
            ? $"{series[..start.Length]} {m.Groups["volume"].Value}{series[start.Length..]}"
            : series;
    }

    /// <summary>The books with their covers: an image in a book's own folder, <c>cover.*</c> first, else its only one.</summary>
    private static List<CollectionBook> WithCovers(IReadOnlyList<CollectionBook> books, IReadOnlyList<TorrentFileEntry> files)
    {
        var images = files.Select(f => f.Path).Where(p => ImageExtensions.Contains(System.IO.Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).ToList();
        return books.Select(book =>
        {
            var folder = System.IO.Path.GetDirectoryName(book.Files[0]);
            if (string.IsNullOrEmpty(folder) || books.Count(b => System.IO.Path.GetDirectoryName(b.Files[0]) == folder) > 1)
            {
                return book; // books side by side in one folder: an image there isn't one book's
            }

            var own = images.Where(i => System.IO.Path.GetDirectoryName(i) == folder).ToList();
            var cover = own.FirstOrDefault(i => System.IO.Path.GetFileNameWithoutExtension(i).Equals("cover", StringComparison.OrdinalIgnoreCase))
                ?? (own.Count == 1 ? own[0] : null);
            return book with { CoverFile = cover };
        }).ToList();
    }

    /// <summary>
    /// A folder or file name without what isn't the title: trailing groups in brackets, such as a Calibre id <c>(1019)</c>,
    /// a year <c>(2014)</c> or release tags <c>(Digital) (Zone-Empire)</c>, and a trailing <c> - author</c>.
    /// </summary>
    private static string Clean(string name, IReadOnlyList<string> authors)
    {
        // "Sarah J Maas - [Lantern 01] - Title": the series and number in brackets, after the author, are read as
        // "Lantern 01 - Title"; a range, "[Lantern 0.1-0.5]", by its first number.
        if (BracketedSeriesNumber().Match(name) is { Success: true } bracketed)
        {
            name = $"{bracketed.Groups["series"].Value} {bracketed.Groups["number"].Value} - {bracketed.Groups["title"].Value}";
        }

        var underscored = !name.Contains(' ', StringComparison.Ordinal) && name.Contains('_', StringComparison.Ordinal);
        var cleaned = Spaces().Replace(TrailingBracketGroups().Replace(underscored ? name.Replace('_', ' ') : name, ""), " ").Trim();
        if (underscored && UnderscoredIssue().Match(cleaned) is { Success: true } issue)
        {
            cleaned = issue.Value; // what followed the number was in brackets, now lost to underscores
        }
        else if (!underscored && IssueBeforeBrackets().Match(cleaned) is { Success: true } tagged)
        {
            cleaned = tagged.Groups["issue"].Value; // tags in brackets, then more: "Daredevil v1 051 (1969) marvel apr- 36p c2c"
        }

        foreach (var author in authors)
        {
            var suffix = " - " + author;
            if (cleaned.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[..^suffix.Length].Trim();
            }
        }

        return cleaned.Length == 0 ? name : cleaned;
    }

    /// <summary>
    /// The torrent's title as the series' name, when it names the same series better than the file names do: every word
    /// of <paramref name="series"/> from its names, apart from a trailing volume such as <c>Vol 1</c>, is in the title
    /// (ignoring "and", "&amp;", "the", "of" and "a"), and the words it adds name neither a collection, an author nor years.
    /// <c>Black White Vol 1</c> in <c>Batman: Black and White</c> becomes <c>Batman: Black and White Vol 1</c>; <c>Doonesbury</c>
    /// in <c>Complete Doonesbury - G. B. Trudeau</c> stays. Otherwise <paramref name="series"/> as it is.
    /// </summary>
    private static string BetterSeriesName(string series, TorrentMetadata collection)
    {
        var volume = TrailingVolume().Match(series);
        var bare = volume.Success ? series[..volume.Index].Trim() : series;
        var title = Clean(collection.Title, collection.Authors);
        var titleWords = Words(title);
        var seriesWords = Words(bare);
        var extra = titleWords.Except(seriesWords).ToHashSet(StringComparer.Ordinal);
        var authorWords = collection.Authors.SelectMany(Words).ToHashSet(StringComparer.Ordinal);
        return seriesWords.Count > 0 && seriesWords.IsSubsetOf(titleWords) && !extra.Overlaps(CollectionWords) && !extra.Overlaps(authorWords)
            && !extra.Any(w => w.All(char.IsAsciiDigit))
            ? (volume.Success ? $"{title} {volume.Value.Trim()}" : title)
            : series;
    }

    /// <summary>Words that say a title is the collection's, not a series' name: "Complete Doonesbury", "Daredevil Collection".</summary>
    private static readonly HashSet<string> CollectionWords = new(
        ["collection", "collected", "complete", "omnibus", "set", "box", "boxed", "bundle", "pack", "library", "anthology", "comics", "series"],
        StringComparer.Ordinal);

    private static readonly HashSet<string> MinorWords = new(["and", "the", "of", "a"], StringComparer.Ordinal);

    /// <summary>The words of a name, lower-cased, without the minor ones.</summary>
    private static HashSet<string> Words(string name) =>
        WordPattern().Matches(TextFolding.Fold(name).ToLowerInvariant()).Select(m => m.Value).Where(w => !MinorWords.Contains(w)).ToHashSet(StringComparer.Ordinal);

    /// <summary>A name such as <c>04 - Mort</c>: its number and the title after it.</summary>
    /// <summary>The title after a series and its number, as in <c>Lantern 01 - Title</c>; null for a name without one.</summary>
    private static string? TitleAfterNumber(string name) =>
        TitleAfterNumberPattern().Match(name) is { Success: true } m ? m.Groups["title"].Value.Trim() : null;

    /// <summary>
    /// An epub's title without a note of the series at its end, such as <c>Empire of Storms (Throne of Glass)</c> or
    /// <c>(Throne of Glass, #5)</c>, when the note names <paramref name="series"/>; a subtitle in brackets stays.
    /// </summary>
    private static string WithoutSeriesNote(string title, string series) =>
        SeriesNote().Match(title) is { Success: true } m && m.Index > 0 && SameName(m.Groups["series"].Value, series)
            ? title[..m.Index].TrimEnd()
            : title;

    private static (decimal Number, string Title)? LeadingNumber(string name) =>
        LeadingNumberPattern().Match(name) is { Success: true } m && Parse(m.Groups["number"].Value) is { } number
            ? (number, m.Groups["title"].Value.Trim())
            : null;

    /// <summary>
    /// A name such as <c>Ultimate Spider-Man 033</c>, <c>Ultimate Spider-Man 000.5</c>, <c>Ultimate Six 05 - The
    /// Ultimates</c> or <c>Running the Kingdom v01</c> (also <c>Vol. 1</c>, <c>Volume 1</c>, <c>#1</c>): its series and number.
    /// A magazine's <c>Popular Mechanics 10 1927</c> is numbered by its date, 1927.10, so its issues sort by it.
    /// </summary>
    private static (string Series, decimal Number)? NumberedName(string name) =>
        DateIssuePattern().Match(name) is { Success: true } date
            ? (date.Groups["series"].Value.Trim(), decimal.Parse($"{date.Groups["year"].Value}.{date.Groups["month"].Value.PadLeft(2, '0')}", CultureInfo.InvariantCulture))
            : (MarkedNumberPattern().Match(name) is { Success: true } marked ? marked : TrailingNumberPattern().Match(name)) is { Success: true } m
        && Parse(m.Groups["number"].Value) is { } number
            ? (m.Groups["series"].Value.Trim(), number)
            : null;

    /// <summary>A numbered list in a description, such as <c>4. Mort</c> or <c>#4 - Mort</c>, by normalized title.</summary>
    private static List<(string Key, decimal Number)> NumberedList(string? description) =>
        description is null
            ? []
            : ListLine().Matches(description)
                .Select(m => (Key: TitleNormalizer.Normalize(m.Groups["title"].Value), Number: Parse(m.Groups["number"].Value)))
                .Where(x => x.Key.Length > 0 && x.Number is not null)
                .Select(x => (x.Key, x.Number!.Value))
                .ToList();

    /// <summary>The number the description's list gives a title: by its key, or by the start of one shortened in either.</summary>
    private static decimal? FromList(List<(string Key, decimal Number)> listed, string title)
    {
        var key = TitleNormalizer.Normalize(title);
        if (key.Length == 0)
        {
            return null;
        }

        var match = listed.FirstOrDefault(l => l.Key == key);
        if (match.Key is null)
        {
            match = listed.FirstOrDefault(l => l.Key.StartsWith(key, StringComparison.Ordinal) || key.StartsWith(l.Key, StringComparison.Ordinal));
        }

        return match.Key is null ? null : match.Number;
    }

    private static bool SameName(string a, string b) => TitleNormalizer.Normalize(a) == TitleNormalizer.Normalize(b);

    private static decimal? Parse(string text) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string Extension(string path) => System.IO.Path.GetExtension(path).TrimStart('.');

    // A part of a story, "(Part 2)", is the title's and stays.
    [GeneratedRegex(@"(\s*(\((?!\s*(?:part|pt\.?)\s*\d+\s*\))[^()]*\)|\[[^\[\]]*\]))+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingBracketGroups();

    [GeneratedRegex(@"\s+\d+\s+files?$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingFileCount();

    // A place in a reading order: two to five digits, maybe a letter ("514b"), then " - " or spaces and a letter, or "_"
    // and a letter or digit ("693_52 (Part 1)").
    [GeneratedRegex(@"^(?<position>\d{2,5})[a-z]?(?:_\s*(?=[\p{L}\d])|\s+-\s+(?=\p{L})|\s+(?=\p{L}))")]
    private static partial Regex ReadingPosition();

    // A story arc's series and title, at the first " - " or "_".
    [GeneratedRegex(@"^(?<series>.*?\S)(?:\s+-\s+|_)(?<title>\S.*)$")]
    private static partial Regex StoryArc();

    // A bundle's book: its author before the first " - ", with letters, spaces, dots, apostrophes and one comma.
    [GeneratedRegex(@"^(?<author>[\p{L}.' ]+(?:,[\p{L}.' ]+)?)\s+-\s+(?<title>\S.*)$")]
    private static partial Regex BundleName();

    [GeneratedRegex(@"^(?<number>\d{1,4}(\.\d+)?)\s*[-.:)_]\s*(?<title>\S.*)$")]
    private static partial Regex LeadingNumberPattern();

    // "Author - [Series 01] - Title", "[Series 0.1-0.5] - Title": the author before is optional, a range counts by its first number.
    [GeneratedRegex(@"^(?:[^\[\]]+?\s+-\s+)?\[(?<series>[^\[\]]*?[^\[\]\s#])\s+#?(?<number>\d{1,4}(?:\.\d+)?)(?:\s*-\s*\d{1,4}(?:\.\d+)?)?\]\s*-\s*(?<title>\S.*)$")]
    private static partial Regex BracketedSeriesNumber();

    [GeneratedRegex(@"^(?<series>.*?[^.\s#])\s+#?(?<number>\d{1,4}(\.\d+)?)\s+-\s+(?<title>\S.*)$")]
    private static partial Regex TitleAfterNumberPattern();

    // A series note at a title's end: "(Throne of Glass)", "(Throne of Glass, #5)", "(Throne of Glass Book 5)".
    [GeneratedRegex(@"\s*\((?<series>[^()]*?[^()\s,#])(?:,?\s*(?:#|book\s+)?\d{1,4}(?:\.\d+)?)?\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SeriesNote();

    // A number after a marker (v, vol., volume, #): the series may then end with a digit, as in "Black White Vol 1 #01".
    // A year may follow it ("Shop Notes.Vol.13.1917").
    [GeneratedRegex(@"^(?<series>.*?[^\s#])\s*(?:#|\b(?:v|vol|volume)\.?)\s*(?<number>\d{1,4}(\.\d{1,2}(?!\d))?)(?:[\s._-]+(?:18|19|20)\d\d)?(\s+-\s+\S.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex MarkedNumberPattern();

    // A number without a marker: the series ends with neither a dot nor a #, so 000.5 is all number, and is the shortest
    // that leaves a number at the end, so "Ultimates 2 001" is issue 1 of "Ultimates 2"; a title may follow the number
    // after " - ". A hyphen may stand for the space ("Doonesbury-1970"), though not after a digit, so 1-40 is no number.
    [GeneratedRegex(@"^(?<series>.*?[^.\s#])(?:\s+|(?<!\d)\s*-\s*)(?<number>\d{1,4}(\.\d+)?)(\s+-\s+\S.*)?$")]
    private static partial Regex TrailingNumberPattern();

    // An underscored name's series and number, as in "Umbrella_Academy_-_Dallas_002__2008___Steam-DCP_" (brackets
    // replaced by underscores too), or month and year, as in "Popular_Mechanics_10_1927"; a title after " - " is kept.
    [GeneratedRegex(@"^.*?[^.\s#]\s+(?:(?:0?[1-9]|1[0-2])\s+(?:18|19|20)\d\d|\d{1,4}(\.\d+)?)(?=\s|$)(\s+-\s+\S.*)?")]
    private static partial Regex UnderscoredIssue();

    // A magazine's issue by month and year: "Popular Mechanics 10 1927", "Popular Mechanics-07-1961".
    [GeneratedRegex(@"^(?<series>.*?[^\d\s._-])[\s_-]+(?<month>0?[1-9]|1[0-2])[\s_.-]+(?<year>(?:18|19|20)\d\d)$")]
    private static partial Regex DateIssuePattern();

    [GeneratedRegex(@"^(?<issue>.*?\S\s+\d{1,4}(\.\d+)?)\s*[\(\[]")]
    private static partial Regex IssueBeforeBrackets();

    [GeneratedRegex(@"^(variant\s*covers?|variants?|covers?)$", RegexOptions.IgnoreCase)]
    private static partial Regex VariantCoversFolder();

    [GeneratedRegex(@"^(?<start>\S.*?)\s+(?<volume>(?:v|vol\.?\s*|volume\s*)\d{1,2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex FolderVolume();

    [GeneratedRegex(@"\s*\b(?:v|vol|volume)\.?\s*\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingVolume();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^\s*#?(?<number>\d{1,4}(\.\d+)?)\s*[-.:)]?\s+(?<title>\S[^\r\n]*?)\s*$", RegexOptions.Multiline)]
    private static partial Regex ListLine();

    [GeneratedRegex(@"^(disc|disk|cd)\s*\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex DiscFolder();
}
