using Fetchshelf.Clients.Abs;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Web.Jobs;

namespace Fetchshelf.Web.Hosting;

/// <summary>
/// The runners behind the jobs, each registered by type. The settings values they are built with are registered once, as
/// option records or as the configured lists, so a runner takes them by type rather than by position: a new setting for
/// a runner goes into its options record.
/// </summary>
public static class RunnerServices
{
    /// <summary>The library organizer: the format lists, the libraries, and the Link and Clean runners.</summary>
    public static IServiceCollection AddOrganizer(this IServiceCollection services, FetchshelfSettings settings)
    {
        services.AddSingleton(new FormatPreferenceLists
        {
            AudioTypes = settings.AudioTypes,
            EbookTypes = settings.EbookTypes,
            ComicTypes = settings.ComicTypes,
            MusicTypes = settings.MusicTypes,
            RadioTypes = settings.RadioTypes,
            Libraries = settings.Library
                .Where(library => library.Name is not null && (library.AudioTypes is not null || library.EbookTypes is not null || library.ComicTypes is not null))
                .ToDictionary(library => library.Name!, library => new LibraryFormatLists(library.AudioTypes, library.EbookTypes, library.ComicTypes), StringComparer.Ordinal),
        });
        services.AddSingleton<IReadOnlyList<Library>>(settings.Library);
        // Selection takes the format lists of the library a torrent will be linked into.
        services.AddSingleton(new SelectionLibraries(
            settings.Library.Select(library => new SelectionLibrary(
                library.ToMatchRule(), new LibraryFormatLists(library.AudioTypes, library.EbookTypes, library.ComicTypes))).ToList(),
            (client, savePath) => (client is null
                    ? settings.QBittorrent.FirstOrDefault()
                    : settings.QBittorrent.FirstOrDefault(c => string.Equals(c.Name, client, StringComparison.OrdinalIgnoreCase)))
                is { } connection ? PathMapper.Translate(connection.PathMapping, savePath) : savePath));
        services.AddSingleton(new LinkRunnerOptions(
            settings.ExcludeNarratorInLibraryDir,
            settings.Languages.Count > 0 && LanguageNameResolver.TryResolve(settings.Languages[0], out var firstLanguage) ? firstLanguage : null,
            MamGenreNames: settings.Genres,
            LookedUpDescription: settings.LookedUpDescription));
        services.AddScoped<ClientStatusChecker>();
        services.AddScoped<LinkRunner>();
        services.AddSingleton(new CoverWriterOptions(settings.CoversPerRun));
        // Covers come from the books' files, then from a cover source when one is registered; never from MAM.
        services.AddScoped(sp => new CoverWriter(
            sp.GetRequiredService<FetchshelfDbContext>(), sp.GetRequiredService<IReadOnlyList<Library>>(), sp.GetRequiredService<CoverWriterOptions>(),
            sp.GetService<ICoverSource>(), sp.GetRequiredService<LibraryWriteGate>(), sp.GetRequiredService<ILogger<CoverWriter>>()));
        services.AddSingleton(new BookLookupOptions(settings.MetadataLookups, settings.Genres, settings.LookedUpDescription));
        services.AddScoped(sp => new BookLookupWriter(
            sp.GetRequiredService<FetchshelfDbContext>(), sp.GetRequiredService<BookLookupOptions>(), sp.GetService<IBookLookupSource>(),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<BookLookupWriter>>(),
            sp.GetRequiredService<IReadOnlyList<Library>>(), sp.GetRequiredService<LibraryWriteGate>(), sp.GetService<AbsClient>()));
        if (settings.ReadStatusFromHardcover)
        {
            // The configuration refuses read_status_from_hardcover without [hardcover], so the client is registered.
            services.AddScoped<Fetchshelf.Data.Catalog.HardcoverReadRunner>();
        }

        services.AddSingleton<LibraryCheckResults>();
        services.AddScoped<LibraryChecker>();
        services.AddScoped<DownloadProgressChecker>();
        services.AddScoped<Cleaner>();
        services.AddSingleton<LibraryWriteGate>();
        if (settings.Seeding is { } seeding)
        {
            services.AddSingleton(seeding);
            services.AddScoped<SeedingRunner>();
            if (seeding.WarnBeforeRemoval)
            {
                services.AddSingleton(new SeedingHold(seeding.Requirement));
            }
        }

        // The Torrents page's bulk actions, run in the background one at a time.
        services.AddSingleton<BulkOperationQueue>();
        services.AddScoped<BulkActionRunner>();
        services.AddScoped<LibraryCheckBulkRunner>();
        services.AddScoped<FindsBulkRunner>();
        services.AddScoped<ListItemsBulkRunner>();
        services.AddHostedService<BulkOperationWorker>();
        return services;
    }

