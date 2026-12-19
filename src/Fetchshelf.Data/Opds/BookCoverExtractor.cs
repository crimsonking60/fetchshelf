using System.IO.Compression;
using System.Xml.Linq;
using SharpCompress.Archives.Rar;

namespace Fetchshelf.Data.Opds;

/// <summary>A cover image and its MIME type.</summary>
public sealed record BookCover(byte[] Bytes, string ContentType);

/// <summary>
/// Reads the cover image out of a book file: an EPUB's declared cover (or the picture its first page shows), a CBZ or
/// CBR's first image, a MOBI, AZW or AZW3's declared cover (<see cref="MobiCoverReader"/>), the cover embedded in an m4b, m4a or mp3 (<see cref="AudioCoverReader"/>),
/// or the picture filling a PDF's first page.
/// </summary>
public static class BookCoverExtractor
{
    /// <summary>A picture covering this much of a PDF's first page is its cover on its own.</summary>
    private const double FillsThePage = 0.9;

    /// <summary>Covers larger than this are left out, as MAM covers are.</summary>
    public const int MaxCoverBytes = 5 * 1024 * 1024;

    private static readonly XNamespace Container = "urn:oasis:names:tc:opendocument:xmlns:container";
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";

    /// <summary>A page longer than this isn't read for a picture: a cover page is short.</summary>
    private const int MaxPageBytes = 64 * 1024;

    /// <summary>A cover page may say a word or two, such as "Cover", besides its picture.</summary>
    private const int MaxCoverPageText = 40;
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp"];

