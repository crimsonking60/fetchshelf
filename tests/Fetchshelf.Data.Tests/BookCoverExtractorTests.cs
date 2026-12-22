using System.IO.Compression;
using System.Text;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Data.Opds;
using Fetchshelf.Tests.Shared;

namespace Fetchshelf.Data.Tests;

public sealed class BookCoverExtractorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-cover-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    internal static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
    internal static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 5, 6];

    /// <summary>Writes a zip with the given entries to a new file in the test folder and returns its path.</summary>
    internal static string WriteZip(string folder, string fileName, params (string Name, byte[] Bytes)[] entries)
    {
        var path = Path.Combine(folder, fileName);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, bytes) in entries)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(bytes);
        }

        return path;
    }

    private static (string, byte[]) Text(string name, string content) => (name, Encoding.UTF8.GetBytes(content));

    private static (string, byte[]) ContainerXml(string opfPath = "OEBPS/content.opf") => Text("META-INF/container.xml", $"""
        <?xml version="1.0"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles><rootfile full-path="{opfPath}" media-type="application/oebps-package+xml"/></rootfiles>
        </container>
        """);

    private static (string, byte[]) Opf(string metadata, string manifest, string path = "OEBPS/content.opf", string after = "") => Text(path, $"""
        <?xml version="1.0"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">{metadata}</metadata>
          <manifest>{manifest}</manifest>
          {after}
        </package>
        """);

    /// <summary>An XHTML page with the given body, naming the XHTML 1.1 DTD as Sigil's pages do.</summary>
    private static (string, byte[]) Page(string name, string body) => Text(name, $"""
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.1//EN" "http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd">
        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:svg="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink">
        <head><title></title></head>
        <body>{body}</body>
        </html>
        """);

    /// <summary>An EPUB without a declared cover, whose first page to be read has the given body.</summary>
    private static string WriteEpubOpeningWith(string folder, string body) => WriteZip(folder, "magazine.epub",
        ContainerXml(),
        Opf("",
            """
            <item id="text" href="Text/story.xhtml" media-type="application/xhtml+xml"/>
            <item id="main.xhtml" href="Text/main.xhtml" media-type="application/xhtml+xml"/>
            <item id="pic" href="Images/fsf1956%20sept.jpg" media-type="image/jpeg"/>
            <item id="art" href="Images/main-1.png" media-type="image/png"/>
            """,
            after: """<spine><itemref idref="main.xhtml"/><itemref idref="text"/></spine><guide></guide>"""),
        Page("OEBPS/Text/main.xhtml", body),
        Page("OEBPS/Text/story.xhtml", """<p>Once upon a time.</p><img src="../Images/main-1.png" alt=""/>"""),
        ("OEBPS/Images/fsf1956 sept.jpg", Jpeg),
        ("OEBPS/Images/main-1.png", Png));

    [Fact]
    public void Extract_NoDeclaredCover_TakesTheOnePictureOfTheFirstPage()
    {
        var path = WriteEpubOpeningWith(_root, """<div style="text-align: center;"><img alt="fsf1956 sept" src="../Images/fsf1956%20sept.jpg"/></div>""");

        Assert.Equal(Jpeg, BookCoverExtractor.Extract(path)!.Bytes);
    }

    [Fact]
    public void Extract_NoDeclaredCover_TakesAnSvgPictureOfTheFirstPage()
    {
        var path = WriteEpubOpeningWith(_root, """<p>Cover</p><svg:svg viewBox="0 0 600 841"><svg:image xlink:href="../Images/fsf1956%20sept.jpg"/></svg:svg>""");

        Assert.Equal(Jpeg, BookCoverExtractor.Extract(path)!.Bytes);
    }

    [Theory]
    [InlineData("""<p>Contents: the first story, the second story, the third story and the editor's note.</p><img src="../Images/fsf1956%20sept.jpg"/>""")]
    [InlineData("""<img src="../Images/fsf1956%20sept.jpg"/><img src="../Images/main-1.png"/>""")]
    [InlineData("""<p>No picture at all</p>""")]
    public void Extract_NoDeclaredCover_AFirstPageThatIsMoreThanAPicture_IsNoCover(string body)
    {
        Assert.Null(BookCoverExtractor.Extract(WriteEpubOpeningWith(_root, body)));
    }

    [Fact]
    public void Extract_NoDeclaredCover_TheGuidesCoverPageComesBeforeTheFirstPage()
    {
        var path = WriteZip(_root, "book.epub",
            ContainerXml(),
            Opf("",
                """
                <item id="title" href="title.xhtml" media-type="application/xhtml+xml"/>
                <item id="front" href="front.xhtml" media-type="application/xhtml+xml"/>
                <item id="a" href="a.png" media-type="image/png"/>
                <item id="b" href="b.jpg" media-type="image/jpeg"/>
                """,
                after: """<spine><itemref idref="title"/><itemref idref="front"/></spine><guide><reference type="cover" href="front.xhtml#top"/></guide>"""),
            Page("OEBPS/title.xhtml", """<img src="a.png"/>"""),
            Page("OEBPS/front.xhtml", """<img src="b.jpg"/>"""),
            ("OEBPS/a.png", Png),
            ("OEBPS/b.jpg", Jpeg));

        Assert.Equal(Jpeg, BookCoverExtractor.Extract(path)!.Bytes);
    }

    /// <summary>A small EPUB 3 with its cover declared by <c>properties="cover-image"</c>.</summary>
    internal static string WriteEpubWithCover(string folder, string fileName) => WriteZip(folder, fileName,
        ContainerXml(),
        Opf("", """<item id="c" href="images/front.jpg" media-type="image/jpeg" properties="cover-image"/>"""),
        ("OEBPS/images/front.jpg", Jpeg));

    [Fact]
    public void Extract_Epub3CoverImageProperty()
    {
        var cover = BookCoverExtractor.Extract(WriteEpubWithCover(_root, "book.epub"));

        Assert.Equal(Jpeg, cover!.Bytes);
        Assert.Equal("image/jpeg", cover.ContentType);
    }

    [Fact]
    public void Extract_Epub2CoverMeta_WithAnEncodedRelativeAddress()
    {
        var path = WriteZip(_root, "book.epub",
            ContainerXml("OEBPS/Text/content.opf"),
            Opf("""<meta name="cover" content="my-cover"/>""",
                """<item id="my-cover" href="../Images/Front%20Cover.png" media-type="image/png"/>""", "OEBPS/Text/content.opf"),
            ("OEBPS/Images/Front Cover.png", Png));

        Assert.Equal("image/png", BookCoverExtractor.Extract(path)!.ContentType);
    }

    [Fact]
    public void Extract_NoDeclaredCover_FallsBackToAnImageNamedCover()
    {
        var path = WriteZip(_root, "book.epub",
            ContainerXml(),
            Opf("", """<item id="pic1" href="map.jpg" media-type="image/jpeg"/><item id="pic2" href="cover.jpg" media-type="image/jpeg"/>"""),
            ("OEBPS/map.jpg", Png),
            ("OEBPS/cover.jpg", Jpeg));

        Assert.Equal(Jpeg, BookCoverExtractor.Extract(path)!.Bytes);
    }

    [Fact]
    public void Extract_EpubWithoutAnyCover_IsNull()
    {
        var path = WriteZip(_root, "book.epub", ContainerXml(), Opf("", """<item id="t" href="text.xhtml" media-type="application/xhtml+xml"/>"""));

        Assert.Null(BookCoverExtractor.Extract(path));
    }

    [Fact]
    public void Extract_CbzFirstImageByName()
    {
        var path = WriteZip(_root, "comic.cbz", ("ComicInfo.xml", "<x/>"u8.ToArray()), ("page002.png", Png), ("page001.jpg", Jpeg));

        Assert.Equal(Jpeg, BookCoverExtractor.Extract(path)!.Bytes);
    }

    [Fact]
    public void Extract_CbzSkipsAnImageTooLargeToBeACover()
    {
        var path = WriteZip(_root, "comic.cbz", ("page000 wrap.jpg", [.. Jpeg, .. new byte[BookCoverExtractor.MaxCoverBytes]]), ("page001.png", Png));

        Assert.Equal(Png, BookCoverExtractor.Extract(path)!.Bytes);
    }

    private static string WriteRar(string folder, string fileName, params (string Name, byte[] Bytes)[] entries) =>
        TestRar.Write(folder, fileName, entries);

    [Fact]
    public void Extract_CbrFirstImageByName()
    {
        var path = WriteRar(_root, "comic.cbr", ("ComicInfo.xml", "<x/>"u8.ToArray()), ("page002.png", Png), ("page001.jpg", Jpeg));

        Assert.Equal(Jpeg, BookCoverExtractor.Extract(path)!.Bytes);
    }

    [Fact]
    public void Extract_ComicsAreReadByWhatTheyAre_NotTheirExtension()
    {
        var zipNamedCbr = WriteZip(_root, "zip.cbr", ("page001.jpg", Jpeg));
        var rarNamedCbz = WriteRar(_root, "rar.cbz", ("page001.png", Png));

        Assert.Equal(Jpeg, BookCoverExtractor.Extract(zipNamedCbr)!.Bytes);
        Assert.Equal(Png, BookCoverExtractor.Extract(rarNamedCbz)!.Bytes);
    }

    [Theory]
    [InlineData("broken.epub")]
    [InlineData("broken.cbz")]
    [InlineData("broken.cbr")]
    public void Extract_NotAZip_IsNull(string fileName)
    {
        var path = Path.Combine(_root, fileName);
        File.WriteAllText(path, "this is not a zip file");

        Assert.Null(BookCoverExtractor.Extract(path));
    }

    [Fact]
    public void Extract_DeclaredCoverIsNotAnImage_IsNull()
    {
        var path = WriteZip(_root, "book.epub",
            ContainerXml(),
            Opf("", """<item id="c" href="cover.jpg" media-type="image/jpeg" properties="cover-image"/>"""),
            Text("OEBPS/cover.jpg", "not really a jpeg"));

        Assert.Null(BookCoverExtractor.Extract(path));
    }

    [Theory]
    [InlineData("book.pdf")]
    [InlineData("book.mobi")]
    public void Extract_FormatWithoutReadableCover_IsNull(string fileName)
    {
        var path = Path.Combine(_root, fileName);
        File.WriteAllText(path, "x");

        Assert.Null(BookCoverExtractor.Extract(path));
    }

    [Fact]
    public async Task CoverCache_ExtractsOnce_AndAFileChangeGetsAFreshCover()
    {
        var bookFolder = Directory.CreateDirectory(Path.Combine(_root, "Author", "Book")).FullName;
        var cacheFolder = Path.Combine(_root, "covers");
        WriteEpubWithCover(bookFolder, "Book.epub");
        var book = CatalogBooks.From(
            "abc", OpdsTestMetadata.Ebook("Book"), bookFolder, DateTimeOffset.UtcNow, 0, null, "epub", [("Book.epub", 10)])!;
        var cache = new OpdsCoverCache(cacheFolder);

        Assert.Equal(Jpeg, (await cache.GetAsync(book))!.Bytes);
        var cached = Assert.Single(Directory.GetFiles(cacheFolder));
        Assert.Equal(Jpeg, (await cache.GetAsync(book))!.Bytes);
        Assert.Equal(cached, Assert.Single(Directory.GetFiles(cacheFolder)));

        // The file is placed again with another cover: the old cached one is replaced.
        File.Delete(Path.Combine(bookFolder, "Book.epub"));
        WriteZip(bookFolder, "Book.epub", ContainerXml(),
            Opf("", """<item id="c" href="c.png" media-type="image/png" properties="cover-image"/>"""), ("OEBPS/c.png", Png));
        File.SetLastWriteTimeUtc(Path.Combine(bookFolder, "Book.epub"), DateTime.UtcNow.AddMinutes(1));

        Assert.Equal("image/png", (await cache.GetAsync(book))!.ContentType);
        Assert.NotEqual(cached, Assert.Single(Directory.GetFiles(cacheFolder)));
    }

    [Fact]
    public async Task CoverCache_BookWithoutCover_IsRememberedAsSuch()
    {
        var bookFolder = Directory.CreateDirectory(Path.Combine(_root, "NoCover")).FullName;
        var cacheFolder = Path.Combine(_root, "covers");
        WriteZip(bookFolder, "Book.epub", ContainerXml(), Opf("", ""));
        var book = CatalogBooks.From("nocover", OpdsTestMetadata.Ebook("Book"), bookFolder, DateTimeOffset.UtcNow, 0, null, "epub", [("Book.epub", 10)])!;
        var cache = new OpdsCoverCache(cacheFolder);

        Assert.Null(await cache.GetAsync(book));
        Assert.EndsWith(".none", Assert.Single(Directory.GetFiles(cacheFolder)));
        Assert.Null(await cache.GetAsync(book));
    }

    /// <summary>An MP4 box: its size, its four-letter type and its contents.</summary>
    private static byte[] Box(string type, params byte[][] contents)
    {
        var body = contents.SelectMany(part => part).ToArray();
        var size = BitConverter.GetBytes(8 + body.Length);
        Array.Reverse(size);
        return [.. size, .. Encoding.ASCII.GetBytes(type), .. body];
    }

    /// <summary>An m4b holding <paramref name="cover"/> in moov/udta/meta/ilst/covr/data, its audio first or last.</summary>
    private string WriteM4b(byte[]? cover, bool moovLast = false)
    {
        var ilst = cover is null ? Box("ilst") : Box("ilst", Box("covr", Box("data", [0, 0, 0, 13, 0, 0, 0, 0], cover)));
        var moov = Box("moov", Box("mvhd", new byte[20]), Box("udta", Box("meta", [0, 0, 0, 0], Box("hdlr", new byte[25]), ilst)));
        var mdat = Box("mdat", new byte[5000]);
        byte[] file = [.. Box("ftyp", "M4B "u8.ToArray()), .. moovLast ? mdat : moov, .. moovLast ? moov : mdat];
        var path = Path.Combine(_root, $"book-{Guid.NewGuid():N}.m4b");
        File.WriteAllBytes(path, file);
        return path;
    }

    private static byte[] SyncSafe(int value) =>
        [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];

    private static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>An ID3v2.3 or 2.4 frame.</summary>
    private static byte[] Frame(int version, string id, byte[] data) =>
        [.. Encoding.ASCII.GetBytes(id), .. version == 4 ? SyncSafe(data.Length) : BigEndian(data.Length), 0, 0, .. data];

    /// <summary>An APIC frame's contents: Latin-1, the MIME type, the picture type and a description.</summary>
    private static byte[] Apic(byte pictureType, byte[] image, byte encoding = 0) =>
        [encoding, .. "image/jpeg"u8.ToArray(), 0, pictureType, .. encoding == 1 ? new byte[] { 0xFF, 0xFE, (byte)'x', 0, 0, 0 } : [(byte)'x', 0], .. image];

    private string WriteMp3(int version, params byte[][] frames)
    {
        var body = frames.SelectMany(frame => frame).ToArray();
        byte[] file = [.. "ID3"u8.ToArray(), (byte)version, 0, 0, .. SyncSafe(body.Length + 10), .. body, .. new byte[10], 0xFF, 0xFB, .. new byte[400]];
        var path = Path.Combine(_root, $"book-{Guid.NewGuid():N}.mp3");
        File.WriteAllBytes(path, file);
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void M4b_CoverIsReadWhereverTheMoovBoxIs(bool moovLast) =>
        Assert.Equal(Png, BookCoverExtractor.Extract(WriteM4b(Png, moovLast))!.Bytes);

    [Fact]
    public void M4b_WithoutCover_OrNotAnMp4_HasNone()
    {
        var notMp4 = Path.Combine(_root, "noise.m4b");
        File.WriteAllBytes(notMp4, Encoding.ASCII.GetBytes("this is not an mp4 file at all"));

        Assert.Null(BookCoverExtractor.Extract(WriteM4b(cover: null)));
        Assert.Null(BookCoverExtractor.Extract(notMp4));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Mp3_FrontCoverIsPreferred_OverAnEarlierPicture(int version)
    {
        var path = WriteMp3(version,
            Frame(version, "TIT2", [0, .. "Dune"u8.ToArray()]),
            Frame(version, "APIC", Apic(0, Png)),
            Frame(version, "APIC", Apic(3, Jpeg, encoding: 1)));

        Assert.Equal(Jpeg, BookCoverExtractor.Extract(path)!.Bytes);
    }

    [Fact]
    public void Mp3_OnlyAnotherPicture_IsUsed_AndNoTagMeansNoCover()
    {
        var other = WriteMp3(3, Frame(3, "APIC", Apic(0, Png)));
        var noTag = Path.Combine(_root, "plain.mp3");
        File.WriteAllBytes(noTag, [0xFF, 0xFB, .. new byte[100]]);

        Assert.Equal(Png, BookCoverExtractor.Extract(other)!.Bytes);
        Assert.Null(BookCoverExtractor.Extract(noTag));
        Assert.Null(BookCoverExtractor.Extract(WriteMp3(3, Frame(3, "TIT2", [0, .. "Dune"u8.ToArray()]))));
    }

    [Fact]
    public void Mp3_Id3v22Picture_IsRead()
    {
        byte[] pic = [0, .. "JPG"u8.ToArray(), 3, 0, .. Jpeg];
        byte[] frame = [.. "PIC"u8.ToArray(), 0, 0, (byte)pic.Length, .. pic];
        Assert.Equal(Jpeg, BookCoverExtractor.Extract(WriteMp3(2, frame))!.Bytes);
    }

    [Theory]
    [InlineData(new[] { "back.jpg", "Cover.png", "folder.jpg" }, "Cover.png")]
    [InlineData(new[] { "back.jpg", "folder.jpg" }, "folder.jpg")]
    [InlineData(new[] { "scan.jpg" }, "scan.jpg")]
    [InlineData(new[] { "one.jpg", "two.jpg" }, null)]
    [InlineData(new string[0], null)]
    public void FolderCover_PrefersCover_ThenFolder_ThenTheOnlyImage(string[] images, string? expected)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Folder")).FullName;
        File.WriteAllText(Path.Combine(folder, "Book.m4b"), "audio");
        foreach (var image in images)
        {
            File.WriteAllBytes(Path.Combine(folder, image), Jpeg);
        }

        Assert.Equal(expected, FolderCover.Find(folder)?.Name);
    }

    [Fact]
    public async Task CoverCache_FolderImageComesFirst_AndWhenItGoesTheBookFilesCoverIsUsed()
    {
        var bookFolder = Directory.CreateDirectory(Path.Combine(_root, "Author", "Audio")).FullName;
        File.Copy(WriteM4b(Png), Path.Combine(bookFolder, "Book.m4b"));
        File.WriteAllBytes(Path.Combine(bookFolder, "cover.jpg"), Jpeg);
        var book = CatalogBooks.From(
            "audio", OpdsTestMetadata.Ebook("Book"), bookFolder, DateTimeOffset.UtcNow, 0, "m4b", null, [("Book.m4b", 10)])!;
        var cache = new OpdsCoverCache(Path.Combine(_root, "covers"));

        Assert.Equal(Jpeg, (await cache.GetAsync(book))!.Bytes);
        File.Delete(Path.Combine(bookFolder, "cover.jpg"));
        Assert.Equal(Png, (await cache.GetAsync(book))!.Bytes);
    }

    [Fact]
    public async Task CoverCache_PdfGetsItsFolderImage_ButNotInASharedSeriesFolder()
    {
        var bookFolder = Directory.CreateDirectory(Path.Combine(_root, "Author", "Pdf")).FullName;
        File.WriteAllText(Path.Combine(bookFolder, "Book.pdf"), "%PDF");
        File.WriteAllBytes(Path.Combine(bookFolder, "cover.jpg"), Jpeg);
        var book = CatalogBooks.From(
            "pdf", OpdsTestMetadata.Ebook("Book"), bookFolder, DateTimeOffset.UtcNow, 0, null, "pdf", [("Book.pdf", 4)])!;
        var cache = new OpdsCoverCache(Path.Combine(_root, "covers"));

        Assert.Equal(Jpeg, (await cache.GetAsync(book))!.Bytes);
        Assert.Null(await cache.GetAsync(book with { HasOwnFolder = false }));
    }

    [Fact]
    public async Task CoverCache_Prune_RemovesBooksNoLongerLinked_AndAbandonedWrites_AtMostOnceAWeek()
    {
        var cacheFolder = Path.Combine(_root, "covers");
        var cache = new OpdsCoverCache(cacheFolder);
        var now = new DateTimeOffset(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);
        Assert.Null(cache.PruneIfDue(["kept"], now));

        foreach (var id in new[] { "kept", "gone-3", "nocover" })
        {
            var bookFolder = Directory.CreateDirectory(Path.Combine(_root, "books", id)).FullName;
            if (id == "nocover")
            {
                WriteZip(bookFolder, "Book.epub", ContainerXml(), Opf("", ""));
            }
            else
            {
                WriteEpubWithCover(bookFolder, "Book.epub");
            }

            await cache.GetAsync(CatalogBooks.From(id, OpdsTestMetadata.Ebook("Book"), bookFolder, now, 0, null, "epub", [("Book.epub", 10)])!);
        }

        var kept = Directory.GetFiles(cacheFolder).Single(file => Path.GetFileName(file).StartsWith("kept-", StringComparison.Ordinal));
        var abandoned = kept + ".0123abc";
        var writing = kept + ".4567def";
        File.WriteAllBytes(abandoned, Jpeg);
        File.SetLastWriteTimeUtc(abandoned, now.UtcDateTime.AddHours(-2));
        File.WriteAllBytes(writing, Jpeg);
        File.SetLastWriteTimeUtc(writing, now.UtcDateTime.AddMinutes(-1));
        // A cover read the way an older version read it, of a book still in the library.
        File.WriteAllBytes(Path.Combine(cacheFolder, "kept-file-10-638000000000000000.cover"), Jpeg);

        // "gone-3" is cached as "gone3": the removed one is found by the same name.
        Assert.Equal(4, cache.PruneIfDue(["kept", "nocover-x"], now));
        Assert.Equal([kept, writing], Directory.GetFiles(cacheFolder).Where(file => !file.EndsWith(".pruned", StringComparison.Ordinal)).Order());

        Assert.Null(cache.PruneIfDue([], now.AddDays(6)));
        Assert.Equal(2, cache.PruneIfDue([], now.AddDays(8)));
    }
    /// <summary>One image drawn on a test PDF's page: its bytes and size in pixels, and where it is drawn, in points.</summary>
    /// <param name="ImageMask">A stencil: one bit per pixel, unfiltered, painting the current colour where it is 0.</param>
    private sealed record PdfPicture(
        byte[] Bytes, int PixelWidth, int PixelHeight, double X, double Y, double Width, double Height, string Filter = "DCTDecode", bool ImageMask = false);

    /// <summary>A one-page A4 PDF whose page is filled by one picture with the given filter, such as JPXDecode.</summary>
    private static string WritePdfWithFilter(string folder, string fileName, byte[] picture, int pixelWidth, int pixelHeight, string filter) =>
        WritePdf(folder, fileName, new PdfPicture(picture, pixelWidth, pixelHeight, 0, 0, 595, 842, filter));

    /// <summary>
    /// Writes a one-page A4 PDF (595 by 842 points) whose page draws one DCT (JPEG) image at the given size, and returns its
    /// path. The image's bytes aren't decoded, so the test JPEG's few bytes do.
    /// </summary>
    private static string WritePdf(string folder, string fileName, byte[] image, int width, int height) =>
        WritePdf(folder, fileName, new PdfPicture(image, 100, 140, 0, 0, width, height));

    /// <summary>Writes a one-page A4 PDF whose page draws the given JPEG images, and returns its path.</summary>
    private static string WritePdf(string folder, string fileName, params PdfPicture[] pictures)
    {
        static string Number(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var content = string.Join(" ", pictures.Select((p, i) => $"q {Number(p.Width)} 0 0 {Number(p.Height)} {Number(p.X)} {Number(p.Y)} cm /Im{i + 1} Do Q"));
        var xObjects = string.Join(" ", pictures.Select((_, i) => $"/Im{i + 1} {i + 5} 0 R"));
        var objects = new List<(string Text, byte[]? Stream)>
        {
            ("<< /Type /Catalog /Pages 2 0 R >>", null),
            ("<< /Type /Pages /Kids [3 0 R] /Count 1 >>", null),
            ($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << {xObjects} >> >> /Contents 4 0 R >>", null),
            ($"<< /Length {content.Length} >>", Encoding.ASCII.GetBytes(content)),
        };
        objects.AddRange(pictures.Select(p => (
            p.ImageMask
                ? $"<< /Type /XObject /Subtype /Image /Width {p.PixelWidth} /Height {p.PixelHeight} /ImageMask true /BitsPerComponent 1 /Length {p.Bytes.Length} >>"
                : $"<< /Type /XObject /Subtype /Image /Width {p.PixelWidth} /Height {p.PixelHeight} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /{p.Filter} /Length {p.Bytes.Length} >>",
            (byte[]?)p.Bytes)));
        using var pdf = new MemoryStream();
        var offsets = new List<long>();
        void Write(string text) => pdf.Write(Encoding.ASCII.GetBytes(text));
        Write("%PDF-1.4\n");
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Position);
            Write($"{i + 1} 0 obj\n{objects[i].Text}\n");
            if (objects[i].Stream is { } stream)
            {
                Write("stream\n");
                pdf.Write(stream);
                Write("\nendstream\n");
            }

            Write("endobj\n");
        }

        var xref = pdf.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write($"{offset:D10} 00000 n \n");
        }

        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        var path = Path.Combine(folder, fileName);
        File.WriteAllBytes(path, pdf.ToArray());
        return path;
    }

    /// <summary>A real JPEG of one colour, which SkiaSharp can decode.</summary>
    private static byte[] SolidJpeg(int width, int height, SkiaSharp.SKColor colour)
    {
        using var bitmap = new SkiaSharp.SKBitmap(width, height);
        bitmap.Erase(colour);
        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    [Fact]
    public void Pdf_ACoverCutIntoStrips_IsPutTogether_TopStripFirst()
    {
        // Three strips 800 pixels wide, 500, 500 and 200 high, filling an A4 page: 842 points over 1,200 pixels.
        var scale = 842.0 / 1200;
        var (red, green, blue) = (SolidJpeg(800, 500, SkiaSharp.SKColors.Red), SolidJpeg(800, 500, SkiaSharp.SKColors.Lime), SolidJpeg(800, 200, SkiaSharp.SKColors.Blue));
        var path = WritePdf(_root, "magazine.pdf",
            new PdfPicture(blue, 800, 200, 0, 0, 595, 200 * scale),
            new PdfPicture(red, 800, 500, 0, 700 * scale, 595, 500 * scale),
            new PdfPicture(green, 800, 500, 0, 200 * scale, 595, 500 * scale));

        var cover = BookCoverExtractor.Extract(path);

        Assert.Equal("image/jpeg", cover!.ContentType);
        using var bitmap = SkiaSharp.SKBitmap.Decode(cover.Bytes);
        Assert.Equal((800, 1200), (bitmap.Width, bitmap.Height));
        Assert.True(bitmap.GetPixel(400, 250).Red > 200, "the red strip is on top");
        Assert.True(bitmap.GetPixel(400, 750).Green > 200, "the green strip is in the middle");
        Assert.True(bitmap.GetPixel(400, 1100).Blue > 200, "the blue strip is at the bottom");
    }

    /// <summary>A JPEG 2000 codestream of one colour, encoded by CoreJ2K from a PPM.</summary>
    private static byte[] SolidJpeg2000(int width, int height, (byte R, byte G, byte B) colour)
    {
        var header = Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n");
        var ppm = new byte[header.Length + (width * height * 3)];
        header.CopyTo(ppm, 0);
        for (var i = header.Length; i < ppm.Length; i += 3)
        {
            (ppm[i], ppm[i + 1], ppm[i + 2]) = colour;
        }

        using var stream = new MemoryStream(ppm);
        return CoreJ2K.J2kImage.ToBytes(CoreJ2K.J2kImage.CreateEncodableSource(stream)!, (CoreJ2K.j2k.util.ParameterList?)null);
    }

    [Fact]
    public void Pdf_AJpeg2000Cover_IsTurnedIntoAJpeg()
    {
        var path = WritePdfWithFilter(_root, "scan.pdf", SolidJpeg2000(80, 112, (200, 30, 30)), 80, 112, "JPXDecode");

        var cover = BookCoverExtractor.Extract(path);

        Assert.Equal("image/jpeg", cover!.ContentType);
        using var bitmap = SkiaSharp.SKBitmap.Decode(cover.Bytes);
        Assert.Equal((80, 112), (bitmap.Width, bitmap.Height));
        var pixel = bitmap.GetPixel(40, 56);
        Assert.True(pixel.Red > 170 && pixel.Green < 70 && pixel.Blue < 70, $"red, not {pixel}");
    }

    [Fact]
    public void Pdf_PicturesApart_AreNoCover()
    {
        // Two pictures across the page with a gap between them fill less of it than a cut-up cover does.
        var picture = SolidJpeg(400, 400, SkiaSharp.SKColors.Red);
        var apart = WritePdf(_root, "apart.pdf",
            new PdfPicture(picture, 400, 400, 0, 500, 595, 342), new PdfPicture(picture, 400, 400, 0, 0, 342 * 595 / 842.0, 342));

        Assert.Null(BookCoverExtractor.Extract(apart));
    }

    [Fact]
    public void Pdf_ACoverCutIntoTilesOfDifferentSizes_IsPutTogether_WithoutTheStencilOverIt()
    {
        // As a layered scan: a red picture across the top half, a green column down the left of the bottom half and a
        // blue picture beside it, with a stencil for the black print over the whole page, larger than any one picture.
        var (red, green, blue) = (SolidJpeg(600, 425, SkiaSharp.SKColors.Red), SolidJpeg(150, 425, SkiaSharp.SKColors.Lime), SolidJpeg(450, 425, SkiaSharp.SKColors.Blue));
        var stencil = new byte[(200 / 8) * 280];
        var path = WritePdf(_root, "layered.pdf",
            new PdfPicture(red, 600, 425, 0, 421, 595, 421),
            new PdfPicture(green, 150, 425, 0, 0, 149, 421),
            new PdfPicture(blue, 450, 425, 149, 0, 446, 421),
            new PdfPicture(stencil, 200, 280, 0, 0, 595, 842, ImageMask: true));

        var cover = BookCoverExtractor.Extract(path);

        Assert.Equal("image/jpeg", cover!.ContentType);
        using var bitmap = SkiaSharp.SKBitmap.Decode(cover.Bytes);
        Assert.InRange(bitmap.Width / (double)bitmap.Height, 0.69, 0.73);
        Assert.True(bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 4).Red > 200, "red across the top");
        Assert.True(bitmap.GetPixel(bitmap.Width / 10, bitmap.Height * 3 / 4).Green > 200, "green at the bottom left");
        Assert.True(bitmap.GetPixel(bitmap.Width * 3 / 4, bitmap.Height * 3 / 4).Blue > 200, "blue at the bottom right");
    }

    [Fact]
    public void Pdf_PicturesDrawnOverEachOther_AreNotPutTogether()
    {
        // A designed page layering two pictures over a third that fills most of it: not a cut-up scan. The largest one
        // is taken, as before.
        var (red, green) = (SolidJpeg(400, 500, SkiaSharp.SKColors.Red), SolidJpeg(200, 200, SkiaSharp.SKColors.Lime));
        var path = WritePdf(_root, "designed.pdf",
            new PdfPicture(red, 400, 500, 0, 100, 595, 742),
            new PdfPicture(green, 200, 200, 0, 0, 595, 300),
            new PdfPicture(green, 200, 200, 100, 300, 300, 300));

        var cover = BookCoverExtractor.Extract(path);

        Assert.Equal(red, cover!.Bytes);
    }

    [Fact]
    public void Pdf_AStencilAlone_IsNoCover()
    {
        var path = WritePdf(_root, "stencil.pdf", new PdfPicture(new byte[(200 / 8) * 280], 200, 280, 0, 0, 595, 842, ImageMask: true));

        Assert.Null(BookCoverExtractor.Extract(path));
    }

    [Fact]
    public void Pdf_ThePictureFillingTheFirstPage_IsTheCover()
    {
        var path = WritePdf(_root, "book.pdf", Jpeg, 595, 842);

        var cover = BookCoverExtractor.Extract(path);

        Assert.Equal("image/jpeg", cover!.ContentType);
        Assert.Equal(Jpeg, cover.Bytes);
    }

    [Fact]
    public void Pdf_ASmallPictureOnTheFirstPage_LikeAPublishersLogo_IsNoCover()
    {
        var path = WritePdf(_root, "book.pdf", Jpeg, 200, 100);

        Assert.Null(BookCoverExtractor.Extract(path));
    }

    [Fact]
    public void Pdf_ThatIsNoPdf_IsNoCover()
    {
        var path = Path.Combine(_root, "book.pdf");
        File.WriteAllText(path, "not a pdf");

        Assert.Null(BookCoverExtractor.Extract(path));
    }
}

internal static class OpdsTestMetadata
{
    public static Core.Metadata.TorrentMetadata Ebook(string title) =>
        OrganizerTestSupport.BuildMetadata(title: title) with { MediaType = Core.Metadata.MediaType.Ebook };

}
