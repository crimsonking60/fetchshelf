using Fetchshelf.Core.Audio;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Opds;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Web.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Books;

/// <summary>One book of the Books page: its own page, and the body of the dialog the Books page opens.</summary>
public class DetailModel(
    BookCatalogCache catalogCache,
    FetchshelfSettings settings,
    Fetchshelf.Clients.Mam.MamClientOptions mamOptions,
    ShelfStore shelfStore,
    ReadStatusStore readStatusStore,
    AudioQualityReader audioQualityReader,
    LibraryWriteGate libraryWriteGate,
    Fetchshelf.Data.FetchshelfDbContext dbContext,
    ILogger<DetailModel> logger)
    : PageModel
{
    /// <summary>Why the cover just uploaded wasn't saved, such as a file that isn't an image.</summary>
    public string? CoverError { get; private set; }

    /// <summary>Set on the book's page after a cover was saved.</summary>
    [TempData]
    public string? CoverSaved { get; set; }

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

    /// <summary>"Open on MAM", for a book with a MAM id.</summary>
    public string? MamLink => Book?.MamId is { } mamId ? Duplicates.DuplicateViewModel.MamTorrentLink(mamOptions.BaseUrl, mamId) : null;

    /// <summary>
    /// The book's genres, each with the Books page's filter it leads to: those that are MAM's main category or one of its
    /// genres, with `genres = true`. The rest have no filter.
    /// </summary>
    public IReadOnlyList<(string Name, string? Fiction, string? Genre)> GenreLinks
    {
        get
        {
            if (Book is not { } book)
            {
                return [];
            }

            var genres = settings.Genres
                ? book.GenreCategories.ToLookup(GenreLabels.Label, GenreFilters.ValueOf, StringComparer.OrdinalIgnoreCase)
                : null;
            var fiction = settings.Genres ? book.FictionCategory : null;
            return book.Genres
                .Select(name => fiction is { } main && name == GenreLabels.FictionLabel(main)
                    ? (name, main.ToString(), (string?)null)
                    : (name, (string?)null, genres?[name].FirstOrDefault()))
                .ToList();
        }
    }

    /// <summary>"Open on Hardcover", for a book a lookup found at Hardcover.</summary>
    public string? HardcoverLink { get; private set; }

    public bool InDialog { get; private set; }

    /// <summary>The quality of each audio file, in the book's order; filled by <see cref="OnGetQualityAsync"/> only.</summary>
    public IReadOnlyList<AudioQuality?> AudioFileQualities { get; private set; } = [];

    /// <summary>The audio files' quality together; null when none could be read.</summary>
    public BookAudioQuality? AudioQuality { get; private set; }

    /// <summary>Whether the book's series and authors get Follow buttons: with `[follow]`.</summary>
    public bool ShowsFollow => settings.Follow is not null;

    /// <summary>Everything followed, for the Follow buttons; empty without `[follow]`.</summary>
    public IReadOnlyDictionary<(Fetchshelf.Data.Entities.FollowKind, string), Following.FollowState> Followed { get; private set; } =
        new Dictionary<(Fetchshelf.Data.Entities.FollowKind, string), Following.FollowState>();

    /// <summary>The book's authors, with the keys they are followed by.</summary>
    public IReadOnlyList<Torrents.NameLink> FollowAuthors => Book is null
        ? []
        : Book.Authors.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => new Torrents.NameLink(name.Trim(), PersonNameKey.Of(name))).ToList();

    /// <summary>The book's series, each once, with the keys they are followed by.</summary>
    public IReadOnlyList<Torrents.NameLink> FollowSeries => Book is null
        ? []
        : Book.Series.Where(series => !string.IsNullOrWhiteSpace(series.Name))
            .Select(series => new Torrents.NameLink(series.Name.Trim(), SeriesNameKey.Of(series.Name)))
            .DistinctBy(link => link.Key)
            .ToList();

    /// <summary>
    /// Where following one comes back to: in the Books page's dialog, the page that opened it (htmx names it), so its
    /// filters stay; else the book's own page.
    /// </summary>
    public string FollowReturnUrl =>
        InDialog && Uri.TryCreate(Request.Headers["HX-Current-URL"].ToString(), UriKind.Absolute, out var opener)
            && string.Equals(opener.Authority, Request.Host.Value, StringComparison.OrdinalIgnoreCase)
            ? opener.PathAndQuery
            : Url.Page("/Books/Detail", new { id = Book?.Id }) ?? "/books";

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

    /// <summary>
    /// <b>Upload cover</b>: writes the image as <c>cover.jpg</c> (or <c>.png</c>, <c>.webp</c>) in the book's own folder,
    /// where the Books page, the OPDS catalog and Audiobookshelf find it, and comes back to the book's page. Not for a
    /// book in a series-layout library, whose folder its series' books share.
    /// </summary>
    public async Task<IActionResult> OnPostCoverAsync(string id, IFormFile? cover, CancellationToken cancellationToken)
    {
        if (!await LoadAsync(id, cancellationToken))
        {
            return NotFound();
        }

        var book = Book!;
        if (!book.HasOwnFolder)
        {
            CoverError = "This book's library keeps a series' books in one folder, so a cover there would be every book's. A cover can only come from inside the book's file.";
            return Page();
        }

        if (cover is null || cover.Length == 0)
        {
            CoverError = "Choose an image to upload.";
            return Page();
        }

        if (cover.Length > BookCoverExtractor.MaxCoverBytes)
        {
            CoverError = $"The image is {Size(cover.Length)}; a cover may be at most {Size(BookCoverExtractor.MaxCoverBytes)}.";
            return Page();
        }

        using var memory = new MemoryStream();
        await cover.CopyToAsync(memory, cancellationToken);
        var bytes = memory.ToArray();
        if (FolderCover.ExtensionFor(bytes) is null)
        {
            CoverError = "The file isn't a JPEG, PNG or WebP image.";
            return Page();
        }

        using (var gate = libraryWriteGate.TryAcquire())
        {
            if (gate is null)
            {
                CoverError = "The Link or Clean job, or a bulk action, is working on the library's files. Try again in a moment.";
                return Page();
            }

            try
            {
                var path = FolderCover.Write(book.Folder, bytes);
                logger.LogInformation("Cover uploaded for {Title}: {Path}", book.Title, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Could not write the uploaded cover of {Title} into {Folder}: {Error}", book.Title, book.Folder, ex.Message);
                CoverError = $"The cover couldn't be written into the book's folder: {ex.Message}";
                return Page();
            }
        }

        CoverSaved = "The cover was saved in the book's folder.";
        return RedirectToPage(new { id });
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
        AbsLink = book.AbsId is not null && settings.Audiobookshelf is { } abs
            ? abs.ItemLink(book.AbsId)
            : null;
        HardcoverLink = await dbContext.BookLookups
            .Where(lookup => lookup.TorrentId == book.Id && lookup.Source == BookLookup.Hardcover)
            .Select(lookup => lookup.Url)
            .FirstOrDefaultAsync(cancellationToken);
        await LoadShelvesAsync(cancellationToken);
        IsRead = settings.ReadStatus && await readStatusStore.IsReadAsync(book.Id, cancellationToken);
        if (ShowsFollow)
        {
            Followed = await Following.FollowButtonsViewModel.LoadFollowedAsync(dbContext, cancellationToken);
        }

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
