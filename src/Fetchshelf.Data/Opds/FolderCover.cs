namespace Fetchshelf.Data.Opds;

/// <summary>
/// The cover image in a book's own folder: the one the Link job writes with `covers_from_mam`, the one a split
/// collection's book brings from the torrent, or one put there by hand or by Audiobookshelf.
/// </summary>
public static class FolderCover
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];

    /// <summary>
    /// The folder's cover: an image named <c>cover</c> (any case), else one named <c>folder</c>, else its only image;
    /// null when there is none, several without either name, or the folder isn't there. Sub-folders aren't looked in.
    /// </summary>
    public static FileInfo? Find(string bookFolder)
    {
        List<FileInfo> images;
        try
        {
            var directory = new DirectoryInfo(bookFolder);
            if (!directory.Exists)
            {
                return null;
            }

            images = directory.EnumerateFiles()
                .Where(file => ImageExtensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                .OrderBy(file => file.Name, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        FileInfo? Named(string name) =>
            images.FirstOrDefault(file => Path.GetFileNameWithoutExtension(file.Name).Equals(name, StringComparison.OrdinalIgnoreCase));
        return Named("cover") ?? Named("folder") ?? (images.Count == 1 ? images[0] : null);
    }

    /// <summary>The extension a cover in these bytes is written with: JPEG, PNG or WebP; null for anything else.</summary>
    public static string? ExtensionFor(ReadOnlySpan<byte> bytes) => BookCoverExtractor.SniffImageType(bytes) switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/webp" => ".webp",
        _ => null,
    };

    /// <summary>
    /// Writes <paramref name="bytes"/> as the folder's cover, <c>cover.jpg</c> (or <c>.png</c>, <c>.webp</c>), which
    /// <see cref="Find"/> takes before any other image. A cover already there under that name in any format is replaced:
    /// written under a temporary name and renamed into place, so a cover the Link job hard-linked from the torrent is
    /// replaced, never written through. Other images in the folder are left alone.
    /// </summary>
    /// <returns>The cover's path.</returns>
    /// <exception cref="ArgumentException">The bytes aren't a JPEG, PNG or WebP image, or are larger than a cover may be.</exception>
    public static string Write(string bookFolder, byte[] bytes)
    {
        if (bytes.Length > BookCoverExtractor.MaxCoverBytes)
        {
            throw new ArgumentException($"A cover may be at most {BookCoverExtractor.MaxCoverBytes / (1024 * 1024)} MB.", nameof(bytes));
        }

        var extension = ExtensionFor(bytes) ?? throw new ArgumentException("A cover must be a JPEG, PNG or WebP image.", nameof(bytes));
        var path = Path.Combine(bookFolder, "cover" + extension);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temporaryPath, bytes);
        File.Move(temporaryPath, path, overwrite: true);
        foreach (var other in new DirectoryInfo(bookFolder).EnumerateFiles())
        {
            if (other.FullName != path && ImageExtensions.Contains(other.Extension, StringComparer.OrdinalIgnoreCase)
                && Path.GetFileNameWithoutExtension(other.Name).Equals("cover", StringComparison.OrdinalIgnoreCase))
            {
                other.Delete();
            }
        }

        return path;
    }

    /// <summary>The image at <paramref name="path"/>, or null when it is too large or not an image Fetchshelf knows.</summary>
    public static BookCover? Read(string path)
    {
        if (new FileInfo(path).Length > BookCoverExtractor.MaxCoverBytes)
        {
            return null;
        }

        var bytes = File.ReadAllBytes(path);
        return BookCoverExtractor.SniffImageType(bytes) is { } contentType ? new BookCover(bytes, contentType) : null;
    }
}
