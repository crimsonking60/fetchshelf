using System.Globalization;
using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Catalog;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Fetchshelf.Web.Pages.Shelves;

/// <summary>
/// The rule editor of a magic shelf, new or saved. Server-rendered: the rules are a form of lines, and each change (a
/// rule or group added or removed, a field changed) posts it and gets the editor back, unsaved; a value changed gets
/// the preview back. <b>Save</b> stores the rules.
/// </summary>
public class EditModel(BookCatalogCache catalogCache, FetchshelfSettings settings, ShelfStore shelfStore) : PageModel
{
    /// <summary>The <see cref="Op"/> that saves.</summary>
    public const string Save = "save";

    /// <summary>How many of the matching books the preview names.</summary>
    public const int SampleSize = 10;

    /// <summary>The magic shelf edited; null for a new one.</summary>
    [BindProperty]
    public int? Id { get; set; }

    [BindProperty]
    public string? Name { get; set; }

    /// <summary>The editor's lines, as posted: the top group first.</summary>
    [BindProperty]
    public List<ShelfRuleRow> Rows { get; set; } = [];

    /// <summary>The button pressed: <see cref="Save"/>, or one of <see cref="ShelfRuleOutline"/>'s, <c>name:line</c>.</summary>
    [BindProperty]
    public string? Op { get; set; }

    /// <summary>Why the rules weren't saved.</summary>
    public string? Error { get; private set; }

    /// <summary>Each rule line's problem, by line number: why it matches no book.</summary>
    public IReadOnlyDictionary<int, string> Problems { get; private set; } = new Dictionary<int, string>();

    /// <summary>How many books the rules match now.</summary>
    public int MatchCount { get; private set; }

    /// <summary>The first <see cref="SampleSize"/> of them, the newest added first.</summary>
    public IReadOnlyList<CatalogBook> Sample { get; private set; } = [];

    /// <summary>
    /// The fields offered: Genre and Main category only with `genres = true`, as without it there are none to test, and
    /// On the list only with a list configured.
    /// </summary>
    public IReadOnlyList<ShelfRuleField> Fields =>
        ShelfRuleFields.All
            .Where(f => settings.Genres || f.Name is not (ShelfRuleFields.Genre or ShelfRuleFields.Fiction))
            .Where(f => f.Name != ShelfRuleFields.List || Data.AutoDownloader.ListDefinition.AllOf(settings).Count > 0)
            .ToList();

    /// <summary>The names suggested for the author, narrator and series fields: the catalog's.</summary>
    public IReadOnlyList<string> AuthorNames { get; private set; } = [];

    public IReadOnlyList<string> NarratorNames { get; private set; } = [];

    public IReadOnlyList<string> SeriesNames { get; private set; } = [];

    private BookCatalog _catalog = new([], []);
    private ShelvesData _shelves = ShelvesData.None;

    /// <summary>Where the editor goes back to: the shelf, or for a new one the Shelves view.</summary>
    public string BackUrl => Id is { } id
        ? Url.Page("/Books/Index", new { Shelf = id.ToString(CultureInfo.InvariantCulture) })!
        : Url.Page("/Books/Index", new { View = Books.IndexModel.ViewShelves })!;

    public async Task<IActionResult> OnGetAsync(int? id, CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        if (id is { } shelfId)
        {
            switch (_shelves.Find(shelfId))
            {
                case null:
                    return RedirectToPage("/Books/Index", new { View = Books.IndexModel.ViewShelves });
                case { IsMagic: false }:
                    return RedirectToPage("/Books/Index", new { Shelf = shelfId.ToString(CultureInfo.InvariantCulture) });
                case { } shelf:
                    (Id, Name) = (shelf.Id, shelf.Name);
                    Rows = ShelfRuleOutline.From(shelf.Rules ?? ShelfRuleGroup.Empty);
                    Error = shelf.RulesError is { } rulesError ? $"Its rules couldn't be read ({rulesError}); saving replaces them." : null;
                    break;
            }
        }
        else
        {
            // A new shelf starts with one rule to fill in, rather than an empty group that matches every book.
            Rows = ShelfRuleOutline.From(new ShelfRuleGroup(ShelfRuleJoin.And, [ShelfRuleFields.NewRule()]));
        }

        Evaluate();
        return Page();
    }

    /// <summary>A button of the editor, or a field changed: the editor again, unsaved; or <see cref="Save"/>.</summary>
    public async Task<IActionResult> OnPostChangeAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        Rows = ShelfRuleOutline.Normalize(Rows);
        if (Op == Save)
        {
            if (await SaveAsync(cancellationToken) is { } saved)
            {
                return saved;
            }
        }
        else
        {
            ShelfRuleOutline.Apply(Rows, Op);
            Evaluate();
        }