    /// <summary>
    /// The auto-downloader: the tag rules, selection, the runner of every kind of block that is configured, the safety
    /// buffers and the Download runner.
    /// </summary>
    public static IServiceCollection AddAutoDownloader(this IServiceCollection services, FetchshelfSettings settings)
    {
        services.AddSingleton<IReadOnlyList<TagRule>>(settings.Tag
            .Select(t => new TagRule
            {
                Filter = SharedFilterConfigMapper.ToTorrentFilter(t),
                Category = t.Category,
                Tags = t.Tags,
                Client = t.Client,
                SavePath = t.SavePath,
            })
            .ToList());
        services.AddScoped<SelectionRunner>();
        services.AddScoped<AutograbberRunner>();
        // Lists can be set on the Lists page, so their services are there without a list in config.toml.
        services.AddSingleton(sp => new ListCatalog(settings, sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<ILogger<ListCatalog>>()));
        services.AddScoped<ListImporter>();
        services.AddScoped<ListService>();
        services.AddScoped<PageListStore>();

        if (settings.Follow is { } followSettings)
        {
            services.AddSingleton(followSettings);
            services.AddSingleton(new FollowRunnerOptions(
                settings.Languages.Count > 0 && LanguageNameResolver.TryResolve(settings.Languages[0], out var followLanguage) ? followLanguage : null));
            services.AddScoped<FollowRunner>();
            if (followSettings.AudiobookshelfSeries != FollowSyncMode.Off)
            {
                // The Follow job finds it by its optional parameter; [audiobookshelf] is required with it.
                services.AddScoped<AudiobookshelfSeriesSync>();
            }

            if (followSettings.FollowsFromHardcover)
            {
                // Found the same way; [hardcover] is required with it, so its client is registered.
                services.AddSingleton<IHardcoverFollowSource>(sp => new HardcoverFollowSource(sp.GetRequiredService<Fetchshelf.Clients.Hardcover.HardcoverClient>()));
                services.AddScoped<HardcoverFollowSync>();
            }

            services.AddScoped<FollowService>();
        }

        if (settings.Upgrade is { } upgradeSettings)
        {
            services.AddSingleton(upgradeSettings);
            services.AddScoped<UpgradeRunner>();
        }

        if (settings.Bonus is { } bonusSettings)
        {
            services.AddSingleton(bonusSettings);
            services.AddScoped<BonusRunner>();
        }

        // The buffers each queued torrent is held to: the Download job checks them, the Account page shows what they leave.
        services.AddSingleton(sp =>
        {
            var lists = sp.GetRequiredService<ListCatalog>();
            return new SafetyBuffers(settings.UnsatBuffer, settings.WedgeBuffer, () => BlockBuffersOf(settings, lists.Lists));
        });
        services.AddSingleton(new DownloadRunnerOptions(settings.MinRatio, settings.AddTorrentsStopped));
        services.AddScoped<DownloadRunner>();
        services.AddScoped<RetroactiveTagApplier>();
        return services;
    }

    /// <summary>
    /// Every block's own buffers, under the grabber name its selections carry: a named autograb's name, a list's job
    /// name, `Upgrade`, every "Follow: …" name for `[follow]`, and the Search page's for `[search]`.
    /// </summary>
    public static IReadOnlyList<BlockBuffers> BlockBuffersOf(FetchshelfSettings settings, IReadOnlyList<ListDefinition> lists) =>
        settings.Autograb.Where(a => a.Name is not null).Select(a => new BlockBuffers(a.Name!, a.UnsatBuffer, a.WedgeBuffer))
            .Concat(lists.Select(list => new BlockBuffers(list.JobName, list.UnsatBuffer, list.WedgeBuffer)))
            .Concat(settings.Upgrade is { } upgrade ? [new BlockBuffers(JobNames.Upgrade, upgrade.UnsatBuffer, upgrade.WedgeBuffer)] : [])
            .Concat(settings.Follow is { } follow ? [new BlockBuffers(FollowRunner.GrabberPrefix, follow.UnsatBuffer, follow.WedgeBuffer, IsPrefix: true)] : [])
            .Concat(settings.Search is { UnsatBuffer: not null } or { WedgeBuffer: not null }
                ? [new BlockBuffers(JobNames.ManualSearchGrabber, settings.Search.UnsatBuffer, settings.Search.WedgeBuffer)]
                : [])
            .ToList();
}
