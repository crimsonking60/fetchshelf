using Fetchshelf.Clients.QBittorrent;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Web.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fetchshelf.Web.Tests;

/// <summary>The Torrents page's bulk actions as <see cref="BulkActionRunner"/> works through them.</summary>
public sealed class BulkActionRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-bulk-tests-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private sealed class CountingLookup(TorrentMetadata metadata) : IMetadataLookup
    {
        public List<string> Hashes { get; } = [];

        public Task<TorrentMetadata?> TryLookupByInfoHashAsync(string infoHash, CancellationToken cancellationToken = default)
        {
            Hashes.Add(infoHash);
            return Task.FromResult<TorrentMetadata?>(metadata);
        }
    }

    private sealed class NoHttpClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("No qBittorrent in this test.");
    }

    [Fact]
    public async Task Refresh_SkipsATorrentEditedByHand_AndRefreshesTheRest()
    {
        using var context = new FetchshelfDbContext(new DbContextOptionsBuilder<FetchshelfDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_root, "test.db")}").Options);
        DatabaseMigrator.Migrate(context);
        var edited = OrganizerTestSupport.BuildMetadata("Edited") with { MetadataSource = MetadataSource.Manual };
        foreach (var (id, metadata) in new[] { ("edited", edited), ("plain", OrganizerTestSupport.BuildMetadata("Plain")) })
        {
            context.Torrents.Add(new TorrentEntity
            {
                Id = id,
                MamId = 1,
                Title = metadata.Title,
                NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
                MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
                CreatedAt = DateTimeOffset.UtcNow,
            });
        }

        await context.SaveChangesAsync();
        var lookup = new CountingLookup(OrganizerTestSupport.BuildMetadata("From MAM"));
        var eventStore = new EventStore(context);
        var formats = new FormatPreferenceLists { AudioTypes = ["m4b"], EbookTypes = ["epub"], MusicTypes = [], RadioTypes = [] };
        var runner = new BulkActionRunner(
            context,
            new LinkRunner(context, eventStore, lookup, [], formats, new LinkRunnerOptions(ExcludeNarratorInLibraryDir: false)),
            new Cleaner(context, eventStore, formats, []),
            new LibraryWriteGate(),
            new FetchshelfSettings(),
            new QBittorrentClientFactory(new NoHttpClients()),
            NullLogger<BulkActionRunner>.Instance);
        var operation = new BulkOperation(1, BulkAction.Refresh, ["edited", "plain"], category: null, DateTimeOffset.UtcNow);

        await runner.RunAsync(operation, CancellationToken.None);

        Assert.Equal(["plain"], lookup.Hashes);
        Assert.Equal($"Edited: {BulkActionRunner.EditedByHandSkipped}", Assert.Single(operation.Problems));
        Assert.Equal("Refreshed 1 of 2 torrents.", operation.Summary);
        context.ChangeTracker.Clear();
        Assert.Equal("Edited", (await context.Torrents.SingleAsync(t => t.Id == "edited")).Title);
    }

    private FetchshelfDbContext NewContext()
    {
        var context = new FetchshelfDbContext(new DbContextOptionsBuilder<FetchshelfDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_root, "test.db")}").Options);
        DatabaseMigrator.Migrate(context);
        return context;
    }

    private static BulkActionRunner SplitRunner(FetchshelfDbContext context, bool librarySplits)
    {
        var eventStore = new EventStore(context);
        var formats = new FormatPreferenceLists { AudioTypes = ["m4b"], EbookTypes = ["epub"], MusicTypes = [], RadioTypes = [] };
        var settings = new FetchshelfSettings
        {
            Library = [new Library { Name = "Ebooks", Category = "ebooks", LibraryDir = "/library/ebooks", SplitCollections = librarySplits }],
        };
        return new BulkActionRunner(
            context,
            new LinkRunner(context, eventStore, new CountingLookup(OrganizerTestSupport.BuildMetadata("From MAM")), [], formats,
                new LinkRunnerOptions(ExcludeNarratorInLibraryDir: false)),
            new Cleaner(context, eventStore, formats, []),
            new LibraryWriteGate(),
            settings,
            new QBittorrentClientFactory(new NoHttpClients()),
            NullLogger<BulkActionRunner>.Instance);
    }

    private static TorrentEntity Collection(string id, MediaType mediaType = MediaType.Ebook, bool? choice = null, string? libraryPath = null)
    {
        var metadata = OrganizerTestSupport.BuildMetadata(id) with { MediaType = mediaType };
        return new TorrentEntity
        {
            Id = id,
            MamId = 1,
            Title = id,
            NormalizedTitleKey = TitleNormalizer.Normalize(id),
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
            LinkerName = "Ebooks",
            SplitCollection = choice,
            LibraryPath = libraryPath,
        };
    }

    [Theory]
    [InlineData(true, SplitChoices.Split, false, null)] // the library splits: no exception stored
    [InlineData(true, SplitChoices.NoSplit, null, false)]
    [InlineData(true, SplitChoices.AsLibrary, false, null)]
    [InlineData(false, SplitChoices.Split, null, true)]
    [InlineData(false, SplitChoices.NoSplit, true, null)] // the library doesn't split: no exception stored
    [InlineData(false, SplitChoices.AsLibrary, true, null)]
    public async Task SetSplitChoice_StoresOnlyAnExceptionToTheLibrary(bool librarySplits, string choice, bool? before, bool? after)
    {
        using var context = NewContext();
        context.Torrents.Add(Collection("comics", choice: before));
        await context.SaveChangesAsync();
        var operation = new BulkOperation(1, BulkAction.SetSplitChoice, ["comics"], choice, DateTimeOffset.UtcNow);

        await SplitRunner(context, librarySplits).RunAsync(operation, CancellationToken.None);

        Assert.Empty(operation.Problems);
        context.ChangeTracker.Clear();
        Assert.Equal(after, (await context.Torrents.SingleAsync()).SplitCollection);
    }

    [Fact]
    public async Task SetSplitChoice_ABooksIdActsOnItsCollection()
    {
        using var context = NewContext();
        const string hash = "939c95997a312c59cd9a2e2a89fb47aab0db5848";
        context.Torrents.Add(Collection(hash));
        await context.SaveChangesAsync();
        var operation = new BulkOperation(
            1, BulkAction.SetSplitChoice, [CollectionBookId.For(hash, 1), CollectionBookId.For(hash, 2)], SplitChoices.Split, DateTimeOffset.UtcNow);

        await SplitRunner(context, librarySplits: false).RunAsync(operation, CancellationToken.None);

        Assert.Equal("Set “Split” for 1 torrent.", operation.Summary); // once for the collection
        context.ChangeTracker.Clear();
        Assert.True((await context.Torrents.SingleAsync()).SplitCollection);
    }

    [Fact]
    public async Task SetSplitChoice_PassesOverAnAudiobook()
    {
        using var context = NewContext();
        context.Torrents.Add(Collection("audio", MediaType.Audiobook));
        context.Torrents.Add(Collection("comics"));
        await context.SaveChangesAsync();
        var operation = new BulkOperation(1, BulkAction.SetSplitChoice, ["audio", "comics"], SplitChoices.Split, DateTimeOffset.UtcNow);

        await SplitRunner(context, librarySplits: false).RunAsync(operation, CancellationToken.None);

        Assert.Equal($"audio: {BulkActionRunner.AudiobookSkipped}", Assert.Single(operation.Problems));
        Assert.Equal("Set “Split” for 1 of 2 torrents.", operation.Summary);
        context.ChangeTracker.Clear();
        Assert.Null((await context.Torrents.SingleAsync(t => t.Id == "audio")).SplitCollection);
        Assert.True((await context.Torrents.SingleAsync(t => t.Id == "comics")).SplitCollection);
    }

    [Fact]
    public async Task SetSplitChoice_RelinksALinkedCollectionWhoseChoiceChanged_ButNotOneAlreadySo()
    {
        using var context = NewContext();
        context.Torrents.Add(Collection("changed", libraryPath: "/library/ebooks/Changed"));
        context.Torrents.Add(Collection("same", choice: true, libraryPath: "/library/ebooks/Same"));
        await context.SaveChangesAsync();
        var operation = new BulkOperation(1, BulkAction.SetSplitChoice, ["changed", "same"], SplitChoices.Split, DateTimeOffset.UtcNow);

        await SplitRunner(context, librarySplits: false).RunAsync(operation, CancellationToken.None);

        // No qBittorrent here, so the relink is refused: that it was tried shows in the problem.
        var problem = Assert.Single(operation.Problems);
        Assert.StartsWith("changed: The choice was stored, but relinking it failed: ", problem);
        context.ChangeTracker.Clear();
        Assert.True((await context.Torrents.SingleAsync(t => t.Id == "changed")).SplitCollection);
    }
}
