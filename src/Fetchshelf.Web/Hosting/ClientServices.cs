using Fetchshelf.Clients.Abs;
using Fetchshelf.Clients.Covers;
using Fetchshelf.Clients.Hardcover;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Clients.QBittorrent;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Account;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.MamCalls;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Web.Audiobookshelf;
using Fetchshelf.Web.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fetchshelf.Web.Hosting;

/// <summary>The clients of the services Fetchshelf talks to: MAM, qBittorrent, and, when configured, Audiobookshelf and Hardcover.</summary>
public static class ClientServices
{
    public static IServiceCollection AddMam(this IServiceCollection services, FetchshelfSettings settings)
    {
        services.AddSingleton(new MamClientOptions
        {
            MamId = settings.MamId,
            UserAgent = $"Fetchshelf/{AppVersion.Current}",
            LogCalls = settings.LogMamCalls,
        });
        services.AddHttpClient("mam").ConfigureHttpClient((sp, client) =>
        {
            var mamOptions = sp.GetRequiredService<MamClientOptions>();
            client.Timeout = mamOptions.Timeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd(mamOptions.UserAgent);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            UseCookies = false, // MamClient sets the mam_id cookie itself
            AllowAutoRedirect = false, // a redirect leads outside MAM's API, often to its login page; MamClient reports it
        });
        // MamClient is a singleton: one mam_id account => one rate-limited client instance.
        services.AddSingleton(sp => new MamClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("mam"),
            sp.GetRequiredService<MamClientOptions>(),
            logger: sp.GetRequiredService<ILogger<MamClient>>()));
        services.AddSingleton<IMetadataLookup, MamMetadataLookup>();
        services.AddSingleton<MamAccessGate>();
        services.AddSingleton<MamPageGate>();
        // Every call made to MAM, for the MAM API page.
        services.AddSingleton(sp => new MamCallRecorder(
            sp.GetRequiredService<IDbContextFactory<FetchshelfDbContext>>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<MamCallRecorder>>()));
        services.AddHostedService<MamCallRecording>();
        if (settings.BackgroundJobsEnabled)
        {
            // The account's numbers from the start, not only once a job has read them.
            services.AddHostedService<AccountStartupRead>();
            services.AddSingleton(sp => new AccountSnapshotRecorder(
                sp.GetRequiredService<IDbContextFactory<FetchshelfDbContext>>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<AccountSnapshotRecorder>>()));
            services.AddHostedService<AccountSnapshotRecording>();
        }

