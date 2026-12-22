// Linked into Fetchshelf.Core.Tests and Fetchshelf.Web.Tests.
using System.IO.Compression;
using System.Text;

namespace Fetchshelf.Tests.Shared;

/// <summary>
/// An epub built in memory, entry by entry, starting from a clean EPUB 3 or EPUB 2 book that each test then changes:
/// mimetype first and stored, a container, a package in <c>OEBPS/</c>, two chapters in <c>OEBPS/text/</c>, a stylesheet,
/// a cover image and a table of contents.
/// </summary>
internal sealed class TestEpub
{
    /// <summary>The first bytes of a JPEG, enough to be taken for one.</summary>
    public static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F'];

    private readonly List<(string Name, byte[] Bytes, bool Stored)> _entries = [];

    public const string Container = """
        <?xml version="1.0"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
        </container>
        """;

    public const string Opf3 = """
        <?xml version="1.0" encoding="utf-8"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
            <dc:title>Lantern</dc:title>
            <dc:creator>Ada Quill</dc:creator>
            <dc:language>en</dc:language>
            <dc:identifier id="id">urn:isbn:9780441013593</dc:identifier>
            <dc:publisher>Dusk Press</dc:publisher>
          </metadata>
          <manifest>
            <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
            <item id="ch1" href="text/ch1.xhtml" media-type="application/xhtml+xml"/>
            <item id="ch2" href="text/ch%202.xhtml" media-type="application/xhtml+xml"/>
            <item id="css" href="styles/book.css" media-type="text/css"/>
            <item id="cover" href="images/cover.jpg" media-type="image/jpeg" properties="cover-image"/>
          </manifest>
          <spine>
            <itemref idref="ch1"/>
            <itemref idref="ch2"/>
          </spine>
        </package>
        """;

    public const string Nav = """
        <?xml version="1.0" encoding="utf-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
        <head><title>Contents</title></head>
        <body>
          <nav epub:type="toc"><ol>
            <li><a href="text/ch1.xhtml">The Beginning</a></li>
            <li><a href="text/ch%202.xhtml#end">The   End</a></li>
          </ol></nav>
        </body>
        </html>
        """;

    public static string Chapter(string body) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.1//EN" "http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd">
        <html xmlns="http://www.w3.org/1999/xhtml">
        <head><title>Chapter</title><link rel="stylesheet" type="text/css" href="../styles/book.css"/></head>
        <body>{body}</body>
        </html>
        """;

    /// <summary>A clean EPUB 3 book: no warnings or errors.</summary>
    public static TestEpub Clean3() => new TestEpub()
        .Stored("mimetype", "application/epub+zip")
        .Set("META-INF/container.xml", Container)
        .Set("OEBPS/content.opf", Opf3)
        .Set("OEBPS/nav.xhtml", Nav)
        .Set("OEBPS/text/ch1.xhtml", Chapter("""<h1>The Beginning</h1><p>It was dark.</p><p><img src="../images/cover.jpg" alt="Cover"/></p><p><a href="https://example.org/">The author's site</a></p>"""))
        .Set("OEBPS/text/ch 2.xhtml", Chapter("""<h1 id="end">The End</h1><p>It was light.</p>"""))
        .Set("OEBPS/styles/book.css", "body { font-family: serif; }\nh1 { background: url(../images/cover.jpg); }")
        .Set("OEBPS/images/cover.jpg", Jpeg);

    /// <summary>A clean EPUB 2 book, with an NCX table of contents and the cover named by a meta element.</summary>
    public static TestEpub Clean2() => Clean3()
        .Remove("OEBPS/nav.xhtml")
        .Set("OEBPS/content.opf", """
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="id">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
                <dc:title>Lantern</dc:title>
                <dc:creator opf:role="aut">Ada Quill</dc:creator>
                <dc:language>en-GB</dc:language>
                <dc:identifier id="id" opf:scheme="ISBN">978-0-441-01359-3</dc:identifier>
                <meta name="cover" content="cover"/>
              </metadata>
              <manifest>
                <item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/>
                <item id="ch1" href="text/ch1.xhtml" media-type="application/xhtml+xml"/>
                <item id="ch2" href="text/ch%202.xhtml" media-type="application/xhtml+xml"/>
                <item id="css" href="styles/book.css" media-type="text/css"/>
                <item id="cover" href="images/cover.jpg" media-type="image/jpeg"/>
              </manifest>
              <spine toc="ncx">
                <itemref idref="ch1"/>
                <itemref idref="ch2"/>
              </spine>
            </package>
            """)
        .Set("OEBPS/toc.ncx", """
            <?xml version="1.0" encoding="utf-8"?>
            <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
              <navMap>
                <navPoint id="p1" playOrder="1"><navLabel><text>Opening</text></navLabel><content src="text/ch1.xhtml"/></navPoint>
                <navPoint id="p2" playOrder="2"><navLabel><text>Closing</text></navLabel><content src="text/ch%202.xhtml"/></navPoint>
              </navMap>
            </ncx>
            """);

    /// <summary>Adds an entry, or replaces the one of that name in its place.</summary>
    public TestEpub Set(string name, string content) => Set(name, Encoding.UTF8.GetBytes(content));

    public TestEpub Set(string name, byte[] bytes, bool stored = false)
    {
        var index = _entries.FindIndex(e => e.Name == name);
        if (index >= 0)
        {
            _entries[index] = (name, bytes, stored);
        }
        else
        {
            _entries.Add((name, bytes, stored));
        }

        return this;
    }

    public TestEpub Stored(string name, string content) => Set(name, Encoding.UTF8.GetBytes(content), stored: true);

    public TestEpub Remove(string name)
    {
        _entries.RemoveAll(e => e.Name == name);
        return this;
    }

    /// <summary>Changes text in an entry; the text must be there.</summary>
    public TestEpub Replace(string name, string old, string replacement)
    {
        var (_, bytes, stored) = _entries.Single(e => e.Name == name);
        var text = Encoding.UTF8.GetString(bytes);
        if (!text.Contains(old, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"'{old}' isn't in {name}");
        }

        return Set(name, Encoding.UTF8.GetBytes(text.Replace(old, replacement, StringComparison.Ordinal)), stored);
    }

    /// <summary>Moves an entry to the end of the zip.</summary>
    public TestEpub MoveToEnd(string name)
    {
        var entry = _entries.Single(e => e.Name == name);
        _entries.Remove(entry);
        _entries.Add(entry);
        return this;
    }

    public MemoryStream Zip()
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes, stored) in _entries)
            {
                using var target = zip.CreateEntry(name, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
                target.Write(bytes);
            }
        }

        stream.Position = 0;
        return stream;
    }

    public byte[] Bytes() => Zip().ToArray();
}
