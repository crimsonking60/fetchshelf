using System.IO.Compression;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Net.Http.Headers;

namespace Fetchshelf.Web.Catalog;

/// <summary>
/// The files inside a book's epub, for the Books page's reader: chapters, stylesheets, images and fonts, read from the
/// zip as they are asked for and never extracted. Epub pages are untrusted HTML served from Fetchshelf's own origin, so
/// every answer forbids scripts, plugins, frames, forms and anything from elsewhere.
/// </summary>
public static class EpubContent
{
    /// <summary>The policy every answer carries: nothing runs, and nothing loads from outside Fetchshelf.</summary>
    public const string ContentSecurityPolicy =
        "default-src 'self' data:; script-src 'none'; object-src 'none'; frame-src 'none'; form-action 'none'; base-uri 'none'";

    private static readonly Dictionary<string, string> TypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".xhtml"] = "application/xhtml+xml",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".css"] = "text/css",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".avif"] = "image/avif",
        [".bmp"] = "image/bmp",
        [".otf"] = "font/otf",
        [".ttf"] = "font/ttf",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
    };

    /// <summary>The media types a manifest may give that are served as they are.</summary>
    private static readonly HashSet<string> AllowedTypes = new(TypesByExtension.Values, StringComparer.OrdinalIgnoreCase);

    /// <summary>The address of a file inside the book's epub, each part of its entry name escaped.</summary>
    public static string Href(CatalogBook book, int index, string entryName) =>
        $"/books/{Uri.EscapeDataString(book.Id)}/ebook/{index}/content/{string.Join('/', entryName.Split('/').Select(Uri.EscapeDataString))}";

    /// <summary>Whether a book's file of this extension can be read on the reader page.</summary>
    public static bool IsEpub(string extension) => extension.Equals("epub", StringComparison.OrdinalIgnoreCase);

    public static void MapEpubContent(this RouteGroupBuilder books) =>
        books.MapGet("/ebook/{index:int}/content/{**path}", async (BookCatalogCache cache, HttpContext context, string id, int index, string? path, CancellationToken ct) =>
        {
            var response = context.Response;
            response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
            response.Headers.XContentTypeOptions = "nosniff";
            // A missing picture in a book is the book's problem, not a broken link of Fetchshelf's.
            if (context.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
            {
                statusPages.Enabled = false;
            }

            if ((await cache.GetAsync(ct)).Find(id) is not { } book || index < 0 || index >= book.EbookFiles.Count
                || !IsEpub(book.EbookFiles[index].Extension)
                || BookFiles.FullPath(book, book.EbookFiles[index]) is not { } file || !File.Exists(file)
                || EntryName(path) is not { } entryName)
            {
                return Results.NotFound();
            }

            var info = new FileInfo(file);
            var tag = new EntityTagHeaderValue($"\"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}\"");
            response.Headers.CacheControl = "private, no-cache";
            return await Task.Run(() => Read(file, entryName, tag), ct);
        });

    /// <summary>
    /// The entry name a request's path stands for; null for one that could leave the zip's top or isn't plain: ".."
    /// or "." parts, a leading slash, a backslash, a drive or control characters. The router has already decoded it.
    /// </summary>
    public static string? EntryName(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith('/') || path.Contains('\\', StringComparison.Ordinal) || path.Any(char.IsControl)
            || path.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }

        return path.Split('/').Any(part => part is "" or "." or "..") ? null : path;
    }

    private static IResult Read(string file, string entryName, EntityTagHeaderValue tag)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            if (zip.GetEntry(entryName) is not { } entry || entry.Length > EpubInspector.LargeEntry)
            {
                return Results.NotFound();
            }

            var package = EpubPackage.Read(zip, out _);
            if (ContentType(entryName, package?.ItemAt(entryName)?.MediaType) is not { } contentType)
            {
                return Results.NotFound();
            }

            // The declared length can't be trusted in a crafted zip, so the copy stops at the limit too.
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk)) > 0)
            {
                if (buffer.Length + read > EpubInspector.LargeEntry)
                {
                    return Results.NotFound();
                }

                buffer.Write(chunk, 0, read);
            }

            var bytes = buffer.ToArray();
            // A browser shows nothing but an error for XHTML that isn't well-formed; as HTML it shows the chapter. HTML's
            // named entities, such as &nbsp;, a browser takes in XHTML only under an XHTML DOCTYPE.
            if (contentType == "application/xhtml+xml" && !BrowserReadsAsXhtml(System.Text.Encoding.UTF8.GetString(bytes)))
            {
                contentType = "text/html";
            }

            return Results.Bytes(bytes, contentType, entityTag: tag);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Xml.XmlException)
        {
            return Results.NotFound();
        }
    }

    private static bool BrowserReadsAsXhtml(string text) =>
        EpubInspector.WellFormedProblem(text, strict: true) is null
        || (text.Contains("<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML", StringComparison.OrdinalIgnoreCase) && EpubInspector.WellFormedProblem(text) is null);

    /// <summary>
    /// The type a file is served as: its manifest type when that is allowed, else its extension's; null for anything
    /// else, such as scripts and unknown files, which the reader never needs.
    /// </summary>
    public static string? ContentType(string entryName, string? manifestType)
    {
        if (manifestType is { Length: > 0 } && AllowedTypes.Contains(manifestType))
        {
            return manifestType.ToLowerInvariant();
        }

        return TypesByExtension.GetValueOrDefault(Path.GetExtension(entryName));
    }
}
