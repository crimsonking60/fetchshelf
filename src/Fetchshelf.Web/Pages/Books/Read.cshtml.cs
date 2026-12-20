using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Web.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Fetchshelf.Web.Pages.Books;

/// <summary>
/// A book's epub, one chapter at a time, under a check of the file. For spot checks: there is no pagination, reading
/// position or bookmarks. The check runs on every showing and isn't stored.
/// </summary>
public class ReadModel(BookCatalogCache catalogCache, ILogger<ReadModel> logger) : PageModel
{
    public CatalogBook Book { get; private set; } = null!;

    /// <summary>The epub's place among the book's ebook files.</summary>
    public int Index { get; private set; }

    public CatalogFile EpubFile { get; private set; } = null!;

    public EpubReport Report { get; private set; } = null!;

    /// <summary>The chapter shown, from 1.</summary>
    public int Chapter { get; private set; }

    /// <summary>The reading order, as the reader offers it.</summary>
    public IReadOnlyList<EpubSpineItem> Chapters => Report.Package?.Spine.Where(s => s.Item is not null).ToList() ?? [];

    /// <summary>The address of each chapter inside the epub, in order.</summary>
    public IReadOnlyList<string> ChapterHrefs => Chapters.Select(s => EpubContent.Href(Book, Index, s.Item!.Path)).ToList();

    /// <summary>Whether the check opens by itself: when it found more than notes.</summary>
    public bool CheckOpen => Report.Worst is EpubSeverity.Error or EpubSeverity.Warning;

    public async Task<IActionResult> OnGetAsync(string id, int index, int? chapter, CancellationToken cancellationToken)
    {
        if ((await catalogCache.GetAsync(cancellationToken)).Find(id) is not { } book || index < 0 || index >= book.EbookFiles.Count
            || !EpubContent.IsEpub(book.EbookFiles[index].Extension) || BookFiles.FullPath(book, book.EbookFiles[index]) is not { } path)
        {
            return NotFound();
        }

        Book = book;
        Index = index;
        EpubFile = book.EbookFiles[index];
        var facts = new EpubBookFacts(book.Title, book.Authors, book.Language);
        try
        {
            Report = await Task.Run(
                () =>
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920);
                    return EpubInspector.Inspect(stream, facts);
                },
                cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Reading {Path} for the reader failed: {Error}", path, ex.Message);
            Report = new EpubReport(
                [new EpubFinding(EpubSeverity.Error, EpubArea.Structure, $"The file can't be read: {ex.Message}")], null, [], 0, 0, 0);
        }

        Chapter = Math.Clamp(chapter ?? 1, 1, Math.Max(Chapters.Count, 1));
        return Page();
    }

    /// <summary>A severity as the check names it.</summary>
    public static string SeverityName(EpubSeverity severity) => severity switch
    {
        EpubSeverity.Error => "Error",
        EpubSeverity.Warning => "Warning",
        _ => "Note",
    };

    /// <summary>The check's findings counted, such as "1 warning, 4 notes", or "nothing found".</summary>
    public string FindingsSummary()
    {
        var parts = new[] { EpubSeverity.Error, EpubSeverity.Warning, EpubSeverity.Note }
            .Select(severity => (severity, count: Report.Findings.Count(f => f.Severity == severity)))
            .Where(c => c.count > 0)
            .Select(c => $"{c.count} {SeverityName(c.severity).ToLowerInvariant()}{(c.count == 1 ? "" : "s")}")
            .ToList();
        return parts.Count == 0 ? "nothing found" : string.Join(", ", parts);
    }
}
