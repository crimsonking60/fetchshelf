using Fetchshelf.Core.Jobs;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Web.Metrics;
using Fetchshelf.Web.Catalog;
using Fetchshelf.Web.Login;
using Fetchshelf.Web.Opds;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog;

namespace Fetchshelf.Web.Hosting;

/// <summary>What the host is built with, besides the command line.</summary>
/// <param name="Paths">Where the configuration file, the database and the log folder are.</param>
public sealed record FetchshelfAppOptions(FetchshelfPaths Paths);

/// <summary>A built app, with the settings it was built from and the `[backup]` folder, if any, resolved to a full path.</summary>
public sealed record FetchshelfBuiltApp(WebApplication App, FetchshelfSettings Settings, string? BackupFolder);

/// <summary>
/// The Fetchshelf host: <see cref="Build"/> puts the app together, from loading the configuration to the middleware, and
/// <see cref="RunAsync"/> is the whole life of the process, command-line modes included.
/// </summary>
public static class FetchshelfApp
{
    /// <summary>
    /// Builds the app: loads the configuration, registers every service and maps the endpoints. It doesn't touch the
    /// database. <c>builder.Build()</c> runs on the caller's path, which <c>WebApplicationFactory</c> relies on.
    /// </summary>
    /// <exception cref="ConfigurationException">The configuration can't be used; the message says why.</exception>
    public static FetchshelfBuiltApp Build(string[] args, FetchshelfAppOptions options)
    {
        var paths = options.Paths;
        var builder = WebApplication.CreateBuilder(args);
        builder.Host.UseSerilog(dispose: true);

        var settings = ConfigLoader.Load(paths.ConfigFile);
        Directory.CreateDirectory(paths.DataFolder);
        // The backup folder can only be checked once the data file's place is known: a relative one is under its folder.
        var backupFolder = settings.Backup?.ResolveFolder(paths.DataFile);

        builder.WebHost.UseUrls(ListenAddress.Build(settings));
        if (AllowedHosts.For(settings) is { } allowedHosts)
        {
            // ASP.NET Core's host filtering reads this, and answers any other Host with HTTP 400 before a page runs.
            builder.Configuration["AllowedHosts"] = allowedHosts;
        }

        builder.Services.AddSingleton(settings);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services
            .AddFetchshelfData(paths)
            .AddFetchshelfNotifications(settings)
            .AddQBittorrent(settings)
            .AddMam(settings)
            .AddAudiobookshelf(settings)
            .AddHardcover(settings)
            .AddCoverSources(settings)
            .AddBookLookupSources(settings)
            .AddOrganizer(settings)
            .AddAutoDownloader(settings)
            .AddFetchshelfJobs(settings)
            .AddFetchshelfWeb(settings, paths)
            .AddFetchshelfLogin(settings, paths);

        var app = builder.Build();
        foreach (var warning in settings.Warnings)
        {
            app.Logger.LogWarning("Configuration: {Warning}", warning);
        }

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler("/Error");
        }

        // A page that isn't there, such as a list or torrent that is gone, or a request refused, says so instead of coming back blank. Only for a
        // page opened in the browser: OPDS readers, the metrics and health endpoints and htmx's requests get the bare status.
        app.UseWhen(
            context => HttpMethods.IsGet(context.Request.Method) && !context.Request.Headers.ContainsKey("HX-Request")
                && !context.Request.Path.StartsWithSegments("/opds") && !context.Request.Path.StartsWithSegments("/metrics")
                && !context.Request.Path.StartsWithSegments("/health"),
            branch => branch.UseStatusCodePagesWithReExecute("/status/{0}"));
        app.UseRouting();
        // With `password_hash`, every endpoint below asks for the login unless it is marked AllowAnonymous.
        app.UseAuthentication();
        app.UseAuthorization();
        // The stylesheets, scripts and icons, which the login page needs too.
        app.MapStaticAssets().AllowAnonymous();
        app.MapRazorPages()
           .WithStaticAssets();
        // The Queue page was called Selected until 2026.11; old bookmarks and links still reach it.
        app.MapGet("/selected", (HttpContext context) => Results.Redirect("/queue" + context.Request.QueryString, permanent: true));
        // The home page is `home_page`, else the menu's first page (Books by default). The Search page was the home page
        // until 2026.12, at "/": an old link to a search, which has a query string, still reaches it.
        app.MapGet("/", (HttpContext context, FetchshelfSettings settings, ListCatalog listCatalog) => Results.Redirect(
            context.Request.QueryString.HasValue
                ? "/search" + context.Request.QueryString
                : ViewComponents.MainNavViewComponent.HomeUrl(settings, listCatalog)));
        app.MapThemeEndpoint();
        // Docker's health check and monitoring can't log in.
        app.MapHealthChecks("/health").AllowAnonymous();
        if (settings.Metrics)
        {
            // No login even with `password_hash`, as Prometheus can't log in; allowed_hosts applies as to every endpoint.
            app.MapGet("/metrics", async (MetricsCollector collector, CancellationToken ct) =>
                Results.Text(PrometheusText.Format(await collector.CollectAsync(ct)), PrometheusText.ContentType))
                .AllowAnonymous();
        }

        app.MapBookEndpoints();
        if (settings.Opds is { } opds)
        {
            app.MapOpdsEndpoints(opds);
        }

