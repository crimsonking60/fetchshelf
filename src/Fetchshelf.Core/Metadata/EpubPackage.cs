using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Fetchshelf.Core.Metadata;

/// <summary>One file the package lists.</summary>
/// <param name="Path">The address, resolved against the OPF's folder, as a zip entry name.</param>
public sealed record EpubManifestItem(string Id, string Href, string Path, string MediaType, IReadOnlySet<string> Properties)
{
    public bool IsImage => MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One step of the reading order.</summary>
/// <param name="Item">The manifest item; null when the spine names an id the manifest doesn't have.</param>
/// <param name="Name">The chapter's name from the table of contents, or else its file name.</param>
public sealed record EpubSpineItem(string IdRef, EpubManifestItem? Item, bool Linear, string Name);

/// <summary>What the package's metadata says, as written.</summary>
public sealed record EpubPackageMetadata(
    IReadOnlyList<string> Titles,
    IReadOnlyList<string> Creators,
    IReadOnlyList<string> Languages,
    IReadOnlyList<(string Value, string? Scheme)> Identifiers,
    string? Publisher,
    string? Date,
    EpubInfo Info);

/// <summary>
/// An epub's package: its manifest, its reading order (spine) with each chapter's name, and its table of contents, read
/// from <c>META-INF/container.xml</c> and the OPF it names. Built for the Books page's reader and the epub check.
/// </summary>
public sealed class EpubPackage
{
    private static readonly XNamespace Opf = EpubZip.Opf;
    private static readonly XNamespace Dc = EpubZip.Dc;
    private static readonly XNamespace Ncx = "http://www.daisy.org/z3986/2005/ncx/";
    private static readonly XNamespace Ops = "http://www.idpf.org/2007/ops";

    private EpubPackage(string opfPath, XDocument document)
    {
        OpfPath = opfPath;
        Document = document;
    }

    public string OpfPath { get; }

    /// <summary>The OPF as read, for the check's further questions.</summary>
    public XDocument Document { get; }

    /// <summary>The package's <c>version</c>, such as "2.0" or "3.0"; null when it gives none.</summary>
    public string? Version { get; private init; }

    /// <summary>Whether the book is fixed layout (<c>rendition:layout</c> pre-paginated).</summary>
    public bool FixedLayout { get; private init; }

    public IReadOnlyList<EpubManifestItem> Manifest { get; private init; } = [];

    public IReadOnlyList<EpubSpineItem> Spine { get; private init; } = [];

    /// <summary>The table of contents' entry name: the EPUB 3 nav document, else the EPUB 2 NCX; null when there is neither.</summary>
    public string? TocPath { get; private init; }

    /// <summary>The entry names the table of contents points at, in its order, without fragments.</summary>
    public IReadOnlyList<string> TocTargets { get; private init; } = [];

    /// <summary>Why the table of contents couldn't be read, such as a nav document that isn't well-formed; null when it could.</summary>
    public string? TocProblem { get; private init; }

    public EpubPackageMetadata Metadata { get; private init; } = null!;

    /// <summary>The manifest item at the entry name, ignoring case as zips are often made on Windows; null when none.</summary>
    public EpubManifestItem? ItemAt(string path) =>
        Manifest.FirstOrDefault(i => i.Path == path) ?? Manifest.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The package of the epub in <paramref name="zip"/>; null with <paramref name="problem"/> saying why when there is no
    /// container, no OPF, or either isn't well-formed XML.
    /// </summary>
    public static EpubPackage? Read(ZipArchive zip, out string? problem)
    {
        problem = null;
        string? opfPath;
        try
        {
            opfPath = EpubZip.OpfPath(zip);
        }
        catch (XmlException ex)
        {
            problem = $"META-INF/container.xml isn't well-formed XML (line {ex.LineNumber}): the epub can't be opened.";
            return null;
        }

        if (zip.GetEntry("META-INF/container.xml") is null)
        {
            problem = "There is no META-INF/container.xml, which says where the book's package is: the epub can't be opened.";
            return null;
        }

        if (opfPath is null)
        {
            problem = "META-INF/container.xml names no package document: the epub can't be opened.";
            return null;
        }

        if (zip.GetEntry(opfPath) is not { } opfEntry)
        {
            problem = $"The package document {opfPath}, named by META-INF/container.xml, isn't in the zip: the epub can't be opened.";
            return null;
        }

        XDocument document;
        try
        {
            using var stream = opfEntry.Open();
            document = EpubZip.Load(stream);
        }
        catch (XmlException ex)
        {
            problem = $"The package document {opfPath} isn't well-formed XML (line {ex.LineNumber}): the epub can't be opened.";
            return null;
        }

        return From(zip, opfPath, document);
    }

    private static EpubPackage From(ZipArchive zip, string opfPath, XDocument document)
    {
        var folder = EpubZip.FolderOf(opfPath);
        var manifest = document.Descendants(Opf + "manifest").Elements(Opf + "item")
            .Select(item => (Id: (string?)item.Attribute("id") ?? string.Empty, Href: (string?)item.Attribute("href") ?? string.Empty, Item: item))
            .Where(item => item.Href.Length > 0)
            .Select(item => new EpubManifestItem(
                item.Id,
                item.Href,
                EpubZip.Resolve(folder, item.Href) ?? item.Href,
                ((string?)item.Item.Attribute("media-type"))?.Trim() ?? string.Empty,
                (((string?)item.Item.Attribute("properties")) ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)))
            .ToList();
        var byId = manifest.Where(i => i.Id.Length > 0).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());

