using System.Buffers.Binary;

namespace Fetchshelf.Core.Metadata;

/// <summary>An image's type and size, from its first bytes; the comic reader and its check use it.</summary>
public static class ImageHeader
{
    /// <summary>The raster image type of these bytes (JPEG, PNG, GIF, WebP or AVIF); null for anything else, SVG included.</summary>
    public static string? TypeOf(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8) ? "image/gif"
        : bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8) ? "image/webp"
        : bytes.Length >= 12 && bytes[4..8].SequenceEqual("ftyp"u8) && (bytes[8..12].SequenceEqual("avif"u8) || bytes[8..12].SequenceEqual("avis"u8)) ? "image/avif"
        : null;

    /// <summary>
    /// The width and height of a JPEG, PNG, GIF or WebP image from its first bytes; null when the header is cut short,
    /// unknown, or an AVIF image, whose size isn't read.
    /// </summary>
    public static (int Width, int Height)? SizeOf(ReadOnlySpan<byte> bytes) => TypeOf(bytes) switch
    {
        "image/jpeg" => Jpeg(bytes),
        "image/png" => bytes.Length >= 24 && bytes[12..16].SequenceEqual("IHDR"u8)
            ? Valid(BinaryPrimitives.ReadInt32BigEndian(bytes[16..]), BinaryPrimitives.ReadInt32BigEndian(bytes[20..]))
            : null,
        "image/gif" => bytes.Length >= 10
            ? Valid(BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]), BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]))
            : null,
        "image/webp" => WebP(bytes),
        _ => null,
    };

    private static (int, int)? Valid(int width, int height) => width > 0 && height > 0 ? (width, height) : null;

    private static (int, int)? Jpeg(ReadOnlySpan<byte> bytes)
    {
        var i = 2;
        while (i + 4 <= bytes.Length)
        {
            if (bytes[i] != 0xFF)
            {
                return null;
            }

            var marker = bytes[i + 1];
            if (marker == 0xFF)
            {
                // Fill bytes before a marker.
                i++;
                continue;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                i += 2;
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[(i + 2)..]);
            // A frame header (SOF0 to SOF15, apart from DHT, JPG and DAC, which share the range): its height, then width.
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return i + 9 <= bytes.Length
                    ? Valid(BinaryPrimitives.ReadUInt16BigEndian(bytes[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(bytes[(i + 5)..]))
                    : null;
            }

            if (marker == 0xDA || length < 2)
            {
                return null;
            }

            i += 2 + length;
        }

        return null;
    }

    private static (int, int)? WebP(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 30)
        {
            return null;
        }

        var chunk = bytes[12..16];
        if (chunk.SequenceEqual("VP8 "u8))
        {
            // A lossy frame: a start code, then 14-bit width and height.
            return bytes[23] == 0x9D && bytes[24] == 0x01 && bytes[25] == 0x2A
                ? Valid(BinaryPrimitives.ReadUInt16LittleEndian(bytes[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..]) & 0x3FFF)
                : null;
        }

        if (chunk.SequenceEqual("VP8L"u8))
        {
            // Lossless: a signature byte, then 14 bits each of width and height, less one.
            if (bytes[20] != 0x2F)
            {
                return null;
            }

            var bits = BinaryPrimitives.ReadUInt32LittleEndian(bytes[21..]);
            return Valid((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }

        if (chunk.SequenceEqual("VP8X"u8))
        {
            // Extended: 24 bits each of width and height, less one, after the flags.
            return Valid(
                (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16)) + 1,
                (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16)) + 1);
        }

        return null;
    }
}
