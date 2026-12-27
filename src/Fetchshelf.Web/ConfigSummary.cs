using System.Globalization;
using System.Text;
using Fetchshelf.Data.Configuration;
using YamlDotNet.Serialization.NamingConventions;

namespace Fetchshelf.Web;

/// <summary>
/// What a loaded configuration amounts to, as plain text for <c>--check-config</c>: the jobs under the names and
/// schedules the Jobs page will show, the libraries, and the safety settings. Secrets are only reported as set or
/// not, never shown.
/// </summary>
public static class ConfigSummary
{
    public static string Build(FetchshelfSettings settings, string configFilePath, bool mamIdFromEnvironment)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Configuration OK: {configFilePath}");
        foreach (var warning in settings.Warnings)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Warning: {warning}");
        }

        text.AppendLine();

        var mamIdSource = settings.MamIdFile is not null ? " (from mam_id_file)" : mamIdFromEnvironment ? " (from FETCHSHELF_CONF_mam_id)" : "";
        text.AppendLine(settings.BackgroundJobsEnabled
            ? $"MAM: mam_id set{mamIdSource}; background jobs run"
            : "MAM: no mam_id; the web UI runs, but no background job does");
        text.AppendLine(CultureInfo.InvariantCulture,
            $"Safety: min_ratio {settings.MinRatio.ToString(CultureInfo.InvariantCulture)}, unsat_buffer {settings.UnsatBuffer}, wedge_buffer {settings.WedgeBuffer}");

        text.AppendLine(settings.LoginRequired
            ? "Login: the web pages ask for the password of password_hash"
            : "Login: none (password_hash not set), so anyone who can reach the pages can use them");
        text.AppendLine(settings.AllowedHosts.Count == 0
            ? "Allowed hosts: any (allowed_hosts not set)"
            : $"Allowed hosts: {string.Join(", ", settings.AllowedHosts)}, and localhost");

        AppendQBittorrent(text, settings);
        AppendLibraries(text, settings);
        AppendJobs(text, settings);

        text.AppendLine(CultureInfo.InvariantCulture, $"Tag rules: {settings.Tag.Count}");
        if (settings.Audiobookshelf is { } abs)
        {
            var scan = abs.ScanLibrary ? "; libraries scanned after changes (needs an admin token)" : "";
            text.AppendLine(CultureInfo.InvariantCulture, $"Audiobookshelf: {abs.Url}{Count(abs.PathMapping.Count, "path mapping")}{scan}");
        }

        if (settings.Hardcover is not null)
        {
            text.AppendLine("Hardcover: token set");
        }

        if (settings.Opds is { } opds)
        {
            text.AppendLine((opds.Libraries.Count == 0 ? "OPDS: the ebooks of every library" : $"OPDS: {string.Join(", ", opds.Libraries)}")
                + (opds.RequiresLogin ? $", login {opds.Username}" : ", no login"));
        }

        AppendNotifications(text, settings);
        AppendMenu(text, settings);

        return text.ToString();
    }

    /// <summary>
    /// The menu the pages will show, one line per section with Others, and the home page. Lists set only on the Lists
    /// page aren't known here: without a list in the file or a MAM account, the Lists page is left out.
    /// </summary>
    private static void AppendMenu(StringBuilder text, FetchshelfSettings settings)
    {
        var inputs = new Navigation.NavInputs(
            HasAccount: settings.BackgroundJobsEnabled,
            FollowConfigured: settings.Follow is not null,
            ListsConfigured: MenuPageKeys.MissingCondition(MenuPageKeys.Lists, settings) is null,
            ErrorCount: 0, ErrorDescription: string.Empty, FollowCount: 0, LibraryFindings: 0,
            SeedingConfigured: settings.Seeding is not null);
        var model = Navigation.NavModel.Build(inputs, settings.Menu, settings.HomePage);
        text.AppendLine(settings.Menu is null ? "Menu (the default):" : "Menu:");
        foreach (var section in model.Sections)
        {
            text.AppendLine(section.HasSubmenu || section.Label != section.Entries[0].Label
                ? $"  {section.Label}: {string.Join(", ", section.Entries.Select(e => e.Label))}"
                : $"  {section.Label}");
        }

        var home = model.Sections.SelectMany(s => s.Entries).First(e => e.Url == model.HomeUrl);
        text.AppendLine(CultureInfo.InvariantCulture, $"Home page: {home.Label} ({home.Url})");
    }

    /// <summary>The `[[notify]]` blocks: name, format and events. The URLs are secrets, so they are only reported as set.</summary>
    private static void AppendNotifications(StringBuilder text, FetchshelfSettings settings)
    {
        if (settings.Notify.Count == 0)
        {
            return;
        }

        text.AppendLine(string.IsNullOrWhiteSpace(settings.WebUrl)
            ? "Notifications: no web_url, so messages carry no links"
            : $"Notifications: messages link to {settings.WebUrl}");
        var rows = NotifyTarget.From(settings).Select(target => (target.Name,
            $"{Fetchshelf.Core.Notifications.NotificationFormatNames.Name(target.Format)}, url set, "
            + (target.Events.Count == Fetchshelf.Core.Notifications.NotificationEvents.All.Count
                ? "all events"
                : string.Join(", ", Fetchshelf.Core.Notifications.NotificationEvents.All.Where(target.Events.Contains)
                    .Select(Fetchshelf.Core.Notifications.NotificationEvents.Name))))).ToList();
        AppendRows(text, rows);
    }

    private static void AppendQBittorrent(StringBuilder text, FetchshelfSettings settings)
    {
        if (settings.QBittorrent.Count == 0)
        {
            text.AppendLine("qBittorrent: none configured");
            return;
        }

        text.AppendLine("qBittorrent:");
        foreach (var connection in settings.QBittorrent)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {connection.Url}{Count(connection.PathMapping.Count, "path mapping")}");
        }
    }

    private static void AppendLibraries(StringBuilder text, FetchshelfSettings settings)
    {
        if (settings.Library.Count == 0)
        {
            text.AppendLine("Libraries: none, so the Link job links nothing");
            return;
        }

        text.AppendLine("Libraries:");
        var libraries = settings.Library.Select((library, index) =>
        {
            var match = !string.IsNullOrWhiteSpace(library.Category) ? $"category {library.Category}" : $"download_dir {library.DownloadDir}";
            var metadataFiles = new[]
            {
                library.MetadataJson ? "metadata.json" : null,
                library.MetadataOpf ? "metadata.opf" : null,
                library.IsSeriesLayout && library.SeriesJson ? "series.json" : null,
            }.OfType<string>();
            var layout = library.IsSeriesLayout ? $"series layout (one-shots in {library.OneshotsDir})" : null;
            var genres = library.Genres.Describe() is { } condition ? $"genres: {condition}" : null;
            var details = string.Join(", ", new[] { Underscored(library.Method.ToString()), layout, genres }.OfType<string>().Concat(metadataFiles));
            return (Name: library.Name ?? $"library {index + 1}", Match: match, Target: $"-> {library.LibraryDir}  {details}");
        }).ToList();
        var matchWidth = libraries.Max(library => library.Match.Length);
        var rows = libraries.Select(library => (library.Name, $"{library.Match.PadRight(matchWidth)}  {library.Target}")).ToList();
        AppendRows(text, rows);
    }

    private static void AppendJobs(StringBuilder text, FetchshelfSettings settings)
    {
        if (!settings.BackgroundJobsEnabled)
        {
            text.AppendLine("Jobs: none without mam_id");
            return;
        }

        // In the order Program.cs registers them, which is the order of the Jobs page.
        var rows = new List<(string Name, string Details)>
        {
            (JobNames.Link, Schedule(settings.LinkInterval)),
            (JobNames.LibraryCheck, Schedule(0)),
            (JobNames.Clean, "after every Link run"),
        };
        if (settings.Audiobookshelf is { } abs)
        {
            rows.Add((JobNames.Audiobookshelf, Schedule(abs.Interval)));
        }

        if (settings.Seeding is { } seeding)
        {
            var tag = seeding.TagUnsatisfied is { } name ? $", tag {name}" : "";
            var hold = seeding.WarnBeforeRemoval ? ", on_cleaned held back while unsatisfied" : "";
            rows.Add((JobNames.Seeding, $"{seeding.SeedHours} hours within {seeding.WithinDays} days, {Schedule(seeding.Interval)}{tag}{hold}"));
        }

        if (settings.ReadStatusFromHardcover)
        {
            rows.Add((JobNames.HardcoverRead, $"the Hardcover Read status, {Schedule(settings.HardcoverReadInterval)}"));
        }

        if (settings.Backup is { } backup)
        {
            rows.Add((JobNames.Backup,
                $"to {backup.Folder}, {Schedule(backup.Interval)}, keep {backup.Keep}{(backup.BeforeUpgrade ? ", and before upgrades" : "")}"));
        }

        for (var i = 0; i < settings.Autograb.Count; i++)
        {
            var entry = settings.Autograb[i];
            var type = entry.Type?.ToString();
            rows.Add((AutoDownloaderJobNames.Autograb(entry, i),
                $"autograb {type}, cost {Underscored(entry.Cost.ToString())}, {Schedule(entry.SearchInterval ?? settings.SearchInterval)}, "
                + $"at most {entry.MaxActiveDownloads ?? Fetchshelf.Core.AutoDownloader.SelectionBudget.DefaultAutograbCap} waiting"
                + (entry.MaxActiveDownloads is null ? " (the default)" : "") + DryRun(entry.DryRun)));
        }

        for (var i = 0; i < settings.HardcoverList.Count; i++)
        {
            var entry = settings.HardcoverList[i];
            var source = entry.Status is { } status ? $"Hardcover {Underscored(status.ToString())}" : $"Hardcover list '{entry.List}'";
            rows.Add((AutoDownloaderJobNames.HardcoverList(entry, i),
                $"{source}, {GrabBlocks(entry.Grab.Count)}, " +
                $"{Schedule(entry.SearchInterval ?? settings.SearchInterval)}{DryRun(entry.DryRun)}"));
        }

        for (var i = 0; i < settings.FileList.Count; i++)
        {
            var entry = settings.FileList[i];
            var shelf = entry.Shelf is null ? "" : $", shelf '{entry.Shelf}'";
            rows.Add((AutoDownloaderJobNames.FileList(entry, i),
                $"file {entry.Path}{shelf}, {GrabBlocks(entry.Grab.Count)}, " +
                $"{Schedule(entry.SearchInterval ?? settings.SearchInterval)}{DryRun(entry.DryRun)}"));
        }

        foreach (var entry in settings.BookmarksList)
        {
            rows.Add((AutoDownloaderJobNames.BookmarksList(entry),
                $"MAM bookmarks, {GrabBlocks(entry.Grab.Count)}, " +
                $"{Schedule(entry.SearchInterval ?? settings.SearchInterval)}{DryRun(entry.DryRun)}"));
        }

        if (settings.Follow is { } follow)
        {
            rows.Add((JobNames.Follow,
                $"{GrabBlocks(follow.Grab.Count)}, {follow.SearchesPerRun} searches per run, " +
                $"{Schedule(follow.SearchInterval ?? settings.SearchInterval)}{DryRun(follow.DryRun)}"));
        }

        if (settings.Upgrade is { } upgrade)
        {
            var libraries = upgrade.Libraries.Count == 0 ? "every library" : string.Join(", ", upgrade.Libraries);
            rows.Add((JobNames.Upgrade,
                $"{libraries}, {upgrade.SearchesPerRun} searches per run, " +
                $"{Schedule(upgrade.SearchInterval ?? settings.SearchInterval)}{DryRun(upgrade.DryRun)}"));
        }

        if (settings.Bonus is { } bonus)
        {
            rows.Add((JobNames.Bonus, $"keep_points {bonus.KeepPoints}, {Schedule(bonus.BonusInterval)}{DryRun(bonus.DryRun)}"));
        }

        var afterSelections = settings.DownloadAfterSelection ? ", and after selections" : "";
        rows.Add((JobNames.Download, settings.DownloadIntervalMinutes > 0
            ? $"every {settings.DownloadIntervalMinutes} min{afterSelections}"
            : $"only from the Jobs page{afterSelections}"));

        text.AppendLine("Jobs:");
        AppendRows(text, rows);
    }

    private static void AppendRows(StringBuilder text, IReadOnlyList<(string Name, string Details)> rows)
    {
        var width = rows.Max(row => row.Name.Length);
        foreach (var (name, details) in rows)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {name.PadRight(width)}  {details}");
        }
    }

    private static string Schedule(int minutes) => minutes > 0 ? $"every {minutes} min" : "only from the Jobs page";

    private static string GrabBlocks(int count) => $"{count} grab block{(count == 1 ? "" : "s")}";

    private static string DryRun(bool dryRun) => dryRun ? ", dry run" : "";

    private static string Count(int count, string noun) => count == 0 ? "" : $" ({count} {noun}{(count == 1 ? "" : "s")})";

    private static string Underscored(string name) => UnderscoredNamingConvention.Instance.Apply(name);
}
