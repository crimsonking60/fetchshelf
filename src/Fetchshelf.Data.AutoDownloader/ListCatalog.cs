using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>A list set on the Lists page that isn't run, and why.</summary>
/// <param name="ListId">The list's id.</param>
/// <param name="Kind">Its block's section (<see cref="PageListBlock.Kinds"/>).</param>
/// <param name="Problem">Why it isn't run.</param>
/// <param name="WaitingForFile">
/// Whether it is a copy of a list in config.toml, run once that list's block is removed from the file.
/// </param>
public sealed record PageListProblem(string ListId, string Kind, string Problem, bool WaitingForFile = false);

/// <summary>
/// Every list Fetchshelf runs: those in config.toml, then those set on the Lists page, which are kept in the database
/// (<see cref="PageListEntity"/>). A list set on the page is read and checked with the file, as if its block were added
/// at the end; one the file's settings turn down isn't run and is listed in <see cref="Problems"/>. Read again with
/// <see cref="LoadAsync"/> after a list on the page changes, which raises <see cref="Changed"/>.
/// </summary>
public sealed class ListCatalog
{
    private readonly FetchshelfSettings _settings;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly ILogger<ListCatalog> _logger;
    private readonly SemaphoreSlim _loading = new(1, 1);
    private State _state;

    /// <param name="settings">The file's settings.</param>
    /// <param name="scopeFactory">Gives the database; without one, only the file's lists are known.</param>
    /// <param name="logger">Logs lists that aren't run, and renamed lists.</param>
    public ListCatalog(FetchshelfSettings settings, IServiceScopeFactory? scopeFactory = null, ILogger<ListCatalog>? logger = null)
    {
        _settings = settings;
        _scopeFactory = scopeFactory;
        _logger = logger ?? NullLogger<ListCatalog>.Instance;
        _state = new State(ListDefinition.AllOf(settings), [], settings);
    }

    /// <summary>
    /// The lists of the file and of <paramref name="pageLists"/>, without a database: for `--check-config`, which reads
    /// the page's lists itself, and for tests.
    /// </summary>
    public static ListCatalog Of(FetchshelfSettings settings, IReadOnlyList<PageListEntity> pageLists)
    {
        var catalog = new ListCatalog(settings);
        catalog._state = catalog.Read(pageLists);
        return catalog;
    }

    /// <summary>The lists that are run: the file's, in its order, then the page's, oldest first.</summary>
    public IReadOnlyList<ListDefinition> Lists => _state.Lists;

    /// <summary>The lists set on the page that aren't run, and why.</summary>
    public IReadOnlyList<PageListProblem> Problems => _state.Problems;

    /// <summary>The file's settings with the page's lists that are run added, as the jobs read them.</summary>
    public FetchshelfSettings Settings => _state.Settings;

    /// <summary>Raised after <see cref="LoadAsync"/> has read the lists again.</summary>
    public event Action? Changed;

