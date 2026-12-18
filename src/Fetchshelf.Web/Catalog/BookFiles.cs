using System.IO.Compression;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Opds;

namespace Fetchshelf.Web.Catalog;

/// <summary>Serves one of a book's files, for the OPDS catalog and the Books page alike.</summary>
public static class BookFiles
{
    /// <summary>
    /// The book's file at <paramref name="index"/> among its files of <paramref name="kind"/>, with range support and a
    /// "Title - Author.ext" name. Nothing from the request becomes part of the path: the book and file come from the
    /// catalog, and the stored relative path must still lead inside the book's folder.
    /// </summary>
    public static IResult Serve(CatalogBook book, CatalogFileKind kind, int index, ILogger logger)
    {
        var files = CatalogFiles.Of(book, kind);
        if (index < 0 || index >= files.Count || PathOf(book, files[index], logger) is not { } path)
        {
            return Results.NotFound();
        }

        return Results.File(
            path, CatalogFiles.ContentTypeFor(files[index].Extension), CatalogFiles.DownloadName(book, files, index), enableRangeProcessing: true);
    }

    /// <summary>
    /// The book's ebook file at <paramref name="index"/>, with a comic always sent as a cbz, for readers that can't open
    /// RAR. A comic that is a RAR archive (most cbr files, and the odd misnamed cbz) is turned into a zip as it is sent:
    /// stored, with its length known up front, without ranges. A cbr that is really a zip is sent as it is, under the
    /// cbz name and type. A RAR that can't be turned into a zip (encrypted, multi-volume, damaged) is sent as it is,
    /// and the log says why. Other files are served as by <see cref="Serve"/>.
    /// </summary>
    public static IResult ServeComicAsCbz(CatalogBook book, int index, ILogger logger)
    {
        var files = book.EbookFiles;
        if (index < 0 || index >= files.Count || !IsComic(files[index].Extension))
        {
            return Serve(book, CatalogFileKind.Ebook, index, logger);
        }

        if (PathOf(book, files[index], logger) is not { } path)
        {
            return Results.NotFound();
        }

        var name = CatalogFiles.DownloadName(book, files, index, "cbz");
        var cbz = CatalogFiles.ContentTypeFor("cbz");
        if (!ComicAsZip.IsRar(path))
        {
            return Results.File(path, cbz, name, enableRangeProcessing: true);
        }

        var plan = ComicAsZip.Plan(path);
        if (plan.Entries is null)
        {
            logger.LogWarning("Download of {Title}: {Path} is sent as it is, not as a cbz: {Reason}", book.Title, path, plan.Refusal);
            return Serve(book, CatalogFileKind.Ebook, index, logger);
        }

        return new ComicZipResult(path, plan, name, logger);
    }

    /// <summary>Whether a file of this extension is a comic that can be sent as a cbz.</summary>
    public static bool IsComic(string extension) => extension.ToLowerInvariant() is "cbr" or "cbz";

    /// <summary>A RAR comic sent as a zip, with its exact length.</summary>
    private sealed class ComicZipResult(string path, ComicZipPlan plan, string downloadName, ILogger logger) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var response = httpContext.Response;
            response.ContentType = CatalogFiles.ContentTypeFor("cbz");
            response.ContentLength = plan.Length;
            response.Headers.ContentDisposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment")
            {
                FileNameStar = downloadName,
            }.ToString();
            if (HttpMethods.IsHead(httpContext.Request.Method))
            {
                return;
            }

            var output = new SyncWritesBuffered(response.Body);
            try
            {
                await ComicAsZip.WriteAsync(path, plan, output, httpContext.RequestAborted);
                await output.FlushAsync(httpContext.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ComicAsZip.IsArchiveError(ex))
            {
                // Part of the zip is already sent: the download is cut off, so the reader sees it fail rather than
                // keep a short, broken file.
                logger.LogWarning(ex, "Sending {Path} as a cbz failed part way", path);
                httpContext.Abort();
            }
        }
    }

    /// <summary>
    /// All of a book's audio files as one zip, streamed as it is written: stored without compression (audio doesn't
    /// compress), never built on disk, named after the files as placed, `Disc N` folders included. It has no length
    /// and can't be resumed, which is why the files can also be downloaded one by one. Not found when the book has no
    /// audio, or when any of its files is missing or outside its folder.
    /// </summary>
    public static IResult ServeAudioZip(CatalogBook book, ILogger logger)
    {
        var entries = new List<(string Name, string Path)>();
        foreach (var file in book.AudioFiles)
        {
            if (PathOf(book, file, logger) is not { } path)
            {
                return Results.NotFound();
            }

            entries.Add((file.RelativePath.Replace('\\', '/'), path));
        }

        if (entries.Count == 0)
        {
            return Results.NotFound();
        }

        return Results.Stream(
            async response =>
            {
                var output = new SyncWritesBuffered(response);
                await using (var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null))
                {
                    foreach (var (name, path) in entries)
                    {
                        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                        entry.LastWriteTime = File.GetLastWriteTime(path);
                        await using (var target = await entry.OpenAsync())
                        {
                            await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                            await source.CopyToAsync(target);
                        }

                        await output.FlushAsync();
                    }
                }

                await output.FlushAsync();
            },
            "application/zip",
            CatalogFiles.NamedAfter(book, string.Empty, "zip"));
    }

    /// <summary>The file's full path, or null when it would lead outside the book's folder. It may be missing.</summary>
    public static string? FullPath(CatalogBook book, CatalogFile file)
    {
        var folder = Path.GetFullPath(book.Folder);
        var path = Path.GetFullPath(Path.Combine(folder, file.RelativePath));
        return path == folder.TrimEnd(Path.DirectorySeparatorChar) || !PathPrefix.IsSameOrUnder(path, folder) ? null : path;
    }

    /// <summary>The file's full path, or null when it would lead outside the book's folder or is missing.</summary>
    private static string? PathOf(CatalogBook book, CatalogFile file, ILogger logger)
    {
        if (FullPath(book, file) is not { } path)
        {
            return null;
        }

        if (!File.Exists(path))
        {
            logger.LogWarning("Download of {Title}: {Path} is missing", book.Title, path);
            return null;
        }

        return path;
    }

    /// <summary>
    /// The response stream for a zip being written. The zip writes an entry's small trailing record synchronously,
    /// which the server refuses; those writes are kept here and sent with the next asynchronous write or flush.
    /// </summary>
    private sealed class SyncWritesBuffered(Stream inner) : Stream
    {
        private readonly MemoryStream _pending = new();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => _pending.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => _pending.Write(buffer);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await SendPendingAsync(cancellationToken);
            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await SendPendingAsync(cancellationToken);
            await inner.FlushAsync(cancellationToken);
        }

        // Nothing is sent synchronously: what is pending goes with the next asynchronous write or flush.
        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        private async Task SendPendingAsync(CancellationToken cancellationToken)
        {
            if (_pending.Length > 0)
            {
                await inner.WriteAsync(_pending.GetBuffer().AsMemory(0, (int)_pending.Length), cancellationToken);
                _pending.SetLength(0);
            }
        }
    }
}
