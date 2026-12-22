using System.Text;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Tests.Shared;

namespace Fetchshelf.Core.Tests;

public class EpubInspectorTests
{
    private static readonly EpubBookFacts Lantern = new("Lantern", ["Ada Quill"], Language.English);

    private static EpubReport Inspect(TestEpub epub, EpubBookFacts? book = null, long entryLimit = EpubInspector.DefaultEntryScanLimit, long totalLimit = EpubInspector.DefaultTotalScanLimit) =>
        EpubInspector.Inspect(epub.Zip(), book ?? Lantern, entryLimit, totalLimit);

    private static BookCheckFinding Finding(EpubReport report, BookCheckSeverity severity, string text) =>
        Assert.Single(report.Findings, f => f.Severity == severity && f.Text.Contains(text, StringComparison.Ordinal));

    private static void NoFinding(EpubReport report, string text) =>
        Assert.DoesNotContain(report.Findings, f => f.Text.Contains(text, StringComparison.Ordinal));

    private static void OnlyNotes(EpubReport report) =>
        Assert.All(report.Findings, f => Assert.True(f.Severity == BookCheckSeverity.Note, $"{f.Severity}: {f.Text}"));

    private static TestEpub WithChapter(string body) => TestEpub.Clean3().Set("OEBPS/text/ch1.xhtml", TestEpub.Chapter(body));

    [Fact]
    public void CleanEpub3_NoWarningOrError_AndTheCounts()
    {
        var report = Inspect(TestEpub.Clean3());

        OnlyNotes(report);
        Assert.True(report.Readable);
        Assert.Equal(2, report.Chapters);
        Assert.Equal(1, report.Images);
        Finding(report, BookCheckSeverity.Note, "EPUB 3.0");
        Assert.Contains(("Publisher", "Dusk Press"), report.Summary);
    }

    [Fact]
    public void CleanEpub2_NoWarningOrError()
    {
        var report = Inspect(TestEpub.Clean2());

        OnlyNotes(report);
        Finding(report, BookCheckSeverity.Note, "EPUB 2.0");
        NoFinding(report, "cover");
        NoFinding(report, "language");
    }

    [Fact]
    public void NotAZip_IsAnError_AndNotReadable()
    {
        var report = EpubInspector.Inspect(new MemoryStream(Encoding.UTF8.GetBytes("not a zip at all")), Lantern);

        Finding(report, BookCheckSeverity.Error, "isn't a zip");
        Assert.False(report.Readable);
    }

    [Fact]
    public void NoContainer_IsAnError() =>
        Finding(Inspect(TestEpub.Clean3().Remove("META-INF/container.xml")), BookCheckSeverity.Error, "no META-INF/container.xml");

    [Fact]
    public void MissingPackage_IsAnError() =>
        Finding(Inspect(TestEpub.Clean3().Remove("OEBPS/content.opf")), BookCheckSeverity.Error, "isn't in the zip");

