using Fetchshelf.Core.Audio;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Fetchshelf.Web.Pages.Books;

/// <summary>One book of the Books page: its own page, and the body of the dialog the Books page opens.</summary>
public class DetailModel(
    BookCatalogCache catalogCache, FetchshelfSettings settings, ShelfStore shelfStore, ReadStatusStore readStatusStore, AudioQualityReader audioQualityReader)
    : PageModel
{
    /// <summary>Every shelf, and whether the book is on it, for its Shelves row.</summary>
    public IReadOnlyList<(int Id, string Name, bool On)> Shelves { get; private set; } = [];

    /// <summary>Why the last change to the book's shelves didn't go through, such as a new shelf's name taken.</summary>
    public string? ShelfError { get; private set; }

    public CatalogBook? Book { get; private set; }

    /// <summary>Whether `read_status` is on, which shows the <b>I have read this</b> box.</summary>
    public bool ReadStatusOn => settings.ReadStatus;

    /// <summary>Whether the book is marked as read.</summary>
    public bool IsRead { get; private set; }

    /// <summary>The lists the book is on, by id and name, in configuration order; empty when it is on none.</summary>
    public IReadOnlyList<(string Id, string Name)> Lists { get; private set; } = [];

    /// <summary>The book's library, as the page names it.</summary>
    public string? LibraryName { get; private set; }

    /// <summary>"Open in Audiobookshelf", for a matched book when `[audiobookshelf]` is configured.</summary>
    public string? AbsLink { get; private set; }

    public bool InDialog { get; private set; }

    /// <summary>The quality of each audio file, in the book's order; filled by <see cref="OnGetQualityAsync"/> only.</summary>
    public IReadOnlyList<AudioQuality?> AudioFileQualities { get; private set; } = [];

    /// <summary>The audio files' quality together; null when none could be read.</summary>
    public BookAudioQuality? AudioQuality { get; private set; }

    public string LanguageName => Book is null ? string.Empty : LanguageNameResolver.DisplayName(Book.Language);

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken cancellationToken) =>
        await LoadAsync(id, cancellationToken) ? Page() : NotFound();

    public async Task<IActionResult> OnGetPartialAsync(string id, CancellationToken cancellationToken)
    {
        InDialog = true;
        return await LoadAsync(id, cancellationToken) ? Partial("_BookDetailPartial", this) : NotFound();
    }

    /// <summary>
    /// The audio files' quality, read from their headers: the line under the Files heading, and each file's note. It
    /// is fetched once the page or dialog shows, as reading a book in many files the first time can take a moment.
    /// </summary>
    public async Task<IActionResult> OnGetQualityAsync(string id, CancellationToken cancellationToken)
    {
        if ((await catalogCache.GetAsync(cancellationToken)).Find(id) is not { } book)
        {
            return NotFound();
        }

        Book = book;
        AudioFileQualities = await Task.Run(
            () => book.AudioFiles
                .Select(file => BookFiles.FullPath(book, file) is { } path ? audioQualityReader.Read(path) : null)
                .ToList(),
            cancellationToken);
        AudioQuality = BookAudioQuality.Of(AudioFileQualities);
        return Partial("_BookAudioQuality", this);
    }

    /// <summary>
    /// The book's Shelves row: puts it on exactly the ticked shelves, and on a new one when <paramref name="newShelf"/> names
    /// one. Answers htmx with the row, saved; else comes back to the book's page.
    /// </summary>
    public async Task<IActionResult> OnPostShelvesAsync(string id, List<int> shelfIds, string? newShelf, CancellationToken cancellationToken)
    {
        var ticked = shelfIds.ToHashSet();
        if (!string.IsNullOrWhiteSpace(newShelf))
        {
            try
            {
                ticked.Add((await shelfStore.CreateAsync(newShelf, cancellationToken)).Id);
            }
            catch (ShelfNameException ex)
            {
                ShelfError = ex.Message;
            }
        }

        if (!await LoadAsync(id, cancellationToken))
        {
            return NotFound();
        }

        await shelfStore.SetShelvesAsync(Book!.Id, ticked, cancellationToken);
        await LoadShelvesAsync(cancellationToken);
        return Request.Headers.ContainsKey("HX-Request") ? Partial("_BookShelves", this) : RedirectToPage(new { id });
    }

    /// <summary>
    /// The <b>I have read this</b> box: marks the book as read, or not. Answers htmx with the box, saved; else comes back to
    /// the book's page.
    /// </summary>
    public async Task<IActionResult> OnPostReadAsync(string id, bool read, CancellationToken cancellationToken)
    {
        if (!settings.ReadStatus || !await LoadAsync(id, cancellationToken))
        {
            return NotFound();
        }

        await readStatusStore.SetAsync(Book!.Id, read, cancellationToken);
        IsRead = read;
        return Request.Headers.ContainsKey("HX-Request") ? Partial("_BookRead", this) : RedirectToPage(new { id });
    }

    private async Task LoadShelvesAsync(CancellationToken cancellationToken)
    {
        var data = await shelfStore.ReadAsync(cancellationToken);
        var on = ShelfStore.ShelvesOf(data, Book!.Id);
        Shelves = data.Manual.Select(shelf => (shelf.Id, shelf.Name, on.Contains(shelf.Id))).ToList();
    }

    private async Task<bool> LoadAsync(string id, CancellationToken cancellationToken)
    {
        var catalog = await catalogCache.GetAsync(cancellationToken);
        if (catalog.Find(id) is not { } book)
        {
            return false;
        }

        Book = book;
        Lists = catalog.Lists
            .Where(list => list.Books.Any(listBook => string.Equals(listBook.BookId, book.Id, StringComparison.OrdinalIgnoreCase)))
            .Select(list => (list.Id, list.Name))
            .ToList();
        LibraryName = catalog.Libraries.FirstOrDefault(library => library.Index == book.LibraryIndex)?.Name;
        AbsLink = book.AbsId is not null && settings.Audiobookshelf?.Url is { } absUrl
            ? $"{absUrl.TrimEnd('/')}/audiobookshelf/item/{book.AbsId}"
            : null;
        await LoadShelvesAsync(cancellationToken);
        IsRead = settings.ReadStatus && await readStatusStore.IsReadAsync(book.Id, cancellationToken);
        return true;
    }

    /// <summary>A file's size as people read it: "812 KB", "1.4 GB".</summary>
    public static string Size(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} bytes"
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{size:0.#} {units[unit]}");
    }
}
