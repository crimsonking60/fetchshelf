using System.Globalization;
using System.Text.RegularExpressions;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Notifications;

namespace Fetchshelf.Data.Configuration;

/// <summary>
/// Checks the values <see cref="ConfigLoader"/> has read: numbers within the range that makes sense, and every
/// shared torrent filter convertible, so a mistake stops startup instead of failing a job later. Runs after
/// environment overrides, so overridden values are checked too.
/// </summary>
internal static partial class ConfigValueValidator
{
    /// <summary>The longest interval: 30 days, well inside what the scheduler's delay accepts (about 49 days).</summary>
    public const int MaxIntervalMinutes = 43_200;

    public static void ValidateRanges(FetchshelfSettings settings)
    {
        if (!double.IsFinite(settings.MinRatio) || settings.MinRatio <= 0)
        {
            throw Invalid($"'min_ratio' must be a number above 0; got {Format(settings.MinRatio)}.");
        }

        if (settings.WebPort is < 1 or > 65_535)
        {
            throw Invalid($"'web_port' must be between 1 and 65535; got {settings.WebPort}.");
        }

        CheckInterval("search_interval", settings.SearchInterval, label: null);
        CheckInterval("link_interval", settings.LinkInterval, label: null);
        CheckInterval("download_interval", settings.DownloadInterval, label: null);
        CheckInterval("hardcover_read_interval", settings.HardcoverReadInterval, label: null);
        CheckAtLeast("unsat_buffer", settings.UnsatBuffer, 0, label: null);
        CheckAtLeast("wedge_buffer", settings.WedgeBuffer, 0, label: null);
        CheckAtLeast("min_seeders", settings.MinSeeders, 0, label: null);
        if (settings.Covers is not null && settings.CoversFromMam is not null)
        {
            throw Invalid("'covers' and 'covers_from_mam' are both set; 'covers_from_mam' is its old name. Keep 'covers' only.");
        }

        settings.CoversPerRun = settings.Covers ?? settings.CoversFromMam ?? 0;
        if (settings.CoversPerRun is < 0 or > FetchshelfSettings.MaxCoversFromMam)
        {
            throw Invalid($"'{settings.CoversSettingName}' must be between 0 and {FetchshelfSettings.MaxCoversFromMam}; got {settings.CoversPerRun}.");
        }

        if (settings.MetadataLookups is < 0 or > FetchshelfSettings.MaxMetadataLookups)
        {
            throw Invalid($"'metadata_lookups' must be between 0 and {FetchshelfSettings.MaxMetadataLookups}; got {settings.MetadataLookups}.");
        }

        if (settings.Description is not (FetchshelfSettings.DescriptionFromMam or FetchshelfSettings.DescriptionFromLookup))
        {
            throw Invalid($"'description' must be \"{FetchshelfSettings.DescriptionFromMam}\" or \"{FetchshelfSettings.DescriptionFromLookup}\"; got \"{settings.Description}\".");
        }

        if (settings.CoversFromMam is not null)
        {
            settings.Warnings.Add("'covers_from_mam' is now called 'covers'; rename it in the configuration. It works the same until then.");
        }

        if (settings.Audiobookshelf is { } abs)
        {
            CheckInterval("interval", abs.Interval, "the [audiobookshelf] section");
            if (!string.IsNullOrWhiteSpace(abs.BrowserUrl) && !IsWebAddress(abs.BrowserUrl))
            {
                throw Invalid(
                    $"the [audiobookshelf] section's 'browser_url' must be an http or https address, such as \"http://192.168.1.10:13378\"; got '{abs.BrowserUrl}'.");
            }
        }

        var unreadableId = settings.IgnoreTorrents.FirstOrDefault(id =>
            !long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var mamId) || mamId <= 0);
        if (unreadableId is not null)
        {
            throw Invalid($"'ignore_torrents' holds '{unreadableId}', which is not a MAM torrent id; expected whole numbers such as \"123456\".");
        }

        if (settings.ExtraCategories.Any(string.IsNullOrWhiteSpace))
        {
            throw Invalid("'extra_categories' holds an empty category name.");
        }