        return new FetchshelfBuiltApp(app, settings, backupFolder);
    }

    /// <summary>
    /// Runs Fetchshelf: <c>--healthcheck</c>, <c>--hash-password</c> and <c>--check-config</c> answer and exit; otherwise it builds the app,
    /// backs up and upgrades the database, registers the jobs and serves until stopped. Returns the process's exit code.
    /// </summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var paths = FetchshelfPaths.FromArgumentsOrEnvironment(args);
        if (args.Contains(HealthProbe.Argument))
        {
            return await HealthProbe.RunAsync(paths.ConfigFile, TimeSpan.FromSeconds(5));
        }

        if (args.Contains(PasswordHashCommand.Argument))
        {
            return PasswordHashCommand.Run(Console.In, Console.Out, Console.Error, interactive: !Console.IsInputRedirected);
        }

        if (args.Contains(ConfigCheck.Argument))
        {
            return ConfigCheck.Run(paths.ConfigFile, Console.Out, paths.DataFile);
        }

        var logLevel = Environment.GetEnvironmentVariable("FETCHSHELF_LOG");
        Log.Logger = FetchshelfLogging
            .Build(paths.LogFolder, logLevel)
            .CreateLogger();
        Log.Information("Fetchshelf {Version} starting", AppVersion.Current);
        if (FetchshelfLogging.LevelWarning(logLevel) is { } levelWarning)
        {
            Log.Warning("{Warning}", levelWarning);
        }

        FetchshelfBuiltApp built;
        try
        {
            built = Build(args, new FetchshelfAppOptions(paths));
        }
        catch (ConfigurationException ex)
        {
            Log.Fatal("Cannot start with {ConfigFile}: {Reason:l}", paths.ConfigFile, ex.Message);
            await Log.CloseAndFlushAsync();
            return 1;
        }

        var (app, settings, backupFolder) = built;
        if (!PrepareDatabase(app, settings, paths, backupFolder))
        {
            await Log.CloseAndFlushAsync();
            return 1;
        }

        if (settings.BackgroundJobsEnabled)
        {
            FetchshelfJobs.RegisterOrganizerJobs(app.Services, settings, paths.DataFile, backupFolder);
            FetchshelfJobs.RegisterAutoDownloaderJobs(app.Services, settings);
        }

        FetchshelfJobs.ConnectMamCalls(app.Services);
        if (NotificationServices.NotificationsOn(settings))
        {
            FetchshelfJobs.ConnectMamNotifications(app.Services);
        }

        if (settings.BackgroundJobsEnabled)
        {
            FetchshelfJobs.ConnectAccountSnapshots(app.Services);
        }

        // The lists set on the Lists page, checked against the file. Before the job runs are read: a list renamed since
        // they were written has its runs moved to its new name.
        await app.Services.GetRequiredService<ListCatalog>().LoadAsync();

        // Before the schedulers start, which plan each job's first run from its last one.
        var jobRegistry = app.Services.GetRequiredService<IJobRegistry>();
        await jobRegistry.LoadLastRunsAsync();
        app.Lifetime.ApplicationStopping.Register(jobRegistry.InterruptAll);

        // The runs the shutdown stopped are written in the background once they have ended; give them a moment to end and reach
        // the database. This waits once the hosted services have stopped but before the host is disposed, as the writes need its
        // services. Any run that isn't written by then is marked interrupted at the next start.
        app.Lifetime.ApplicationStopped.Register(() =>
        {
            async Task RecordedAsync()
            {
                await jobRegistry.RunsEndedAsync();
                await jobRegistry.RunRecordsWrittenAsync();
            }

            if (!RecordedAsync().Wait(TimeSpan.FromSeconds(5)))
            {
                Log.Warning("Some job runs could not be recorded before Fetchshelf stopped");
            }
        });

        await app.RunAsync();
        return 0;
    }

    /// <summary>
    /// Backs the database up when `[backup]` asks for a backup before upgrades and one is due, then upgrades it. False when
    /// that backup failed, so Fetchshelf must not start.
    /// </summary>
    private static bool PrepareDatabase(WebApplication app, FetchshelfSettings settings, FetchshelfPaths paths, string? backupFolder)
    {
        using var startupScope = app.Services.CreateScope();
        var startupDbContext = startupScope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        if (settings.Backup is { BeforeUpgrade: true } && backupFolder is not null)
        {
            try
            {
                if (DatabaseBackup.BeforeUpgrade(startupDbContext, paths.DataFile, backupFolder, AppVersion.Current,
                        BackupSettings.KeepBeforeUpgrade, DateTimeOffset.UtcNow) is { } backup)
                {
                    Log.Information("Backed up the database to {Backup} before upgrading it", backup.Path);
                }
            }
            catch (Exception ex)
            {
                // Upgrading without the copy [backup] promises would be worse than not starting.
                Log.Fatal(ex, "Cannot back up the database before upgrading it, so Fetchshelf does not start: {Reason:l}. "
                    + "To start without that backup, set before_upgrade = false in [backup]", ex.Message);
                return false;
            }
        }

        DatabaseMigrator.Migrate(startupDbContext, settings.DatabaseWal, message => Log.Information("{Upgrade}", message));
        if (FetchshelfVersionRecord.RecordStartup(startupDbContext, AppVersion.Current, DateTimeOffset.UtcNow) is { } newer)
        {
            // Going back to an older version needs the backup taken before the upgrade; this is the moment to say so.
            Log.Warning(
                "This database was last used by Fetchshelf {Recorded}, which is newer than this {Current}. A newer version "
                + "may have changed the database in ways this one doesn't know, and that can fail later. To go back to "
                + "{Current}, stop Fetchshelf and restore a backup whose name has {Current} or an older version in it",
                newer, AppVersion.Current, AppVersion.Current);
        }

        // A renamed [[library]], or a folder now under another one, gives its books the library's current name.
        if (LibraryNameSync.Sync(startupDbContext, settings.Library) is var renamed and > 0)
        {
            Log.Information("Gave {Count} books the name of the library that holds them now", renamed);
        }

        return true;
    }
}