    /// <summary>
    /// The cover of the book at <paramref name="path"/>, or null when its format has no cover Fetchshelf can read,
    /// it declares none, or the file isn't a readable zip. Throws only for I/O errors reading the file.
    /// </summary>
    public static BookCover? Extract(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".m4b" or ".m4a" or ".mp3")
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            var bytes = extension == ".mp3" ? AudioCoverReader.ReadId3(stream) : AudioCoverReader.ReadMp4(stream);
            return bytes is not null && SniffImageType(bytes) is { } contentType ? new BookCover(bytes, contentType) : null;
        }

        if (extension == ".pdf")
        {
            return PdfCover(path);
        }

        if (extension is ".mobi" or ".azw" or ".azw3")
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            var bytes = MobiCoverReader.Read(stream);
            return bytes is not null && SniffImageType(bytes) is { } contentType ? new BookCover(bytes, contentType) : null;
        }

        if (extension is not (".epub" or ".cbz" or ".cbr"))
        {
            return null;
        }

        // A comic's extension doesn't always tell the truth: a .cbr may be a zip, and a .cbz a RAR archive.
        if (extension is ".cbz" or ".cbr" && ComicAsZip.IsRar(path))
        {
            return RarFirstImage(path);
        }

        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = extension == ".epub" ? EpubCoverEntry(zip) : FirstImage(zip);
            return entry is null ? null : Read(entry);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// The picture filling a PDF's first page: its largest image when that covers at least half the page, as a scanned or
    /// retail cover is one picture, while a title page of text with a small logo has none that large. Some scans cut the
    /// page into tiles that together fill it (<see cref="PdfMosaicCover"/>), or into strips of the same width, one above
    /// the other (<see cref="PdfStripCover"/>); those are put together. Stencils (image masks) are left out. The
    /// page is not drawn, so text printed over the picture isn't in the cover, and a cover drawn as vector graphics isn't
    /// found. A JPEG is taken as it is, a JPEG 2000 picture is turned into a JPEG, and other images are taken only when
    /// PdfPig can turn them into a PNG. Null for a PDF that can't be read, such as an encrypted one.
    /// </summary>
    private static BookCover? PdfCover(string path)
    {
        try
        {
            using var document = UglyToad.PdfPig.PdfDocument.Open(path);
            if (document.NumberOfPages == 0)
            {
                return null;
            }

            var page = document.GetPage(1);
            var pageArea = page.Width * page.Height;
            // A stencil (an image mask) is no picture: it paints the page's sharp black print, such as a layered scan's
            // text and barcode, over the pictures, and alone it is a page of black specks on white.
            var images = page.GetImages().Where(i => !i.IsImageMask).ToList();
            var image = images.MaxBy(i => i.BoundingBox.Area);
            if (image is null || pageArea <= 0)
            {
                return null;
            }

            // A cover some scans cut up is put together: strips stacked as they are, else tiles of different sizes that
            // together fill the page.
            if (image.BoundingBox.Area < pageArea * FillsThePage)
            {
                if (PdfStripCover.Join(images, pageArea) is { } strips)
                {
                    return strips;
                }

                if (PdfMosaicCover.Coverage(images, page.CropBox.Bounds) >= PdfMosaicCover.MinCoverage
                    && PdfMosaicCover.Join(images, page.CropBox.Bounds) is { } mosaic)
                {
                    return mosaic;
                }
            }

            if (image.BoundingBox.Area < pageArea / 2)
            {
                return null;
            }

            var bytes = PdfImageBytes(image);
            return bytes is { Length: > 0 and <= MaxCoverBytes } && SniffImageType(bytes) is { } contentType ? new BookCover(bytes, contentType) : null;
        }
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException or OperationCanceledException))
        {
            // PdfPig, CoreJ2K and SkiaSharp throw their own exceptions, and others, for damaged, encrypted or unusual files.
            return null;
        }
    }

    /// <summary>
    /// A PDF image as a JPEG when it is one, or is a JPEG 2000 picture (<see cref="Jpeg2000Picture"/>), else as a PNG when
    /// PdfPig can make one; null otherwise, such as for the black-and-white JBIG2 and CCITT fax pictures of some scans.
    /// </summary>
    internal static byte[]? PdfImageBytes(UglyToad.PdfPig.Content.IPdfImage image)
    {
        var bytes = image.RawMemory.ToArray();
        return SniffImageType(bytes) is "image/jpeg" ? bytes
            : Jpeg2000Picture.Is(bytes) ? Jpeg2000Picture.ToJpeg(bytes)
            : image.TryGetPng(out var png) ? png : null;
    }

    /// <summary>The image type of <paramref name="bytes"/> from its first bytes, or null when it isn't a known image.</summary>
    public static string? SniffImageType(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "image/png"
        : bytes.StartsWith("GIF8"u8) ? "image/gif"
        : bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : null;

    /// <summary>
    /// The cover declared in the EPUB's package: the manifest item with <c>properties="cover-image"</c> (EPUB 3), else
    /// the item named by <c>&lt;meta name="cover"&gt;</c> (EPUB 2), else an image item whose id or address says "cover".
    /// An EPUB that declares none often still opens on its cover: then the one picture of the page the guide calls the
    /// cover, or else of the first page to be read, when that page is nothing but the picture (<see cref="PicturePage"/>).
    /// </summary>
    private static ZipArchiveEntry? EpubCoverEntry(ZipArchive zip)
    {
        var containerEntry = zip.GetEntry("META-INF/container.xml");
        if (containerEntry is null)
        {
            return null;
        }

        string? opfPath;
        using (var stream = containerEntry.Open())
        {
            opfPath = (string?)XDocument.Load(stream).Descendants(Container + "rootfile").FirstOrDefault()?.Attribute("full-path");
        }

        if (string.IsNullOrEmpty(opfPath) || zip.GetEntry(opfPath) is not { } opfEntry)
        {
            return null;
        }

        XDocument opf;
        using (var stream = opfEntry.Open())
        {
            opf = XDocument.Load(stream);
        }

        var items = opf.Descendants(Opf + "item").ToList();
        var coverId = (string?)opf.Descendants(Opf + "meta").FirstOrDefault(meta => (string?)meta.Attribute("name") == "cover")?.Attribute("content");
        var item =
            items.FirstOrDefault(i => ((string?)i.Attribute("properties"))?.Split(' ').Contains("cover-image") == true)
            ?? items.FirstOrDefault(i => coverId is not null && (string?)i.Attribute("id") == coverId)
            ?? items.FirstOrDefault(i => ((string?)i.Attribute("media-type"))?.StartsWith("image/", StringComparison.Ordinal) == true
                && (((string?)i.Attribute("id"))?.Contains("cover", StringComparison.OrdinalIgnoreCase) == true
                    || ((string?)i.Attribute("href"))?.Contains("cover", StringComparison.OrdinalIgnoreCase) == true));
        // Addresses in the package are relative to it.
        var folder = Path.GetDirectoryName(opfPath)?.Replace('\\', '/') ?? string.Empty;
        if ((string?)item?.Attribute("href") is { Length: > 0 } href)
        {
            return zip.GetEntry(Resolve(folder, href));
        }

        var guideCover = opf.Descendants(Opf + "reference")
            .FirstOrDefault(reference => string.Equals((string?)reference.Attribute("type"), "cover", StringComparison.OrdinalIgnoreCase));
        var firstId = (string?)opf.Descendants(Opf + "itemref").FirstOrDefault()?.Attribute("idref");
        var firstPage = items.FirstOrDefault(i => firstId is not null && (string?)i.Attribute("id") == firstId);
        foreach (var page in new[] { (string?)guideCover?.Attribute("href"), (string?)firstPage?.Attribute("href") })
        {
            if (page is { Length: > 0 } && zip.GetEntry(Resolve(folder, page)) is { } pageEntry
                && PicturePage(pageEntry) is { } picture)
            {
                var pageFolder = Path.GetDirectoryName(pageEntry.FullName)?.Replace('\\', '/') ?? string.Empty;
                return zip.GetEntry(Resolve(pageFolder, picture));
            }
        }

        return null;
    }

    /// <summary>
    /// The address of a page's one picture, an <c>img</c> or an SVG <c>image</c>, when the page shows nothing else: no
    /// other picture and hardly any text, as a cover page. Null for any other page, or one that isn't well-formed XHTML.
    /// </summary>
    private static string? PicturePage(ZipArchiveEntry page)
    {
        if (page.Length > MaxPageBytes)
        {
            return null;
        }

        XDocument document;
        try
        {
            using var stream = page.Open();
            // Pages name the XHTML DTD; it is neither fetched nor read.
            using var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }

        if (document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "body") is not { } body)
        {
            return null;
        }

        var pictures = body.Descendants()
            .Select(e => e.Name.LocalName switch
            {
                "img" => (string?)e.Attribute("src") ?? string.Empty,
                "image" => (string?)e.Attribute(XLink + "href") ?? (string?)e.Attribute("href") ?? string.Empty,
                _ => null,
            })
            .Where(address => address is not null)
            .ToList();
        var text = string.Concat(body.DescendantNodes().OfType<XText>().Select(t => t.Value)).Count(c => !char.IsWhiteSpace(c));
        return pictures is [{ Length: > 0 } address] && text <= MaxCoverPageText && !address.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            ? address
            : null;
    }

    /// <summary>An address inside the EPUB, relative to <paramref name="folder"/> and perhaps percent-encoded, as a zip entry name.</summary>
    private static string Resolve(string folder, string href)
    {
        var path = Uri.UnescapeDataString(href.Split('#')[0]);
        return NormalizePath(folder.Length == 0 ? path : $"{folder}/{path}");
    }

    /// <summary>The first image of a RAR archive, as for a zip; null when it has none or isn't a readable RAR archive.</summary>
    private static BookCover? RarFirstImage(string path)
    {
        try
        {
            using var archive = RarArchive.OpenArchive(path);
            var entry = archive.Entries
                .Where(e => !e.IsDirectory && e.Key is { } key && ImageExtensions.Contains(Path.GetExtension(key).ToLowerInvariant()))
                .OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(e => e.Size <= MaxCoverBytes);
            if (entry is null)
            {
                return null;
            }

            using var stream = entry.OpenEntryStream();
            return ReadCapped(stream);
        }
        catch (Exception ex) when (ex is SharpCompress.Common.ArchiveException or SharpCompress.Common.InvalidFormatException or InvalidOperationException
            or NotSupportedException or IndexOutOfRangeException or ArgumentException)
        {
            // A broken, encrypted or unusual archive: no cover rather than an error.
            return null;
        }
    }

    /// <summary>
    /// The first image by name small enough to be a cover: a comic sometimes starts with a large wraparound scan, and
    /// the front cover follows it.
    /// </summary>
    private static ZipArchiveEntry? FirstImage(ZipArchive zip) =>
        zip.Entries
            .Where(entry => ImageExtensions.Contains(Path.GetExtension(entry.FullName).ToLowerInvariant()))
            .OrderBy(entry => entry.FullName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(entry => entry.Length <= MaxCoverBytes);

    private static BookCover? Read(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxCoverBytes)
        {
            return null;
        }

        // The declared length can't be trusted in a broken or crafted zip, so the copy stops at the limit as well.
        using var stream = entry.Open();
        return ReadCapped(stream);
    }

    /// <summary>An image read from <paramref name="stream"/>, or null when it is larger than the cap or not an image.</summary>
    private static BookCover? ReadCapped(Stream stream)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > MaxCoverBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.ToArray();
        return SniffImageType(bytes) is { } contentType ? new BookCover(bytes, contentType) : null;
    }

    /// <summary>Resolves "." and ".." in a path inside the zip.</summary>
    private static string NormalizePath(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (part is not ("." or ""))
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }
}
