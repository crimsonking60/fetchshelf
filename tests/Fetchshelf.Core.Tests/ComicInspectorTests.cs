using Fetchshelf.Core.Metadata;
using Fetchshelf.Tests.Shared;

namespace Fetchshelf.Core.Tests;

public class ComicInspectorTests
{
    private static readonly ComicBookFacts Book = new("Nightfall", ["Ada Quill"], [("Nightfall", "3")]);

    /// <summary>A clean comic in memory: ten pages of the same size and a ComicInfo.xml that agrees with the book.</summary>
    private static Dictionary<string, byte[]> Clean()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var i = 1; i <= 10; i++)
        {
            files[$"Nightfall 003/{i:D3}.jpg"] = TestImages.Jpeg(1988, 3056);
        }

        files["ComicInfo.xml"] = TestImages.ComicInfo(
            ("Title", "Nightfall"), ("Series", "Nightfall"), ("Number", "3"), ("Writer", "Ada Quill"), ("PageCount", "10"), ("Publisher", "Dusk Press"));
        return files;
    }

    private static ComicReport Inspect(
        Dictionary<string, byte[]> files, string extension = "cbz", ComicArchiveKind? kind = ComicArchiveKind.Zip, bool solid = false,
        bool encrypted = false, bool complete = true, string? problem = null, ComicBookFacts? book = null, int pageLimit = ComicInspector.DefaultPageLimit,
        Func<string, long>? sizeOf = null, ISet<string>? damaged = null)
    {
        var listing = new ComicListing(
            extension, kind,
            files.Select(f => new ComicEntry(f.Key, sizeOf?.Invoke(f.Key) ?? f.Value.Length, f.Value.Length)).ToList(),
            solid, encrypted, complete, problem);
        IEnumerable<ComicEntryHead> Read(IReadOnlyCollection<string> names, int maxBytes) =>
            names.Select(n => damaged?.Contains(n) == true
                ? new ComicEntryHead(n, null, "CRC error")
                : new ComicEntryHead(n, files[n].Take(maxBytes).ToArray(), null));
        return ComicInspector.Inspect(listing, Read, book ?? Book, pageLimit);
    }

    private static BookCheckFinding Finding(ComicReport report, string text) =>
        Assert.Single(report.Findings, f => f.Text.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void Clean_NoWarningsOrErrors_PagesInOrder_AndTheSummary()
    {
        var report = Inspect(Clean());

        Assert.DoesNotContain(report.Findings, f => f.Severity is BookCheckSeverity.Error or BookCheckSeverity.Warning);
        Assert.True(report.Readable);
        Assert.Equal(10, report.Pages.Count);
        Assert.Equal("Nightfall 003/001.jpg", report.Pages[0]);
        Assert.Contains(("Series", "Nightfall #3"), report.Summary);
        Assert.Contains(("Publisher", "Dusk Press"), report.Summary);
        Assert.False(report.RightToLeft);
        Assert.Equal(BookCheckSeverity.Note, report.Worst);
    }

    [Fact]
    public void NotAnArchive_IsAnError_AndNotReadable()
    {
        var report = Inspect([], kind: null, problem: "unknown format");

        Assert.Equal(BookCheckSeverity.Error, Finding(report, "neither a zip nor a RAR").Severity);
        Assert.False(report.Readable);
        Assert.Empty(report.Pages);
    }

    [Fact]
    public void Encrypted_MultiVolume_AndNoImages_AreErrors()
    {
        Assert.False(Inspect(Clean(), encrypted: true).Readable);
        Assert.Equal(BookCheckSeverity.Error, Finding(Inspect(Clean(), encrypted: true), "encrypted").Severity);
        Assert.Equal(BookCheckSeverity.Error, Finding(Inspect(Clean(), kind: ComicArchiveKind.Rar, extension: "cbr", complete: false), "multi-volume").Severity);
        Assert.Equal(BookCheckSeverity.Error, Finding(Inspect(new() { ["notes.txt"] = "hi"u8.ToArray() }), "no images").Severity);
    }

    [Fact]
    public void DamagedPages_AreAnErrorListingThem()
    {
        var finding = Finding(Inspect(Clean(), damaged: new HashSet<string> { "Nightfall 003/004.jpg" }), "can't be read from the archive");

        Assert.Equal(BookCheckSeverity.Error, finding.Severity);
        Assert.Equal(["Nightfall 003/004.jpg (CRC error)"], finding.Files);
    }

    [Fact]
    public void WrongExtension_SolidRar_AndNestedFolders_AreNotes()
    {
        Assert.Equal(BookCheckSeverity.Note, Finding(Inspect(Clean(), extension: "cbr"), "named .cbr but is a zip").Severity);
        Assert.Equal(BookCheckSeverity.Note, Finding(Inspect(Clean(), kind: ComicArchiveKind.Rar, solid: true), "named .cbz but is a RAR").Severity);
        Assert.Equal(BookCheckSeverity.Note, Finding(Inspect(Clean(), kind: ComicArchiveKind.Rar, extension: "cbr", solid: true), "solid RAR").Severity);

        var files = Clean();
        files["Extras/001.jpg"] = TestImages.Jpeg(1988, 3056);
        var folders = Finding(Inspect(files), "folders");
        Assert.Equal(["Extras", "Nightfall 003"], folders.Files);
    }

    [Fact]
    public void APageThatIsntItsExtensionsImage_IsAWarning()
    {
        var files = Clean();
        files["Nightfall 003/002.jpg"] = TestImages.Png(1988, 3056);
        files["Nightfall 003/003.jpg"] = "<html>"u8.ToArray();

        var finding = Finding(Inspect(files), "aren't the image their names say");

        Assert.Equal(BookCheckSeverity.Warning, finding.Severity);
        Assert.Equal(["Nightfall 003/002.jpg (is PNG)", "Nightfall 003/003.jpg (not an image)"], finding.Files);
    }

    [Fact]
    public void GapsInTheNumbering_AreANote_ASpreadNamedForTwoPagesIsNone()
    {
        var files = Clean();
        files.Remove("Nightfall 003/004.jpg");
        files.Remove("Nightfall 003/007.jpg");
        var gaps = Finding(Inspect(files), "Gaps");
        Assert.Equal(BookCheckSeverity.Note, gaps.Severity);
        Assert.Contains("2 numbers are missing (4, 7)", gaps.Text);

        files = Clean();
        files.Remove("Nightfall 003/004.jpg");
        files.Remove("Nightfall 003/005.jpg");
        files["Nightfall 003/004-005.jpg"] = TestImages.Jpeg(3976, 3056);
        Assert.DoesNotContain(Inspect(files).Findings, f => f.Text.Contains("Gaps", StringComparison.Ordinal));
    }

    [Fact]
    public void Numbering_TheIssueNumberEveryNameShares_IsNoPageNumber()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var name in new[] { "Dusk697-00", "Dusk697-01", "Dusk697-02-03", "Dusk697-04", "Dusk697-06" })
        {
            files[$"{name}.jpg"] = TestImages.Jpeg(1988, 3056);
        }

        Assert.Contains("1 number is missing (5)", Finding(Inspect(files), "Gaps").Text);
    }

    [Fact]
    public void Numbering_MoreMissingThanThereArePages_IsNoGap()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["a1.jpg"] = TestImages.Jpeg(1988, 3056),
            ["b50.jpg"] = TestImages.Jpeg(1988, 3056),
            ["c99.jpg"] = TestImages.Jpeg(1988, 3056),
        };

        Assert.DoesNotContain(Inspect(files).Findings, f => f.Text.Contains("Gaps", StringComparison.Ordinal));
    }

    [Fact]
    public void NamesThatSortDifferentlyByPlainName_AreANote()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var n in new[] { 1, 2, 10 })
        {
            files[$"{n}.jpg"] = TestImages.Jpeg(1988, 3056);
        }

        var finding = Finding(Inspect(files), "sort differently");

        Assert.Equal(BookCheckSeverity.Note, finding.Severity);
        Assert.Contains("put 10.jpg where 2.jpg belongs", finding.Text);
        Assert.DoesNotContain(Inspect(Clean()).Findings, f => f.Text.Contains("sort differently", StringComparison.Ordinal));
    }

    [Fact]
    public void ASpread_IsANote_AThumbnail_AWarning()
    {
        var files = Clean();
        files["Nightfall 003/005.jpg"] = TestImages.Jpeg(3976, 3056);
        files["Nightfall 003/009.jpg"] = TestImages.Jpeg(200, 300);

        var report = Inspect(files);

        Assert.Equal(["Nightfall 003/005.jpg"], Finding(report, "double-page spread").Files);
        var small = Finding(report, "much smaller");
        Assert.Equal(BookCheckSeverity.Note, small.Severity);
        Assert.Equal(["Nightfall 003/009.jpg (200 × 300)"], small.Files);
    }

    [Fact]
    public void AHugePage_IsANote()
    {
        var files = Clean();
        files["Nightfall 003/006.jpg"] = TestImages.Jpeg(6000, 9000);

        Assert.Equal(BookCheckSeverity.Note, Finding(Inspect(files), "Very large pages").Severity);
    }

    [Fact]
    public void ComicInfo_Missing_IsANote_NotWellFormed_AWarning()
    {
        var files = Clean();
        files.Remove("ComicInfo.xml");
        Assert.Equal(BookCheckSeverity.Note, Finding(Inspect(files), "No ComicInfo.xml").Severity);

        files["ComicInfo.xml"] = "<ComicInfo><Title>Nightfall</ComicInfo>"u8.ToArray();
        Assert.Equal(BookCheckSeverity.Warning, Finding(Inspect(files), "isn't well-formed").Severity);
    }

    [Fact]
    public void ComicInfo_APageCountThatDiffers_IsAWarning()
    {
        var files = Clean();
        files["ComicInfo.xml"] = TestImages.ComicInfo(("Series", "Nightfall"), ("PageCount", "12"));

        Assert.Equal(BookCheckSeverity.Warning, Finding(Inspect(files), "says 12 pages, and the archive holds 10").Severity);
    }

    [Fact]
    public void ComicInfo_AnotherTitleWriterOrNumber_AreNotes()
    {
        var files = Clean();
        files["ComicInfo.xml"] = TestImages.ComicInfo(("Title", "Tide Songs"), ("Series", "Tide Songs"), ("Number", "4"), ("Writer", "Someone Else"));

        var report = Inspect(files);

        Assert.Contains("\"Tide Songs\"", Finding(report, "unlike the book's").Text);
        Assert.Equal(BookCheckSeverity.Note, Finding(report, "names the writer Someone Else").Severity);
        Assert.DoesNotContain(report.Findings, f => f.Text.Contains("numbers it", StringComparison.Ordinal));

        files["ComicInfo.xml"] = TestImages.ComicInfo(("Series", "Nightfall"), ("Number", "004"), ("Writer", "ADA QUILL, Dusk Inker"));
        report = Inspect(files);
        Assert.Contains("numbers it 004 in Nightfall, and the book is 3", Finding(report, "numbers it").Text);
        Assert.DoesNotContain(report.Findings, f => f.Text.Contains("writer", StringComparison.Ordinal));
    }

    [Fact]
    public void ComicInfo_MangaRightToLeft()
    {
        var files = Clean();
        files["ComicInfo.xml"] = TestImages.ComicInfo(("Series", "Nightfall"), ("Manga", "YesAndRightToLeft"));

        var report = Inspect(files);

        Assert.True(report.RightToLeft);
        Assert.Contains(("Manga", "yes, right to left"), report.Summary);
    }

    [Fact]
    public void ProgramsUnsafeNamesHighRatioAndExtraFiles()
    {
        var files = Clean();
        files["setup.exe"] = [1];
        files["../escape.jpg"] = TestImages.Jpeg(1988, 3056);
        files["Thumbs.db"] = [1];
        files["__MACOSX/._001.jpg"] = [1];

        var report = Inspect(files, sizeOf: name => name == "setup.exe" ? 200L * 1024 * 1024 : files[name].Length);

        Assert.Equal(["setup.exe"], Finding(report, "Programs or archives").Files);
        Assert.Equal(["../escape.jpg"], Finding(report, "Unsafe file names").Files);
        Assert.Contains("setup.exe (200 MB)", Finding(report, "very large, or compressed").Files);
        var others = Finding(report, "Other files");
        Assert.Equal(BookCheckSeverity.Note, others.Severity);
        Assert.Equal(["setup.exe", "../escape.jpg", "Thumbs.db", "__MACOSX/._001.jpg"], others.Files);
    }

    [Fact]
    public void HeaderReading_StopsAtTheLimit_AndSaysSo()
    {
        var files = Clean();
        files["Nightfall 003/009.jpg"] = "not an image"u8.ToArray();

        var report = Inspect(files, pageLimit: 4);

        Assert.Contains("Only the first 4 pages were checked", Finding(report, "Only the first").Text);
        Assert.DoesNotContain(report.Findings, f => f.Text.Contains("aren't the image", StringComparison.Ordinal));
    }
}
