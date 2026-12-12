using Fetchshelf.Core.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Data.AutoDownloader.Tests;

/// <summary>
/// The lists Fetchshelf runs: config.toml's, then those set on the Lists page, checked with the file; and a renamed list
/// keeping its books, job history and selections.
/// </summary>
public sealed class ListCatalogTests : IDisposable
{
    private static readonly DateTimeOffset Created = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-list-catalog-tests-").FullName;

    private string ConfigPath => Path.Combine(_tempDir, "config.toml");

    private string DbPath => Path.Combine(_tempDir, "data.db");

    public void Dispose()
    {
        SqliteConnectionPoolClear();
        Directory.Delete(_tempDir, recursive: true);
    }

    private static void SqliteConnectionPoolClear() => Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

    private const string FileWithSaga = """
        mam_id = ""

        [hardcover]
        token = "t"

        [[hardcover_list]]
        name = "Saga"
        status = "want_to_read"

        [[hardcover_list.grab]]
        cost = "free"
        """;

    private static string HardcoverBlock(string name, string slug, string extra = "") => $"""
        [[hardcover_list]]
        name = "{name}"
        list = "{slug}"
        {extra}

        [[hardcover_list.grab]]
        cost = "free"
        """;

    private FetchshelfSettings LoadFile(string toml = FileWithSaga)
    {
        File.WriteAllText(ConfigPath, toml);
        return ConfigLoader.Load(ConfigPath);
    }

    private static PageListEntity Page(string listId, string toml, int minutes = 0, string kind = PageListBlock.HardcoverList) => new()
    {
        ListId = listId,
        Kind = kind,
        Toml = toml,
        CreatedAt = Created.AddMinutes(minutes),
        UpdatedAt = Created.AddMinutes(minutes),
    };

    [Fact]
    public void Of_APageList_ComesAfterTheFilesUnderItsOwnId()
    {
        var catalog = ListCatalog.Of(LoadFile(), [Page("page:lantern", HardcoverBlock("Lantern", "lantern-books"))]);

        Assert.Equal(["Saga", "Lantern"], catalog.Lists.Select(list => list.JobName));
        var lantern = catalog.Lists[1];
        Assert.Equal("page:lantern", lantern.ListId);
        Assert.True(lantern.FromPage);
        Assert.False(catalog.Lists[0].FromPage);
        Assert.IsType<HardcoverListEntry>(lantern.Entry);
        Assert.Empty(catalog.Problems);
        Assert.Equal(2, catalog.Settings.HardcoverList.Count);
    }

    [Fact]
    public void Of_APageListTheFileTurnsDown_IsntRun_AndSaysWhy()
    {
        var catalog = ListCatalog.Of(LoadFile(), [Page("page:lantern", HardcoverBlock("Lantern", "lantern-books", "client = \"Nightfall\""))]);

        Assert.Equal(["Saga"], catalog.Lists.Select(list => list.JobName));
        var problem = Assert.Single(catalog.Problems);
        Assert.Equal("page:lantern", problem.ListId);
        Assert.Contains("Nightfall", problem.Problem);
        Assert.DoesNotContain("Invalid configuration", problem.Problem);
        Assert.False(problem.WaitingForFile);
    }

    private const string FileWithBookmarksAutograb = """
        mam_id = ""

        [[autograb]]
        name = "Free bookmarks"
        type = "bookmarks"
        cost = "free"
        """;

    private const string BookmarksBlock = "[[bookmarks_list]]\nname = \"Test\"\n[[bookmarks_list.grab]]\ncost = \"free\"\n";

    [Fact]
    public void Check_ABookmarksListBesideABookmarksAutograb_SaysWhatToDoInConfigToml()
    {
        var catalog = ListCatalog.Of(LoadFile(FileWithBookmarksAutograb), []);

        var problem = catalog.Check(BookmarksBlock);

        Assert.Equal(
            "The bookmarks list can't be added here: the [[autograb]] 'Free bookmarks' in config.toml already selects the bookmarked "
            + "torrents, and a bookmarks list would select them too. To use the bookmarks list instead, which shows each bookmark on "
            + "the Lists page, remove that autograb from config.toml and restart Fetchshelf.",
            problem);
    }

