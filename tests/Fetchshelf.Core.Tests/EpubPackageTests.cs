using System.IO.Compression;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Tests.Shared;

namespace Fetchshelf.Core.Tests;

public class EpubPackageTests
{
    private static EpubPackage Read(TestEpub epub)
    {
        using var zip = new ZipArchive(epub.Zip(), ZipArchiveMode.Read);
        var package = EpubPackage.Read(zip, out var problem);
        Assert.Null(problem);
        return package!;
    }

    [Fact]
    public void Spine_InOrder_ResolvedAgainstThePackagesFolder_NamedByTheNavDocument()
    {
        var package = Read(TestEpub.Clean3());

        Assert.Equal("OEBPS/content.opf", package.OpfPath);
        Assert.Equal("3.0", package.Version);
        Assert.Equal(["OEBPS/text/ch1.xhtml", "OEBPS/text/ch 2.xhtml"], package.Spine.Select(s => s.Item!.Path));
        Assert.Equal(["The Beginning", "The End"], package.Spine.Select(s => s.Name));
        Assert.Equal("OEBPS/nav.xhtml", package.TocPath);
    }

    [Fact]
    public void Spine_NamedByTheNcx_InAnEpub2Book()
    {
        var package = Read(TestEpub.Clean2());

        Assert.Equal(["Opening", "Closing"], package.Spine.Select(s => s.Name));
        Assert.Equal("OEBPS/toc.ncx", package.TocPath);
        Assert.Equal(["OEBPS/text/ch1.xhtml", "OEBPS/text/ch 2.xhtml"], package.TocTargets);
    }

    [Fact]
    public void SpineItemWithoutAName_IsShownByItsFileName()
    {
        var package = Read(TestEpub.Clean3().Replace("OEBPS/nav.xhtml", """<li><a href="text/ch%202.xhtml#end">The   End</a></li>""", ""));

        Assert.Equal(["The Beginning", "ch 2.xhtml"], package.Spine.Select(s => s.Name));
    }

    [Fact]
    public void Spine_LinearNo_AndAnIdTheManifestLacks()
    {
        var package = Read(TestEpub.Clean3().Replace("OEBPS/content.opf", """<itemref idref="ch2"/>""", """<itemref idref="ch2" linear="no"/><itemref idref="gone"/>"""));

        Assert.Equal([true, false, true], package.Spine.Select(s => s.Linear));
        Assert.Null(package.Spine[2].Item);
    }

    [Fact]
    public void Metadata_AsWritten()
    {
        var metadata = Read(TestEpub.Clean3()).Metadata;

        Assert.Equal(["Lantern"], metadata.Titles);
        Assert.Equal(["Ada Quill"], metadata.Creators);
        Assert.Equal(["en"], metadata.Languages);
        Assert.Equal("Dusk Press", metadata.Publisher);
        Assert.Equal("9780441013593", metadata.Info.Isbn);
    }

    [Fact]
    public void Read_NoContainer_SaysWhy()
    {
        using var zip = new ZipArchive(TestEpub.Clean3().Remove("META-INF/container.xml").Zip(), ZipArchiveMode.Read);

        Assert.Null(EpubPackage.Read(zip, out var problem));
        Assert.Contains("META-INF/container.xml", problem);
    }

    [Theory]
    [InlineData("OEBPS", "text/ch1.xhtml", "OEBPS/text/ch1.xhtml")]
    [InlineData("OEBPS/text", "../images/a%20b.jpg#x", "OEBPS/images/a b.jpg")]
    [InlineData("", "ch1.xhtml", "ch1.xhtml")]
    [InlineData("OEBPS", "https://example.org/a.jpg", null)]
    [InlineData("OEBPS", "//example.org/a.jpg", null)]
    [InlineData("OEBPS", "#top", null)]
    public void Resolve_AddressesInsideTheEpub(string folder, string href, string? expected) =>
        Assert.Equal(expected, EpubZip.Resolve(folder, href));
}
