using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data;

/// <summary>
/// EF Core context for Fetchshelf's persistent store. Every save keeps a torrent's people, series and genre rows and
/// its language, media type and main category columns in step with its metadata JSON (<see cref="TorrentProjectionSync"/>), whichever
/// page or job changed it.
/// </summary>
public sealed class FetchshelfDbContext(DbContextOptions<FetchshelfDbContext> options) : DbContext(options)
{
    public DbSet<TorrentEntity> Torrents => Set<TorrentEntity>();

    public DbSet<SelectedTorrentEntity> SelectedTorrents => Set<SelectedTorrentEntity>();

    public DbSet<DuplicateTorrentEntity> DuplicateTorrents => Set<DuplicateTorrentEntity>();

    public DbSet<ErroredTorrentEntity> ErroredTorrents => Set<ErroredTorrentEntity>();

    public DbSet<EventEntity> Events => Set<EventEntity>();

    public DbSet<ListEntity> Lists => Set<ListEntity>();

    public DbSet<ListItemEntity> ListItems => Set<ListItemEntity>();

    public DbSet<PageListEntity> PageLists => Set<PageListEntity>();

    public DbSet<JobRunEntity> JobRuns => Set<JobRunEntity>();

    public DbSet<NotificationStateEntity> NotificationStates => Set<NotificationStateEntity>();

    public DbSet<DatabaseInfoEntity> DatabaseInfo => Set<DatabaseInfoEntity>();

    public DbSet<AccountSnapshotEntity> AccountSnapshots => Set<AccountSnapshotEntity>();

    public DbSet<MamCallEntity> MamCalls => Set<MamCallEntity>();

    public DbSet<TorrentPersonEntity> TorrentPeople => Set<TorrentPersonEntity>();

    public DbSet<TorrentSeriesEntity> TorrentSeries => Set<TorrentSeriesEntity>();

    public DbSet<TorrentGenreEntity> TorrentGenres => Set<TorrentGenreEntity>();

    public DbSet<FollowEntity> Follows => Set<FollowEntity>();

    public DbSet<FollowFindEntity> FollowFinds => Set<FollowFindEntity>();

    public DbSet<AudiobookshelfSeriesBookEntity> AudiobookshelfSeriesBooks => Set<AudiobookshelfSeriesBookEntity>();

    public DbSet<StoppedFollowEntity> StoppedFollows => Set<StoppedFollowEntity>();

    public DbSet<BookLookupEntity> BookLookups => Set<BookLookupEntity>();

    public DbSet<ShelfEntity> Shelves => Set<ShelfEntity>();

    public DbSet<ShelfItemEntity> ShelfItems => Set<ShelfItemEntity>();

    public DbSet<ShelfAbsCollectionEntity> ShelfAbsCollections => Set<ShelfAbsCollectionEntity>();

    public DbSet<ReadBookEntity> ReadBooks => Set<ReadBookEntity>();

    public DbSet<HardcoverReadMarkEntity> HardcoverReadMarks => Set<HardcoverReadMarkEntity>();

    public DbSet<LibraryCheckIgnoreEntity> LibraryCheckIgnores => Set<LibraryCheckIgnoreEntity>();

    /// <summary>The people, series and genre rows the last save added for its torrents, dropped again if that save failed.</summary>
    internal List<object> PendingProjectionRows { get; } = [];

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        // Changes are detected once, here: the projection needs them, and the save then doesn't look again.
        ChangeTracker.DetectChanges();
        var autoDetect = ChangeTracker.AutoDetectChangesEnabled;
        ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            var replaced = TorrentProjectionSync.Prepare(this);
            if (replaced.Count == 0)
            {
                return base.SaveChanges(acceptAllChangesOnSuccess);
            }

