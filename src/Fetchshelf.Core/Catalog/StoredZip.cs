using System.Buffers.Binary;
using System.Text;

namespace Fetchshelf.Core.Catalog;

/// <summary>One file of a <see cref="StoredZip"/>: its name in the zip, its exact size and its time.</summary>
public sealed record StoredZipEntry(string Name, long Size, DateTime LastWriteTime);

/// <summary>
/// A zip whose files are stored as they are, without compression, written front to back to a stream that can't seek,
/// such as a response. Its length is known before it is written (<see cref="Length"/>), so it can be sent with a
/// Content-Length. Each file's CRC is worked out while it is written and follows it in a data descriptor. Names are
/// UTF-8. It has no Zip64, so it holds less than 4 GB and fewer than 65,535 files (<see cref="Fits"/>).
/// </summary>
public static class StoredZip
{
    private const int LocalHeaderSize = 30;
    private const int DataDescriptorSize = 16;
    private const int CentralHeaderSize = 46;
    private const int EndOfCentralDirectorySize = 22;

    /// <summary>Whether the files fit in a zip without Zip64.</summary>
    public static bool Fits(IReadOnlyList<StoredZipEntry> entries) =>
        entries.Count < ushort.MaxValue
        && entries.All(entry => entry.Size >= 0 && Encoding.UTF8.GetByteCount(entry.Name) <= ushort.MaxValue)
        && Length(entries) < uint.MaxValue;

    /// <summary>The exact length of the zip <see cref="Writer"/> writes for these files.</summary>
    public static long Length(IReadOnlyList<StoredZipEntry> entries) =>
        entries.Sum(entry =>
        {
            var name = Encoding.UTF8.GetByteCount(entry.Name);
            return LocalHeaderSize + name + entry.Size + DataDescriptorSize + CentralHeaderSize + name;
        })
        + EndOfCentralDirectorySize;

    /// <summary>Writes the files one after the other, then the zip's directory.</summary>
    public sealed class Writer(Stream output)
    {
        private readonly List<(byte[] Name, uint Crc, uint Size, uint Offset, uint DosTime)> _written = [];
        private long _position;

        /// <summary>
        /// Writes one file, copying <paramref name="content"/> to its end. Throws <see cref="InvalidDataException"/> when
        /// the content isn't the size the entry gave, since the zip's announced length would be wrong.
        /// </summary>
        public async Task AddAsync(StoredZipEntry entry, Stream content, CancellationToken cancellationToken = default)
        {
            var name = Encoding.UTF8.GetBytes(entry.Name);
            var offset = (uint)_position;
            var dosTime = DosTime(entry.LastWriteTime);

            var header = new byte[LocalHeaderSize + name.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(header, 0x04034B50);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(10), dosTime);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), (ushort)name.Length);
            name.CopyTo(header, LocalHeaderSize);
            await WriteAsync(header, cancellationToken);

            var crc = new Crc32();
            long size = 0;
            var buffer = new byte[81920];
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
            {
                size += read;
                if (size > entry.Size)
                {
                    break;
                }

                crc.Append(buffer.AsSpan(0, read));
                await WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            if (size != entry.Size)
            {
                throw new InvalidDataException($"{entry.Name} holds {size} bytes or more, not the {entry.Size} its archive gave");
            }

            var descriptor = new byte[DataDescriptorSize];
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor, 0x08074B50);
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(4), crc.Value);
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(8), (uint)size);
            BinaryPrimitives.WriteUInt32LittleEndian(descriptor.AsSpan(12), (uint)size);
            await WriteAsync(descriptor, cancellationToken);
            _written.Add((name, crc.Value, (uint)size, offset, dosTime));
        }

        /// <summary>Writes the zip's directory, after the last file.</summary>
        public async Task FinishAsync(CancellationToken cancellationToken = default)
        {
            var start = (uint)_position;
            foreach (var (name, crc, size, offset, dosTime) in _written)
            {
                var header = new byte[CentralHeaderSize + name.Length];
                BinaryPrimitives.WriteUInt32LittleEndian(header, 0x02014B50);
                BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 20);
                BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 20);
                BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), Flags);
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), dosTime);
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), crc);
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), size);
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), size);
                BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), (ushort)name.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(42), offset);
                name.CopyTo(header, CentralHeaderSize);
                await WriteAsync(header, cancellationToken);
            }

            var end = new byte[EndOfCentralDirectorySize];
            BinaryPrimitives.WriteUInt32LittleEndian(end, 0x06054B50);
            BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(8), (ushort)_written.Count);
            BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(10), (ushort)_written.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(12), (uint)_position - start);
            BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(16), start);
            await WriteAsync(end, cancellationToken);
            await output.FlushAsync(cancellationToken);
        }

        // Bit 3: the CRC and sizes follow the data. Bit 11: the name is UTF-8.
        private const ushort Flags = 0x0808;

        private async Task WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            await output.WriteAsync(bytes, cancellationToken);
            _position += bytes.Length;
        }

        /// <summary>The time in MS-DOS form, which starts in 1980 and counts in two-second steps.</summary>
        private static uint DosTime(DateTime time)
        {
            if (time.Year < 1980)
            {
                time = new DateTime(1980, 1, 1);
            }
            else if (time.Year > 2107)
            {
                time = new DateTime(2107, 12, 31, 23, 59, 58);
            }

            var date = ((time.Year - 1980) << 9) | (time.Month << 5) | time.Day;
            var clock = (time.Hour << 11) | (time.Minute << 5) | (time.Second / 2);
            return (uint)((date << 16) | clock);
        }
    }

    /// <summary>The CRC-32 zip uses (polynomial 0xEDB88320).</summary>
    private sealed class Crc32
    {
        private static readonly uint[] Table = BuildTable();
        private uint _crc = 0xFFFFFFFFu;

        public uint Value => ~_crc;

        public void Append(ReadOnlySpan<byte> bytes)
        {
            var crc = _crc;
            foreach (var b in bytes)
            {
                crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            }

            _crc = crc;
        }

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (var i = 0u; i < 256; i++)
            {
                var crc = i;
                for (var bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
                }

                table[i] = crc;
            }

            return table;
        }
    }
}
