using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Fetchshelf.Core.Metadata;

/// <summary>
/// Finding an epub's package document (OPF) and the files it names, shared by the metadata reader, the cover extractor
/// and <see cref="EpubPackage"/>. XML is read without DTDs and without fetching anything.
/// </summary>
public static partial class EpubZip
{
    public static readonly XNamespace Container = "urn:oasis:names:tc:opendocument:xmlns:container";
    public static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    public static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";

    /// <summary>The settings every epub XML file is read with: a DTD is neither read nor fetched.</summary>
    public static XmlReaderSettings ReaderSettings => new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };

    /// <summary>The OPF's entry name, from <c>META-INF/container.xml</c>; null when there is none.</summary>
    /// <exception cref="XmlException">The container isn't well-formed XML.</exception>
    public static string? OpfPath(ZipArchive zip)
    {
        if (zip.GetEntry("META-INF/container.xml") is not { } containerEntry)
        {
            return null;
        }

        using var stream = containerEntry.Open();
        return Load(stream).Descendants(Container + "rootfile")
            .Select(r => (string?)r.Attribute("full-path"))
            .FirstOrDefault(p => !string.IsNullOrEmpty(p));
    }

    /// <summary>The package document, or null when the container or the OPF it names is missing.</summary>
    /// <exception cref="XmlException">The container or the OPF isn't well-formed XML.</exception>
    public static (string Path, XDocument Package)? ReadPackage(ZipArchive zip)
    {
        if (OpfPath(zip) is not { } opfPath || zip.GetEntry(opfPath) is not { } opfEntry)
        {
            return null;
        }

        using var stream = opfEntry.Open();
        return (opfPath, Load(stream));
    }

    /// <summary>
    /// An epub XML file. One that fails is read again as <see cref="Tolerant"/> makes it, as browsers and e-readers read
    /// it: with HTML's named entities, and as XML 1.0 when it says 1.1.
    /// </summary>
    /// <exception cref="XmlException">The file isn't well-formed even so.</exception>
    public static XDocument Load(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        try
        {
            using var reader = XmlReader.Create(buffer, ReaderSettings);
            return XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException)
        {
            buffer.Position = 0;
            using var text = new StreamReader(buffer, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var reader = XmlReader.Create(new StringReader(Tolerant(text.ReadToEnd())), ReaderSettings);
            return XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
    }

    /// <summary>
    /// Epub XML as a strict XML 1.0 parser takes it: HTML's named entities, such as <c>&amp;nbsp;</c>, which browsers
    /// know from the XHTML DOCTYPE, become character references, and an XML 1.1 declaration says 1.0.
    /// </summary>
    public static string Tolerant(string xml)
    {
        var text = XmlOneOne().Replace(xml, "${start}1.0", 1);
        return NamedEntity().Replace(text, match =>
        {
            if (match.Groups[1].Value is "amp" or "lt" or "gt" or "quot" or "apos")
            {
                return match.Value;
            }

            var decoded = System.Net.WebUtility.HtmlDecode(match.Value);
            return decoded == match.Value ? match.Value : string.Concat(decoded.EnumerateRunes().Select(rune => $"&#{rune.Value};"));
        });
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"&([A-Za-z][A-Za-z0-9]{1,31});")]
    private static partial System.Text.RegularExpressions.Regex NamedEntity();

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<start>\uFEFF?\s*<\?xml\s+version\s*=\s*[""'])1\.1(?=[""'])")]
    private static partial System.Text.RegularExpressions.Regex XmlOneOne();

    /// <summary>The folder of an entry name, "" at the zip's top.</summary>
    public static string FolderOf(string entryName) =>
        entryName.LastIndexOf('/') is var slash and >= 0 ? entryName[..slash] : string.Empty;

    /// <summary>
    /// An address inside the epub, relative to <paramref name="folder"/>, perhaps percent-encoded and with a fragment, as
    /// a zip entry name; null for an address elsewhere (with a scheme, or starting with <c>//</c>) or an empty one.
    /// </summary>
    public static string? Resolve(string folder, string href)
    {
        var address = href.Split('#')[0].Trim();
        if (address.Length == 0 || address.StartsWith("//", StringComparison.Ordinal) || HasScheme(address))
        {
            return null;
        }

        var path = Uri.UnescapeDataString(address.Split('?')[0]);
        return Normalize(folder.Length == 0 || path.StartsWith('/') ? path : $"{folder}/{path}");
    }

    /// <summary>Whether an address starts with a scheme, such as <c>https:</c> or <c>javascript:</c>.</summary>
    public static bool HasScheme(string address)
    {
        var colon = address.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && char.IsAsciiLetter(address[0])
            && address[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.')
            && address.IndexOf('/', StringComparison.Ordinal) is var slash && (slash < 0 || slash > colon);
    }

    /// <summary>Resolves "." and ".." in a path inside the zip; a ".." at the top is dropped.</summary>
    public static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (part is not ("." or ""))
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }
}
