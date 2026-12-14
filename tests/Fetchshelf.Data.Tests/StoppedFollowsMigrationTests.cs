using Fetchshelf.Data.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Fetchshelf.Data.Tests;

/// <summary>The series stopped before authors could be stopped too, kept by the migration that makes the stopped follows of both kinds.</summary>
public sealed class StoppedFollowsMigrationTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-stopped-follows-tests-").FullName;

    private FetchshelfDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<FetchshelfDbContext>().UseFetchshelfSqlite(Path.Combine(_tempDir, "data.db")).Options);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void TheSeriesStoppedBefore_AreStoppedSeriesAfterTheMigration()
    {
        using (var old = CreateContext())
        {
            var migrations = old.Database.GetMigrations().ToList();
            old.GetService<IMigrator>().Migrate(migrations[migrations.FindIndex(m => m.EndsWith("_AddHardcoverFollows", StringComparison.Ordinal)) - 1]);
            old.Database.ExecuteSqlRaw("INSERT INTO StoppedSeries (NameKey, StoppedAt) VALUES ('lantern', '2026-12-01 10:00:00+00:00');");
        }

        using var context = CreateContext();
        DatabaseMigrator.Migrate(context);

        var stopped = Assert.Single(context.StoppedFollows.AsNoTracking());
        Assert.Equal((FollowKind.Series, "lantern"), (stopped.Kind, stopped.NameKey));
    }
}
