using System.Net;
using Fetchshelf.Core.Jobs;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Web.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Web.Tests;

/// <summary>
/// Lists set on the Lists page: their jobs, which come, change and go while Fetchshelf runs, and how the Lists page, the
/// Config page and `--check-config` show them.
/// </summary>
public sealed class PageListsTests : IDisposable
{
    private static readonly DateTimeOffset Created = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-page-lists-tests-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_tempDir, recursive: true);
    }

    private const string Config = """
        mam_id = ""
        search_interval = 0

        [hardcover]
        token = "hc-token"

        [[hardcover_list]]
        name = "Saga"
        status = "want_to_read"

        [[hardcover_list.grab]]
        cost = "free"
        """;

    private static string Block(string name, string extra = "") => $"""
        [[hardcover_list]]
        name = "{name}"
        list = "lantern-books"
        {extra}

        [[hardcover_list.grab]]
        cost = "free"
        """;

    private static PageListEntity Page(string toml, string listId = "page:lantern") => new()
    {
        ListId = listId,
        Kind = PageListBlock.HardcoverList,
        Toml = toml,
        CreatedAt = Created,
        UpdatedAt = Created,
    };

    private static async Task SaveAsync(IServiceProvider services, Action<FetchshelfDbContext> change)
    {
        using var scope = services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        change(dbContext);
        await dbContext.SaveChangesAsync();
    }

    /// <summary>The page's lists' jobs, with a catalog and a registry over a database of their own.</summary>
    private (ServiceProvider Services, ListCatalog Catalog, JobRegistry Registry, PageListJobs Jobs) PageListJobs()
    {
        var configPath = Path.Combine(_tempDir, "config.toml");
        File.WriteAllText(configPath, Config);
        var settings = ConfigLoader.Load(configPath);
        var registry = new JobRegistry();
        var services = new ServiceCollection();
        services.AddDbContext<FetchshelfDbContext>(options => options.UseSqlite($"Data Source={Path.Combine(_tempDir, "data.db")}"));
        services.AddSingleton<IJobRegistry>(registry);
        var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope())
        {
            DatabaseMigrator.Migrate(scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>());
        }

        var catalog = new ListCatalog(settings, provider.GetRequiredService<IServiceScopeFactory>());
        var jobs = new PageListJobs(catalog, registry, provider, settings, TimeProvider.System, NullLogger<PageListJobs>.Instance, TimeSpan.FromMinutes(1));
        return (provider, catalog, registry, jobs);
    }

    [Fact]
    public async Task PageListJobs_FollowTheListsAsTheyAreAddedRenamedAndRemoved()
    {
        var (services, catalog, registry, jobs) = PageListJobs();
        using var _ = services;
        await jobs.StartAsync(CancellationToken.None);
        Assert.Empty(registry.GetAll());

        await SaveAsync(services, db => db.PageLists.Add(Page(Block("Lantern"))));
        await catalog.LoadAsync();
        var lantern = registry.Get("Lantern")!;
        Assert.Contains("Set on the Lists page", lantern.Description);

        await SaveAsync(services, db => db.PageLists.Single().Toml = Block("Nightfall", "mode = \"follow\""));
        await catalog.LoadAsync();
        Assert.Null(registry.Get("Lantern"));
        Assert.Same(lantern, registry.Get("Nightfall"));
        Assert.Contains("to download by hand", lantern.Description);

        await SaveAsync(services, db => db.PageLists.Remove(db.PageLists.Single()));
        await catalog.LoadAsync();
        Assert.Empty(registry.GetAll());

        await jobs.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task PageListJobs_AListThatIsntRun_HasNoJob()
    {
        var (services, catalog, registry, jobs) = PageListJobs();
        using var _ = services;
        await SaveAsync(services, db => db.PageLists.Add(Page(Block("Lantern", "client = \"Nightfall\""))));
        await catalog.LoadAsync();

        await jobs.StartAsync(CancellationToken.None);

        Assert.Empty(registry.GetAll());
        await jobs.StopAsync(CancellationToken.None);
    }

    private static Task<FetchshelfWebAppFixture> AppWithPageListsAsync(params PageListEntity[] pageLists) =>
        AppWithPageListsAsync(Config, pageLists);

    private static async Task<FetchshelfWebAppFixture> AppWithPageListsAsync(string config, params PageListEntity[] pageLists)
    {
        var fixture = new FetchshelfWebAppFixture(config);
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            dbContext.PageLists.AddRange(pageLists);
            await dbContext.SaveChangesAsync();
            // At startup, before the jobs are registered; the test host doesn't run that part.
            await scope.ServiceProvider.GetRequiredService<ListCatalog>().LoadAsync();
        }

        return fixture;
    }

    [Fact]
    public async Task ListsPage_ShowsAPageListBesideTheFiles_AndOneThatIsntRunWithWhy()
    {
        using var fixture = await AppWithPageListsAsync(
            Page(Block("Lantern")),
            Page(Block("Nightfall", "client = \"Dusk\"").Replace("lantern-books", "nightfall-books", StringComparison.Ordinal), "page:nightfall"));

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/Lists"));

        Assert.Contains("Saga", html);
        Assert.Contains("Lantern", html);
        Assert.Contains("isn't run", html);
        Assert.Contains("Dusk", html);
    }

    [Fact]
    public async Task WithoutListsInUi_AListSetOnThePage_IsRunAndShown_ButCantBeChanged()
    {
        using var fixture = await AppWithPageListsAsync(Page(Block("Lantern")));
        var client = fixture.CreateClient();

        Assert.Contains(fixture.CreateScope().ServiceProvider.GetRequiredService<ListCatalog>().Lists, list => list.FromPage && list.DisplayName == "Lantern");
        var lists = await client.GetStringAsync("/Lists");
        Assert.Contains("Lantern", lists);
        Assert.DoesNotContain("id=\"add-list\"", lists);

        var page = await client.GetStringAsync("/Lists/Detail/page:lantern");
        Assert.Contains("id=\"list-not-editable\"", page);
        Assert.Contains("<code>lists_in_ui = true</code>", page);
        Assert.DoesNotContain("id=\"list-actions\"", page);
        var fromFile = await client.GetStringAsync("/Lists/Detail/hardcover:status:want_to_read");
        Assert.DoesNotContain("id=\"copy-list\"", fromFile);
        Assert.DoesNotContain("id=\"list-not-editable\"", fromFile);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Lists/Edit?id=page:lantern")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Lists/Edit?kind=hardcover_list")).StatusCode);
        var token = System.Text.RegularExpressions.Regex.Match(
            await client.GetStringAsync("/Books?View=shelves"), @"name=""__RequestVerificationToken"" type=""hidden"" value=""([^""]+)""").Groups[1].Value;
        foreach (var handler in new[] { "Remove", "Copy" })
        {
            var response = await client.PostAsync(
                $"/Lists/Detail/page:lantern?handler={handler}", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var scope = fixture.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().PageLists.CountAsync());
    }

    [Fact]
    public async Task Navigation_WithOnlyAListSetOnTheListsPage_HasTheListsEntry()
    {
        const string withoutLists = """
            mam_id = ""
            search_interval = 0

            [hardcover]
            token = "hc-token"
            """;
        using var withNone = await AppWithPageListsAsync(withoutLists);
        using var withPageList = await AppWithPageListsAsync(withoutLists, Page(Block("Lantern")));

        Assert.DoesNotContain("href=\"/Lists\"", await withNone.CreateClient().GetStringAsync("/Books"));
        Assert.Contains("href=\"/Lists\"", await withPageList.CreateClient().GetStringAsync("/Books"));
    }

    [Fact]
    public async Task ConfigPage_SaysHowManyListsAreSetOnTheListsPage()
    {
        using var fixture = await AppWithPageListsAsync(Page(Block("Lantern")));

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/Config"));

        Assert.Contains("id=\"page-lists\"", html);
        Assert.Contains("1 list is set on the", html);
    }

    [Fact]
    public async Task ConfigPage_WithoutPageLists_SaysNothingOfThem()
    {
        using var fixture = await AppWithPageListsAsync();

        var html = await fixture.CreateClient().GetStringAsync("/Config");

        Assert.DoesNotContain("id=\"page-lists\"", html);
    }

    [Fact]
    public async Task CheckConfig_ListsThePagesLists_AndWhyOneIsntRun()
    {
        var configPath = Path.Combine(_tempDir, "config.toml");
        var dataPath = Path.Combine(_tempDir, "data.db");
        File.WriteAllText(configPath, Config);
        var options = new DbContextOptionsBuilder<FetchshelfDbContext>().UseSqlite($"Data Source={dataPath}").Options;
        await using (var dbContext = new FetchshelfDbContext(options))
        {
            DatabaseMigrator.Migrate(dbContext);
            dbContext.PageLists.Add(Page(Block("Lantern")));
            dbContext.PageLists.Add(Page(Block("Nightfall", "client = \"Dusk\"").Replace("lantern-books", "nightfall-books", StringComparison.Ordinal), "page:nightfall"));
            await dbContext.SaveChangesAsync();
        }

        using var output = new StringWriter();
        var exitCode = ConfigCheck.Run(configPath, output, dataPath);

        Assert.Equal(0, exitCode);
        var text = output.ToString();
        Assert.Contains("Lists set on the Lists page:", text);
        Assert.Contains("  Lantern: Hardcover", text);
        Assert.Contains("page:nightfall: not run:", text);
        Assert.Contains("needs lists_in_ui = true (experimental)", text);
    }

    [Fact]
    public void CheckConfig_WithoutADatabase_SaysNothingOfPageLists()
    {
        var configPath = Path.Combine(_tempDir, "config.toml");
        File.WriteAllText(configPath, Config);

        using var output = new StringWriter();
        ConfigCheck.Run(configPath, output, Path.Combine(_tempDir, "missing.db"));

        Assert.DoesNotContain("Lists page", output.ToString());
        Assert.False(File.Exists(Path.Combine(_tempDir, "missing.db")));
    }
}