    [Fact]
    public void Of_ABookmarksPageListWhenConfigTomlGetsABookmarksAutograb_IsntRun_AndSaysWhy()
    {
        var catalog = ListCatalog.Of(LoadFile(FileWithBookmarksAutograb), [Page("page:test", BookmarksBlock, kind: PageListBlock.BookmarksList)]);

        Assert.Empty(catalog.Lists);
        Assert.StartsWith("the [[autograb]] 'Free bookmarks' in config.toml already selects", Assert.Single(catalog.Problems).Problem);
    }

    [Fact]
    public void Of_APageListWithoutAName_IsntRun()
    {
        var catalog = ListCatalog.Of(LoadFile(), [Page("page:lantern", "[[hardcover_list]]\nlist = \"lantern-books\"\n[[hardcover_list.grab]]\ncost = \"free\"\n")]);

        Assert.Contains("needs a name", Assert.Single(catalog.Problems).Problem);
    }

    [Fact]
    public void Of_TwoPageListsOfOneName_TheOlderIsRun()
    {
        var catalog = ListCatalog.Of(LoadFile(), [
            Page("page:newer", HardcoverBlock("Lantern", "other-books"), minutes: 5),
            Page("page:older", HardcoverBlock("Lantern", "lantern-books"), minutes: 1),
        ]);

        Assert.Equal("page:older", catalog.Lists.Single(list => list.FromPage).ListId);
        Assert.Equal("page:newer", Assert.Single(catalog.Problems).ListId);
    }

    [Fact]
    public void Of_ACopyOfAFileList_WaitsForTheFilesBlockToGo()
    {
        var settings = LoadFile();
        var sagaId = ListDefinition.AllOf(settings).Single().ListId;

        var catalog = ListCatalog.Of(settings, [Page(sagaId, HardcoverBlock("Saga", "saga-books"))]);

        Assert.False(Assert.Single(catalog.Lists).FromPage);
        Assert.True(Assert.Single(catalog.Problems).WaitingForFile);
    }

