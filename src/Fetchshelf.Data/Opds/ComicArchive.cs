using System.IO.Compression;
using Fetchshelf.Core.Metadata;
using SharpCompress.Archives.Rar;
using SharpCompress.Readers;
using SharpCompress.Readers.Rar;

namespace Fetchshelf.Data.Opds;

/// <summary>
/// A comic (cbz or cbr) opened by what it is, not by its extension: RAR through SharpCompress and anything else as a
/// zip. Lists its entries from the headers, and reads one entry, or the first bytes of several, for the comic reader and
/// its check. Never writes anything.
/// </summary>
public static class ComicArchive
{
    /// <summary>The archive's entries and what it is; a damaged or unknown file gives a listing with its problem.</summary>
    public static ComicListing List(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.');
        try
        {
            if (ComicAsZip.IsRar(path))
            {
                using var archive = RarArchive.OpenArchive(path);
                var files = archive.Entries.Where(e => !e.IsDirectory).ToList();
                return new ComicListing(
                    extension,
                    ComicArchiveKind.Rar,
                    files.Select(e => new ComicEntry(NameOf(e.Key), e.Size, e.CompressedSize, e.IsEncrypted)).ToList(),
                    Solid: archive.IsSolid,
                    Encrypted: archive.IsEncrypted,
                    Complete: archive.IsComplete && !files.Any(e => e.IsSplitAfter || e.VolumeIndexFirst != e.VolumeIndexLast));
            }

            using var zip = ZipFile.OpenRead(path);
            return new ComicListing(
                extension,
                ComicArchiveKind.Zip,
                zip.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => new ComicEntry(e.FullName, e.Length, e.CompressedLength, e.IsEncrypted)).ToList());
        }
        catch (Exception ex) when (ComicAsZip.IsArchiveError(ex))
        {
            return new ComicListing(extension, null, [], Problem: ex.Message);
        }
    }

    /// <summary>
    /// The first <paramref name="maxBytes"/> of each entry named, in the archive's order; a solid RAR is read in one pass.
    /// An entry that can't be read comes with the reason.
    /// </summary>
    public static IReadOnlyList<ComicEntryHead> ReadHeads(string path, ComicListing listing, IReadOnlyCollection<string> names, int maxBytes)
    {
        var wanted = names.ToHashSet(StringComparer.Ordinal);
        var heads = new List<ComicEntryHead>();
        void Read(string name, Func<Stream> open)
        {
            if (!wanted.Remove(name))
            {
                return;
            }

            try
            {
                using var stream = open();
                heads.Add(new ComicEntryHead(name, ReadUpTo(stream, maxBytes, cut: true), null));
            }
            catch (Exception ex) when (ComicAsZip.IsArchiveError(ex))
            {
                heads.Add(new ComicEntryHead(name, null, ex.Message));
            }
        }

        try
        {
            // A RAR's entries are read in one forward pass, solid or not: a part-read entry opened from the archive
            // leaves the next one unreadable, while the reader moves past what wasn't read.
            Each(path, listing, forward: true, (name, open) =>
            {
                Read(name, open);
                return wanted.Count > 0;
            });
        }
        catch (Exception ex) when (ComicAsZip.IsArchiveError(ex))
        {
            // The archive broke off: what wasn't read yet can't be.
            heads.AddRange(wanted.Select(name => new ComicEntryHead(name, null, ex.Message)));
        }

        return heads;
    }

    /// <summary>
    /// One entry's bytes; null when there is no such entry, or it is larger than <paramref name="maxBytes"/> (whatever its
    /// header claims, the copy stops there).
    /// </summary>
    public static byte[]? ReadEntry(string path, ComicListing listing, string name, long maxBytes)
    {
        if (listing.Entries.FirstOrDefault(e => e.Name == name) is not { } entry || entry.Size > maxBytes)
        {
            return null;
        }

        byte[]? bytes = null;
        Each(path, listing, forward: false, (entryName, open) =>
        {
            if (entryName != name)
            {
                return true;
            }

            using var stream = open();
            bytes = ReadUpTo(stream, maxBytes, cut: false);
            return false;
        });
        return bytes;
    }

    /// <summary>
    /// Goes through the archive's files in order, giving each one's name and a way to open it, while
    /// <paramref name="visit"/> returns true. A solid RAR, or any RAR with <paramref name="forward"/>, is read front to
    /// back; otherwise each entry is opened by itself.
    /// </summary>
    private static void Each(string path, ComicListing listing, bool forward, Func<string, Func<Stream>, bool> visit)
    {
        if (listing.Kind == ComicArchiveKind.Rar)
        {
            if (listing.Solid || forward)
            {
                // The forward reader skips what isn't read, unpacking only where a solid archive needs it.
                using var reader = RarReader.OpenReader(path, new ReaderOptions());
                while (reader.MoveToNextEntry())
                {
                    if (!reader.Entry.IsDirectory && !visit(NameOf(reader.Entry.Key), reader.OpenEntryStream))
                    {
                        return;
                    }
                }

                return;
            }

            using var archive = RarArchive.OpenArchive(path);
            foreach (var entry in archive.Entries.Where(e => !e.IsDirectory))
            {
                if (!visit(NameOf(entry.Key), entry.OpenEntryStream))
                {
                    return;
                }
            }

            return;
        }

        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            if (!visit(entry.FullName, entry.Open))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Up to <paramref name="maxBytes"/> of the stream. Past that, with <paramref name="cut"/> the bytes read so far,
    /// else null.
    /// </summary>
    private static byte[]? ReadUpTo(Stream stream, long maxBytes, bool cut)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while (buffer.Length < maxBytes && (read = stream.Read(chunk, 0, (int)Math.Min(chunk.Length, maxBytes - buffer.Length))) > 0)
        {
            buffer.Write(chunk, 0, read);
        }

        if (!cut && buffer.Length >= maxBytes && stream.Read(chunk, 0, 1) > 0)
        {
            return null;
        }

        return buffer.ToArray();
    }

    private static string NameOf(string? key) => (key ?? string.Empty).Replace('\\', '/').TrimStart('/');
}
