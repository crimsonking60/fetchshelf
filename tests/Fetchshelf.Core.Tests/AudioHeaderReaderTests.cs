using System.Buffers.Binary;
using System.Text;
using Fetchshelf.Core.Audio;

namespace Fetchshelf.Core.Tests;

/// <summary>An audio file's quality read from its headers, for files built here byte by byte.</summary>
public class AudioHeaderReaderTests
{
    // MP3 ---------------------------------------------------------------------------------------------------------------

    /// <summary>An MPEG 1 layer III frame header: 0xFFFB, then the bitrate and sample rate indexes, then the channel mode.</summary>
    private static byte[] Mp3Frame(int bitrateIndex, bool mono, int sampleRateIndex = 0)
    {
        // 44.1 kHz: frame length 144 * bitrate / 44100, without padding.
        var bitrate = new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 }[bitrateIndex];
        var sampleRate = new[] { 44100, 48000, 32000 }[sampleRateIndex];
        var frame = new byte[144 * bitrate * 1000 / sampleRate];
        frame[0] = 0xFF;
        frame[1] = 0xFB;
        frame[2] = (byte)(bitrateIndex << 4 | sampleRateIndex << 2);
        frame[3] = (byte)(mono ? 0xC0 : 0x00);
        return frame;
    }

    private static byte[] Id3v2(int size)
    {
        var tag = new byte[10 + size];
        Encoding.ASCII.GetBytes("ID3").CopyTo(tag, 0);
        tag[3] = 4;
        tag[6] = (byte)((size >> 21) & 0x7F);
        tag[7] = (byte)((size >> 14) & 0x7F);
        tag[8] = (byte)((size >> 7) & 0x7F);
        tag[9] = (byte)(size & 0x7F);
        return tag;
    }

    private static AudioQuality? Read(params byte[][] parts) => AudioHeaderReader.Read(new MemoryStream(parts.SelectMany(p => p).ToArray()));

    [Fact]
    public void Mp3_WithoutAHeader_IsAConstantBitrateOverTheFile()
    {
        // 64 kb/s mono: 600 frames of 1152 samples at 44.1 kHz, after a tag (with a cover, say) that is skipped.
        var frames = Enumerable.Repeat(Mp3Frame(5, mono: true), 600).ToArray();

        var quality = Read([Id3v2(5000), .. frames]);

        Assert.NotNull(quality);
        Assert.Equal("MP3", quality.Codec);
        Assert.Equal(64, quality.BitrateKbps);
        Assert.Equal(44100, quality.SampleRateHz);
        Assert.Equal(1, quality.Channels);
        Assert.False(quality.VariableBitrate);
        Assert.Equal(600 * 208 * 8 / 64_000.0, quality.Duration.TotalSeconds, 3); // the frames as built, without padding
    }

    [Fact]
    public void Mp3_WithAXingHeader_TakesItsFramesAndBytes()
    {
        // The first frame holds the Xing header (after 32 bytes of stereo side information): 10 000 frames, 2 MB.
        var first = Mp3Frame(9, mono: false);
        Encoding.ASCII.GetBytes("Xing").CopyTo(first, 4 + 32);
        BinaryPrimitives.WriteUInt32BigEndian(first.AsSpan(4 + 32 + 4), 3);
        BinaryPrimitives.WriteUInt32BigEndian(first.AsSpan(4 + 32 + 8), 10_000);
        BinaryPrimitives.WriteUInt32BigEndian(first.AsSpan(4 + 32 + 12), 2_000_000);

        var quality = Read(first, Mp3Frame(9, mono: false), Mp3Frame(11, mono: false));

        Assert.NotNull(quality);
        var seconds = 10_000 * 1152 / 44100.0;
        Assert.Equal(seconds, quality.Duration.TotalSeconds, 1);
        Assert.Equal((int)Math.Round(2_000_000 * 8 / seconds / 1000), quality.BitrateKbps);
        Assert.Equal(2, quality.Channels);
        Assert.True(quality.VariableBitrate);
    }

    [Fact]
    public void Mp3_AnInfoHeader_IsAConstantBitrate()
    {
        var first = Mp3Frame(9, mono: true);
        Encoding.ASCII.GetBytes("Info").CopyTo(first, 4 + 17);
        BinaryPrimitives.WriteUInt32BigEndian(first.AsSpan(4 + 17 + 4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(first.AsSpan(4 + 17 + 8), 3000);

        var quality = Read(first, Mp3Frame(9, mono: true));

        Assert.NotNull(quality);
        Assert.False(quality.VariableBitrate);
        Assert.Equal(3000 * 1152 / 44100.0, quality.Duration.TotalSeconds, 1);
    }

    [Fact]
    public void Mp3_AStrayFrameSyncBeforeTheFirstFrame_IsPassedOver()
    {
        // 0xFF 0xFB followed by bytes that don't lead to a second frame.
        var stray = new byte[] { 0xFF, 0xFB, 0x50, 0x00, 1, 2, 3, 4, 5 };

        var quality = Read(stray, Mp3Frame(5, mono: true), Mp3Frame(5, mono: true), Mp3Frame(5, mono: true));

        Assert.NotNull(quality);
        Assert.Equal(64, quality.BitrateKbps);
    }

    // MP4 (M4B) ---------------------------------------------------------------------------------------------------------

    private static byte[] Box(string type, params byte[][] contents)
    {
        var body = contents.SelectMany(c => c).ToArray();
        var box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    private static byte[] Bytes(int count) => new byte[count];

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] U16(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>An esds box: an ES descriptor holding a decoder config (AAC, the average bitrate) and its AudioSpecificConfig.</summary>
    private static byte[] Esds(uint averageBitrate, byte[] audioSpecificConfig)
    {
        byte[] decoderSpecific = [0x05, (byte)audioSpecificConfig.Length, .. audioSpecificConfig];
        byte[] decoderConfig = [0x04, (byte)(13 + decoderSpecific.Length), 0x40, 0x15, 0, 0, 0, .. U32(averageBitrate), .. U32(averageBitrate), .. decoderSpecific];
        byte[] es = [0x03, (byte)(3 + decoderConfig.Length), 0, 1, 0, .. decoderConfig];
        return Box("esds", Bytes(4), es);
    }

    /// <summary>
    /// An M4B: ftyp, a big mdat, then moov with a chapter text track before the sound track, whose sample entry says
    /// stereo at the given rate while its AudioSpecificConfig may say otherwise.
    /// </summary>
    private static byte[] M4b(uint seconds, uint averageBitrate, byte[] audioSpecificConfig, uint entrySampleRate = 44100)
    {
        byte[] Track(string handler, byte[] stsd) => Box("trak",
            Box("mdia",
                Box("mdhd", Bytes(12), U32(1000), U32(seconds * 1000), Bytes(4)),
                Box("hdlr", Bytes(8), Encoding.ASCII.GetBytes(handler), Bytes(12)),
                Box("minf", Box("stbl", stsd))));

        var mp4a = Box("mp4a", Bytes(6), U16(1), U16(0), Bytes(6), U16(2), U16(16), Bytes(4), U32(entrySampleRate << 16),
            Esds(averageBitrate, audioSpecificConfig));
        return [
            .. Box("ftyp", Encoding.ASCII.GetBytes("M4B "), Bytes(4)),
            .. Box("mdat", Bytes(4000)),
            .. Box("moov",
                Track("text", Box("stsd", Bytes(4), U32(1), Box("text", Bytes(8)))),
                Track("soun", Box("stsd", Bytes(4), U32(1), mp4a))),
        ];
    }

    [Fact]
    public void M4b_TakesTheSoundTrack_AndTheAacConfigsChannelsAndRate()
    {
        // AAC LC (2), 22.05 kHz (index 7), mono (1): 00010 0111 0001 000
        var quality = AudioHeaderReader.Read(new MemoryStream(M4b(36_000, 63_000, [0x13, 0x88])));

        Assert.NotNull(quality);
        Assert.Equal("AAC", quality.Codec);
        Assert.Equal(63, quality.BitrateKbps);
        Assert.Equal(22050, quality.SampleRateHz);
        Assert.Equal(1, quality.Channels);
        Assert.Equal(TimeSpan.FromHours(10), quality.Duration);
        Assert.Null(quality.VariableBitrate);
    }

    [Fact]
    public void M4b_HeAac_PlaysAtItsExtensionRate()
    {
        // HE-AAC (5), 22.05 kHz (7), stereo (2), extension 44.1 kHz (4): 00101 0111 0010 0100 ...
        var quality = AudioHeaderReader.Read(new MemoryStream(M4b(600, 48_000, [0x2B, 0x92, 0x00])));

        Assert.NotNull(quality);
        Assert.Equal("HE-AAC", quality.Codec);
        Assert.Equal(44100, quality.SampleRateHz);
        Assert.Equal(2, quality.Channels);
    }

    [Fact]
    public void M4b_TheAacConfigsRate_WinsOverTheEntrysDoubledOne()
    {
        // AAC LC at 24 kHz (6), stereo, in an entry that says 48 kHz: HE-AAC signalled only inside the stream would
        // play at 48, but plain AAC is stored like this too, and only decoding tells them apart.
        var quality = AudioHeaderReader.Read(new MemoryStream(M4b(600, 96_000, [0x13, 0x10], entrySampleRate: 48000)));

        Assert.NotNull(quality);
        Assert.Equal("AAC", quality.Codec);
        Assert.Equal(24000, quality.SampleRateHz);
    }

    [Fact]
    public void M4b_WithoutAnAverageBitrate_TakesTheFilesSizeOverItsLength()
    {
        var file = M4b(1, 0, [0x12, 0x10]);

        var quality = AudioHeaderReader.Read(new MemoryStream(file));

        Assert.NotNull(quality);
        Assert.Equal((int)Math.Round(file.Length * 8 / 1000.0), quality.BitrateKbps);
    }

    // FLAC and Ogg ------------------------------------------------------------------------------------------------------

    [Fact]
    public void Flac_TakesItsStreamInfo()
    {
        // 44.1 kHz, stereo, 16 bits, 441 000 samples (10 s).
        var info = new byte[34];
        info[10] = 0x0A;
        info[11] = 0xC4;
        info[12] = 0x42; // the rate's last 4 bits (0100), channels - 1 (001), bits - 1's first bit (0)
        info[13] = 0xF0; // bits - 1's last 4 bits (1111), then the sample count's first 4 bits
        BinaryPrimitives.WriteUInt32BigEndian(info.AsSpan(14), 441_000);
        byte[] file = [.. Encoding.ASCII.GetBytes("fLaC"), 0x80, 0, 0, 34, .. info, .. new byte[100_000]];

        var quality = AudioHeaderReader.Read(new MemoryStream(file));

        Assert.NotNull(quality);
        Assert.Equal("FLAC", quality.Codec);
        Assert.Equal(44100, quality.SampleRateHz);
        Assert.Equal(2, quality.Channels);
        Assert.Equal(10, quality.Duration.TotalSeconds, 3);
        Assert.Equal((int)Math.Round(file.Length * 8 / 10.0 / 1000), quality.BitrateKbps);
    }

    /// <summary>An Ogg page with one packet, at the given granule position.</summary>
    private static byte[] OggPage(long granule, byte[] packet)
    {
        var header = new byte[27];
        Encoding.ASCII.GetBytes("OggS").CopyTo(header, 0);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(6), granule);
        header[26] = 1;
        return [.. header, (byte)packet.Length, .. packet];
    }

    [Fact]
    public void Opus_TakesItsLengthFromTheLastPage_LessThePreSkip()
    {
        byte[] head = [.. Encoding.ASCII.GetBytes("OpusHead"), 1, 1, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        var file = OggPage(0, head).Concat(new byte[20_000]).Concat(OggPage(312 + 48_000 * 60, new byte[50])).ToArray();

        var quality = AudioHeaderReader.Read(new MemoryStream(file));

        Assert.NotNull(quality);
        Assert.Equal("Opus", quality.Codec);
        Assert.Equal(48000, quality.SampleRateHz);
        Assert.Equal(1, quality.Channels);
        Assert.Equal(60, quality.Duration.TotalSeconds, 3);
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14 })]
    [InlineData(new byte[] { (byte)'f', (byte)'L', (byte)'a', (byte)'C', 0, 0 })]
    [InlineData(new byte[] { 0, 0, 0, 0, (byte)'f', (byte)'t', (byte)'y', (byte)'p', 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF })]
    public void AnUnknownOrDamagedFile_IsNotRead(byte[] file) => Assert.Null(AudioHeaderReader.Read(new MemoryStream(file)));

    // A book's files together ----------------------------------------------------------------------------------------------

    [Fact]
    public void ABooksFiles_GiveTheirRange_AnAverageByLength_AndTheirTotalLength()
    {
        var files = new AudioQuality?[]
        {
            new("MP3", 64, 44100, 1, TimeSpan.FromMinutes(30), false),
            new("MP3", 128, 44100, 1, TimeSpan.FromMinutes(10), false),
            null,
        };

        var book = BookAudioQuality.Of(files);

        Assert.NotNull(book);
        Assert.Equal(64, book.MinBitrateKbps);
        Assert.Equal(128, book.MaxBitrateKbps);
        Assert.Equal(80, book.AverageBitrateKbps);
        Assert.Equal(TimeSpan.FromMinutes(40), book.Duration);
        Assert.False(book.Complete);
        Assert.Equal("MP3 · 64–128 kb/s CBR (average 80) · 44.1 kHz mono · 40 min, from 2 of 3 files (the others couldn't be read)", book.Describe());
    }

    [Fact]
    public void ABookInOneFile_IsDescribedPlainly()
    {
        var book = BookAudioQuality.Of([new AudioQuality("AAC", 63, 22050, 2, TimeSpan.FromMinutes(843))]);

        Assert.Equal("AAC · 63 kb/s · 22.05 kHz stereo · 14 h 3 min", book!.Describe());
        Assert.Equal("63 kb/s · 22.05 kHz stereo · 14 h 3 min", new AudioQuality("AAC", 63, 22050, 2, TimeSpan.FromMinutes(843)).Describe());
        Assert.Null(BookAudioQuality.Of([null]));
    }
}