    [Fact]
    public void Check_ABlockThatFits_IsNull_AndOneThatDoesnt_SaysWhy()
    {
        var catalog = ListCatalog.Of(LoadFile(), [Page("page:lantern", HardcoverBlock("Lantern", "lantern-books"))]);

        Assert.Null(catalog.Check(HardcoverBlock("Nightfall", "nightfall-books")));
        Assert.Contains("Lantern", catalog.Check(HardcoverBlock("Lantern", "nightfall-books")));
        // The list it replaces is left out, so a list can keep its own name.
        Assert.Null(catalog.Check(HardcoverBlock("Lantern", "nightfall-books"), "page:lantern"));
        Assert.NotNull(catalog.Check("[bonus]\nkeep_points = 1\n"));
    }

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddDbContext<FetchshelfDbContext>(options => options.UseSqlite($"Data Source={DbPath}"));
        var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        DatabaseMigrator.Migrate(scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>());
        return provider;
    }

    [Fact]
    public async Task LoadAsync_ReadsThePagesLists_AndSaysSo()
    {
        using var provider = Services();
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            db.PageLists.Add(Page("page:lantern", HardcoverBlock("Lantern", "lantern-books")));
            await db.SaveChangesAsync();
        }

        var catalog = new ListCatalog(LoadFile(), provider.GetRequiredService<IServiceScopeFactory>());
        var changed = 0;
        catalog.Changed += () => changed++;
        Assert.Single(catalog.Lists);

        await catalog.LoadAsync();

        Assert.Equal(["Saga", "Lantern"], catalog.Lists.Select(list => list.JobName));
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task LoadAsync_ARenamedList_TakesItsJobHistoryAndSelectionsAlong()
    {
        using var provider = Services();
        var settings = LoadFile();
        var sagaId = ListDefinition.AllOf(settings).Single().ListId;
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            db.Lists.Add(new ListEntity { Id = sagaId, Name = "Old saga", ListType = "Hardcover", CreatedAt = Created, JobName = "Old saga" });
            db.JobRuns.Add(new JobRunEntity
            {
                JobName = "Old saga",
                StartedAt = Created,
                FinishedAt = Created,
                Result = Core.Jobs.JobRunResult.Success,
                Trigger = Core.Jobs.JobTrigger.Manual,
            });
            db.SelectedTorrents.Add(SelectedTorrent(1, "Old saga"));
            db.SelectedTorrents.Add(SelectedTorrent(2, "Someone else"));
            await db.SaveChangesAsync();
        }

        await new ListCatalog(settings, provider.GetRequiredService<IServiceScopeFactory>()).LoadAsync();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            Assert.Equal("Saga", (await db.JobRuns.SingleAsync()).JobName);
            Assert.Equal("Saga", (await db.SelectedTorrents.SingleAsync(s => s.MamId == 1)).GrabberName);
            Assert.Equal("Someone else", (await db.SelectedTorrents.SingleAsync(s => s.MamId == 2)).GrabberName);
            Assert.Equal("Saga", (await db.Lists.SingleAsync()).JobName);
        }
    }

    [Fact]
    public async Task LoadAsync_AFileListRenamedInTheFile_KeepsItsBooksErrorsAndShelfRules()
    {
        using var provider = Services();
        var listPath = Path.Combine(_tempDir, "nightfall.csv");
        var settings = LoadFile($"""
            mam_id = ""

            [[file_list]]
            name = "Nightfall"
            path = "{listPath}"

            [[file_list.grab]]
            cost = "free"
            """);
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            db.Lists.Add(new ListEntity { Id = "file:Dusk", Name = "Dusk", ListType = "File", CreatedAt = Created, JobName = "Dusk", Source = listPath });
            db.ListItems.Add(new ListItemEntity
            {
                ListId = "file:Dusk",
                ExternalId = "book-1",
                BookTitle = "Lantern",
                AuthorsJson = "[]",
                CreatedAt = Created,
            });
            db.ErroredTorrents.Add(new ErroredTorrentEntity
            {
                Stage = ErrorStage.FileList,
                Key = ErrorLog.ListItemKey("file:Dusk", "book-1"),
                ErrorText = "failed",
                OccurredAt = Created,
            });
            db.Shelves.Add(new ShelfEntity
            {
                Name = "From the list",
                Kind = ShelfKind.Magic,
                CreatedAt = Created,
                UpdatedAt = Created,
                RulesJson = ShelfRulesJson.Write(new ShelfRuleGroup(ShelfRuleJoin.And, [new ShelfRule(ShelfRuleFields.List, ShelfRuleFields.IncludesAny, ["file:Dusk"])])),
            });
            await db.SaveChangesAsync();
        }

        await new ListCatalog(settings, provider.GetRequiredService<IServiceScopeFactory>()).LoadAsync();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            var row = await db.Lists.SingleAsync();
            Assert.Equal("file:Nightfall", row.Id);
            Assert.Equal("Nightfall", row.JobName);
            Assert.Equal("file:Nightfall", (await db.ListItems.SingleAsync()).ListId);
            Assert.Equal(ErrorLog.ListItemKey("file:Nightfall", "book-1"), (await db.ErroredTorrents.SingleAsync()).Key);
            var rules = ShelfRulesJson.Read((await db.Shelves.SingleAsync()).RulesJson!);
            Assert.Equal(["file:Nightfall"], rules.AllRules().Single().Values);
        }
    }

    [Fact]
    public async Task LoadAsync_ListsThatSwappedNames_KeepTheirOwnHistories()
    {
        using var provider = Services();
        var settings = LoadFile("""
            mam_id = ""

            [hardcover]
            token = "t"

            [[hardcover_list]]
            name = "Saga"
            list = "first"

            [[hardcover_list.grab]]
            cost = "free"

            [[hardcover_list]]
            name = "Lantern"
            list = "second"

            [[hardcover_list.grab]]
            cost = "free"
            """);
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            db.Lists.Add(new ListEntity { Id = "hardcover:list:first", Name = "Lantern", ListType = "Hardcover", CreatedAt = Created, JobName = "Lantern" });
            db.Lists.Add(new ListEntity { Id = "hardcover:list:second", Name = "Saga", ListType = "Hardcover", CreatedAt = Created, JobName = "Saga" });
            db.SelectedTorrents.Add(SelectedTorrent(1, "Saga"));
            await db.SaveChangesAsync();
        }

        await new ListCatalog(settings, provider.GetRequiredService<IServiceScopeFactory>()).LoadAsync();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            Assert.Equal("Saga", (await db.SelectedTorrents.SingleAsync()).GrabberName);
        }
    }

    private static SelectedTorrentEntity SelectedTorrent(long mamId, string grabber) => new()
    {
        MamId = mamId,
        DownloadLink = $"dl{mamId}",
        CostDecision = "Ratio",
        MetadataJson = "{}",
        NormalizedTitleKey = $"book {mamId}",
        CreatedAt = Created,
        GrabberName = grabber,
    };
}
