using Fetchshelf.Core.Catalog;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Catalog;

/// <summary>
/// A shelf as the pages show it: its details and its items, with the replacements of the books on it; for a magic shelf,
/// its rules instead, or why they couldn't be read.
/// </summary>
/// <param name="InAudiobookshelf">Whether the Audiobookshelf job keeps it as a collection there.</param>
public sealed record ShelfData(
    int Id, string Name, string? Sort, int Position, IReadOnlyList<ShelfItem> Items,
    string Kind = ShelfKind.Manual, ShelfRuleGroup? Rules = null, string? RulesError = null, bool InAudiobookshelf = false)
{
    /// <summary>Whether the shelf's books are chosen by its rules, rather than put on it.</summary>
    public bool IsMagic => Kind == ShelfKind.Magic;
}

/// <summary>Every shelf, in their order, with what <see cref="ShelfResolver"/> needs to resolve their books.</summary>
/// <param name="Now">When the shelves were read: the time a magic shelf's rules count back from.</param>
/// <param name="KnownLibraries">The configured libraries' names, to find a rule naming one that is gone; null to not check.</param>
/// <param name="KnownLists">The configured lists' ids, to find a rule naming one that is gone; null to not check.</param>
public sealed record ShelvesData(
    IReadOnlyList<ShelfData> Shelves, IReadOnlyDictionary<string, string> ReplacedBy, DateTimeOffset? Now = null, IReadOnlySet<string>? KnownLibraries = null,
    IReadOnlySet<string>? KnownLists = null)
{
    public static readonly ShelvesData None = new([], new Dictionary<string, string>());

    /// <summary>The last catalog's context, kept as one reference so requests sharing <see cref="None"/> can't tear it.</summary>
    private CachedContext? _context;

    private sealed record CachedContext(BookCatalog Catalog, ShelfRuleContext Context);

    public ShelfData? Find(int id) => Shelves.FirstOrDefault(shelf => shelf.Id == id);

    /// <summary>The shelves books are put on by hand: the ones to choose from when putting books on one.</summary>
    public IReadOnlyList<ShelfData> Manual => Shelves.Where(shelf => !shelf.IsMagic).ToList();

    /// <summary>
    /// A shelf's books in the catalog: the latest put on first, or for a magic shelf those its rules match, the newest
    /// added first (none when its rules couldn't be read).
    /// </summary>
    public IReadOnlyList<CatalogBook> BooksOf(ShelfData shelf, BookCatalog catalog) =>
        !shelf.IsMagic ? ShelfResolver.Resolve(catalog, shelf.Items, ReplacedBy)
        : shelf.Rules is { } rules ? ShelfRuleEvaluator.Select(catalog.Recent(), rules, ContextFor(catalog))
        : [];

    /// <summary>The books of <paramref name="catalog"/> these rules match, as a magic shelf with them would have them.</summary>
    public IReadOnlyList<CatalogBook> Matching(ShelfRuleGroup rules, BookCatalog catalog) => ShelfRuleEvaluator.Select(catalog.Recent(), rules, ContextFor(catalog));

    /// <summary>What a magic shelf's rules are tested against in <paramref name="catalog"/>: the plain shelves' books in it, and its libraries.</summary>
    public ShelfRuleContext ContextFor(BookCatalog catalog)
    {
        if (_context is { } cached && ReferenceEquals(cached.Catalog, catalog))
        {
            return cached.Context;
        }

        var names = catalog.Libraries.ToDictionary(library => library.Index, library => library.Name);
        var context = new ShelfRuleContext(
            Now ?? DateTimeOffset.UtcNow,
            index => names.GetValueOrDefault(index),
            Manual.ToDictionary(
                shelf => shelf.Id,
                shelf => (IReadOnlySet<string>)ShelfResolver.Resolve(catalog, shelf.Items, ReplacedBy).Select(book => book.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)),
            KnownLibraries,
            catalog.Lists.ToDictionary(
                list => list.Id,
                list => (IReadOnlySet<string>)list.Books.Select(book => book.BookId).ToHashSet(StringComparer.OrdinalIgnoreCase),
                StringComparer.Ordinal),
            KnownLists,
            ShelfRuleContext.GapsIn(catalog.Books));
        _context = new CachedContext(catalog, context);
        return context;
    }

    /// <summary>Why a magic shelf's rules match fewer books than they say: each rule that matches none, and why.</summary>
    public IReadOnlyList<string> ProblemsOf(ShelfData shelf, BookCatalog catalog) =>
        !shelf.IsMagic ? []
        : shelf.Rules is { } rules ? ShelfRuleEvaluator.Problems(rules, ContextFor(catalog)).Select(problem => problem.Problem).Distinct().ToList()
        : [$"Its rules couldn't be read: {shelf.RulesError}"];
}

