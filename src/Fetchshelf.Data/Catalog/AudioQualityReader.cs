using System.Collections.Concurrent;
using Fetchshelf.Core.Audio;

namespace Fetchshelf.Data.Catalog;

/// <summary>
/// Reads audio files' quality from their headers (<see cref="AudioHeaderReader"/>) for the Books page and the Clean job,
/// keeping what it read until a file's size or time changes. Kept in memory only: reading again after a restart costs
/// a few kilobytes a file.
/// </summary>
public sealed class AudioQualityReader
{
    private readonly ConcurrentDictionary<string, (long Length, DateTime Modified, AudioQuality? Quality)> _read = new(StringComparer.Ordinal);

    /// <summary>The file's quality; null when it is missing, can't be opened, or its headers can't be read.</summary>
    public AudioQuality? Read(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return null;
            }

            if (_read.TryGetValue(path, out var known) && known.Length == file.Length && known.Modified == file.LastWriteTimeUtc)
            {
                return known.Quality;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 4096);
            var quality = AudioHeaderReader.Read(stream);
            _read[path] = (file.Length, file.LastWriteTimeUtc, quality);
            return quality;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Each file's quality, in the order given.</summary>
    public IReadOnlyList<AudioQuality?> Read(IEnumerable<string> paths) => paths.Select(Read).ToList();
}
