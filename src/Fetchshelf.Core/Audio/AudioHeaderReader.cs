using System.Buffers.Binary;
using System.Text;

namespace Fetchshelf.Core.Audio;

/// <summary>
/// Reads an audio file's quality from its headers: MP3 (with a Xing, Info or VBRI header when it has one), MP4 audio
/// (M4B, M4A: AAC, ALAC and the like), FLAC, and Ogg (Opus, Vorbis). The format is told from the file's first bytes,
/// not its name. Only the headers are read, a few kilobytes, plus the end of an Ogg file for its length; the bitrate is
/// the header's when it gives one, else the file's size over its length.
/// </summary>
public static class AudioHeaderReader
{
    /// <summary>How far into an MP3 the first frame is looked for, after any ID3v2 tag.</summary>
    private const int Mp3SearchBytes = 64 * 1024;

    /// <summary>The quality of the audio in a seekable stream; null when its format isn't known or its headers are damaged.</summary>
    public static AudioQuality? Read(Stream stream)
    {
        try
        {
            var start = SkipId3v2(stream);
            var magic = ReadAt(stream, start, 12);
            if (magic is null)
            {
                return null;
            }

            if (Encoding.ASCII.GetString(magic, 4, 4) == "ftyp")
            {
                return ReadMp4(stream);
            }

            return Encoding.ASCII.GetString(magic, 0, 4) switch
            {
                "fLaC" => ReadFlac(stream, start),
                "OggS" => ReadOgg(stream, start),
                _ => ReadMp3(stream, start),
            };
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Where the audio starts: after any ID3v2 tags (an MP3's, and sometimes a FLAC's).</summary>
    private static long SkipId3v2(Stream stream)
    {
        long offset = 0;
        while (ReadAt(stream, offset, 10) is { } header && header[0] == 'I' && header[1] == 'D' && header[2] == '3')
        {
            var size = (header[6] & 0x7F) << 21 | (header[7] & 0x7F) << 14 | (header[8] & 0x7F) << 7 | (header[9] & 0x7F);
            offset += 10 + size + ((header[5] & 0x10) != 0 ? 10 : 0);
        }

        return offset;
    }

    private static byte[]? ReadAt(Stream stream, long offset, int count)
    {
        if (offset < 0 || offset + count > stream.Length)
        {
            return null;
        }

        stream.Position = offset;
        var buffer = new byte[count];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static int KbpsOver(long bytes, double seconds) => seconds > 0 ? (int)Math.Round(bytes * 8 / seconds / 1000) : 0;

    // MP3 ---------------------------------------------------------------------------------------------------------------

    private static readonly int[][] Mpeg1Bitrates =
    [
        [0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448], // layer I
        [0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384], // layer II
        [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320], // layer III
    ];

    private static readonly int[][] Mpeg2Bitrates =
    [
        [0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256], // layer I
        [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160], // layer II
        [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160], // layer III
    ];

    /// <summary>An MPEG audio frame header's fields.</summary>
    private sealed record Mp3Frame(int Version, int Layer, int BitrateKbps, int SampleRate, bool Mono, int Length, int SamplesPerFrame)
    {
        /// <summary>Where a Xing or Info header starts, from the frame's start: after the side information.</summary>
        public int XingOffset => 4 + (Version == 1 ? (Mono ? 17 : 32) : (Mono ? 9 : 17));
    }

    /// <summary>The frame header at <paramref name="i"/>; null when it isn't one.</summary>
    private static Mp3Frame? FrameAt(byte[] buffer, int i)
    {
        if (i + 4 > buffer.Length || buffer[i] != 0xFF || (buffer[i + 1] & 0xE0) != 0xE0)
        {
            return null;
        }

        var versionBits = (buffer[i + 1] >> 3) & 3; // 3: MPEG 1, 2: MPEG 2, 0: MPEG 2.5
        var layerBits = (buffer[i + 1] >> 1) & 3; // 3: layer I, 2: layer II, 1: layer III
        var bitrateIndex = buffer[i + 2] >> 4;
        var sampleRateIndex = (buffer[i + 2] >> 2) & 3;
        if (versionBits == 1 || layerBits == 0 || bitrateIndex is 0 or 15 || sampleRateIndex == 3)
        {
            return null;
        }

        var version = versionBits == 3 ? 1 : 2;
        var layer = 4 - layerBits;
        var bitrate = (version == 1 ? Mpeg1Bitrates : Mpeg2Bitrates)[layer - 1][bitrateIndex];
        var sampleRate = new[] { 44100, 48000, 32000 }[sampleRateIndex] / (versionBits == 3 ? 1 : versionBits == 2 ? 2 : 4);
        var padding = (buffer[i + 2] >> 1) & 1;
        var samples = layer == 1 ? 384 : layer == 3 && version != 1 ? 576 : 1152;
        var length = layer == 1
            ? (12 * bitrate * 1000 / sampleRate + padding) * 4
            : samples / 8 * bitrate * 1000 / sampleRate + padding;
        return new Mp3Frame(version, layer, bitrate, sampleRate, (buffer[i + 3] >> 6) == 3, length, samples);
    }

    private static AudioQuality? ReadMp3(Stream stream, long start)
    {
        var count = (int)Math.Min(Mp3SearchBytes, stream.Length - start);
        var buffer = ReadAt(stream, start, count);
        if (buffer is null)
        {
            return null;
        }

        // The first frame whose next frame follows where it says, so a stray 0xFF in leftover tag bytes isn't taken.
        for (var i = 0; i + 4 <= buffer.Length; i++)
        {
            if (FrameAt(buffer, i) is not { } frame || frame.Length <= 0)
            {
                continue;
            }

            var next = i + frame.Length;
            if (next + 4 <= buffer.Length && FrameAt(buffer, next) is null)
            {
                continue;
            }

            return Mp3Quality(stream, buffer, i, start + i, frame);
        }

        return null;
    }

    private static AudioQuality Mp3Quality(Stream stream, byte[] buffer, int i, long frameStart, Mp3Frame frame)
    {
        var channels = frame.Mono ? 1 : 2;
        var xing = i + frame.XingOffset;
        if (xing + 16 <= buffer.Length && Encoding.ASCII.GetString(buffer, xing, 4) is "Xing" or "Info")
        {
            var flags = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(xing + 4));
            var position = xing + 8;
            long? frames = (flags & 1) != 0 ? BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(position)) : null;
            position += (flags & 1) != 0 ? 4 : 0;
            long? bytes = (flags & 2) != 0 && position + 4 <= buffer.Length ? BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(position)) : null;
            if (frames is > 0)
            {
                var seconds = (double)frames.Value * frame.SamplesPerFrame / frame.SampleRate;
                var audioBytes = bytes is > 0 ? bytes.Value : AudioBytes(stream, frameStart);
                var variable = Encoding.ASCII.GetString(buffer, xing, 4) == "Xing";
                return new AudioQuality("MP3", KbpsOver(audioBytes, seconds), frame.SampleRate, channels, TimeSpan.FromSeconds(seconds), variable);
            }
        }

        var vbri = i + 4 + 32;
        if (vbri + 18 <= buffer.Length && Encoding.ASCII.GetString(buffer, vbri, 4) == "VBRI")
        {
            var bytes = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(vbri + 10));
            var frames = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(vbri + 14));
            if (frames > 0)
            {
                var seconds = (double)frames * frame.SamplesPerFrame / frame.SampleRate;
                return new AudioQuality("MP3", KbpsOver(bytes, seconds), frame.SampleRate, channels, TimeSpan.FromSeconds(seconds), true);
            }
        }

        // No header: a constant bitrate, the first frame's, over the rest of the file.
        var length = AudioBytes(stream, frameStart) * 8.0 / (frame.BitrateKbps * 1000);
        return new AudioQuality("MP3", frame.BitrateKbps, frame.SampleRate, channels, TimeSpan.FromSeconds(length), false);
    }

    /// <summary>The bytes from the first frame to the end, less an ID3v1 tag.</summary>
    private static long AudioBytes(Stream stream, long frameStart)
    {
        var end = stream.Length;
        if (ReadAt(stream, end - 128, 3) is { } tag && Encoding.ASCII.GetString(tag) == "TAG")
        {
            end -= 128;
        }

        return Math.Max(0, end - frameStart);
    }

    // MP4 (M4B, M4A) ---------------------------------------------------------------------------------------------------

    /// <summary>A box: its type, and where its contents start and end.</summary>
    private readonly record struct Box(string Type, long ContentStart, long End);

    private static IEnumerable<Box> BoxesIn(Stream stream, long start, long end)
    {
        var offset = start;
        while (offset + 8 <= end && ReadAt(stream, offset, 8) is { } header)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = Encoding.ASCII.GetString(header, 4, 4);
            var contentStart = offset + 8;
            if (size == 1)
            {
                if (ReadAt(stream, offset + 8, 8) is not { } large)
                {
                    yield break;
                }

                size = (long)BinaryPrimitives.ReadUInt64BigEndian(large);
                contentStart += 8;
            }
            else if (size == 0)
            {
                size = end - offset;
            }

            if (size < contentStart - offset || offset + size > end)
            {
                yield break;
            }

            yield return new Box(type, contentStart, offset + size);
            offset += size;
        }
    }

    private static Box? First(IEnumerable<Box> boxes, string type)
    {
        foreach (var box in boxes)
        {
            if (box.Type == type)
            {
                return box;
            }
        }

        return null;
    }

    private static Box? Child(Stream stream, Box parent, string type) => First(BoxesIn(stream, parent.ContentStart, parent.End), type);

    private static AudioQuality? ReadMp4(Stream stream)
    {
        var moov = First(BoxesIn(stream, 0, stream.Length), "moov");
        if (moov is null)
        {
            return null;
        }

        foreach (var trak in BoxesIn(stream, moov.Value.ContentStart, moov.Value.End).Where(b => b.Type == "trak"))
        {
            if (Child(stream, trak, "mdia") is not { } mdia
                || Child(stream, mdia, "hdlr") is not { } hdlr
                || ReadAt(stream, hdlr.ContentStart + 8, 4) is not { } handler
                || Encoding.ASCII.GetString(handler) != "soun"
                || Child(stream, mdia, "mdhd") is not { } mdhd
                || Child(stream, mdia, "minf") is not { } minf
                || Child(stream, minf, "stbl") is not { } stbl
                || Child(stream, stbl, "stsd") is not { } stsd)
            {
                continue;
            }

            var seconds = Mp4Seconds(stream, mdhd);
            return seconds > 0 ? Mp4Quality(stream, stsd, seconds) : null;
        }

        return null;
    }

    private static double Mp4Seconds(Stream stream, Box mdhd)
    {
        if (ReadAt(stream, mdhd.ContentStart, 32) is not { } header)
        {
            return 0;
        }

        return header[0] == 1
            ? (double)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(24)) / BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20))
            : (double)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(16)) / BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(12));
    }

    private static AudioQuality? Mp4Quality(Stream stream, Box stsd, double seconds)
    {
        // The first sample entry: its format, then the audio sample entry's fields.
        var entryStart = stsd.ContentStart + 8;
        var entry = ReadAt(stream, entryStart, 36);
        if (entry is null)
        {
            return null;
        }

        var format = Encoding.ASCII.GetString(entry, 4, 4);
        var version = BinaryPrimitives.ReadUInt16BigEndian(entry.AsSpan(16));
        var channels = BinaryPrimitives.ReadUInt16BigEndian(entry.AsSpan(24));
        var sampleRate = (int)(BinaryPrimitives.ReadUInt32BigEndian(entry.AsSpan(32)) >> 16);
        var entryEnd = entryStart + BinaryPrimitives.ReadUInt32BigEndian(entry);
        var childrenStart = entryStart + 36 + (version == 1 ? 16 : version == 2 ? 36 : 0);

        var codec = format switch
        {
            "mp4a" => "AAC",
            "alac" => "ALAC",
            "fLaC" => "FLAC",
            "Opus" => "Opus",
            "ac-3" => "AC-3",
            "ec-3" => "E-AC-3",
            ".mp3" => "MP3",
            _ => format.Trim().ToUpperInvariant(),
        };
        var bitrate = 0;
        if (format == "mp4a"
            && First(BoxesIn(stream, childrenStart, entryEnd), "esds") is { } esds
            && ReadAt(stream, esds.ContentStart, (int)Math.Min(256, esds.End - esds.ContentStart)) is { } esdsBytes
            && DecoderConfig(esdsBytes) is { } config)
        {
            bitrate = (int)Math.Round(config.AverageBitrate / 1000.0);
            codec = config.ObjectType is 0x69 or 0x6B ? "MP3" : "AAC";
            if (config.AudioSpecific is { } audio)
            {
                // The sample entry's own sample rate and channels are often wrong for AAC: 2 for a mono book, or half
                // the rate of an HE-AAC one.
                // HE-AAC signalled only inside the stream looks like plain AAC at half the rate here, and is shown so.
                codec = audio.Codec;
                sampleRate = audio.SampleRate > 0 ? audio.SampleRate : sampleRate;
                channels = audio.Channels > 0 ? (ushort)audio.Channels : channels;
            }
        }

        if (bitrate <= 0)
        {
            bitrate = KbpsOver(stream.Length, seconds);
        }

        return new AudioQuality(codec, bitrate, sampleRate, channels, TimeSpan.FromSeconds(seconds));
    }

    /// <summary>An AAC stream's own description: its kind, the sample rate it plays at, and its channels (0 when not given).</summary>
    private sealed record AacConfig(string Codec, int SampleRate, int Channels);

    /// <summary>The esds box's decoder configuration: the codec's object type, the average bitrate and the AAC description.</summary>
    private sealed record EsdsConfig(int ObjectType, long AverageBitrate, AacConfig? AudioSpecific);

    private static EsdsConfig? DecoderConfig(byte[] esds)
    {
        EsdsConfig? config = null;
        var i = 4; // version and flags
        while (i < esds.Length)
        {
            var tag = esds[i++];
            var length = 0;
            for (var n = 0; n < 4 && i < esds.Length; n++)
            {
                var b = esds[i++];
                length = (length << 7) | (b & 0x7F);
                if ((b & 0x80) == 0)
                {
                    break;
                }
            }

            if (tag == 0x03)
            {
                // ES_ID, then flags saying which optional fields follow: a stream it depends on, a URL, an OCR stream.
                var flags = esds[i + 2];
                i += 3;
                i += (flags & 0x80) != 0 ? 2 : 0;
                i += (flags & 0x40) != 0 ? esds[i] + 1 : 0;
                i += (flags & 0x20) != 0 ? 2 : 0;
            }
            else if (tag == 0x04 && i + 13 <= esds.Length)
            {
                // The object type, stream type, buffer size and maximum bitrate, then the average; its own
                // descriptors follow.
                config = new EsdsConfig(esds[i], BinaryPrimitives.ReadUInt32BigEndian(esds.AsSpan(i + 9)), null);
                i += 13;
            }
            else if (tag == 0x05 && config is not null && i + length <= esds.Length)
            {
                return config with { AudioSpecific = AudioSpecificConfig(esds.AsSpan(i, length)) };
            }
            else
            {
                i += length;
            }
        }

        return config;
    }

    private static readonly int[] AacSampleRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

    /// <summary>
    /// An AAC AudioSpecificConfig: the object type, sample rate and channel configuration, and for HE-AAC the rate its
    /// spectral band replication plays at.
    /// </summary>
    private static AacConfig? AudioSpecificConfig(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 2)
        {
            return null;
        }

        var position = 0;
        var data = bytes.ToArray();
        int Bits(int count)
        {
            var value = 0;
            for (var n = 0; n < count; n++, position++)
            {
                if (position / 8 >= data.Length)
                {
                    throw new EndOfStreamException();
                }

                value = (value << 1) | ((data[position / 8] >> (7 - position % 8)) & 1);
            }

            return value;
        }

        int Rate()
        {
            var index = Bits(4);
            return index == 15 ? Bits(24) : index < AacSampleRates.Length ? AacSampleRates[index] : 0;
        }

        var objectType = Bits(5);
        objectType = objectType == 31 ? 32 + Bits(6) : objectType;
        var sampleRate = Rate();
        var channels = Bits(4);
        if (objectType is 5 or 29)
        {
            sampleRate = Rate();
        }

        return objectType switch
        {
            5 => new AacConfig("HE-AAC", sampleRate, channels),
            29 => new AacConfig("HE-AACv2", sampleRate, channels == 1 ? 2 : channels), // parametric stereo plays as stereo
            _ => new AacConfig("AAC", sampleRate, channels),
        };
    }

    // FLAC ---------------------------------------------------------------------------------------------------------------

    private static AudioQuality? ReadFlac(Stream stream, long start)
    {
        // The STREAMINFO block comes first: its header, then 34 bytes.
        var info = ReadAt(stream, start + 4, 4 + 34);
        if (info is null || (info[0] & 0x7F) != 0)
        {
            return null;
        }

        var b = info.AsSpan(4 + 10);
        var sampleRate = b[0] << 12 | b[1] << 4 | b[2] >> 4;
        var channels = ((b[2] >> 1) & 7) + 1;
        var samples = (long)(b[3] & 0x0F) << 32 | (long)b[4] << 24 | (long)b[5] << 16 | (long)b[6] << 8 | b[7];
        if (sampleRate == 0 || samples == 0)
        {
            return null;
        }

        var seconds = (double)samples / sampleRate;
        return new AudioQuality("FLAC", KbpsOver(stream.Length - start, seconds), sampleRate, channels, TimeSpan.FromSeconds(seconds));
    }

    // Ogg (Opus, Vorbis) -------------------------------------------------------------------------------------------------

    private static AudioQuality? ReadOgg(Stream stream, long start)
    {
        var first = ReadAt(stream, start, (int)Math.Min(4096, stream.Length - start));
        if (first is null || first.Length < 28)
        {
            return null;
        }

        var packet = 27 + first[26]; // after the page header and its segment table
        if (packet + 19 > first.Length)
        {
            return null;
        }

        string codec;
        int channels, sampleRate, preSkip = 0;
        if (Encoding.ASCII.GetString(first, packet, 8) == "OpusHead")
        {
            codec = "Opus";
            channels = first[packet + 9];
            preSkip = BinaryPrimitives.ReadUInt16LittleEndian(first.AsSpan(packet + 10));
            sampleRate = 48000; // Opus always decodes at 48 kHz, and its granule positions count at that rate
        }
        else if (first[packet] == 1 && Encoding.ASCII.GetString(first, packet + 1, 6) == "vorbis" && packet + 16 <= first.Length)
        {
            codec = "Vorbis";
            channels = first[packet + 11];
            sampleRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(packet + 12));
        }
        else
        {
            return null;
        }

        if (LastGranule(stream) is not { } granule || sampleRate <= 0 || granule <= preSkip)
        {
            return null;
        }

        var seconds = (double)(granule - preSkip) / sampleRate;
        return new AudioQuality(codec, KbpsOver(stream.Length - start, seconds), sampleRate, channels, TimeSpan.FromSeconds(seconds));
    }

    /// <summary>The last page's granule position: the number of samples to the end.</summary>
    private static long? LastGranule(Stream stream)
    {
        var count = (int)Math.Min(64 * 1024, stream.Length);
        if (ReadAt(stream, stream.Length - count, count) is not { } tail)
        {
            return null;
        }

        for (var i = tail.Length - 27; i >= 0; i--)
        {
            if (tail[i] == 'O' && tail[i + 1] == 'g' && tail[i + 2] == 'g' && tail[i + 3] == 'S')
            {
                var granule = BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(i + 6));
                if (granule > 0)
                {
                    return granule;
                }
            }
        }

        return null;
    }
}