        for (var i = 0; i < settings.Autograb.Count; i++)
        {
            var autograb = settings.Autograb[i];
            var label = Label("autograb", autograb.Name, i);
            CheckInterval("search_interval", autograb.SearchInterval, label);
            CheckAtLeast("unsat_buffer", autograb.UnsatBuffer, 0, label);
            CheckAtLeast("wedge_buffer", autograb.WedgeBuffer, 0, label);
            CheckAtLeast("max_active_downloads", autograb.MaxActiveDownloads, 1, label);
            CheckAtLeast("max_pages", autograb.MaxPages, 1, label);

            // mark_removed reads a gap in the results' MAM ids as a sign of a removal; a bookmark list is all gaps.
            if (autograb.MarkRemoved && autograb.Type?.Kind == AutograbType.Bookmarks.Kind)
            {
                throw Invalid($"{label} sets 'mark_removed', which needs a search by id range; bookmark lists aren't one.");
            }
        }

        for (var i = 0; i < settings.QBittorrent.Count; i++)
        {
            var connection = settings.QBittorrent[i];
            var label = Label("qbittorrent", name: null, i);
            CheckDoesSomething("on_cleaned", connection.OnCleaned, label);
            CheckDoesSomething("on_unlinked", connection.OnUnlinked, label);
            CheckDoesSomething("on_invalid_torrent", connection.OnInvalidTorrent, label);
        }

        for (var i = 0; i < settings.HardcoverList.Count; i++)
        {
            var list = settings.HardcoverList[i];
            var label = Label("hardcover_list", list.Name, i);
            CheckInterval("search_interval", list.SearchInterval, label);
            CheckBlockBudgets(list.UnsatBuffer, list.WedgeBuffer, list.MaxActiveDownloads, label);
        }

        for (var i = 0; i < settings.FileList.Count; i++)
        {
            var list = settings.FileList[i];
            var label = Label("file_list", list.Name, i);
            CheckInterval("search_interval", list.SearchInterval, label);
            CheckBlockBudgets(list.UnsatBuffer, list.WedgeBuffer, list.MaxActiveDownloads, label);
        }

        if (settings.BookmarksList.Count > 1)
        {
            throw Invalid("there can be only one [[bookmarks_list]] section, as MAM keeps one list of bookmarks.");
        }

        for (var i = 0; i < settings.BookmarksList.Count; i++)
        {
            var list = settings.BookmarksList[i];
            var label = Label("bookmarks_list", list.Name, i);
            CheckInterval("search_interval", list.SearchInterval, label);
            CheckBlockBudgets(list.UnsatBuffer, list.WedgeBuffer, list.MaxActiveDownloads, label);
        }

        if (settings.Upgrade is { } upgrade)
        {
            const string label = "the [upgrade] section";
            CheckInterval("search_interval", upgrade.SearchInterval, label);
            CheckBlockBudgets(upgrade.UnsatBuffer, upgrade.WedgeBuffer, upgrade.MaxActiveDownloads, label);
            CheckAtLeast("searches_per_run", upgrade.SearchesPerRun, 1, label);
            if (upgrade.SearchAgainAfter is < 1 or > UpgradeSettings.MaxSearchAgainAfterDays)
            {
                throw Invalid($"'search_again_after' in {label} must be between 1 and {UpgradeSettings.MaxSearchAgainAfterDays} days; got {upgrade.SearchAgainAfter}.");
            }
        }