/// <summary>Why a shelf couldn't be made or renamed.</summary>
public sealed class ShelfNameException(string message) : Exception(message);

/// <summary>
/// The shelves in the database, read per request (they are small, and change with every click) and changed from the
/// Books page: made, renamed, sorted and deleted, and books put on and taken off.
/// </summary>
/// <param name="libraryNames">The configured libraries' names, to find a magic shelf's rule naming one that is gone.</param>
/// <param name="listIds">The configured lists' ids, likewise.</param>
public sealed class ShelfStore(
    FetchshelfDbContext dbContext, TimeProvider? timeProvider = null, IReadOnlyList<string>? libraryNames = null, IReadOnlyList<string>? listIds = null)
{
    /// <summary>The longest name a shelf may have.</summary>
    public const int MaxNameLength = 100;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>Every shelf with its items, and where the books on them were replaced by better copies.</summary>
    public async Task<ShelvesData> ReadAsync(CancellationToken cancellationToken = default)
    {
        var shelves = await dbContext.Shelves.AsNoTracking().ToListAsync(cancellationToken);
        if (shelves.Count == 0)
        {
            return ShelvesData.None;
        }

        var known = libraryNames?.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var items = (await dbContext.ShelfItems.AsNoTracking().ToListAsync(cancellationToken)).ToLookup(item => item.ShelfId);
        var replacedBy = await ReplacementsAsync(items.SelectMany(group => group).Select(item => item.TorrentId).Distinct().ToList(), cancellationToken);
        return new ShelvesData(
            shelves.OrderBy(s => s.Position).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .Select(s => ToData(s, items[s.Id].Select(i => new ShelfItem(i.TorrentId, i.AddedAt)).ToList()))
                .ToList(),
            replacedBy,
            _time.GetUtcNow(),
            known,
            listIds?.ToHashSet(StringComparer.Ordinal));
    }

    private static ShelfData ToData(ShelfEntity shelf, List<ShelfItem> items)
    {
        if (shelf.Kind != ShelfKind.Magic)
        {
            return new ShelfData(shelf.Id, shelf.Name, shelf.Sort, shelf.Position, items, InAudiobookshelf: shelf.InAudiobookshelf);
        }

        try
        {
            return new ShelfData(
                shelf.Id, shelf.Name, shelf.Sort, shelf.Position, [], ShelfKind.Magic, ShelfRulesJson.Read(shelf.RulesJson ?? "{}"),
                InAudiobookshelf: shelf.InAudiobookshelf);
        }
        catch (ShelfRuleException ex)
        {
            return new ShelfData(shelf.Id, shelf.Name, shelf.Sort, shelf.Position, [], ShelfKind.Magic, RulesError: ex.Message, InAudiobookshelf: shelf.InAudiobookshelf);
        }
    }

    /// <summary>The replacement chains from these records, as far as <see cref="ShelfResolver.MaxReplacements"/> steps.</summary>
    private async Task<Dictionary<string, string>> ReplacementsAsync(List<string> ids, CancellationToken cancellationToken)
    {
        var replacedBy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var toRead = ids;
        for (var step = 0; step < ShelfResolver.MaxReplacements && toRead.Count > 0; step++)
        {
            var next = await dbContext.Torrents.AsNoTracking()
                .Where(t => toRead.Contains(t.Id) && t.ReplacedWithTorrentId != null)
                .Select(t => new { t.Id, t.ReplacedWithTorrentId })
                .ToListAsync(cancellationToken);
            foreach (var torrent in next)
            {
                replacedBy[torrent.Id] = torrent.ReplacedWithTorrentId!;
            }

            toRead = next.Select(t => t.ReplacedWithTorrentId!).Where(id => !replacedBy.ContainsKey(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        return replacedBy;
    }

    /// <summary>Makes a shelf, last in the order. Throws <see cref="ShelfNameException"/> for an empty, too long or taken name.</summary>
    public async Task<ShelfEntity> CreateAsync(string name, CancellationToken cancellationToken = default)
    {
        name = await CheckNameAsync(name, null, cancellationToken);
        var now = _time.GetUtcNow();
        var position = await dbContext.Shelves.Select(s => (int?)s.Position).MaxAsync(cancellationToken) ?? 0;
        var shelf = new ShelfEntity { Name = name, Position = position + 1, CreatedAt = now, UpdatedAt = now };
        dbContext.Shelves.Add(shelf);
        await dbContext.SaveChangesAsync(cancellationToken);
        return shelf;
    }

    /// <summary>Makes a magic shelf with these rules, last in the order. Throws <see cref="ShelfNameException"/> as <see cref="CreateAsync"/> does.</summary>
    public async Task<ShelfEntity> CreateMagicAsync(string name, ShelfRuleGroup rules, CancellationToken cancellationToken = default)
    {
        name = await CheckNameAsync(name, null, cancellationToken);
        var now = _time.GetUtcNow();
        var position = await dbContext.Shelves.Select(s => (int?)s.Position).MaxAsync(cancellationToken) ?? 0;
        var shelf = new ShelfEntity
        {
            Name = name,
            Kind = ShelfKind.Magic,
            RulesJson = ShelfRulesJson.Write(rules),
            Position = position + 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        dbContext.Shelves.Add(shelf);
        await dbContext.SaveChangesAsync(cancellationToken);
        return shelf;
    }

    /// <summary>
    /// Gives a magic shelf a name and rules; false when it is gone or isn't a magic shelf. Throws
    /// <see cref="ShelfNameException"/> as <see cref="CreateAsync"/> does.
    /// </summary>
    public async Task<bool> SaveMagicAsync(int id, string name, ShelfRuleGroup rules, CancellationToken cancellationToken = default)
    {
        var shelf = await dbContext.Shelves.FirstOrDefaultAsync(s => s.Id == id && s.Kind == ShelfKind.Magic, cancellationToken);
        if (shelf is null)
        {
            return false;
        }

        (shelf.Name, shelf.RulesJson, shelf.UpdatedAt) = (await CheckNameAsync(name, id, cancellationToken), ShelfRulesJson.Write(rules), _time.GetUtcNow());
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Renames a shelf; false when it is gone. Throws <see cref="ShelfNameException"/> as <see cref="CreateAsync"/> does.</summary>
    public async Task<bool> RenameAsync(int id, string name, CancellationToken cancellationToken = default)
    {
        var shelf = await dbContext.Shelves.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (shelf is null)
        {
            return false;
        }

        (shelf.Name, shelf.UpdatedAt) = (await CheckNameAsync(name, id, cancellationToken), _time.GetUtcNow());
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Sets how a shelf's books are ordered: a <see cref="ShelfSorts"/> value, or empty for the shelf's own order (the
    /// newest put on first, or on a magic shelf the newest added).
    /// </summary>
    public async Task<bool> SetSortAsync(int id, string? sort, CancellationToken cancellationToken = default)
    {
        var shelf = await dbContext.Shelves.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (shelf is null)
        {
            return false;
        }

        (shelf.Sort, shelf.UpdatedAt) = (ShelfSorts.IsKnown(sort) ? sort : null, _time.GetUtcNow());
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Sets whether the Audiobookshelf job keeps the shelf as a collection there; turned off, its next run deletes the
    /// collections it made. False when the shelf is gone.
    /// </summary>
    public async Task<bool> SetInAudiobookshelfAsync(int id, bool inAudiobookshelf, CancellationToken cancellationToken = default)
    {
        var shelf = await dbContext.Shelves.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (shelf is null)
        {
            return false;
        }

        (shelf.InAudiobookshelf, shelf.UpdatedAt) = (inAudiobookshelf, _time.GetUtcNow());
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Deletes a shelf, and with it what is on it; the books themselves are untouched.</summary>
    public Task<int> DeleteAsync(int id, CancellationToken cancellationToken = default) =>
        dbContext.Shelves.Where(s => s.Id == id).ExecuteDeleteAsync(cancellationToken);

    /// <summary>
    /// Puts the books (their records' ids) on a shelf; those on it already keep when they were put there. Returns how many
    /// were put on; records that are gone are left out, and nothing is put on a magic shelf.
    /// </summary>
    public async Task<int> PutAsync(int shelfId, IReadOnlyCollection<string> torrentIds, CancellationToken cancellationToken = default)
    {
        if (!await dbContext.Shelves.AnyAsync(s => s.Id == shelfId && s.Kind != ShelfKind.Magic, cancellationToken))
        {
            return 0;
        }

        var on = (await dbContext.ShelfItems.Where(i => i.ShelfId == shelfId).Select(i => i.TorrentId).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = torrentIds.Where(id => !on.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var known = await dbContext.Torrents.Where(t => wanted.Contains(t.Id)).Select(t => t.Id).ToListAsync(cancellationToken);
        var now = _time.GetUtcNow();
        dbContext.ShelfItems.AddRange(known.Select(id => new ShelfItemEntity { ShelfId = shelfId, TorrentId = id, AddedAt = now }));
        await dbContext.SaveChangesAsync(cancellationToken);
        return known.Count;
    }

    /// <summary>Takes a book off a shelf: the record put there, or the copy it was replaced by, which the shelf shows.</summary>
    public async Task TakeOffAsync(int shelfId, string torrentId, CancellationToken cancellationToken = default)
    {
        var data = await ReadAsync(cancellationToken);
        var ids = data.Find(shelfId)?.Items
            .Where(item => Resolves(item.TorrentId, data.ReplacedBy, torrentId))
            .Select(item => item.TorrentId)
            .ToList() ?? [];
        await dbContext.ShelfItems.Where(i => i.ShelfId == shelfId && ids.Contains(i.TorrentId)).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// Puts a book (the record shown) on exactly these shelves: on those ticked it isn't on yet, off those it is on and
    /// aren't ticked. Shelves that are gone, and magic shelves, are left out.
    /// </summary>
    public async Task SetShelvesAsync(string torrentId, IReadOnlySet<int> shelfIds, CancellationToken cancellationToken = default)
    {
        var data = await ReadAsync(cancellationToken);
        var on = ShelvesOf(data, torrentId);
        foreach (var shelf in data.Manual)
        {
            if (shelfIds.Contains(shelf.Id) && !on.Contains(shelf.Id))
            {
                await PutAsync(shelf.Id, [torrentId], cancellationToken);
            }
            else if (!shelfIds.Contains(shelf.Id) && on.Contains(shelf.Id))
            {
                await TakeOffAsync(shelf.Id, torrentId, cancellationToken);
            }
        }
    }

    /// <summary>The shelves a book is on, by the record shown: put there itself, or as a copy it replaced.</summary>
    public static IReadOnlySet<int> ShelvesOf(ShelvesData data, string torrentId) =>
        data.Shelves.Where(shelf => shelf.Items.Any(item => Resolves(item.TorrentId, data.ReplacedBy, torrentId))).Select(shelf => shelf.Id).ToHashSet();

    private static bool Resolves(string putOn, IReadOnlyDictionary<string, string> replacedBy, string shown)
    {
        var id = putOn;
        for (var step = 0; step <= ShelfResolver.MaxReplacements; step++)
        {
            if (string.Equals(id, shown, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!replacedBy.TryGetValue(id, out var better))
            {
                return false;
            }

            id = better;
        }

        return false;
    }

    private async Task<string> CheckNameAsync(string? name, int? id, CancellationToken cancellationToken)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ShelfNameException("Give the shelf a name.");
        }

        if (trimmed.Length > MaxNameLength)
        {
            throw new ShelfNameException($"A shelf's name can be at most {MaxNameLength} characters.");
        }

        var lower = trimmed.ToLowerInvariant();
        if (await dbContext.Shelves.AnyAsync(s => s.Id != id && s.Name.ToLower() == lower, cancellationToken))
        {
            throw new ShelfNameException($"There is a shelf called {trimmed} already.");
        }

        return trimmed;
    }
}

/// <summary>
/// How a shelf's books can be ordered: its own order (the latest put on first; on a magic shelf the newest added), or
/// one of the Books page's sorts.
/// </summary>
public static class ShelfSorts
{
    public static readonly IReadOnlyList<(string Value, string Label)> Options =
    [
        ("", "Added to the shelf"),
        (CatalogSort.Title, "Title"),
        (CatalogSort.Author, "Author"),
        (CatalogSort.Series, "Series order"),
        (CatalogSort.Recent, "Recently added to the library"),
        (CatalogSort.Published, "First published"),
    ];

    /// <summary>A magic shelf's: its books aren't put on it, so its own order is the newest added.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> MagicOptions =
    [
        ("", "Recently added to the library"),
        .. Options.Where(option => option.Value is not ("" or CatalogSort.Recent)),
    ];

    public static IReadOnlyList<(string Value, string Label)> OptionsFor(ShelfData shelf) => shelf.IsMagic ? MagicOptions : Options;

    public static bool IsKnown(string? sort) => !string.IsNullOrEmpty(sort) && Options.Any(option => option.Value == sort);

    public static string LabelOf(string? sort, bool magic = false)
    {
        var options = magic ? MagicOptions : Options;
        return options.FirstOrDefault(option => option.Value == (sort ?? string.Empty)).Label ?? options[0].Label;
    }
}
