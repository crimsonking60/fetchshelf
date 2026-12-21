// Linked into Fetchshelf.Data.Tests and Fetchshelf.Web.Tests.
using System.Text;

namespace Fetchshelf.Tests.Shared;

internal static class TestRar
{
    /// <summary>
    /// A RAR 4 archive with its files stored uncompressed, built by hand since nothing here writes RAR: a marker, the
    /// archive header, a header and the data for each file, and the end block. Each header's check is the low half of
    /// the CRC-32 of the rest of it.
    /// </summary>
    public static string Write(string folder, string fileName, params (string Name, byte[] Bytes)[] entries) =>
        Write(folder, fileName, solid: false, entries);

    /// <summary>
    /// As <see cref="Write(string, string, (string, byte[])[])"/>; with <paramref name="solid"/> the archive is marked
    /// solid, and each file after the first as continuing the one before, so it is read front to back.
    /// </summary>
    public static string Write(string folder, string fileName, bool solid, params (string Name, byte[] Bytes)[] entries)
    {
        static byte[] Block(byte type, ushort flags, byte[] body)
        {
            byte[] rest = [type, .. BitConverter.GetBytes(flags), .. BitConverter.GetBytes((ushort)(7 + body.Length)), .. body];
            return [.. BitConverter.GetBytes((ushort)(Crc32(rest) & 0xFFFF)), .. rest];
        }

        var file = new List<byte>("Rar!\x1a\x07\x00"u8.ToArray());
        file.AddRange(Block(0x73, solid ? (ushort)0x0008 : (ushort)0, new byte[6]));
        var first = true;
        foreach (var (name, bytes) in entries)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            byte[] header =
            [
                .. BitConverter.GetBytes((uint)bytes.Length), .. BitConverter.GetBytes((uint)bytes.Length), 0,
                .. BitConverter.GetBytes(Crc32(bytes)), .. BitConverter.GetBytes(0x5A210000u),
                29, 0x30, .. BitConverter.GetBytes((ushort)nameBytes.Length), .. BitConverter.GetBytes(0x20u), .. nameBytes,
            ];
            file.AddRange(Block(0x74, (ushort)(0x8000 | (solid && !first ? 0x0010 : 0)), header));
            first = false;
            file.AddRange(bytes);
        }

        file.AddRange(Block(0x7B, 0x4000, []));
        var path = Path.Combine(folder, fileName);
        File.WriteAllBytes(path, [.. file]);
        return path;
    }

    /// <summary>The CRC-32 RAR and zip use (polynomial 0xEDB88320), bit by bit: short inputs only.</summary>
    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