        return services;
    }

    /// <summary>
    /// The qBittorrent clients, and the configured `[[qbittorrent]]` connections as a list of clients, built per scope,
    /// for the runners that work with every one of them.
    /// </summary>
    public static IServiceCollection AddQBittorrent(this IServiceCollection services, FetchshelfSettings settings)
    {
        services.AddHttpClient("qbittorrent");
        services.AddSingleton<QBittorrentClientFactory>();
        services.AddSingleton<QBittorrentPresenceCache>();
        services.AddScoped<IReadOnlyList<QBittorrentClient>>(sp =>
            QBittorrentConnections.Build(settings, sp.GetRequiredService<QBittorrentClientFactory>()).Select(c => c.Client).ToList());
        return services;
    }

    /// <summary>The Audiobookshelf client and the matcher, when `[audiobookshelf]` is configured.</summary>
    public static IServiceCollection AddAudiobookshelf(this IServiceCollection services, FetchshelfSettings settings)
    {
        if (settings.Audiobookshelf is not { } absSettings)
        {
            return services;
        }

        services.AddSingleton(new AbsClientOptions { BaseUrl = absSettings.Url, Token = absSettings.Token, MamGenreNames = settings.Genres });
        services.AddHttpClient("abs");
        services.AddSingleton(sp => new AbsClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("abs"), sp.GetRequiredService<AbsClientOptions>()));
        services.AddSingleton(new AbsMatcherOptions(absSettings.FetchshelfToAbsMapping(), absSettings.MediaTypeNames()));
        services.AddScoped<AbsMatcher>();
        services.AddScoped<AbsCollectionSync>();
        if (absSettings.ScanLibrary)
        {
            // The event store tells the queue of every folder whose files changed; the sender asks for the scans.
            services.AddSingleton<AbsScanQueue>();
            services.AddSingleton<IAbsScanQueue>(sp => sp.GetRequiredService<AbsScanQueue>());
            services.AddHostedService<AbsScanSender>();
        }

        return services;
    }

    /// <summary>The Hardcover client and the source of list books, when `[hardcover]` is configured.</summary>
    public static IServiceCollection AddHardcover(this IServiceCollection services, FetchshelfSettings settings)
    {
        if (settings.Hardcover is not { } hardcoverSettings)
        {
            return services;
        }

        services.AddSingleton(new HardcoverClientOptions { Token = hardcoverSettings.Token, UserAgent = $"Fetchshelf/{AppVersion.Current}" });
        services.AddHttpClient("hardcover");
        services.AddSingleton(sp => new HardcoverClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("hardcover"), sp.GetRequiredService<HardcoverClientOptions>()));
        // A singleton, so the token's user is looked up once rather than on every run.
        services.AddSingleton(sp => new HardcoverBookSource(sp.GetRequiredService<HardcoverClient>()));
        return services;
    }

    /// <summary>
    /// The cover sources, when `covers` is above 0 or `[search] covers` is on: Hardcover (with the `[hardcover]` token),
    /// then Open Library, then Audnexus for audiobooks. The Link job's chain is one per scope, so a source that refuses is
    /// left out for the rest of one Link run only; the clients and sources are singletons, so their spacing between
    /// requests holds across runs and pages.
    /// </summary>
    public static IServiceCollection AddCoverSources(this IServiceCollection services, FetchshelfSettings settings)
    {
        if (settings.CoversPerRun <= 0 && !settings.Search.Covers)
        {
            return services;
        }

        services.TryAddSingleton(new CoverClientOptions { UserAgent = $"Fetchshelf/{AppVersion.Current}" });
        services.AddHttpClient("covers", client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton(sp => new OpenLibraryClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("covers"), sp.GetRequiredService<CoverClientOptions>()));
        services.AddSingleton(sp => new AudnexusClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("covers"), sp.GetRequiredService<CoverClientOptions>()));
        services.AddSingleton(sp => new ImageClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("covers"), sp.GetRequiredService<CoverClientOptions>()));
        var withHardcover = settings.Hardcover is not null;
        services.AddSingleton(sp => new CoverSourceList(
        [
            .. withHardcover ? [new HardcoverCoverSource(sp.GetRequiredService<HardcoverClient>(), sp.GetRequiredService<ImageClient>())] : Array.Empty<ICoverSource>(),
            new OpenLibraryCoverSource(sp.GetRequiredService<OpenLibraryClient>()),
            new AudnexusCoverSource(sp.GetRequiredService<AudnexusClient>()),
        ]));
        if (settings.CoversPerRun > 0)
        {
            services.AddScoped<ICoverSource>(sp => new ChainedCoverSource(
                sp.GetRequiredService<CoverSourceList>().Sources, sp.GetRequiredService<ILogger<ChainedCoverSource>>()));
        }

        if (settings.Search.Covers)
        {
            services.AddSingleton<SearchCoverLookup>();
        }

        return services;
    }

    /// <summary>
    /// The sources the Link job looks books up at (`metadata_lookups`): Hardcover with `[hardcover]`, then Open Library's
    /// book API. Only with `metadata_lookups` above 0, so nothing is sent until it is set. One chain per scope, so a source
    /// that refuses is left alone for the rest of that run.
    /// </summary>
    public static IServiceCollection AddBookLookupSources(this IServiceCollection services, FetchshelfSettings settings)
    {
        if (settings.MetadataLookups <= 0)
        {
            return services;
        }

        services.TryAddSingleton(new CoverClientOptions { UserAgent = $"Fetchshelf/{AppVersion.Current}" });
        services.AddHttpClient("book-lookups", client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton(sp => new OpenLibraryBooksClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("book-lookups"), sp.GetRequiredService<CoverClientOptions>()));
        var withHardcover = settings.Hardcover is not null;
        services.AddSingleton(sp => new BookLookupSourceList(
        [
            .. withHardcover ? [new HardcoverLookupSource(sp.GetRequiredService<HardcoverClient>())] : Array.Empty<IBookLookupSource>(),
            new OpenLibraryLookupSource(sp.GetRequiredService<OpenLibraryBooksClient>()),
        ]));
        services.AddScoped<IBookLookupSource>(sp => new ChainedBookLookupSource(
            sp.GetRequiredService<BookLookupSourceList>().Sources, sp.GetRequiredService<ILogger<ChainedBookLookupSource>>(),
            sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