    [Fact]
    public void PackageNotWellFormed_IsAnError() =>
        Finding(Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", "</manifest>", "")), BookCheckSeverity.Error, "isn't well-formed XML");

    [Fact]
    public void EmptySpine_IsAnError_AndNotReadable()
    {
        var report = Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", """<itemref idref="ch1"/>""", "").Replace("OEBPS/content.opf", """<itemref idref="ch2"/>""", ""));

        Finding(report, BookCheckSeverity.Error, "spine) is empty");
        Assert.False(report.Readable);
    }

    [Fact]
    public void SpineItemMissingFromTheManifest_IsAnError() =>
        Assert.Equal(["gone"], Finding(Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", """<itemref idref="ch2"/>""", """<itemref idref="ch2"/><itemref idref="gone"/>""")), BookCheckSeverity.Error, "manifest doesn't have").Files);

    [Fact]
    public void MissingManifestFiles_AnErrorForChapters_AWarningForOthers()
    {
        var report = Inspect(TestEpub.Clean3().Remove("OEBPS/text/ch 2.xhtml").Remove("OEBPS/styles/book.css"));

        Assert.Equal(["OEBPS/text/ch 2.xhtml"], Finding(report, BookCheckSeverity.Error, "Chapters the package lists").Files);
        Assert.Equal(["OEBPS/styles/book.css"], Finding(report, BookCheckSeverity.Warning, "Files the package lists").Files);
    }

    [Fact]
    public void ChapterNotWellFormed_IsAWarning_WithItsLine()
    {
        var report = Inspect(WithChapter("<p>Open<br></p>"));

        var finding = Finding(report, BookCheckSeverity.Warning, "aren't well-formed XHTML");
        Assert.StartsWith("OEBPS/text/ch1.xhtml (line ", Assert.Single(finding.Files), StringComparison.Ordinal);
    }

    [Fact]
    public void HtmlEntities_InAChapter_AreWellFormed_AsBrowsersReadThem() =>
        OnlyNotes(Inspect(WithChapter("<p>Dark&nbsp;night &mdash; &eacute;t&eacute; &amp; more</p>")));

    [Fact]
    public void Xml11Package_IsRead()
    {
        var report = Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", "<?xml version=\"1.0\"", "<?xml version=\"1.1\""));

        OnlyNotes(report);
        Assert.True(report.Readable);
    }

    [Fact]
    public void Drm_EncryptedContent_IsAnError()
    {
        var report = Inspect(TestEpub.Clean3().Set("META-INF/encryption.xml", """
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
              <enc:EncryptedData><enc:EncryptionMethod Algorithm="http://www.w3.org/2001/04/xmlenc#aes128-cbc"/>
                <enc:CipherData><enc:CipherReference URI="OEBPS/text/ch1.xhtml"/></enc:CipherData></enc:EncryptedData>
            </encryption>
            """).Set("META-INF/rights.xml", "<rights/>"));

        Finding(report, BookCheckSeverity.Error, "DRM-protected: the text can't be read");
    }

    [Fact]
    public void FontObfuscationOnly_IsANote()
    {
        var report = Inspect(TestEpub.Clean3().Set("META-INF/encryption.xml", """
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
              <enc:EncryptedData><enc:EncryptionMethod Algorithm="http://www.idpf.org/2008/embedding"/>
                <enc:CipherData><enc:CipherReference URI="OEBPS/fonts/a.otf"/></enc:CipherData></enc:EncryptedData>
            </encryption>
            """));

        Finding(report, BookCheckSeverity.Note, "fonts are obfuscated");
        NoFinding(report, "DRM");
    }

    [Fact]
    public void Mimetype_CompressedAndNotFirst_IsAWarning()
    {
        var report = Inspect(TestEpub.Clean3().Set("mimetype", Encoding.UTF8.GetBytes(new string(' ', 200) + "application/epub+zip")).MoveToEnd("mimetype"));

        var finding = Finding(report, BookCheckSeverity.Warning, "The mimetype file");
        Assert.Contains("isn't the zip's first file", finding.Text, StringComparison.Ordinal);
        Assert.Contains("is compressed", finding.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Mimetype_Missing_IsAWarning() =>
        Finding(Inspect(TestEpub.Clean3().Remove("mimetype")), BookCheckSeverity.Warning, "no mimetype file");

    [Fact]
    public void NoTableOfContents_IsAWarning() =>
        Finding(Inspect(TestEpub.Clean3().Remove("OEBPS/nav.xhtml").Replace("OEBPS/content.opf", " properties=\"nav\"", "")), BookCheckSeverity.Warning, "no table of contents");

    [Fact]
    public void TableOfContentsPointingAtMissingFiles_IsAWarning() =>
        Assert.Equal(
            ["OEBPS/text/gone.xhtml"],
            Finding(Inspect(TestEpub.Clean3().Replace("OEBPS/nav.xhtml", "text/ch1.xhtml", "text/gone.xhtml")), BookCheckSeverity.Warning, "table of contents points at").Files);

    [Fact]
    public void FilesTheManifestDoesNotList_AreANote() =>
        Assert.Equal(
            ["OEBPS/notes.txt"],
            Finding(Inspect(TestEpub.Clean3().Set("OEBPS/notes.txt", "x")), BookCheckSeverity.Note, "isn't listed in the package").Files);

    [Fact]
    public void FixedLayout_IsNoted() =>
        Finding(
            Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", "</metadata>", """<meta property="rendition:layout">pre-paginated</meta></metadata>""")),
            BookCheckSeverity.Note, "fixed layout");

    [Theory]
    [InlineData("<dc:title>Lantern</dc:title>", "<dc:title>Unknown</dc:title>", "title is a placeholder")]
    [InlineData("<dc:title>Lantern</dc:title>", "<dc:title>lantern_final.docx</dc:title>", "title is a file name")]
    [InlineData("<dc:title>Lantern</dc:title>", "", "gives no title")]
    [InlineData("<dc:creator>Ada Quill</dc:creator>", "<dc:creator>Unknown Author</dc:creator>", "author is a placeholder")]
    [InlineData("<dc:creator>Ada Quill</dc:creator>", "", "names no author")]
    public void Metadata_MissingOrPlaceholder_IsAWarning(string old, string replacement, string text) =>
        Finding(Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", old, replacement)), BookCheckSeverity.Warning, text);

    [Fact]
    public void TitleAndAuthorUnlikeTheBooks_AreNotes_ShowingBoth()
    {
        var report = Inspect(TestEpub.Clean3(), new EpubBookFacts("Saga", ["Tide Songs"], Language.English));

        Assert.Equal("The epub's title is \"Lantern\"; the book's is \"Saga\".", Finding(report, BookCheckSeverity.Note, "title is").Text);
        Finding(report, BookCheckSeverity.Note, "the book's are \"Tide Songs\"");
    }

    [Fact]
    public void TitleAndAuthor_ComparedIgnoringCaseTheAndNameOrder()
    {
        var report = Inspect(
            TestEpub.Clean3().Replace("OEBPS/content.opf", "<dc:title>Lantern</dc:title>", "<dc:title>THE LANTERN: A Novel</dc:title>")
                .Replace("OEBPS/content.opf", "<dc:creator>Ada Quill</dc:creator>", "<dc:creator>Quill, Ada</dc:creator>"));

        NoFinding(report, "title is");
        NoFinding(report, "authors are");
    }

    [Fact]
    public void Language_MissingOrUnlikeTheBooks_IsANote()
    {
        Finding(Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", "<dc:language>en</dc:language>", "")), BookCheckSeverity.Note, "gives no language");
        Finding(Inspect(TestEpub.Clean3(), Lantern with { Language = Language.German }), BookCheckSeverity.Note, "language is \"en\"");
    }

    [Theory]
    [InlineData("en-US", Language.English, true)]
    [InlineData("eng", Language.English, true)]
    [InlineData("ger", Language.German, true)]
    [InlineData("nb", Language.Norwegian, true)]
    [InlineData("English", Language.English, true)]
    [InlineData("fr", Language.English, false)]
    [InlineData("xx", Language.English, true)]
    public void SameLanguage_TwoAndThreeLetterCodes(string code, Language language, bool same) =>
        Assert.Equal(same, EpubInspector.SameLanguage(code, language));

    [Fact]
    public void IsbnFailingItsChecksum_IsANote() =>
        Finding(Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", "9780441013593", "9780441013594")), BookCheckSeverity.Note, "ISBN fails its checksum");

    [Fact]
    public void NoIdentifier_IsANote() =>
        Finding(Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", """<dc:identifier id="id">urn:isbn:9780441013593</dc:identifier>""", "")), BookCheckSeverity.Note, "has no identifier");

    [Fact]
    public void NoCover_AndADeclaredCoverMissing_AreNotes()
    {
        Finding(Inspect(TestEpub.Clean3().Replace("OEBPS/content.opf", " properties=\"cover-image\"", "")), BookCheckSeverity.Note, "declares no cover");
        Finding(Inspect(TestEpub.Clean3().Remove("OEBPS/images/cover.jpg")), BookCheckSeverity.Note, "isn't in the zip.");
    }

    [Theory]
    [InlineData("<p>Hi</p><script>alert(1)</script>")]
    [InlineData("""<p onclick="alert(1)">Hi</p>""")]
    [InlineData("""<p><a href="javascript:alert(1)">Hi</a></p>""")]
    public void Scripts_InChapters_AreAWarning(string body) =>
        Assert.Equal(["OEBPS/text/ch1.xhtml"], Finding(Inspect(WithChapter(body)), BookCheckSeverity.Warning, "Scripts").Files);

    [Fact]
    public void Script_InAnSvg_IsAWarning() =>
        Assert.Equal(
            ["OEBPS/images/map.svg"],
            Finding(Inspect(TestEpub.Clean3().Set("OEBPS/images/map.svg", """<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>""")), BookCheckSeverity.Warning, "Scripts").Files);

    [Fact]
    public void JavaScriptFiles_AndScriptedItems_AreWarnings()
    {
        var report = Inspect(TestEpub.Clean3()
            .Set("OEBPS/js/app.js", "alert(1)")
            .Replace("OEBPS/content.opf", """<item id="ch1" href="text/ch1.xhtml" media-type="application/xhtml+xml"/>""", """<item id="ch1" href="text/ch1.xhtml" media-type="application/xhtml+xml" properties="scripted"/>"""));

        Assert.Equal(["OEBPS/js/app.js"], Finding(report, BookCheckSeverity.Warning, "JavaScript files").Files);
        Assert.Equal(["OEBPS/text/ch1.xhtml"], Finding(report, BookCheckSeverity.Warning, "as scripted").Files);
    }

    [Theory]
    [InlineData("""<p><img src="https://tracker.example/pixel.gif" alt=""/></p>""")]
    [InlineData("""<p><img src="//tracker.example/pixel.gif" alt=""/></p>""")]
    [InlineData("""<link rel="stylesheet" href="http://example.org/book.css"/>""")]
    public void RemoteResources_InChapters_AreAWarning(string body) =>
        Assert.Equal(["OEBPS/text/ch1.xhtml"], Finding(Inspect(WithChapter(body)), BookCheckSeverity.Warning, "Remote resources").Files);

    [Theory]
    [InlineData("h1 { background: url(\"https://example.org/a.png\"); }")]
    [InlineData("@import url(https://fonts.example/f.css);")]
    [InlineData("@import \"//fonts.example/f.css\";")]
    public void RemoteResources_InCss_AreAWarning(string css) =>
        Assert.Equal(["OEBPS/styles/book.css"], Finding(Inspect(TestEpub.Clean3().Set("OEBPS/styles/book.css", css)), BookCheckSeverity.Warning, "Remote resources").Files);

    [Fact]
    public void LinksToWebsites_AreNotRemoteResources() =>
        NoFinding(Inspect(WithChapter("""<p><a href="https://example.org/">Site</a> <a href="http://example.org/b">Other</a></p>""")), "Remote");

    [Theory]
    [InlineData("""<iframe src="a.xhtml"></iframe>""")]
    [InlineData("""<form action="x"><input name="a"/></form>""")]
    [InlineData("""<object data="a.swf"></object>""")]
    public void EmbeddedContent_IsAWarning(string body) =>
        Finding(Inspect(WithChapter(body)), BookCheckSeverity.Warning, "Embedded content");

    [Fact]
    public void MetaRefresh_IsAWarning() =>
        Finding(
            Inspect(TestEpub.Clean3().Replace("OEBPS/text/ch1.xhtml", "<head>", """<head><meta http-equiv="refresh" content="0; url=x.xhtml"/>""")),
            BookCheckSeverity.Warning, "Embedded content");

    [Fact]
    public void ProgramsAndArchives_AreAWarning() =>
        Assert.Equal(
            ["OEBPS/setup.exe", "OEBPS/more.zip"],
            Finding(Inspect(TestEpub.Clean3().Set("OEBPS/setup.exe", "MZ").Set("OEBPS/more.zip", "PK")), BookCheckSeverity.Warning, "Programs or archives").Files);

    [Fact]
    public void UnsafeEntryNames_AreAWarning() =>
        Assert.Equal(["../evil.xhtml"], Finding(Inspect(TestEpub.Clean3().Set("../evil.xhtml", "x")), BookCheckSeverity.Warning, "Unsafe file names").Files);

    [Fact]
    public void HighlyCompressedEntry_IsAWarning() =>
        Finding(Inspect(TestEpub.Clean3().Set("OEBPS/padding.txt", new string('a', 3 * 1024 * 1024))), BookCheckSeverity.Warning, "compressed over 100 to 1");

    [Fact]
    public void ScanCap_IsReported()
    {
        var report = Inspect(WithChapter($"<p>{new string('x', 4096)}</p><script>alert(1)</script>"), entryLimit: 1024, totalLimit: 1500);

        var finding = Finding(report, BookCheckSeverity.Note, "Not everything was checked");
        Assert.Contains("only the first 1 KB of", finding.Text, StringComparison.Ordinal);
        Assert.Contains("unchecked", finding.Text, StringComparison.Ordinal);
        NoFinding(report, "Scripts");
    }

    [Fact]
    public void Findings_AreOrderedBySeverity()
    {
        var report = Inspect(TestEpub.Clean3().Remove("OEBPS/text/ch 2.xhtml").Set("OEBPS/js/a.js", "x"));

        Assert.Equal(report.Findings.OrderBy(f => f.Severity).Select(f => f.Text), report.Findings.Select(f => f.Text));
        Assert.Equal(BookCheckSeverity.Error, report.Worst);
    }
}
