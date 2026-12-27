using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Fetchshelf.Data.Tests;

/// <summary>The selections already queued when the by-hand mark came: only the Search page's can be told apart.</summary>
public sealed class SelectedTorrentByHandMigrationTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-by-hand-migration-tests-").FullName;

    private FetchshelfDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<FetchshelfDbContext>().UseFetchshelfSqlite(Path.Combine(_tempDir, "data.db")).Options);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void TheSearchPagesSelections_AreByHand_EveryOtherIsAJobs()
    {
        using (var old = CreateContext())
        {
            var migrations = old.Database.GetMigrations().ToList();
            old.GetService<IMigrator>().Migrate(migrations[migrations.FindIndex(m => m.EndsWith("_AddSelectedTorrentByHand", StringComparison.Ordinal)) - 1]);
            old.Database.ExecuteSqlRaw("""
                INSERT INTO SelectedTorrents (MamId, DownloadLink, CostDecision, MetadataJson, NormalizedTitleKey, CreatedAt, GrabberName)
                VALUES (1, 'dl1', 'Ratio', '{{}}', 'one', '2026-12-01 10:00:00+00:00', 'Manual search'),
                       (2, 'dl2', 'Ratio', '{{}}', 'two', '2026-12-01 10:00:00+00:00', 'Follow: Someone'),
                       (3, 'dl3', 'Ratio', '{{}}', 'three', '2026-12-01 10:00:00+00:00', NULL);
                """);
        }

        using var context = CreateContext();
        DatabaseMigrator.Migrate(context);

        var byHand = context.SelectedTorrents.AsNoTracking().ToDictionary(s => s.MamId, s => s.ByHand);
        Assert.True(byHand[1]);
        Assert.False(byHand[2]);
        Assert.False(byHand[3]);
    }
}