        var spineElement = document.Descendants(Opf + "spine").FirstOrDefault();
        var metas = document.Descendants(Opf + "meta").ToList();

        // The table of contents: the nav document, else the NCX the spine names, else any NCX.
        var nav = manifest.FirstOrDefault(i => i.Properties.Contains("nav"));
        var ncxId = (string?)spineElement?.Attribute("toc");
        var ncx = (ncxId is not null ? byId.GetValueOrDefault(ncxId) : null)
            ?? manifest.FirstOrDefault(i => i.MediaType.Equals("application/x-dtbncx+xml", StringComparison.OrdinalIgnoreCase));
        var toc = new List<(string Path, string Name)>();
        string? tocPath = null;
        string? tocProblem = null;
        foreach (var candidate in new[] { nav, ncx })
        {
            if (candidate is null || zip.GetEntry(candidate.Path) is not { } entry)
            {
                continue;
            }

            tocPath = candidate.Path;
            try
            {
                using var stream = entry.Open();
                var tocDocument = EpubZip.Load(stream);
                toc = candidate == nav ? NavEntries(tocDocument, EpubZip.FolderOf(candidate.Path)) : NcxEntries(tocDocument, EpubZip.FolderOf(candidate.Path));
                tocProblem = null;
                break;
            }
            catch (XmlException ex)
            {
                tocProblem = $"The table of contents {candidate.Path} isn't well-formed XML (line {ex.LineNumber}).";
            }
        }

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, name) in toc)
        {
            if (name.Length > 0)
            {
                names.TryAdd(path, name);
            }
        }

        var spine = (spineElement?.Elements(Opf + "itemref") ?? [])
            .Select(itemref =>
            {
                var idref = (string?)itemref.Attribute("idref") ?? string.Empty;
                var item = byId.GetValueOrDefault(idref);
                var name = item is null ? idref
                    : names.TryGetValue(item.Path, out var named) ? named
                    : Uri.UnescapeDataString(item.Path[(item.Path.LastIndexOf('/') + 1)..]);
                return new EpubSpineItem(idref, item, (string?)itemref.Attribute("linear") != "no", name);
            })
            .ToList();

        var metadata = document.Descendants(Opf + "metadata").FirstOrDefault();
        IReadOnlyList<string> Texts(XName name) =>
            metadata?.Elements(name).Select(e => e.Value.Trim()).ToList() ?? [];
        string? First(XName name) => metadata?.Elements(name).Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);

        return new EpubPackage(opfPath, document)
        {
            Version = ((string?)document.Root?.Attribute("version"))?.Trim(),
            FixedLayout = metas.Any(m => (string?)m.Attribute("property") == "rendition:layout" && m.Value.Trim() == "pre-paginated"),
            Manifest = manifest,
            Spine = spine,
            TocPath = tocPath,
            TocTargets = toc.Select(t => t.Path).ToList(),
            TocProblem = tocProblem,
            Metadata = new EpubPackageMetadata(
                Texts(Dc + "title"),
                Texts(Dc + "creator"),
                Texts(Dc + "language"),
                metadata?.Elements(Dc + "identifier").Select(e => (e.Value.Trim(), (string?)e.Attribute(Opf + "scheme"))).ToList() ?? [],
                First(Dc + "publisher"),
                First(Dc + "date"),
                EpubMetadataReader.FromPackage(document)),
        };
    }

    /// <summary>The links of an EPUB 3 nav document's <c>toc</c> list (or its first list, when none says toc).</summary>
    private static List<(string Path, string Name)> NavEntries(XDocument nav, string folder)
    {
        var navs = nav.Descendants().Where(e => e.Name.LocalName == "nav").ToList();
        var toc = navs.FirstOrDefault(n => ((string?)n.Attribute(Ops + "type"))?.Split(' ').Contains("toc") == true) ?? navs.FirstOrDefault();
        return (toc?.Descendants().Where(e => e.Name.LocalName == "a") ?? [])
            .Select(a => (Path: (string?)a.Attribute("href") is { } href ? EpubZip.Resolve(folder, href) : null, Name: Squeeze(a.Value)))
            .Where(link => link.Path is not null)
            .Select(link => (link.Path!, link.Name))
            .ToList();
    }

    /// <summary>The points of an EPUB 2 NCX's navigation map, in order.</summary>
    private static List<(string Path, string Name)> NcxEntries(XDocument ncx, string folder) =>
        ncx.Descendants(Ncx + "navPoint")
            .Select(point => (
                Path: (string?)point.Element(Ncx + "content")?.Attribute("src") is { } src ? EpubZip.Resolve(folder, src) : null,
                Name: Squeeze(point.Element(Ncx + "navLabel")?.Element(Ncx + "text")?.Value ?? string.Empty)))
            .Where(point => point.Path is not null)
            .Select(point => (point.Path!, point.Name))
            .ToList();

    private static string Squeeze(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
