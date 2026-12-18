using System.IO.Compression;
using Fetchshelf.Data.Opds;
using Fetchshelf.Tests.Shared;

namespace Fetchshelf.Data.Tests;

public sealed class ComicAsZipTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-comic-zip-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 5, 6];

    [Fact]
    public async Task Rar_IsWrittenAsAZip_WithEveryFileInItsOrder_AndThePlannedLength()
    {
        var path = TestRar.Write(_root, "Saga 001.cbr", ("Saga 001/page001.jpg", Jpeg), ("Saga 001\\page002.png", Png), ("ComicInfo.xml", "<x/>"u8.ToArray()));

        var plan = ComicAsZip.Plan(path);
        using var output = new MemoryStream();
        await ComicAsZip.WriteAsync(path, plan, output, CancellationToken.None);

        Assert.Null(plan.Refusal);
        Assert.Equal(output.Length, plan.Length);
        using var zip = new ZipArchive(new MemoryStream(output.ToArray()), ZipArchiveMode.Read);
        Assert.Equal(["Saga 001/page001.jpg", "Saga 001/page002.png", "ComicInfo.xml"], zip.Entries.Select(entry => entry.FullName));
        using var page = new MemoryStream();
        await using (var stream = await zip.Entries[1].OpenAsync())
        {
            await stream.CopyToAsync(page);
        }

        Assert.Equal(Png, page.ToArray());
    }

    [Fact]
    public void IsRar_ByTheFirstBytes_NotTheExtension()
    {
        var rarNamedCbz = TestRar.Write(_root, "rar.cbz", ("page001.jpg", Jpeg));
        var zipNamedCbr = BookCoverExtractorTests.WriteZip(_root, "zip.cbr", ("page001.jpg", Jpeg));

        Assert.True(ComicAsZip.IsRar(rarNamedCbz));
        Assert.False(ComicAsZip.IsRar(zipNamedCbr));
    }

    [Fact]
    public void Plan_DamagedRar_SaysWhy()
    {
        var path = Path.Combine(_root, "broken.cbr");
        File.WriteAllBytes(path, [.. "Rar!\x1a\x07\x00"u8.ToArray(), 1, 2, 3]);

        var plan = ComicAsZip.Plan(path);

        Assert.Null(plan.Entries);
        Assert.NotNull(plan.Refusal);
    }
}
