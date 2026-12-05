namespace Fetchshelf.Core.Audio;

/// <summary>An audio file's quality, as read from its headers.</summary>
/// <param name="Codec">The codec, such as "MP3", "AAC" or "FLAC".</param>
/// <param name="BitrateKbps">The average bitrate in kilobits per second.</param>
/// <param name="SampleRateHz">The sample rate.</param>
/// <param name="Channels">The number of channels: 1 is mono, 2 stereo.</param>
/// <param name="Duration">How long it plays.</param>
/// <param name="VariableBitrate">Whether the bitrate varies; null when the format doesn't say (AAC, FLAC, Ogg).</param>
public sealed record AudioQuality(string Codec, int BitrateKbps, int SampleRateHz, int Channels, TimeSpan Duration, bool? VariableBitrate = null)
{
    /// <summary>The quality without the codec, such as "64 kb/s CBR · 44.1 kHz mono · 22 min".</summary>
    public string Describe() =>
        $"{AudioQualityText.Bitrate(BitrateKbps, BitrateKbps, VariableBitrate)} · {AudioQualityText.Sound([SampleRateHz], [Channels])} · {AudioQualityText.Length(Duration)}";
}

/// <summary>
/// The quality of a book's audio files together: the codecs, the bitrate range and its average weighted by each file's
/// length, and the total length. Files whose headers can't be read are left out, and counted.
/// </summary>
public sealed record BookAudioQuality(
    IReadOnlyList<string> Codecs,
    int MinBitrateKbps,
    int MaxBitrateKbps,
    int AverageBitrateKbps,
    IReadOnlyList<int> SampleRates,
    IReadOnlyList<int> Channels,
    bool? VariableBitrate,
    TimeSpan Duration,
    int FilesRead,
    int FilesTotal)
{
    /// <summary>Whether every file was read, so <see cref="Duration"/> is the book's whole length.</summary>
    public bool Complete => FilesRead == FilesTotal;

    /// <summary>The files together; null when none of them could be read.</summary>
    public static BookAudioQuality? Of(IReadOnlyList<AudioQuality?> files)
    {
        var read = files.OfType<AudioQuality>().ToList();
        if (read.Count == 0)
        {
            return null;
        }

        var seconds = read.Sum(file => file.Duration.TotalSeconds);
        var average = seconds > 0
            ? (int)Math.Round(read.Sum(file => file.BitrateKbps * file.Duration.TotalSeconds) / seconds)
            : (int)Math.Round(read.Average(file => file.BitrateKbps));
        var variable = read.Select(file => file.VariableBitrate).Distinct().ToList();
        return new BookAudioQuality(
            read.Select(file => file.Codec).Distinct(StringComparer.Ordinal).ToList(),
            read.Min(file => file.BitrateKbps),
            read.Max(file => file.BitrateKbps),
            average,
            read.Select(file => file.SampleRateHz).Distinct().Order().ToList(),
            read.Select(file => file.Channels).Distinct().Order().ToList(),
            variable.Count == 1 ? variable[0] : variable.Contains(true) ? true : null,
            TimeSpan.FromSeconds(seconds),
            read.Count,
            files.Count);
    }

    /// <summary>Such as "MP3 · 64 kb/s CBR · 44.1 kHz mono · 14 h 3 min", saying so when some files couldn't be read.</summary>
    public string Describe()
    {
        var bitrate = AudioQualityText.Bitrate(MinBitrateKbps, MaxBitrateKbps, VariableBitrate);
        if (MinBitrateKbps != MaxBitrateKbps)
        {
            bitrate += $" (average {AverageBitrateKbps})";
        }

        var text = $"{string.Join(", ", Codecs)} · {bitrate} · {AudioQualityText.Sound(SampleRates, Channels)} · {AudioQualityText.Length(Duration)}";
        return Complete ? text : $"{text}, from {FilesRead} of {FilesTotal} files (the others couldn't be read)";
    }
}

/// <summary>The words for bitrates, sample rates, channels and lengths.</summary>
public static class AudioQualityText
{
    public static string Bitrate(int min, int max, bool? variable)
    {
        var text = min == max ? $"{min} kb/s" : $"{min}–{max} kb/s";
        return variable switch
        {
            true => text + " VBR",
            false => text + " CBR",
            null => text,
        };
    }

    public static string Sound(IReadOnlyList<int> sampleRates, IReadOnlyList<int> channels) =>
        $"{string.Join("/", sampleRates.Select(SampleRate))} {string.Join("/", channels.Select(Channels))}";

    public static string SampleRate(int hertz) =>
        (hertz / 1000.0).ToString(hertz % 1000 == 0 ? "0" : "0.##", System.Globalization.CultureInfo.InvariantCulture) + " kHz";

    public static string Channels(int channels) => channels switch
    {
        1 => "mono",
        2 => "stereo",
        _ => $"{channels} channels",
    };

    public static string Length(TimeSpan duration)
    {
        if (duration.TotalMinutes < 1)
        {
            return $"{(int)Math.Round(duration.TotalSeconds)} s";
        }

        var minutes = (int)Math.Round(duration.TotalMinutes);
        return minutes >= 60 ? $"{minutes / 60} h {minutes % 60} min" : $"{minutes} min";
    }
}