        if (settings.Bonus is { } bonus)
        {
            const string label = "the [bonus] section";
            CheckInterval("bonus_interval", bonus.BonusInterval, label);
            if (bonus.BonusInterval is > 0 and < BonusSettings.MinIntervalMinutes)
            {
                throw Invalid($"'bonus_interval' in {label} must be 0 (run only from the Jobs page) or at least {BonusSettings.MinIntervalMinutes} minutes; got {bonus.BonusInterval}.");
            }

            CheckAtLeast("keep_points", bonus.KeepPoints, 0, label);
            if (bonus.UploadAmounts.Select(gb => (int?)gb).FirstOrDefault(gb => !BonusSettings.UploadAmountsAllowed.Contains(gb!.Value)) is { } badAmount)
            {
                throw Invalid(
                    $"'upload_amounts' in {label} can only hold the amounts MAM allows automated purchases of: "
                    + $"{string.Join(", ", BonusSettings.UploadAmountsAllowed.SkipLast(1))} or {BonusSettings.UploadAmountsAllowed[^1]} GB; got {badAmount}.");
            }

            if (bonus.WedgeEvery is < 0 or > BonusSettings.MaxWedgeEveryHours)
            {
                throw Invalid($"'wedge_every' in {label} must be between 0 (buy no wedges) and {BonusSettings.MaxWedgeEveryHours} hours (a year); got {bonus.WedgeEvery}.");
            }

            if (bonus.MaxPurchasesPerRun is < 1 or > BonusSettings.MaxPurchasesPerRunLimit)
            {
                throw Invalid($"'max_purchases_per_run' in {label} must be between 1 and {BonusSettings.MaxPurchasesPerRunLimit}; got {bonus.MaxPurchasesPerRun}.");
            }
        }

        if (settings.Backup is { } backup)
        {
            const string label = "the [backup] section";
            if (string.IsNullOrWhiteSpace(backup.Folder))
            {
                throw Invalid($"{label} needs a 'folder' to put the backups in, such as \"backups\" or a folder on another disk.");
            }

            CheckInterval("interval", backup.Interval, label);
            if (backup.Keep is < 1 or > BackupSettings.MaxKeep)
            {
                throw Invalid($"'keep' in {label} must be between 1 and {BackupSettings.MaxKeep}; got {backup.Keep}.");
            }
        }

        if (settings.Seeding is { } seeding)
        {
            const string label = "the [seeding] section";
            CheckInterval("interval", seeding.Interval, label);
            if (seeding.SeedHours is < 1 or > 24 * 365)
            {
                throw Invalid($"'seed_hours' in {label} must be between 1 and {24 * 365}; got {seeding.SeedHours}.");
            }

            if (seeding.WithinDays is < 1 or > 365)
            {
                throw Invalid($"'within_days' in {label} must be between 1 and 365; got {seeding.WithinDays}.");
            }

            if (seeding.TagUnsatisfied is { } tag && (string.IsNullOrWhiteSpace(tag) || tag.Contains(',', StringComparison.Ordinal)))
            {
                throw Invalid($"'tag_unsatisfied' in {label} must be one qBittorrent tag, not empty and without a comma; got '{tag}'.");
            }
        }

        if (settings.Follow is { } follow)
        {
            const string label = "the [follow] section";
            CheckInterval("search_interval", follow.SearchInterval, label);
            CheckBlockBudgets(follow.UnsatBuffer, follow.WedgeBuffer, follow.MaxActiveDownloads, label);
            CheckAtLeast("searches_per_run", follow.SearchesPerRun, 1, label);
            if (follow.SearchAgainAfter is < 1 or > FollowSettings.MaxSearchAgainAfterHours)
            {
                throw Invalid($"'search_again_after' in {label} must be between 1 and {FollowSettings.MaxSearchAgainAfterHours} hours (30 days); got {follow.SearchAgainAfter}.");
            }
        }

