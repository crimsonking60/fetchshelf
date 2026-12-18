using Fetchshelf.Core.Catalog;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;

namespace Fetchshelf.Data.Opds;

/// <summary>What a RAR comic holds when it can be sent as a zip; or why it can't.</summary>
/// <param name="Entries">The files, in the archive's order; null when it can't be sent as a zip.</param>
/// <param name="Refusal">Why it can't, for the log.</param>
public sealed record ComicZipPlan(IReadOnlyList<StoredZipEntry>? Entries, string? Refusal)
{
    public long Length => Entries is null ? 0 : StoredZip.Length(Entries);
}

/// <summary>
/// Sends a RAR comic (cbr) as a zip (cbz), for readers that can't open RAR. The pages are taken from the RAR one after
/// the other and written stored, without compression, since images don't compress; nothing is written to disk. A
/// comic's extension doesn't always say what it is, so the file's first bytes decide (<see cref="IsRar"/>).
/// </summary>
public static class ComicAsZip
{
    /// <summary>Whether the file is a RAR archive, by its first bytes.</summary>
    public static bool IsRar(string path)
    {
        Span<byte> magic = stackalloc byte[4];
        using var stream = File.OpenRead(path);
        return stream.ReadAtLeast(magic, 4, throwOnEndOfStream: false) == 4 && magic.SequenceEqual("Rar!"u8);
    }

    /// <summary>
    /// The files of a RAR archive, read from its headers only; or why it can't be sent as a zip: it is encrypted, a part
    /// of a multi-volume set, damaged, or too large for a zip without Zip64.
    /// </summary>
    public static ComicZipPlan Plan(string path)
    {
        try
        {
            using var archive = RarArchive.OpenArchive(path);
            if (archive.IsEncrypted)
            {
                return new ComicZipPlan(null, "it is encrypted");
            }

            var files = archive.Entries.Where(entry => !entry.IsDirectory).ToList();
            if (!archive.IsComplete || files.Any(entry => entry.IsSplitAfter || entry.VolumeIndexFirst != entry.VolumeIndexLast))
            {
                return new ComicZipPlan(null, "it is one part of a multi-volume set");
            }

            if (files.Any(entry => entry.IsEncrypted))
            {
                return new ComicZipPlan(null, "it is encrypted");
            }

            var entries = files.Select(entry => new StoredZipEntry(
                    NameOf(entry.Key), entry.Size, entry.LastModifiedTime ?? new DateTime(1980, 1, 1)))
                .ToList();
            if (entries.Count == 0)
            {
                return new ComicZipPlan(null, "it holds no files");
            }

            return StoredZip.Fits(entries) ? new ComicZipPlan(entries, null) : new ComicZipPlan(null, "it is too large for a zip");
        }
        catch (Exception ex) when (IsArchiveError(ex))
        {
            return new ComicZipPlan(null, $"it can't be read ({ex.Message})");
        }
    }

    /// <summary>
    /// Writes the RAR's files to <paramref name="output"/> as the zip <paramref name="plan"/> describes. A solid
    /// archive is read front to back. Throws when the archive turns out not to match its
    /// headers; by then part of the zip is sent, so the response is cut off.
    /// </summary>
    public static async Task WriteAsync(string path, ComicZipPlan plan, Stream output, CancellationToken cancellationToken)
    {
        var entries = plan.Entries ?? throw new ArgumentException("The comic can't be sent as a zip", nameof(plan));
        var writer = new StoredZip.Writer(output);
        using var archive = RarArchive.OpenArchive(path);
        var index = 0;

        async Task AddAsync(SharpCompress.Common.IEntry entry, Stream content)
        {
            if (index >= entries.Count || NameOf(entry.Key) != entries[index].Name)
            {
                throw new InvalidDataException($"{path} doesn't hold the files its headers listed");
            }

            await writer.AddAsync(entries[index], content, cancellationToken);
            index++;
        }

        if (archive.IsSolid)
        {
            // A solid archive's files are compressed as one stream, so it is read front to back.
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                if (!reader.Entry.IsDirectory)
                {
                    await using var content = reader.OpenEntryStream();
                    await AddAsync(reader.Entry, content);
                }
            }
        }
        else
        {
            foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
            {
                await using var content = entry.OpenEntryStream();
                await AddAsync(entry, content);
            }
        }

        if (index != entries.Count)
        {
            throw new InvalidDataException($"{path} ended before the files its headers listed");
        }

        await writer.FinishAsync(cancellationToken);
    }

    /// <summary>Whether an exception is SharpCompress refusing a broken, encrypted or unusual archive.</summary>
    public static bool IsArchiveError(Exception ex) =>
        ex is SharpCompressException or ArchiveException or InvalidFormatException or InvalidOperationException or NotSupportedException
            or IndexOutOfRangeException or ArgumentException or IOException or InvalidDataException;

    private static string NameOf(string? key) => (key ?? string.Empty).Replace('\\', '/').TrimStart('/');
}
