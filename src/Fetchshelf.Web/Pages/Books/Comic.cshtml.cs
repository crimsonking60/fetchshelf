using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Opds;
using Fetchshelf.Web.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Fetchshelf.Web.Pages.Books;

/// <summary>
/// A book's comic (cbz or cbr), one page at a time, under a check of the file. For spot checks: there are no two-page
/// spreads, reading position or bookmarks. The check runs on every showing and isn't stored.
/// </summary>
public class ComicModel(BookCatalogCache catalogCache, ComicPages comics, ILogger<ComicModel> logger) : PageModel
{
    public CatalogBook Book { get; private set; } = null!;

    /// <summary>The comic's place among the book's ebook files.</summary>
    public int Index { get; private set; }

    public CatalogFile ComicFile { get; private set; } = null!;

    public ComicReport Report { get; private set; } = null!;

    /// <summary>Whether the file is a RAR archive, which the book's details also offer as a cbz.</summary>
    public bool IsCbr => ComicFile.Extension.Equals("cbr", StringComparison.OrdinalIgnoreCase);

    /// <summary>The page shown, from 1.</summary>
    public int PageNumber { get; private set; }

    /// <summary>The address of each page, in order.</summary>
    public IReadOnlyList<string> PageHrefs => Enumerable.Range(1, Report.Pages.Count).Select(n => ComicPages.PageHref(Book, Index, n)).ToList();

    /// <summary>The check as the page shows it.</summary>
    public BookCheckViewModel Check => new(
        Report.Findings,
        Report.Summary,
        Report.Pages.Count > 0 ? $"{BookCheckRules.Count(Report.Pages.Count, "page", "pages")}, {BookCheckRules.SizeText(Report.Size)} unpacked" : null,
        [BookCheckArea.Structure, BookCheckArea.Pages, BookCheckArea.Metadata, BookCheckArea.Content],
        "Only the pages' images are shown here; nothing else in the archive is opened.");

    /// <param name="p">The page to show, from 1; not "page", which Razor Pages keeps for the page's own name.</param>
    public async Task<IActionResult> OnGetAsync(string id, int index, int? p, CancellationToken cancellationToken)
    {
        if ((await catalogCache.GetAsync(cancellationToken)).Find(id) is not { } book || ComicPages.ComicPath(book, index) is not { } path)
        {
            return NotFound();
        }

        Book = book;
        Index = index;
        ComicFile = book.EbookFiles[index];
        var facts = new ComicBookFacts(book.Title, book.Authors, book.Series.Select(s => (s.Name, s.Entry)).ToList());
        try
        {
            Report = await Task.Run(
                () =>
                {
                    var listing = comics.Listing(path);
                    return ComicInspector.Inspect(listing, (names, maxBytes) => ComicArchive.ReadHeads(path, listing, names, maxBytes), facts);
                },
                cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Reading {Path} for the comic reader failed: {Error}", path, ex.Message);
            Report = new ComicReport(
                [new BookCheckFinding(BookCheckSeverity.Error, BookCheckArea.Structure, $"The file can't be read: {ex.Message}")], [], [], 0, false, false);
        }

        PageNumber = Math.Clamp(p ?? 1, 1, Math.Max(Report.Pages.Count, 1));
        return Page();
    }
}
