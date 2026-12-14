using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data;

/// <summary>Applies pending EF Core migrations at startup, so an existing database is upgraded in place.</summary>
public static class DatabaseMigrator
{
    /// <param name="dbContext">The context whose database is migrated.</param>
    /// <param name="writeAheadLog">
    /// Whether the database uses SQLite's write-ahead log (`database_wal`), so pages can still read while a long job
    /// writes. The journal mode is stored in the database file, so false switches a database back to SQLite's
    /// default mode rather than just not switching.
    /// </param>
    /// <param name="log">Receives one line per data upgrade that ran, for the startup log.</param>
    public static void Migrate(FetchshelfDbContext dbContext, bool writeAheadLog = false, Action<string>? log = null)
    {
        // Migrate takes EF's migration lock, a write to the file, even when there is nothing to do: most starts.
        if (dbContext.Database.GetPendingMigrations().Any())
        {
            dbContext.Database.Migrate();
        }

        dbContext.Database.ExecuteSqlRaw(writeAheadLog ? "PRAGMA journal_mode=WAL;" : "PRAGMA journal_mode=DELETE;");
        ApplyDataUpgrades(dbContext, log ?? (_ => { }));
    }

    /// <summary>
    /// The data version a database is at, kept in SQLite's <c>user_version</c>. EF Core tracks schema migrations in
    /// its own table and leaves <c>user_version</c> alone, so it numbers the changes to stored values that a schema
    /// migration can't make, because they need application code (such as recomputing title keys).
    /// </summary>
    public const int CurrentDataVersion = 10;

    private static void ApplyDataUpgrades(FetchshelfDbContext dbContext, Action<string> log)
    {
        var version = ReadDataVersion(dbContext);
        if (version >= CurrentDataVersion)
        {
            return;
        }

        using var transaction = dbContext.Database.BeginTransaction();
        if (version < 1)
        {
            // Version 1: title keys keep letters of every script, and fall back to the title itself.
            var (torrents, selections) = TitleKeys.RecomputeAll(dbContext);
            if (torrents + selections > 0)
            {
                log($"Recomputed the title keys of {torrents} torrents and {selections} selections for the new title rule");
            }
        }

        if (version < 3)
        {
            // Version 2: every torrent's authors, narrators, series, language and media type as rows and columns.
            // Version 3: its genres and main category too. One pass makes all of them, for a database at either version.
            var started = System.Diagnostics.Stopwatch.StartNew();
            var projected = TorrentProjectionBackfill.RunAll(dbContext);
            if (projected > 0)
            {
                log($"Filled in the authors, narrators, series and genres of {projected} torrents in {started.Elapsed.TotalSeconds:0.0} seconds");
            }
        }

        if (version < 5)
        {
            // Version 4: books looked at for a cover while there was no cover source to fetch from are looked at again,
            // now that there are. Version 5: again, as Hardcover also finds books by title and author. Those with an image
            // are settled again at a glance. One pass does for a database at either version.
            var reopened = dbContext.Database.ExecuteSqlRaw("UPDATE Torrents SET CoverCheckedAt = NULL WHERE LibraryPath IS NOT NULL AND CoverCheckedAt IS NOT NULL;");
            if (reopened > 0)
            {
                log($"{reopened} books are looked at again for a cover, now that covers can be fetched");
            }
        }

        if (version < 6)
        {
            // Version 6: a list's book had in its preferred format (selected, in the library, or found by a followed list)
            // is marked done, as a run now does when that format comes to be had.
            var now = DateTimeOffset.UtcNow;
            var done = 0;
            foreach (var item in dbContext.ListItems.Where(i => i.MarkedDoneAt == null && i.RemovedAt == null && i.PreferFormat != null).ToList())
            {
                if (ListItemSideStatus.IsHadInPreferredFormat(item.PreferFormat, "Audio", item.AudioStatus)
                    || ListItemSideStatus.IsHadInPreferredFormat(item.PreferFormat, "Ebook", item.EbookStatus))
                {
                    (item.MarkedDoneAt, item.MissingSince) = (now, null);
                    done++;
                }
            }

            dbContext.SaveChanges();
            dbContext.ChangeTracker.Clear();
            if (done > 0)
            {
                log($"Marked {done} list books done, as they are had in their list's preferred format");
            }
        }

        if (version < 7)
        {
            // Version 7: first published years are checked for sense. A book looked up with a year before printing, or
            // none a book can have, is forgotten, so the next Link run looks it up again under the check.
            var (printing, nextYear) = (PublishedYears.Printing, DateTimeOffset.UtcNow.Year + 1);
            var forgotten = dbContext.Database.ExecuteSql(
                $"DELETE FROM BookLookups WHERE PublishedYear IS NOT NULL AND (PublishedYear < {printing} OR PublishedYear > {nextYear});");
            if (forgotten > 0)
            {
                log($"{forgotten} books with an unlikely first published year are looked up again");
            }
        }

        if (version < 8)
        {
            // Version 8: a follow put on Auto reads every page at its next search, to select what it found to look at
            // before. Those on Auto with finds to look at already get that read now.
            var (download, found) = ((int)FollowMode.Download, (int)FollowFindStatus.New);
            var reread = dbContext.Database.ExecuteSql(
                $"UPDATE Follows SET FullySearchedAt = NULL WHERE Mode = {download} AND FullySearchedAt IS NOT NULL AND EXISTS (SELECT 1 FROM FollowFinds WHERE FollowFinds.FollowId = Follows.Id AND FollowFinds.Status = {found});");
            if (reread > 0)
            {
                log($"{reread} followed series and authors on Auto read every page at their next search, to select what they found to look at");
            }
        }

        if (version < 9)
        {
            // Version 9: a find keeps its file types and metadata rating for its Quality pill, and a find already listed
            // gets them when a search sees it again. A follow searched in full only reads new uploads, so each with finds
            // from before reads every page at its next search, once.
            var reread = dbContext.Database.ExecuteSqlRaw(
                "UPDATE Follows SET FullySearchedAt = NULL WHERE FullySearchedAt IS NOT NULL AND EXISTS (SELECT 1 FROM FollowFinds WHERE FollowFinds.FollowId = Follows.Id AND FollowFinds.MetadataQuality IS NULL);");
            if (reread > 0)
            {
                log($"{reread} followed series and authors read every page at their next search, to rate the quality of what they found");
            }
        }

        if (version < 10)
        {
            // Version 10: the queue has an order of its own, which the Queue page changes. The waiting selections are
            // numbered in the order the Download job took them until now, oldest first.
            var waiting = dbContext.SelectedTorrents.Where(s => s.StartedAt == null && s.RemovedAt == null).ToList()
                .OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).ToList();
            for (var i = 0; i < waiting.Count; i++)
            {
                waiting[i].Position = i + 1;
            }

            dbContext.SaveChanges();
            dbContext.ChangeTracker.Clear();
        }

        dbContext.Database.ExecuteSqlRaw($"PRAGMA user_version = {CurrentDataVersion};");
        transaction.Commit();
    }

    public static int ReadDataVersion(FetchshelfDbContext dbContext)
    {
        var connection = dbContext.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened)
        {
            connection.Open();
        }

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        finally
        {
            if (opened)
            {
                connection.Close();
            }
        }
    }
}