        CheckAtLeast("unsat_buffer", settings.Search.UnsatBuffer, 0, "[search]");
        CheckAtLeast("wedge_buffer", settings.Search.WedgeBuffer, 0, "[search]");
        if (settings.Search.WedgeOver is { } wedgeOver)
        {
            settings.Search.WedgeOverBytes = TryParseSize(wedgeOver)
                ?? throw Invalid($"[search] 'wedge_over' is '{wedgeOver}', which is not a size; {SizeExample}.");
        }
    }

    /// <summary>
    /// Every <c>[[autograb]]</c>, <c>[[hardcover_list]]</c>, <c>[[file_list]]</c> and <c>[[bookmarks_list]]</c> becomes a job under its <c>name</c>, and its selections
    /// carry that name. So names must be unique among them, compared ignoring case,
    /// and must not be a built-in job's, the Search page's grabber name or of the form a block without a name gets.
    /// Library names must be unique too: <c>[opds] libraries</c> and the page filters refer to libraries by name.
    /// </summary>
    /// <summary>
    /// `menu` and `home_page`: every page known, none listed twice, sections named once and not Others. A `home_page`
    /// whose page this configuration doesn't show is a warning: `/` then leads to the menu's first page.
    /// </summary>
    public static void ValidateMenu(FetchshelfSettings settings)
    {
        var known = $"known pages: {string.Join(", ", MenuPageKeys.All)}";
        void CheckKey(string setting, string key)
        {
            if (!MenuPageKeys.All.Contains(key, StringComparer.Ordinal))
            {
                throw new ConfigurationException($"Invalid configuration: {setting}: unknown page \"{key}\"; {known}.");
            }
        }

        var listed = new HashSet<string>(StringComparer.Ordinal);
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in settings.Menu ?? [])
        {
            if (item is MenuSection section)
            {
                if (string.Equals(section.Name, MenuPageKeys.OthersSection, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ConfigurationException(
                        $"Invalid configuration: menu: the section name {MenuPageKeys.OthersSection} is kept for the pages menu leaves out.");
                }

                if (!sections.Add(section.Name))
                {
                    throw new ConfigurationException($"Invalid configuration: menu: two sections are called {section.Name}.");
                }
            }

            var pages = item switch
            {
                MenuSection s => s.Pages,
                MenuPage p => [p],
                _ => [],
            };
            foreach (var page in pages)
            {
                CheckKey("menu", page.Key);
                if (!listed.Add(page.Key))
                {
                    throw new ConfigurationException($"Invalid configuration: menu: the page \"{page.Key}\" is listed twice.");
                }
            }
        }

        if (settings.HomePage is { } home)
        {
            CheckKey("home_page", home);
            if (MenuPageKeys.MissingCondition(home, settings) is { } missing)
            {
                settings.Warnings.Add($"home_page: the page \"{home}\" needs {missing}, so / leads to the menu's first page instead.");
            }
        }
    }

    public static void ValidateNames(FetchshelfSettings settings)
    {
        var blocks = settings.Autograb.Select((entry, i) => (entry.Name, Label: Label("autograb", entry.Name, i), JobName: AutoDownloaderJobNames.Autograb(entry, i)))
            .Concat(settings.HardcoverList.Select((entry, i) => (entry.Name, Label: Label("hardcover_list", entry.Name, i), JobName: AutoDownloaderJobNames.HardcoverList(entry, i))))
            .Concat(settings.FileList.Select((entry, i) => (entry.Name, Label: Label("file_list", entry.Name, i), JobName: AutoDownloaderJobNames.FileList(entry, i))))
            .Concat(settings.BookmarksList.Select((entry, i) => (entry.Name, Label: Label("bookmarks_list", entry.Name, i), JobName: AutoDownloaderJobNames.BookmarksList(entry))))
            .ToList();

        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, label, jobName) in blocks)
        {
            if (name is not null)
            {
                CheckName(name, label);
            }

            if (seen.TryGetValue(jobName, out var earlier))
            {
                throw Invalid($"{earlier} and {label} have the same name; every autograb and list needs its own.");
            }

            seen[jobName] = label;
        }

        var libraries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < settings.Library.Count; i++)
        {
            if (settings.Library[i].Name is not { } name)
            {
                continue;
            }

            var label = Label("library", name, i);
            if (name.Length == 0 || name.Trim() != name)
            {
                throw Invalid($"{label} has a 'name' that is empty or starts or ends with a space.");
            }

            if (libraries.TryGetValue(name, out var earlier))
            {
                throw Invalid($"{earlier} and {label} have the same name; every library needs its own.");
            }

            libraries[name] = label;
        }

        var qbittorrents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < settings.QBittorrent.Count; i++)
        {
            if (settings.QBittorrent[i].Name is not { } name)
            {
                continue;
            }

            var label = Label("qbittorrent", name, i);
            if (name.Length == 0 || name.Trim() != name)
            {
                throw Invalid($"{label} has a 'name' that is empty or starts or ends with a space.");
            }

            if (qbittorrents.TryGetValue(name, out var earlier))
            {
                throw Invalid($"{earlier} and {label} have the same name; every qBittorrent needs its own.");
            }

            qbittorrents[name] = label;
        }
    }

    /// <summary>
    /// Checks each block's `client` and `save_path`: a `client` names a `[[qbittorrent]]`, and a `save_path` is absolute,
    /// as qBittorrent sees it, so in its own form (`/data/books`, or `D:\Books` for a qBittorrent on Windows).
    /// </summary>
    public static void ValidateDownloadPlacements(FetchshelfSettings settings)
    {
        var blocks = settings.Autograb.Select((entry, i) => (Label: Label("autograb", entry.Name, i), entry.Client, entry.SavePath))
            .Concat(settings.HardcoverList.Select((entry, i) => (Label: Label("hardcover_list", entry.Name, i), entry.Client, entry.SavePath)))
            .Concat(settings.FileList.Select((entry, i) => (Label: Label("file_list", entry.Name, i), entry.Client, entry.SavePath)))
            .Concat(settings.BookmarksList.Select((entry, i) => (Label: Label("bookmarks_list", entry.Name, i), entry.Client, entry.SavePath)))
            .Concat(settings.Tag.Select((entry, i) => (Label: Label("tag", name: null, i), entry.Client, entry.SavePath)))
            .ToList();
        if (settings.Follow is { } follow)
        {
            blocks.Add(("[follow]", follow.Client, follow.SavePath));
        }

        if (settings.Upgrade is { } upgrade)
        {
            blocks.Add(("[upgrade]", upgrade.Client, upgrade.SavePath));
        }

        foreach (var (label, client, savePath) in blocks)
        {
            if (client is not null && !settings.QBittorrent.Any(q => string.Equals(q.Name, client, StringComparison.OrdinalIgnoreCase)))
            {
                var names = settings.QBittorrent.Select(q => q.Name).OfType<string>().ToList();
                throw Invalid(
                    $"{label} has client = \"{client}\", but no [[qbittorrent]] section has that 'name'"
                    + (names.Count == 0 ? "." : $"; the names are {string.Join(", ", names.Select(n => $"\"{n}\""))}."));
            }

            if (savePath is not null && !IsAbsolutePath(savePath))
            {
                throw Invalid(
                    $"{label} has a 'save_path' that is not an absolute path: '{savePath}'. It is the folder as qBittorrent sees it, "
                    + "such as \"/data/audiobooks\".");
            }
        }
    }

    /// <summary>Whether a path is absolute on Linux, macOS or Windows: qBittorrent may run on another system than Fetchshelf.</summary>
    private static bool IsAbsolutePath(string path) =>
        path.StartsWith('/') || path.StartsWith(@"\\", StringComparison.Ordinal)
        || (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/');

    /// <summary>
    /// Checks every `[[notify]]` block and `web_url`. The URLs are secrets, so no message repeats one: it names the block
    /// and says what is wrong with the setting.
    /// </summary>
    public static void ValidateNotify(FetchshelfSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.WebUrl) && !IsWebAddress(settings.WebUrl))
        {
            throw Invalid($"'web_url' must be an http or https address, such as \"https://fetchshelf.example.net\"; got '{settings.WebUrl}'.");
        }

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < settings.Notify.Count; i++)
        {
            var entry = settings.Notify[i];
            var label = Label("notify", entry.Name, i);
            if (entry.Name is { } name && (name.Length == 0 || name.Trim() != name))
            {
                throw Invalid($"{label} has a 'name' that is empty or starts or ends with a space.");
            }

            var effectiveName = NotifyTarget.NameFor(entry, i);
            if (names.TryGetValue(effectiveName, out var earlier))
            {
                throw Invalid($"{earlier} and {label} have the same name; every [[notify]] needs its own.");
            }

            names[effectiveName] = label;

            if (string.IsNullOrWhiteSpace(entry.Url))
            {
                throw Invalid($"{label} needs a 'url' or a 'url_file'.");
            }

            if (!IsWebAddress(entry.Url))
            {
                // Not repeated: the address is a secret.
                throw Invalid($"{label} has a 'url' that is not an http or https address.");
            }

            if (!NotificationFormatNames.TryParse(entry.Format, out _))
            {
                throw Invalid($"{label} has an unknown 'format' '{entry.Format}'; expected one of {NotificationFormatNames.NameList}.");
            }

            if (entry.Events.Count == 0)
            {
                throw Invalid($"{label} has no 'events'; list the events to send, or [\"all\"].");
            }

            var unknown = entry.Events.FirstOrDefault(e => e != NotificationEvents.AllName && !NotificationEvents.TryParse(e, out _));
            if (unknown is not null)
            {
                throw Invalid($"{label} has an unknown event '{unknown}' in 'events'; expected \"all\" or any of {NotificationEvents.NameList}.");
            }
        }
    }

    private static bool IsWebAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host);

    private static void CheckName(string name, string label)
    {
        if (name.Length == 0 || name.Trim() != name)
        {
            throw Invalid($"{label} has a 'name' that is empty or starts or ends with a space.");
        }

        if (JobNames.Reserved.FirstOrDefault(reserved => string.Equals(reserved, name, StringComparison.OrdinalIgnoreCase)) is { } taken)
        {
            throw Invalid($"{label}: '{taken}' is the name of a built-in job; choose another name.");
        }

        if (GeneratedJobNamePattern().IsMatch(name))
        {
            throw Invalid($"{label}: names like '{name}' are given to blocks without a name; choose another name.");
        }
    }

    [GeneratedRegex(@"^((autograb|hardcover_list|file_list)\[\d+\]|bookmarks_list)$", RegexOptions.IgnoreCase)]
    private static partial Regex GeneratedJobNamePattern();

    /// <summary>
    /// Converts the filter of every <c>[[autograb]]</c>, <c>[[hardcover_list]]</c>, <c>[[file_list]]</c> and <c>[[bookmarks_list]]</c> grab block
    /// and <c>[[tag]]</c> rule as their jobs will, and checks its bounds. Runs after the top-level <c>languages</c> are
    /// handed down, so an inherited language is checked in each block it reaches.
    /// </summary>
    public static void ValidateFilters(FetchshelfSettings settings)
    {
        for (var i = 0; i < settings.Autograb.Count; i++)
        {
            ValidateFilter(settings.Autograb[i], Label("autograb", settings.Autograb[i].Name, i));
        }

        for (var i = 0; i < settings.HardcoverList.Count; i++)
        {
            var list = settings.HardcoverList[i];
            for (var g = 0; g < list.Grab.Count; g++)
            {
                ValidateFilter(list.Grab[g], $"grab block {g + 1} of {Label("hardcover_list", list.Name, i)}");
            }
        }

        for (var i = 0; i < settings.FileList.Count; i++)
        {
            var list = settings.FileList[i];
            for (var g = 0; g < list.Grab.Count; g++)
            {
                ValidateFilter(list.Grab[g], $"grab block {g + 1} of {Label("file_list", list.Name, i)}");
            }
        }

        for (var i = 0; i < settings.BookmarksList.Count; i++)
        {
            var list = settings.BookmarksList[i];
            for (var g = 0; g < list.Grab.Count; g++)
            {
                ValidateFilter(list.Grab[g], $"grab block {g + 1} of {Label("bookmarks_list", list.Name, i)}");
            }
        }

        for (var g = 0; g < (settings.Upgrade?.Grab.Count ?? 0); g++)
        {
            ValidateFilter(settings.Upgrade!.Grab[g], $"grab block {g + 1} of the [upgrade] section");
        }

        for (var g = 0; g < (settings.Follow?.Grab.Count ?? 0); g++)
        {
            ValidateFilter(settings.Follow!.Grab[g], $"grab block {g + 1} of the [follow] section");
        }

        for (var i = 0; i < settings.Tag.Count; i++)
        {
            ValidateFilter(settings.Tag[i], Label("tag", settings.Tag[i].Name, i));
        }
    }

    private static void ValidateFilter(SharedFilterConfig config, string label)
    {
        TorrentFilter filter;
        try
        {
            filter = SharedFilterConfigMapper.ToTorrentFilter(config);
        }
        catch (ConfigurationException ex)
        {
            throw Invalid($"{label}: {ex.Message.Replace("Invalid configuration: ", "", StringComparison.Ordinal)}");
        }

        CheckBounds("min_seeders", filter.MinSeeders, "max_seeders", filter.MaxSeeders, label);
        CheckBounds("min_leechers", filter.MinLeechers, "max_leechers", filter.MaxLeechers, label);
        CheckBounds("min_snatched", filter.MinSnatched, "max_snatched", filter.MaxSnatched, label);
        CheckAtLeast("max_authors", filter.MaxAuthors, 1, label);

        if (filter.MinSizeBytes > filter.MaxSizeBytes)
        {
            throw Invalid($"{label} has a 'min_size' ({config.MinSize}) above its 'max_size' ({config.MaxSize}).");
        }

        if (filter.UploadedAfter > filter.UploadedBefore)
        {
            throw Invalid($"{label} has an 'uploaded_after' ({config.UploadedAfter}) later than its 'uploaded_before' ({config.UploadedBefore}).");
        }
    }

    public const string SizeExample = "expected a number and a unit, such as \"500 MiB\" or \"1.5 GB\"";

    /// <summary>A size in MAM's syntax as bytes, or null when it can't be read.</summary>
    public static long? TryParseSize(string size)
    {
        try
        {
            return MamSizeParser.ParseBytes(size);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return null;
        }
    }

    private static void CheckInterval(string setting, int? minutes, string? label)
    {
        if (minutes is < 0 or > MaxIntervalMinutes)
        {
            throw Invalid($"{Where(setting, label)} must be between 0 (run only from the Jobs page) and {MaxIntervalMinutes} minutes (30 days); got {minutes}.");
        }
    }

    /// <summary>A block's own `unsat_buffer`, `wedge_buffer` and `max_active_downloads`, as an autograb's are checked.</summary>
    private static void CheckBlockBudgets(int? unsatBuffer, int? wedgeBuffer, int? maxActiveDownloads, string label)
    {
        CheckAtLeast("unsat_buffer", unsatBuffer, 0, label);
        CheckAtLeast("wedge_buffer", wedgeBuffer, 0, label);
        CheckAtLeast("max_active_downloads", maxActiveDownloads, 1, label);
    }

    private static void CheckAtLeast(string setting, long? value, long minimum, string? label)
    {
        if (value < minimum)
        {
            throw Invalid($"{Where(setting, label)} must be {minimum} or more; got {value}.");
        }
    }

    /// <summary>A category-and-tags table with neither is most likely a mistake: it would do nothing.</summary>
    private static void CheckDoesSomething(string setting, QBittorrentCategoryAndTags? value, string label)
    {
        if (value is not null && string.IsNullOrEmpty(value.Category) && value.Tags.Count == 0)
        {
            throw Invalid($"{Where(setting, label)} sets neither a 'category' nor 'tags', so it would do nothing; set one or remove the table.");
        }
    }

    private static void CheckBounds(string minSetting, long? min, string maxSetting, long? max, string label)
    {
        CheckAtLeast(minSetting, min, 0, label);
        CheckAtLeast(maxSetting, max, 0, label);
        if (min > max)
        {
            throw Invalid($"{label} has a '{minSetting}' ({min}) above its '{maxSetting}' ({max}).");
        }
    }

    private static string Where(string setting, string? label) => label is null ? $"'{setting}'" : $"'{setting}' in {label}";

    /// <summary>"the [[autograb]] 'Bookmarks'", or "the 2nd [[autograb]] section" for one without a name.</summary>
    public static string Label(string section, string? name, int index) =>
        string.IsNullOrWhiteSpace(name) ? $"the {Ordinal(index + 1)} [[{section}]] section" : $"the [[{section}]] '{name}'";

    private static string Ordinal(int number) => (number % 100) switch
    {
        11 or 12 or 13 => $"{number}th",
        _ => (number % 10) switch
        {
            1 => $"{number}st",
            2 => $"{number}nd",
            3 => $"{number}rd",
            _ => $"{number}th",
        },
    };

    private static string Format(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static ConfigurationException Invalid(string message) => new($"Invalid configuration: {message}");
}