    /// <summary>
    /// Reads the lists set on the page, checks them against the file, and moves what a renamed list left under its old
    /// name (<see cref="ListRenames"/>).
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_scopeFactory is null)
        {
            return;
        }

        await _loading.WaitAsync(cancellationToken);
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            var pageLists = await dbContext.PageLists.AsNoTracking().ToListAsync(cancellationToken);
            _state = Read(pageLists);
            foreach (var problem in _state.Problems.Where(p => !p.WaitingForFile))
            {
                _logger.LogWarning("The list {ListId} set on the Lists page isn't run: {Problem}", problem.ListId, problem.Problem);
            }

            foreach (var line in await ListRenames.ReconcileAsync(dbContext, _state.Lists, cancellationToken))
            {
                _logger.LogInformation("{Rename}", line);
            }
        }
        finally
        {
            _loading.Release();
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Why <paramref name="toml"/> can't be a list on the page beside the file's and the page's other lists; null when it
    /// can. <paramref name="listId"/> is the list it would replace, if any, which is left out.
    /// </summary>
    public string? Check(string toml, string? listId = null)
    {
        try
        {
            if (PageListBlock.KindOf(toml) == PageListBlock.BookmarksList && BookmarksAutograb(_settings) is { } autograb)
            {
                return "The bookmarks list can't be added here: " + BesideBookmarksAutograb(autograb);
            }

            var others = _state.Accepted.Where(page => page.ListId != listId).Select(page => page.Toml);
            var settings = ConfigLoader.LoadWith(_settings, others.Append(toml));
            return NameProblem(settings);
        }
        catch (ConfigurationException ex)
        {
            return Plain(ex.Message);
        }
    }

    /// <summary>The page's lists checked one at a time, oldest first, each with the file and those accepted before it.</summary>
    private State Read(IReadOnlyList<PageListEntity> pageLists)
    {
        var fileListIds = ListDefinition.AllOf(_settings).Select(list => list.ListId).ToHashSet(StringComparer.Ordinal);
        var accepted = new List<PageListEntity>();
        var problems = new List<PageListProblem>();
        var settings = _settings;
        foreach (var page in pageLists.OrderBy(page => page.CreatedAt).ThenBy(page => page.ListId, StringComparer.Ordinal))
        {
            if (fileListIds.Contains(page.ListId))
            {
                problems.Add(new PageListProblem(page.ListId, page.Kind,
                    $"config.toml has this list too; it is run from the Lists page once its [[{page.Kind}]] block is removed from config.toml and Fetchshelf is restarted.",
                    WaitingForFile: true));
                continue;
            }

            try
            {
                if (PageListBlock.KindOf(page.Toml) != page.Kind)
                {
                    throw new ConfigurationException($"Invalid configuration: the block isn't a [[{page.Kind}]].");
                }

                if (page.Kind == PageListBlock.BookmarksList && BookmarksAutograb(_settings) is { } autograb)
                {
                    problems.Add(new PageListProblem(page.ListId, page.Kind, BesideBookmarksAutograb(autograb)));
                    continue;
                }

                var withPage = ConfigLoader.LoadWith(_settings, accepted.Select(a => a.Toml).Append(page.Toml));
                if (NameProblem(withPage) is { } nameProblem)
                {
                    problems.Add(new PageListProblem(page.ListId, page.Kind, nameProblem));
                    continue;
                }

                accepted.Add(page);
                settings = withPage;
            }
            catch (ConfigurationException ex)
            {
                problems.Add(new PageListProblem(page.ListId, page.Kind, Plain(ex.Message)));
            }
        }

        return new State(Definitions(settings, accepted), problems, settings) { Accepted = accepted };
    }

    /// <summary>
    /// The lists of <paramref name="settings"/>: the file's as they are, then the page's, which come after the file's of
    /// their kind, under their own ids.
    /// </summary>
    private IReadOnlyList<ListDefinition> Definitions(FetchshelfSettings settings, IReadOnlyList<PageListEntity> accepted)
    {
        var fromFile = ListDefinition.AllOf(_settings);
        if (accepted.Count == 0)
        {
            return fromFile;
        }

        IEnumerable<ListDefinition> Pages(string kind, IEnumerable<ListDefinition> lists, int fileCount) =>
            lists.Skip(fileCount).Zip(accepted.Where(page => page.Kind == kind), (list, page) => list with { ListId = page.ListId, FromPage = true });

        return fromFile
            .Concat(Pages(PageListBlock.HardcoverList, settings.HardcoverList.Select(ListDefinition.ForHardcover), _settings.HardcoverList.Count))
            .Concat(Pages(PageListBlock.FileList, settings.FileList.Select(ListDefinition.ForFile), _settings.FileList.Count))
            .Concat(Pages(PageListBlock.BookmarksList, settings.BookmarksList.Select(entry => ListDefinition.ForBookmarks(entry)), _settings.BookmarksList.Count))
            .ToList();
    }

    /// <summary>A list on the page needs a name of its own: a position in the file means nothing for it.</summary>
    private string? NameProblem(FetchshelfSettings settings)
    {
        var unnamed = settings.HardcoverList.Skip(_settings.HardcoverList.Count).Select(entry => entry.Name)
            .Concat(settings.FileList.Skip(_settings.FileList.Count).Select(entry => entry.Name))
            .Concat(settings.BookmarksList.Skip(_settings.BookmarksList.Count).Select(entry => entry.Name))
            .Any(string.IsNullOrWhiteSpace);
        return unnamed ? "A list set on the Lists page needs a name." : null;
    }

    /// <summary>
    /// The `[[autograb]]` with type = "bookmarks" in config.toml, if any: a bookmarks list set on the Lists page can't run
    /// beside it, as both would select the bookmarked torrents.
    /// </summary>
    public static AutograbEntry? BookmarksAutograb(FetchshelfSettings settings) =>
        settings.Autograb.FirstOrDefault(autograb => autograb.Type?.Kind == AutograbType.Bookmarks.Kind);

    /// <summary>Why a bookmarks list set on the Lists page can't run beside <paramref name="autograb"/>, and what to do about it.</summary>
    public static string BesideBookmarksAutograb(AutograbEntry autograb) =>
        (string.IsNullOrWhiteSpace(autograb.Name) ? "an [[autograb]] with type = \"bookmarks\"" : $"the [[autograb]] '{autograb.Name}'")
        + " in config.toml already selects the bookmarked torrents, and a bookmarks list would select them too. To use the "
        + "bookmarks list instead, which shows each bookmark on the Lists page, remove that autograb from config.toml and restart Fetchshelf.";

    private static string Plain(string message) =>
        message.StartsWith("Invalid configuration: ", StringComparison.Ordinal) ? message["Invalid configuration: ".Length..] : message;

    private sealed record State(IReadOnlyList<ListDefinition> Lists, IReadOnlyList<PageListProblem> Problems, FetchshelfSettings Settings)
    {
        public IReadOnlyList<PageListEntity> Accepted { get; init; } = [];
    }
}
