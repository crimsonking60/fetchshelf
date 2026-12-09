namespace Fetchshelf.Data.Configuration;

/// <summary>One item of `menu`: a page on the top bar by itself (<see cref="MenuPage"/>), or a section of pages (<see cref="MenuSection"/>).</summary>
public abstract record MenuItem;

/// <summary>A page in `menu`, by its key (<see cref="MenuPageKeys"/>), with the label it is shown under; null for its own.</summary>
public sealed record MenuPage(string Key, string? Label = null) : MenuItem;

/// <summary>A section in `menu`: its name on the top bar, and its pages on the second bar.</summary>
public sealed record MenuSection(string Name, IReadOnlyList<MenuPage> Pages) : MenuItem;

/// <summary>
/// The pages `menu` and `home_page` can name, by fixed snake_case keys that stay put when a label changes, in the order
/// the pages left out of `menu` are shown in, under Others.
/// </summary>
public static class MenuPageKeys
{
    public const string Books = "books";
    public const string Following = "following";
    public const string Series = "series";
    public const string Lists = "lists";
    public const string LibraryCheck = "library_check";
    public const string Search = "search";
    public const string Torrents = "torrents";
    public const string Queue = "queue";
    public const string Jobs = "jobs";
    public const string Errors = "errors";
    public const string Duplicates = "duplicates";
    public const string Config = "config";
    public const string Account = "account";
    public const string Events = "events";
    public const string Statistics = "statistics";
    public const string Unsatisfied = "unsatisfied";
    public const string MamApi = "mam_api";

    /// <summary>The section name kept for the pages left out of `menu`.</summary>
    public const string OthersSection = "Others";

    public static IReadOnlyList<string> All { get; } =
    [
        Books, Following, Series, Lists, LibraryCheck, Search, Torrents, Queue, Jobs, Errors, Duplicates, Config,
        Account, Events, Statistics, Unsatisfied, MamApi,
    ];

    /// <summary>
    /// What a page needs that <paramref name="settings"/> lacks, such as "[follow]", for a page that is then not shown;
    /// null for a page that is. Lists also show with lists set on the Lists page, which only the running app knows.
    /// </summary>
    public static string? MissingCondition(string key, FetchshelfSettings settings) => key switch
    {
        Following when settings.Follow is null => "a [follow] section",
        Lists when !settings.BackgroundJobsEnabled && settings.HardcoverList.Count == 0 && settings.FileList.Count == 0
            && settings.BookmarksList.Count == 0 => "a list or a MAM account",
        Account or MamApi when !settings.BackgroundJobsEnabled => "a MAM account (mam_id)",
        Unsatisfied when settings.Seeding is null => "a [seeding] section",
        _ => null,
    };
}