        return IsHtmx ? Partial("_ShelfEditor", this) : Page();
    }

    /// <summary>A value changed: the preview again.</summary>
    public async Task<IActionResult> OnPostPreviewAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
        Rows = ShelfRuleOutline.Normalize(Rows);
        Evaluate();
        return IsHtmx ? Partial("_ShelfPreview", this) : Page();
    }

    private bool IsHtmx => Request.Headers.ContainsKey("HX-Request");

    private async Task<IActionResult?> SaveAsync(CancellationToken cancellationToken)
    {
        var rules = Evaluate();
        if (Problems.Count > 0)
        {
            Error = Problems.Count == 1 ? "A rule isn't complete; it is marked below." : $"{Problems.Count} rules aren't complete; they are marked below.";
            return null;
        }

        try
        {
            int id;
            if (Id is { } existing)
            {
                if (!await shelfStore.SaveMagicAsync(existing, Name ?? string.Empty, rules, cancellationToken))
                {
                    Error = "The shelf is gone; it was deleted while being edited.";
                    return null;
                }

                id = existing;
            }
            else
            {
                id = (await shelfStore.CreateMagicAsync(Name ?? string.Empty, rules, cancellationToken)).Id;
            }

            var url = Url.Page("/Books/Index", new { Shelf = id.ToString(CultureInfo.InvariantCulture) })!;
            if (IsHtmx)
            {
                Response.Headers["HX-Redirect"] = url;
                return new EmptyResult();
            }

            return LocalRedirect(url);
        }
        catch (ShelfNameException ex)
        {
            Error = ex.Message;
            return null;
        }
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        _catalog = await catalogCache.GetAsync(cancellationToken);
        _shelves = await shelfStore.ReadAsync(cancellationToken);
        AuthorNames = _catalog.Authors().Select(group => group.Name).ToList();
        NarratorNames = _catalog.Narrators().Select(group => group.Name).ToList();
        SeriesNames = _catalog.Series().Select(group => group.Name).ToList();
    }

    /// <summary>The rules of the lines, with the problems and the preview worked out.</summary>
    private ShelfRuleGroup Evaluate()
    {
        var (rules, ruleAt) = ShelfRuleOutline.ToRules(Rows);
        var context = _shelves.ContextFor(_catalog);
        Problems = ruleAt
            .Select(pair => (Line: pair.Key, Problem: ShelfRuleEvaluator.ProblemOf(pair.Value, context)))
            .Where(pair => pair.Problem is not null)
            .ToDictionary(pair => pair.Line, pair => pair.Problem!);
        var books = _shelves.Matching(rules, _catalog);
        (MatchCount, Sample) = (books.Count, books.Take(SampleSize).ToList());
        return rules;
    }

    /// <summary>A pick field's choices, as value and label: what the library has, and the values a rule has already.</summary>
    public IReadOnlyList<(string Value, string Label)> ChoicesFor(ShelfRuleRow row)
    {
        var inUse = row.Values.OfType<string>().Where(value => value.Length > 0).ToList();
        List<(string Value, string Label)> choices = row.Field switch
        {
            ShelfRuleFields.MediaType => Enum.GetValues<MediaType>().Select(type => (type.ToString(), MediaTypeLabels.Of(type))).ToList(),
            ShelfRuleFields.Language => _catalog.Books.Select(book => book.Language).Distinct()
                .Select(language => (language.ToString(), LanguageNameResolver.DisplayName(language)))
                .OrderBy(choice => choice.Item2, StringComparer.OrdinalIgnoreCase).ToList(),
            ShelfRuleFields.Genre => GenreFilters.Options(_catalog.Books.SelectMany(book => book.GenreCategories).Distinct(), null, noGenre: false).ToList(),
            ShelfRuleFields.Fiction => [.. GenreFilters.FictionOptions],
            ShelfRuleFields.Library => settings.Library.Select(BookCatalogReader.NameOf).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => (name, name)).ToList(),
            ShelfRuleFields.Format => _catalog.Books.SelectMany(book => book.AudioFiles.Concat(book.EbookFiles)).Select(file => file.Extension).Distinct()
                .Order(StringComparer.Ordinal).Select(extension => (extension, extension)).ToList(),
            ShelfRuleFields.Shelf => _shelves.Manual.Select(shelf => (shelf.Id.ToString(CultureInfo.InvariantCulture), shelf.Name)).ToList(),
            ShelfRuleFields.List => Data.AutoDownloader.ListDefinition.AllOf(settings).Select(list => (list.ListId, list.DisplayName)).ToList(),
            ShelfRuleFields.CameFrom => CameFromChoices(),
            _ => [],
        };

        // A value no longer offered (a library renamed, a shelf deleted) stays, so it can be seen and unticked.
        foreach (var value in inUse.Where(value => !choices.Any(choice => string.Equals(choice.Value, value, StringComparison.OrdinalIgnoreCase))))
        {
            choices.Add((value, row.Field == ShelfRuleFields.Shelf ? "(a deleted shelf)" : $"{value} (gone)"));
        }

        return choices;
    }

    /// <summary>
    /// What grabbed the library's books: every follow as one, the Upgrade job, the Search page, each autograb and list by
    /// its name, and none.
    /// </summary>
    private List<(string Value, string Label)> CameFromChoices()
    {
        var names = _catalog.Books.Select(book => book.GrabbedBy).OfType<string>().ToList();
        var follow = Data.AutoDownloader.FollowRunner.GrabberPrefix.TrimEnd();
        return
        [
            .. names.Any(name => name.StartsWith(follow, StringComparison.Ordinal)) ? [(follow, "Follow (any)")] : Array.Empty<(string, string)>(),
            .. names.Where(name => !name.StartsWith(follow, StringComparison.Ordinal)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(name => (name, name == JobNames.ManualSearchGrabber ? "The Search page" : name == JobNames.Upgrade ? "The Upgrade job" : name)),
            (ShelfRuleFields.NotGrabbed, "Not grabbed by Fetchshelf"),
        ];
    }

    /// <summary>The id of the suggestions for a name field's boxes.</summary>
    public static string? SuggestionsFor(string? field) => field switch
    {
        ShelfRuleFields.Author => "shelf-authors",
        ShelfRuleFields.Narrator => "shelf-narrators",
        ShelfRuleFields.Series => "shelf-series",
        _ => null,
    };
}
