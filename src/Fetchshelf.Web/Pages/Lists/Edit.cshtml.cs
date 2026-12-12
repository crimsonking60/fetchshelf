using System.Text.RegularExpressions;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Fetchshelf.Web.Pages.Lists;

/// <summary>
/// The list editor: adds a Hardcover list, a list file or the bookmarks list on the Lists page, or changes one set there. The form is turned into the
/// list's block and checked with config.toml as the file's own lists are; a problem is shown beside the setting it is
/// about when the message names one. Adding or removing a grab block posts the form back unsaved.
/// </summary>
public partial class EditModel(PageListStore store, ListCatalog listCatalog, FetchshelfSettings settings) : PageModel
{
    public const string AddGrab = "add-grab";
    public const string RemoveGrab = "remove-grab";
    public const string Save = "save";

    /// <summary>The list being changed; null for a new one.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Id { get; set; }

    [BindProperty]
    public ListForm Form { get; set; } = new();

    /// <summary>Why the list wasn't saved, when the message names no setting of the form.</summary>
    public string? Error { get; private set; }

    /// <summary>Problems by the setting they are about: <c>client</c>, or <c>grab1.min_size</c> for the first grab block's.</summary>
    public Dictionary<string, string> FieldErrors { get; } = new(StringComparer.Ordinal);

    /// <summary>The kind a new list is, from <c>?kind=</c>; a list being changed keeps its own.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Kind { get; set; }

    /// <summary>
    /// Whether a list of <paramref name="kind"/> can be added: a Hardcover list with the `[hardcover]` token, a list file
    /// always, and the bookmarks list while there is none, in the file or on the page. None without `lists_in_ui`.
    /// </summary>
    public static bool CanAdd(string kind, FetchshelfSettings settings, ListCatalog catalog) => settings.ListsInUi && kind switch
    {
        PageListBlock.HardcoverList => settings.Hardcover is not null,
        PageListBlock.FileList => true,
        PageListBlock.BookmarksList => ListCatalog.BookmarksAutograb(settings) is null
            && !catalog.Lists.Any(list => list.Entry is BookmarksListEntry)
            && !catalog.Problems.Any(problem => problem.Kind == PageListBlock.BookmarksList),
        _ => false,
    };

    /// <summary>The folder a list file's relative path is under: config.toml's.</summary>
    public string ConfigFolder => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(settings.Source?.Path ?? "config.toml")) ?? "";

    /// <summary>The `[[qbittorrent]]` names a list can send its downloads to.</summary>
    public IReadOnlyList<string> Clients => settings.QBittorrent.Select(client => client.Name).OfType<string>().ToList();

    /// <summary>The top-level `languages`, which a grab block that sets none uses.</summary>
    public IReadOnlyList<string> TopLevelLanguages => settings.Languages;

    /// <summary>The top-level `min_seeders`, which a grab block that sets none uses.</summary>
    public long TopLevelMinSeeders => settings.MinSeeders;

    public int TopLevelSearchInterval => settings.SearchInterval;

    public string BackUrl => Id is null ? Url.Page("/Lists/Index")! : Url.Page("/Lists/Detail", new { id = Id })!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!settings.ListsInUi)
        {
            return NotFound();
        }

        if (Id is null)
        {
            var kind = Kind ?? PageListBlock.HardcoverList;
            if (!CanAdd(kind, settings, listCatalog))
            {
                return NotFound();
            }

            Form = new ListForm { Kind = kind };
            return Page();
        }

        var page = await store.FindAsync(Id, cancellationToken);
        if (page is null)
        {
            return NotFound();
        }

        Form = ListForm.FromTable(page.Kind, ConfigLoader.TablesOf(page.Toml, page.Kind).Single());
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? op, CancellationToken cancellationToken)
    {
        if (!settings.ListsInUi)
        {
            return NotFound();
        }

        // The kind is the list's own, or the one asked for, never what the form says.
        var kind = Id is null ? Kind ?? PageListBlock.HardcoverList : (await store.FindAsync(Id, cancellationToken))?.Kind;
        if (kind is null || (Id is null && !CanAdd(kind, settings, listCatalog)))
        {
            return NotFound();
        }

        Form.Kind = kind;

        // Model binding fills only what was posted: a form posted without blocks has none.
        if (op?.StartsWith(RemoveGrab + ":", StringComparison.Ordinal) == true
            && int.TryParse(op[(RemoveGrab.Length + 1)..], out var index) && index >= 0 && index < Form.Grabs.Count)
        {
            Form.Grabs.RemoveAt(index);
            return Page();
        }

        if (op == AddGrab)
        {
            Form.Grabs.Add(new GrabForm());
            return Page();
        }

        if (!ModelState.IsValid)
        {
            Error = "Some numbers couldn't be read: " + string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).Distinct());
            return Page();
        }

        var toml = TomlBlockWriter.Write(kind, Form.ToTable());
        var saved = Id is null ? await store.AddAsync(toml, cancellationToken) : await store.UpdateAsync(Id, toml, cancellationToken);
        if (!saved.Saved)
        {
            Place(saved.Problem!);
            return Page();
        }

        return RedirectToPage("/Lists/Detail", new { id = saved.ListId });
    }

    /// <summary>Puts a problem beside the setting it names, or above the form.</summary>
    private void Place(string problem)
    {
        var grab = GrabBlock().Match(problem);
        // A clash of names says so in words rather than naming the setting.
        var setting = problem.Contains("same name", StringComparison.Ordinal) || problem.Contains("needs a name", StringComparison.Ordinal)
            ? "name"
            : QuotedSetting().Matches(problem).Select(match => match.Groups[1].Value).FirstOrDefault(KnownSettings.Contains);
        if (setting is null)
        {
            Error = problem;
            return;
        }

        FieldErrors[grab.Success && GrabSettings.Contains(setting) ? $"grab{grab.Groups[1].Value}.{setting}" : setting] = problem;
        if (grab.Success && !GrabSettings.Contains(setting) || !grab.Success && GrabSettings.Contains(setting) && setting != "name")
        {
            // Named, but not where the form has it: say it above the form too.
            Error = problem;
        }
    }

    /// <summary>The problem beside <paramref name="setting"/> of the list, or of grab block <paramref name="grab"/> (from 0).</summary>
    public string? FieldError(string setting, int? grab = null) =>
        FieldErrors.GetValueOrDefault(grab is { } g ? $"grab{g + 1}.{setting}" : setting);

    private static readonly HashSet<string> GrabSettings =
    [
        "cost", "media_type", "categories", "languages", "flags", "min_size", "max_size", "exclude_uploader", "uploaded_after",
        "uploaded_before", "min_seeders", "max_seeders", "min_leechers", "max_leechers", "min_snatched", "max_snatched", "max_authors",
    ];

    private static readonly HashSet<string> KnownSettings = new(GrabSettings
        .Concat(["name", "status", "list", "path", "shelf", "mode", "prefer_format", "category", "client", "save_path", "search_interval", "unsat_buffer",
            "wedge_buffer", "max_active_downloads", "dry_run", "grab"]), StringComparer.Ordinal);

    [GeneratedRegex(@"grab block (\d+)")]
    private static partial Regex GrabBlock();

    [GeneratedRegex(@"'([a-z_]+)'")]
    private static partial Regex QuotedSetting();
}