            using var transaction = Database.CurrentTransaction is null ? Database.BeginTransaction() : null;
            TorrentPeople.Where(p => replaced.Contains(p.TorrentId)).ExecuteDelete();
            TorrentSeries.Where(s => replaced.Contains(s.TorrentId)).ExecuteDelete();
            TorrentGenres.Where(g => replaced.Contains(g.TorrentId)).ExecuteDelete();
            var saved = base.SaveChanges(acceptAllChangesOnSuccess);
            transaction?.Commit();
            return saved;
        }
        finally
        {
            ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ChangeTracker.DetectChanges();
        var autoDetect = ChangeTracker.AutoDetectChangesEnabled;
        ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            var replaced = TorrentProjectionSync.Prepare(this);
            if (replaced.Count == 0)
            {
                return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            }

            await using var transaction = Database.CurrentTransaction is null ? await Database.BeginTransactionAsync(cancellationToken) : null;
            await TorrentPeople.Where(p => replaced.Contains(p.TorrentId)).ExecuteDeleteAsync(cancellationToken);
            await TorrentSeries.Where(s => replaced.Contains(s.TorrentId)).ExecuteDeleteAsync(cancellationToken);
            await TorrentGenres.Where(g => replaced.Contains(g.TorrentId)).ExecuteDeleteAsync(cancellationToken);
            var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            return saved;
        }
        finally
        {
            ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TorrentEntity>(entity =>
        {
            entity.HasKey(t => t.Id);
            entity.HasIndex(t => t.MamId);
            entity.HasIndex(t => t.NormalizedTitleKey);
            entity.HasIndex(t => t.Language);
            entity.HasIndex(t => t.MediaType);
            entity.HasIndex(t => t.FictionCategory);
            entity.HasIndex(t => t.SeedingState);
            entity.HasIndex(t => t.CollectionTorrentId);
            // The Link job asks, for every linked torrent, whether another one is in the same folder: without an index
            // each question read the whole table, and a run over a large library took a minute.
            entity.HasIndex(t => t.LibraryPath);
        });

        modelBuilder.Entity<TorrentPersonEntity>(entity =>
        {
            entity.ToTable("TorrentPeople");
            entity.HasOne<TorrentEntity>().WithMany().HasForeignKey(p => p.TorrentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(p => p.TorrentId);
            entity.HasIndex(p => new { p.Role, p.NameKey });
        });

        modelBuilder.Entity<FollowEntity>(entity =>
        {
            entity.HasIndex(f => new { f.Kind, f.NameKey }).IsUnique();
        });

        modelBuilder.Entity<FollowFindEntity>(entity =>
        {
            entity.HasOne<FollowEntity>().WithMany().HasForeignKey(f => f.FollowId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(f => new { f.FollowId, f.MamId }).IsUnique();
            entity.HasIndex(f => f.Status);
        });

        modelBuilder.Entity<ShelfEntity>(entity =>
        {
            entity.Property(s => s.Name).UseCollation("NOCASE");
            entity.HasIndex(s => s.Name).IsUnique();
        });

        modelBuilder.Entity<ShelfItemEntity>(entity =>
        {
            entity.HasKey(i => new { i.ShelfId, i.TorrentId });
            entity.HasOne<ShelfEntity>().WithMany().HasForeignKey(i => i.ShelfId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<TorrentEntity>().WithMany().HasForeignKey(i => i.TorrentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(i => i.TorrentId);
        });

        modelBuilder.Entity<LibraryCheckIgnoreEntity>(entity => entity.HasIndex(i => i.Path).IsUnique());

        modelBuilder.Entity<ReadBookEntity>(entity =>
        {
            entity.HasKey(r => r.TorrentId);
            entity.HasOne<TorrentEntity>().WithOne().HasForeignKey<ReadBookEntity>(r => r.TorrentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HardcoverReadMarkEntity>(entity =>
        {
            entity.HasKey(m => new { m.HardcoverBookId, m.TorrentId });
            entity.HasIndex(m => m.TorrentId);
            entity.HasOne<TorrentEntity>().WithMany().HasForeignKey(m => m.TorrentId).OnDelete(DeleteBehavior.Cascade);
        });

        // No foreign key to the shelf: the row outlives it until its collection is deleted in Audiobookshelf.
        modelBuilder.Entity<ShelfAbsCollectionEntity>(entity => entity.HasIndex(c => new { c.ShelfId, c.AbsLibraryId }).IsUnique());

        modelBuilder.Entity<BookLookupEntity>(entity =>
        {
            entity.HasKey(l => l.TorrentId);
            entity.HasOne<TorrentEntity>().WithOne().HasForeignKey<BookLookupEntity>(l => l.TorrentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StoppedFollowEntity>(entity =>
        {
            entity.ToTable("StoppedFollows");
            entity.HasKey(s => new { s.Kind, s.NameKey });
        });

        modelBuilder.Entity<AudiobookshelfSeriesBookEntity>(entity =>
        {
            entity.ToTable("AudiobookshelfSeriesBooks");
            entity.HasIndex(b => b.NameKey);
        });

        modelBuilder.Entity<TorrentSeriesEntity>(entity =>
        {
            entity.ToTable("TorrentSeries");
            entity.HasOne<TorrentEntity>().WithMany().HasForeignKey(s => s.TorrentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(s => s.TorrentId);
            entity.HasIndex(s => s.NameKey);
        });

        modelBuilder.Entity<TorrentGenreEntity>(entity =>
        {
            entity.ToTable("TorrentGenres");
            entity.HasOne<TorrentEntity>().WithMany().HasForeignKey(g => g.TorrentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(g => g.TorrentId);
            entity.HasIndex(g => g.Genre);
        });

        modelBuilder.Entity<SelectedTorrentEntity>(entity =>
        {
            entity.HasIndex(e => e.MamId);
        });

        modelBuilder.Entity<ErroredTorrentEntity>(entity =>
        {
            entity.HasIndex(e => new { e.Stage, e.Key }).IsUnique();
        });

        modelBuilder.Entity<EventEntity>(entity =>
        {
            entity.HasIndex(e => e.TorrentId);
            entity.HasIndex(e => e.MamId);
        });

        modelBuilder.Entity<ListEntity>(entity =>
        {
            entity.HasKey(l => l.Id);
        });

        modelBuilder.Entity<PageListEntity>(entity =>
        {
            entity.HasKey(l => l.ListId);
        });

        modelBuilder.Entity<ListItemEntity>(entity =>
        {
            entity.HasKey(i => new { i.ListId, i.ExternalId });
            entity.HasIndex(i => i.ListId);
        });

        modelBuilder.Entity<NotificationStateEntity>(entity =>
        {
            entity.HasKey(s => s.Key);
        });

        modelBuilder.Entity<DatabaseInfoEntity>(entity =>
        {
            entity.ToTable("DatabaseInfo");
            entity.HasKey(i => i.Key);
        });

        modelBuilder.Entity<AccountSnapshotEntity>(entity =>
        {
            entity.HasKey(s => s.Day);
        });

        modelBuilder.Entity<MamCallEntity>(entity =>
        {
            entity.HasIndex(c => c.StartedAtMs);
        });

        modelBuilder.Entity<JobRunEntity>(entity =>
        {
            entity.HasIndex(r => r.JobName);
        });
    }
}
