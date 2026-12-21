using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Opds;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Net.Http.Headers;

namespace Fetchshelf.Web.Catalog;

/// <summary>
/// A book's comics (cbz and cbr) for the Books page's comic reader: each file's listing, kept in memory for a few
/// minutes so moving between pages doesn't read the archive's headers again, and its pages, served one at a time. Only
/// pages whose first bytes show a raster image are served, so nothing in a comic can run on Fetchshelf's origin.
/// </summary>
public sealed class ComicPages(IMemoryCache cache)
{
    /// <summary>A page larger than this, unpacked, isn't served.</summary>
    public const long MaxPageBytes = BookCheckRules.LargeEntry;

    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(5);

    /// <summary>The reader page of a comic among the book's ebook files.</summary>
    public static string ReadHref(CatalogBook book, int index) => $"/books/{Uri.EscapeDataString(book.Id)}/ebook/{index}/comic";

    /// <summary>The address of a comic's page, from 1.</summary>
    public static string PageHref(CatalogBook book, int index, int page) => $"/books/{Uri.EscapeDataString(book.Id)}/ebook/{index}/page/{page}";

    /// <summary>
    /// The listing of the comic at <paramref name="path"/>, read from its headers or the memory; a changed file
    /// (by size or time) is read again.
    /// </summary>
    public ComicListing Listing(string path)
    {
        var info = new FileInfo(path);
        var key = (nameof(ComicPages), path, info.Length, info.LastWriteTimeUtc.Ticks);
        return cache.GetOrCreate(key, entry =>
        {
            entry.SlidingExpiration = Kept;
            return ComicArchive.List(path);
        })!;
    }

    /// <summary>The book's ebook file at <paramref name="index"/> when it is a comic, with its full path.</summary>
    public static string? ComicPath(CatalogBook book, int index) =>
        index >= 0 && index < book.EbookFiles.Count && BookFiles.IsComic(book.EbookFiles[index].Extension)
            ? BookFiles.FullPath(book, book.EbookFiles[index])
            : null;

}

/// <summary>The comic reader's page endpoint, behind the pages' login like the other book endpoints.</summary>
public static class ComicPageEndpoints
{
    public static void MapComicPages(this RouteGroupBuilder books) =>
        books.MapGet("/ebook/{index:int}/page/{page:int}", async (BookCatalogCache catalog, ComicPages comics, HttpContext context, string id, int index, int page, CancellationToken ct) =>
        {
            var response = context.Response;
            response.Headers.XContentTypeOptions = "nosniff";
            // A missing page is the comic's problem, not a broken link of Fetchshelf's.
            if (context.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
            {
                statusPages.Enabled = false;
            }

            if ((await catalog.GetAsync(ct)).Find(id) is not { } book || ComicPages.ComicPath(book, index) is not { } path || !File.Exists(path))
            {
                return Results.NotFound();
            }

            var info = new FileInfo(path);
            var tag = new EntityTagHeaderValue($"\"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}-{page}\"");
            response.Headers.CacheControl = "private, no-cache";
            return await Task.Run(
                () =>
                {
                    var listing = comics.Listing(path);
                    if (!listing.Readable || page < 1 || page > listing.Pages.Count)
                    {
                        return Results.NotFound();
                    }

                    try
                    {
                        var bytes = ComicArchive.ReadEntry(path, listing, listing.Pages[page - 1], ComicPages.MaxPageBytes);
                        return bytes is not null && ImageHeader.TypeOf(bytes) is { } contentType
                            ? Results.Bytes(bytes, contentType, entityTag: tag)
                            : Results.NotFound();
                    }
                    catch (Exception ex) when (ComicAsZip.IsArchiveError(ex) || ex is UnauthorizedAccessException)
                    {
                        return Results.NotFound();
                    }
                },
                ct);
        });
}
