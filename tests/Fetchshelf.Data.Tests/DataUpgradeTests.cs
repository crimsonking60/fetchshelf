using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Tests;

/// <summary>The data upgrades <see cref="DatabaseMigrator"/> runs once, tracked by SQLite's user_version.</summary>
public sealed class DataUpgradeTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fetchshelf-data-upgrade-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_dbPath);
    }

    private FetchshelfDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<FetchshelfDbContext>().UseSqlite($"Data Source={_dbPath}").Options);

    private static TorrentMetadata Metadata(string title) => new()
    {
        MamId = 1,
        VipStatus = VipStatus.NotVip,
        MediaType = MediaType.Ebook,
        LegacyCategory = LegacyCategory.EbookGeneralFiction,
        Language = Language.Russian,
        FictionCategory = FictionCategory.Fiction,
        GenreCategories = new HashSet<GenreCategory> { GenreCategory.Historical, GenreCategory.LiteraryClassics },
        Title = title,
        Authors = ["Лев Толстой"],
        MetadataSource = MetadataSource.Mam,
        UploadTime = DateTimeOffset.UtcNow,
    };

    /// <summary>A database as the previous version left it: keys made by the old rule, and data version 0.</summary>
    private void SeedOldDatabase()
    {
        using var context = CreateContext();
        DatabaseMigrator.Migrate(context);
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash1",
            MamId = 1,
            Title = "Война и мир",
            NormalizedTitleKey = "",
            MetadataJson = TorrentMetadataSerializer.Serialize(Metadata("Война и мир")),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash2",
            MamId = 2,
            Title = "The Hobbit",
            NormalizedTitleKey = "hobbit",
            MetadataJson = TorrentMetadataSerializer.Serialize(Metadata("The Hobbit")),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        context.SelectedTorrents.Add(new SelectedTorrentEntity
        {
            MamId = 3,
            DownloadLink = "dl3",
            CostDecision = "Ratio",
            MetadataJson = TorrentMetadataSerializer.Serialize(Metadata("Анна Каренина")),
            NormalizedTitleKey = "",
            CreatedAt = DateTimeOffset.UtcNow,
        });
        context.SaveChanges();
        context.Database.ExecuteSqlRaw("PRAGMA user_version = 0;");
    }

    [Fact]
    public void Migrate_DatabaseAtDataVersion0_RecomputesTitleKeysAndMovesToVersion1()
    {
        SeedOldDatabase();
        var messages = new List<string>();

        using var context = CreateContext();
        DatabaseMigrator.Migrate(context, log: messages.Add);

        Assert.Equal("война и мир", context.Torrents.Single(t => t.Id == "hash1").NormalizedTitleKey);
        Assert.Equal("hobbit", context.Torrents.Single(t => t.Id == "hash2").NormalizedTitleKey);
        Assert.Equal("анна каренина", context.SelectedTorrents.Single().NormalizedTitleKey);
        Assert.Equal(DatabaseMigrator.CurrentDataVersion, DatabaseMigrator.ReadDataVersion(context));
        Assert.Equal("Recomputed the title keys of 1 torrents and 1 selections for the new title rule", messages[0]);
    }

    /// <summary>A database as version 1 left it: torrents without author, series, language or media type rows and columns.</summary>
    private void SeedVersion1Database()
    {
        SeedOldDatabase();
        using var context = CreateContext();
        context.Database.ExecuteSqlRaw("DELETE FROM TorrentPeople; DELETE FROM TorrentSeries; UPDATE Torrents SET Language = NULL, MediaType = NULL;");
        context.Database.ExecuteSqlRaw("PRAGMA user_version = 1;");
    }

    [Fact]
    public void Migrate_DatabaseAtDataVersion1_FillsInAuthorsSeriesLanguageAndMediaType()
    {
        SeedVersion1Database();
        var messages = new List<string>();

        using var context = CreateContext();
        DatabaseMigrator.Migrate(context, log: messages.Add);

        var people = context.TorrentPeople.OrderBy(p => p.TorrentId).ToList();
        Assert.Equal(["hash1", "hash2"], people.Select(p => p.TorrentId));
        Assert.All(people, p => Assert.Equal("Лев Толстой", p.Name));
        Assert.All(context.Torrents.ToList(), t => Assert.Equal(("Russian", "Ebook"), (t.Language, t.MediaType)));
        Assert.Equal(DatabaseMigrator.CurrentDataVersion, DatabaseMigrator.ReadDataVersion(context));
        Assert.StartsWith("Filled in the authors, narrators, series and genres of 2 torrents in ", Assert.Single(messages));
    }

    [Fact]
    public void Migrate_DatabaseAtDataVersion2_FillsInGenresAndMainCategory()
    {
        SeedOldDatabase();
        using (var old = CreateContext())
        {
            old.Database.ExecuteSqlRaw("DELETE FROM TorrentGenres; UPDATE Torrents SET FictionCategory = NULL;");
            old.Database.ExecuteSqlRaw("PRAGMA user_version = 2;");
        }

        using var context = CreateContext();
        DatabaseMigrator.Migrate(context);

        Assert.Equal(
            [("hash1", GenreCategory.Historical), ("hash1", GenreCategory.LiteraryClassics), ("hash2", GenreCategory.Historical), ("hash2", GenreCategory.LiteraryClassics)],
            context.TorrentGenres.AsEnumerable().Select(g => (g.TorrentId, g.Genre)).Order());
        Assert.All(context.Torrents.ToList(), t => Assert.Equal("Fiction", t.FictionCategory));
        // The authors are made again, not doubled.
        Assert.Equal(2, context.TorrentPeople.Count());
        Assert.Equal(DatabaseMigrator.CurrentDataVersion, DatabaseMigrator.ReadDataVersion(context));
    }

    [Fact]
    public void Migrate_DatabaseAtDataVersion3_LooksAgainForCoversOfLinkedBooks()
    {
        SeedOldDatabase();
        var checkedAt = DateTimeOffset.UtcNow;
        using (var old = CreateContext())
        {
            DatabaseMigrator.Migrate(old);
            foreach (var torrent in old.Torrents)
            {
                torrent.CoverCheckedAt = checkedAt;
                torrent.LibraryPath = torrent.Id == "hash1" ? "/library/Author/Book" : null;
            }

            old.SaveChanges();
            old.Database.ExecuteSqlRaw("PRAGMA user_version = 3;");
        }

        using var context = CreateContext();
        DatabaseMigrator.Migrate(context);

        Assert.Null(context.Torrents.Single(t => t.Id == "hash1").CoverCheckedAt);
        // Not linked: left as it was.
        Assert.NotNull(context.Torrents.Single(t => t.Id == "hash2").CoverCheckedAt);
        Assert.Equal(DatabaseMigrator.CurrentDataVersion, DatabaseMigrator.ReadDataVersion(context));
    }

    [Fact]
    public void Migrate_DatabaseAtDataVersion6_ForgetsLookupsWithAnUnlikelyYear()
    {
        using (var old = CreateContext())
        {
            DatabaseMigrator.Migrate(old);
            foreach (var (id, year) in new[] { ("slip", (int?)19), ("future", 2999), ("fine", 1889), ("none", null) })
            {
                old.Torrents.Add(new TorrentEntity
                {
                    Id = id,
                    MamId = 1,
                    Title = id,
                    NormalizedTitleKey = id,
                    MetadataJson = "{}",
                    CreatedAt = DateTimeOffset.UtcNow,
                });
                old.BookLookups.Add(new BookLookupEntity { TorrentId = id, Source = "Hardcover", PublishedYear = year, CheckedAt = DateTimeOffset.UtcNow });
            }

            old.SaveChanges();
            old.Database.ExecuteSqlRaw("PRAGMA user_version = 6;");
        }

        var messages = new List<string>();
        using var context = CreateContext();
        DatabaseMigrator.Migrate(context, log: messages.Add);

        Assert.Equal(["fine", "none"], context.BookLookups.AsNoTracking().Select(l => l.TorrentId).OrderBy(id => id).ToList());
        Assert.Contains("2 books with an unlikely first published year are looked up again", messages);
        Assert.Equal(DatabaseMigrator.CurrentDataVersion, DatabaseMigrator.ReadDataVersion(context));
    }

    [Fact]
    public void Migrate_DatabaseAtDataVersion7_HasFollowsOnAutoWithFindsToLookAtReadEveryPage()
    {
        var fully = DateTimeOffset.UtcNow.AddDays(-3);
        using (var old = CreateContext())
        {
            DatabaseMigrator.Migrate(old);
            foreach (var (name, mode) in new[] { ("Auto With A Find", FollowMode.Download), ("Auto Without", FollowMode.Download), ("Watched With A Find", FollowMode.Watch) })
            {
                old.Follows.Add(new FollowEntity
                {
                    Kind = FollowKind.Author,
                    NameKey = name,
                    DisplayName = name,
                    Mode = mode,
                    CreatedAt = fully,
                    LastSearchedAt = fully,
                    FullySearchedAt = fully,
                });
            }

            old.SaveChanges();
            foreach (var (follow, mamId) in old.Follows.Where(f => f.DisplayName.EndsWith("With A Find")).Select(f => f.Id).AsEnumerable().Select((id, i) => (id, (long)i + 1)))
            {
                old.FollowFinds.Add(new FollowFindEntity
                {
                    FollowId = follow,
                    MamId = mamId,
                    Title = "A Book",
                    MediaSide = "Audio",
                    Status = FollowFindStatus.New,
                    FoundAt = fully,
                    StatusAt = fully,
                    MetadataQuality = "Good", // rated already, so version 9 leaves them alone
                });
            }

            old.SaveChanges();
            old.Database.ExecuteSqlRaw("PRAGMA user_version = 7;");
        }

        var messages = new List<string>();
        using var context = CreateContext();
        DatabaseMigrator.Migrate(context, log: messages.Add);

        var fullySearched = context.Follows.AsNoTracking().ToDictionary(f => f.DisplayName, f => f.FullySearchedAt);
        Assert.Null(fullySearched["Auto With A Find"]);
        Assert.Equal(fully, fullySearched["Auto Without"]);
        Assert.Equal(fully, fullySearched["Watched With A Find"]);
        Assert.Contains("1 followed series and authors on Auto read every page at their next search, to select what they found to look at", messages);
        Assert.Equal(DatabaseMigrator.CurrentDataVersion, DatabaseMigrator.ReadDataVersion(context));
    }

    [Fact]
    public void Migrate_DatabaseAtDataVersion8_HasFollowsWithUnratedFindsReadEveryPage()
    {
        var fully = DateTimeOffset.UtcNow.AddDays(-3);
        using (var old = CreateContext())
        {
            DatabaseMigrator.Migrate(old);
            foreach (var name in new[] { "Unrated Find", "Rated Find", "No Finds" })
            {
                old.Follows.Add(new FollowEntity
                {
                    Kind = FollowKind.Author,
                    NameKey = name,
                    DisplayName = name,
                    Mode = FollowMode.Watch,
                    CreatedAt = fully,
                    LastSearchedAt = fully,
                    FullySearchedAt = fully,
                });
            }

            old.SaveChanges();
            var ids = old.Follows.ToDictionary(f => f.DisplayName, f => f.Id);
            FollowFindEntity Find(string follow, long mamId, string? quality) => new()
            {
                FollowId = ids[follow],
                MamId = mamId,
                Title = "A Book",
                MediaSide = "Audio",
                Status = FollowFindStatus.Dismissed,
                FoundAt = fully,
                StatusAt = fully,
                MetadataQuality = quality,
            };
            old.FollowFinds.AddRange(Find("Unrated Find", 1, null), Find("Rated Find", 2, "Good"));
            old.SaveChanges();
            old.Database.ExecuteSqlRaw("PRAGMA user_version = 8;");
        }

        var messages = new List<string>();
        using var context = CreateContext();
        DatabaseMigrator.Migrate(context, log: messages.Add);

        var fullySearched = context.Follows.AsNoTracking().ToDictionary(f => f.DisplayName, f => f.FullySearchedAt);
        Assert.Null(fullySearched["Unrated Find"]);
        Assert.Equal(fully, fullySearched["Rated Find"]);
        Assert.Equal(fully, fullySearched["No Finds"]);
        Assert.Contains("1 followed series and authors read every page at their next search, to rate the quality of what they found", messages);
        Assert.Equal(DatabaseMigrator.CurrentDataVersion, DatabaseMigrator.ReadDataVersion(context));
    }

    [Fact]
    public void Version10_NumbersTheWaitingSelections_OldestFirst()
    {
        var now = DateTimeOffset.UtcNow;
        using (var old = CreateContext())
        {
            DatabaseMigrator.Migrate(old);
            SelectedTorrentEntity Selection(long mamId, DateTimeOffset createdAt, bool started = false) => new()
            {
                MamId = mamId,
                DownloadLink = $"dl{mamId}",
                CostDecision = "Ratio",
                MetadataJson = TorrentMetadataSerializer.Serialize(Metadata($"Book {mamId}")),
                NormalizedTitleKey = $"book {mamId}",
                CreatedAt = createdAt,
                StartedAt = started ? createdAt : null,
            };
            old.SelectedTorrents.AddRange(
                Selection(1, now.AddHours(-1)), Selection(2, now.AddHours(-3)), Selection(3, now.AddHours(-2)), Selection(4, now.AddHours(-9), started: true));
            old.SaveChanges();
            old.Database.ExecuteSqlRaw("PRAGMA user_version = 9;");
        }

        using var context = CreateContext();
        DatabaseMigrator.Migrate(context);

        var positions = context.SelectedTorrents.AsNoTracking().ToDictionary(s => s.MamId, s => s.Position);
        Assert.Equal(3, positions[1]);
        Assert.Equal(1, positions[2]);
        Assert.Equal(2, positions[3]);
        Assert.Equal(0, positions[4]);
    }

    [Fact]
    public void Migrate_DatabaseAtDataVersion5_MarksListBooksHadInTheirPreferredFormatDone()
    {
        using (var old = CreateContext())
        {
            DatabaseMigrator.Migrate(old);
            ListItemEntity Item(string id, string? prefer, string? audio, string? ebook) => new()
            {
                ListId = "hardcover:status:want_to_read",
                ExternalId = id,
                BookTitle = $"Book {id}",
                AuthorsJson = "[]",
                PreferFormat = prefer,
                AudioStatus = audio,
                EbookStatus = ebook,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            old.ListItems.AddRange(
                Item("selected", "Audio", ListItemSideStatus.Selected, ListItemSideStatus.NotWanted),
                Item("found", "Ebook", null, ListItemSideStatus.Found),
                Item("other-format", "Audio", ListItemSideStatus.NotFound, ListItemSideStatus.Selected),
                Item("no-preference", null, ListItemSideStatus.Selected, ListItemSideStatus.Selected));
            old.SaveChanges();
            old.Database.ExecuteSqlRaw("PRAGMA user_version = 5;");
        }

        var messages = new List<string>();
        using var context = CreateContext();
        DatabaseMigrator.Migrate(context, log: messages.Add);

        var done = context.ListItems.AsNoTracking().Where(i => i.MarkedDoneAt != null).Select(i => i.ExternalId).OrderBy(id => id).ToList();
        Assert.Equal(["found", "selected"], done);
        Assert.Contains("Marked 2 list books done, as they are had in their list's preferred format", messages);
        Assert.Equal(DatabaseMigrator.CurrentDataVersion, DatabaseMigrator.ReadDataVersion(context));
    }

    [Fact]
    public void Migrate_DatabaseAtDataVersion1_ReadsTheMetadataJson_WithoutWritingItBack()
    {
        SeedVersion1Database();
        var commands = new CommandRecorder();

        using var context = new FetchshelfDbContext(new DbContextOptionsBuilder<FetchshelfDbContext>()
            .UseSqlite($"Data Source={_dbPath}").AddInterceptors(commands).Options);
        DatabaseMigrator.Migrate(context);

        Assert.Contains(commands.Texts, text => text.Contains("UPDATE \"Torrents\"", StringComparison.Ordinal));
        Assert.DoesNotContain(commands.Texts, text => text.Contains("UPDATE \"Torrents\"", StringComparison.Ordinal)
            && text.Contains("\"MetadataJson\" = ", StringComparison.Ordinal));
        Assert.Equal("Russian", context.Torrents.AsNoTracking().Single(t => t.Id == "hash1").Language);
    }

    private sealed class CommandRecorder : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public List<string> Texts { get; } = [];

        public override int NonQueryExecuted(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData, int result)
        {
            Texts.Add(command.CommandText);
            return result;
        }

        public override System.Data.Common.DbDataReader ReaderExecuted(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandExecutedEventData eventData,
            System.Data.Common.DbDataReader result)
        {
            Texts.Add(command.CommandText);
            return result;
        }
    }

    [Fact]
    public void Migrate_AuthorsAlreadyFilledIn_RunAgain_MakesNoSecondRows()
    {
        SeedVersion1Database();
        using (var context = CreateContext())
        {
            DatabaseMigrator.Migrate(context);
            context.Database.ExecuteSqlRaw("PRAGMA user_version = 1;");
        }

        using var reopened = CreateContext();
        DatabaseMigrator.Migrate(reopened);

        Assert.Equal(2, reopened.TorrentPeople.Count());
    }

    [Fact]
    public void Migrate_DatabaseAtTheCurrentDataVersion_LeavesTheKeysAlone()
    {
        SeedOldDatabase();
        using (var context = CreateContext())
        {
            DatabaseMigrator.Migrate(context);
            context.Database.ExecuteSqlRaw("UPDATE Torrents SET NormalizedTitleKey = 'set by hand' WHERE Id = 'hash1';");
        }

        var messages = new List<string>();
        using var reopened = CreateContext();
        DatabaseMigrator.Migrate(reopened, log: messages.Add);

        Assert.Equal("set by hand", reopened.Torrents.Single(t => t.Id == "hash1").NormalizedTitleKey);
        Assert.Empty(messages);
    }

    [Fact]
    public void Migrate_NewDatabase_StartsAtTheCurrentDataVersionWithoutAMessage()
    {
        var messages = new List<string>();
        using var context = CreateContext();

        DatabaseMigrator.Migrate(context, log: messages.Add);

        Assert.Equal(DatabaseMigrator.CurrentDataVersion, DatabaseMigrator.ReadDataVersion(context));
        Assert.Empty(messages);
    }
}
