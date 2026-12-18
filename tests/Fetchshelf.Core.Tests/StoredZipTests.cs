using System.IO.Compression;
using System.Text;
using Fetchshelf.Core.Catalog;

namespace Fetchshelf.Core.Tests;

public class StoredZipTests
{
    private static readonly DateTime Time = new(2026, 12, 18, 10, 30, 20);

    private static async Task<byte[]> WriteAsync(params (string Name, byte[] Bytes)[] files)
    {
        using var output = new MemoryStream();
        var writer = new StoredZip.Writer(output);
        foreach (var (name, bytes) in files)
        {
            await writer.AddAsync(new StoredZipEntry(name, bytes.Length, Time), new MemoryStream(bytes));
        }

        await writer.FinishAsync();
        return output.ToArray();
    }

    [Fact]
    public async Task Writer_WritesAZipThatReadsBack_StoredWithItsNamesTimesAndContents()
    {
        var page = Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7)).ToArray();
        var zip = await WriteAsync(("page001.jpg", page), ("Lantern 01/Ådne's page.png", [1, 2, 3]), ("ComicInfo.xml", "<x/>"u8.ToArray()));

        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        Assert.Equal(["page001.jpg", "Lantern 01/Ådne's page.png", "ComicInfo.xml"], archive.Entries.Select(entry => entry.FullName));
        var first = archive.Entries[0];
        Assert.Equal(page.Length, first.CompressedLength);
        Assert.Equal(Time, first.LastWriteTime.DateTime);
        using var content = new MemoryStream();
        await using (var stream = await first.OpenAsync())
        {
            await stream.CopyToAsync(content);
        }

        Assert.Equal(page, content.ToArray());
        Assert.Equal("<x/>", new StreamReader(await archive.Entries[2].OpenAsync(), Encoding.UTF8).ReadToEnd());
    }

    [Fact]
    public async Task Length_IsExactlyWhatTheWriterWrites()
    {
        var files = new[] { ("a.jpg", new byte[1234]), ("Nightfall/ü.png", new byte[5]), ("empty.txt", Array.Empty<byte>()) };

        var zip = await WriteAsync(files);

        Assert.Equal(zip.Length, StoredZip.Length(files.Select(f => new StoredZipEntry(f.Item1, f.Item2.Length, Time)).ToList()));
    }

    [Fact]
    public async Task Writer_ContentOfAnotherSize_Throws()
    {
        var writer = new StoredZip.Writer(new MemoryStream());

        await Assert.ThrowsAsync<InvalidDataException>(() => writer.AddAsync(new StoredZipEntry("short.jpg", 10, Time), new MemoryStream(new byte[9])));
        await Assert.ThrowsAsync<InvalidDataException>(() => writer.AddAsync(new StoredZipEntry("long.jpg", 10, Time), new MemoryStream(new byte[11])));
    }

    [Fact]
    public void Fits_OnlyBelowFourGigabytesAndSixtyFiveThousandFiles()
    {
        Assert.True(StoredZip.Fits([new StoredZipEntry("a.jpg", 3_000_000_000, Time)]));
        Assert.False(StoredZip.Fits([new StoredZipEntry("a.jpg", 3_000_000_000, Time), new StoredZipEntry("b.jpg", 1_500_000_000, Time)]));
        Assert.False(StoredZip.Fits(Enumerable.Range(0, 70_000).Select(i => new StoredZipEntry($"{i}.jpg", 1, Time)).ToList()));
    }
}
