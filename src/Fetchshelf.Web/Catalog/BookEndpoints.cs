using Fetchshelf.Core.Catalog;
using System.Security.Cryptography;
using Fetchshelf.Data.Opds;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Net.Http.Headers;

namespace Fetchshelf.Web.Catalog;

/// <summary>
/// The Books page's covers and downloads, behind the pages' own login (`password_hash`) like the page itself. The OPDS
/// catalog serves the same files under `/opds`, with its own login.
/// </summary>
public static class BookEndpoints
{
    public static string CoverHref(CatalogBook book) => $"/books/{Uri.EscapeDataString(book.Id)}/cover";

    public static string AudioZipHref(CatalogBook book) => $"/books/{Uri.EscapeDataString(book.Id)}/audio.zip";

    public static string FileHref(CatalogBook book, CatalogFileKind kind, int index) =>
        $"/books/{Uri.EscapeDataString(book.Id)}/{(kind == CatalogFileKind.Audio ? "audio" : "ebook")}/{index}";

    /// <summary>A comic file sent as a cbz, turned from RAR into a zip as it is sent.</summary>
    public static string CbzHref(CatalogBook book, int index) => $"/books/{Uri.EscapeDataString(book.Id)}/ebook/{index}/cbz";

    /// <summary>The reader page of an epub among the book's ebook files.</summary>
    public static string ReadHref(CatalogBook book, int index) => $"/books/{Uri.EscapeDataString(book.Id)}/ebook/{index}/read";

    public static void MapBookEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var books = endpoints.MapGroup("/books/{id}");
        books.MapGet("/cover", async (BookCatalogCache cache, OpdsCoverCache covers, HttpResponse response, string id, CancellationToken ct) =>
        {
            if ((await cache.GetAsync(ct)).Find(id) is not { } book || await covers.GetAsync(book, ct) is not { } cover)
            {
                // Expected for a book whose file has no cover: the page shows its initial instead. Answered without the
                // status page, which logs every 404 as a broken link.
                if (response.HttpContext.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
                {
                    statusPages.Enabled = false;
                }

                return Results.NotFound();
            }

            // Asked again on every showing, and answered 304 while unchanged: a cover uploaded on the book's page shows at once.
            response.Headers.CacheControl = "private, no-cache";
            var tag = new EntityTagHeaderValue($"\"{Convert.ToHexString(SHA256.HashData(cover.Bytes), 0, 16)}\"");
            return Results.Bytes(cover.Bytes, cover.ContentType, entityTag: tag);
        });

        books.MapGet("/audio/{index:int}", (BookCatalogCache cache, ILoggerFactory loggers, string id, int index, CancellationToken ct) =>
            ServeAsync(cache, loggers, id, CatalogFileKind.Audio, index, ct));
        books.MapGet("/audio.zip", async (BookCatalogCache cache, ILoggerFactory loggers, string id, CancellationToken ct) =>
            (await cache.GetAsync(ct)).Find(id) is { } book
                ? BookFiles.ServeAudioZip(book, loggers.CreateLogger(typeof(BookEndpoints)))
                : Results.NotFound());
        books.MapGet("/ebook/{index:int}", (BookCatalogCache cache, ILoggerFactory loggers, string id, int index, CancellationToken ct) =>
            ServeAsync(cache, loggers, id, CatalogFileKind.Ebook, index, ct));
        books.MapGet("/ebook/{index:int}/cbz", async (BookCatalogCache cache, ILoggerFactory loggers, string id, int index, CancellationToken ct) =>
            (await cache.GetAsync(ct)).Find(id) is { } book && index >= 0 && index < book.EbookFiles.Count && BookFiles.IsComic(book.EbookFiles[index].Extension)
                ? BookFiles.ServeComicAsCbz(book, index, loggers.CreateLogger(typeof(BookEndpoints)))
                : Results.NotFound());
        books.MapEpubContent();
        books.MapComicPages();
    }

    private static async Task<IResult> ServeAsync(
        BookCatalogCache cache, ILoggerFactory loggers, string id, CatalogFileKind kind, int index, CancellationToken ct) =>
        (await cache.GetAsync(ct)).Find(id) is { } book
            ? BookFiles.Serve(book, kind, index, loggers.CreateLogger(typeof(BookEndpoints)))
            : Results.NotFound();
}
