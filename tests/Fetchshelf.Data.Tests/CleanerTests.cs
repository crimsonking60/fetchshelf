using Fetchshelf.Clients.QBittorrent;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fetchshelf.Data.Tests;

public sealed class CleanerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-cleaner-tests-").FullName;

    private string DbPath => Path.Combine(_root, "test.db");

    private static readonly FormatPreferenceLists Formats = new()
    {
        AudioTypes = ["m4b", "m4a", "mp3"],
        EbookTypes = ["epub", "pdf"],
        MusicTypes = ["flac", "mp3", "pdf"],
        RadioTypes = ["mp3"],
    };

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string LibraryDir => Path.Combine(_root, "library");

    private Cleaner CreateCleaner(FetchshelfDbContext context) =>
        new(context, new EventStore(context), Formats, [new Library { LibraryDir = LibraryDir }]);

    private async Task<TorrentEntity> AddLinkedTorrentAsync(
        FetchshelfDbContext context, string id, string audioExtension, long sizeBytes, string libraryPath, string? title = null)
    {
        Directory.CreateDirectory(libraryPath);
        var fileName = $"{id}.{audioExtension}";
        File.WriteAllText(Path.Combine(libraryPath, fileName), new string('x', (int)sizeBytes));
        File.WriteAllText(Path.Combine(libraryPath, "metadata.json"), "{}");

        var metadata = title is null ? OrganizerTestSupport.BuildMetadata() : OrganizerTestSupport.BuildMetadata(title);
        var entity = new TorrentEntity
        {
            Id = id,
            MamId = 1,
            NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
            Title = metadata.Title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = libraryPath,
            LinkedFilesJson = System.Text.Json.JsonSerializer.Serialize(new List<LinkedFileRecord> { new(fileName, sizeBytes) }),
            ChosenAudioExtension = audioExtension,
        };
        context.Torrents.Add(entity);
        await context.SaveChangesAsync();
        return entity;
    }

    [Fact]
    public async Task RunAsync_LowerRankedDuplicate_IsReplaced()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var keeperPath = Path.Combine(_root, "keeper");
        var loserPath = Path.Combine(_root, "loser");
        await AddLinkedTorrentAsync(context, "keeper", "m4b", 100, keeperPath); // rank 0 (best)
        await AddLinkedTorrentAsync(context, "loser", "mp3", 100, loserPath); // rank 2 (worse)

        var cleaner = CreateCleaner(context);
        await cleaner.RunAsync([]);

        var loser = await context.Torrents.SingleAsync(t => t.Id == "loser");
        Assert.Equal("keeper", loser.ReplacedWithTorrentId);
        Assert.NotNull(loser.ReplacedAt);
        Assert.Null(loser.LibraryPath);
        Assert.False(File.Exists(Path.Combine(loserPath, "loser.mp3")));
        Assert.False(Directory.Exists(loserPath));

        var keeper = await context.Torrents.SingleAsync(t => t.Id == "keeper");
        Assert.Null(keeper.ReplacedWithTorrentId);

        var cleanedEvent = await context.Events.SingleAsync(e => e.Kind == EventKind.Cleaned);
        Assert.Equal("loser", cleanedEvent.TorrentId);
        Assert.Equal("keeper", cleanedEvent.ReplacedByTorrentId);
    }

    /// <summary>An MP3 of <paramref name="frames"/> MPEG 1 layer III frames at 44.1 kHz, after an ID3v2 tag of <paramref name="tagBytes"/>.</summary>
    private static byte[] Mp3(int bitrateIndex, int frames, int tagBytes = 0)
    {
        var bitrate = new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128 }[bitrateIndex];
        var frame = new byte[144 * bitrate * 1000 / 44100];
        frame[0] = 0xFF;
        frame[1] = 0xFB;
        frame[2] = (byte)(bitrateIndex << 4);
        frame[3] = 0xC0; // mono
        var tag = new byte[tagBytes == 0 ? 0 : 10 + tagBytes];
        if (tagBytes > 0)
        {
            "ID3"u8.CopyTo(tag);
            tag[6] = (byte)((tagBytes >> 21) & 0x7F);
            tag[7] = (byte)((tagBytes >> 14) & 0x7F);
            tag[8] = (byte)((tagBytes >> 7) & 0x7F);
            tag[9] = (byte)(tagBytes & 0x7F);
        }

        return [.. tag, .. Enumerable.Repeat(frame, frames).SelectMany(f => f)];
    }

    /// <summary>A linked MP3 copy whose file holds <paramref name="audio"/>, its linked size the file's.</summary>
    private async Task AddLinkedMp3Async(FetchshelfDbContext context, string id, byte[] audio)
    {
        var path = Path.Combine(_root, id);
        var torrent = await AddLinkedTorrentAsync(context, id, "mp3", 1, path);
        await File.WriteAllBytesAsync(Path.Combine(path, $"{id}.mp3"), audio);
        torrent.LinkedFilesJson = System.Text.Json.JsonSerializer.Serialize(new List<LinkedFileRecord> { new($"{id}.mp3", audio.Length) });
        await context.SaveChangesAsync();
    }

    private Cleaner CreateCleanerReadingAudio(FetchshelfDbContext context) =>
        new(context, new EventStore(context), Formats, [new Library { LibraryDir = LibraryDir }], audioQualityReader: new AudioQualityReader());

    [Fact]
    public async Task RunAsync_SameFormat_KeepsTheHigherBitrate_ThoughTheOtherCopyIsLarger()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await AddLinkedMp3Async(context, "at128", Mp3(9, 300));
        await AddLinkedMp3Async(context, "at64", Mp3(5, 300, tagBytes: 400_000)); // a large cover makes it the larger file

        await CreateCleanerReadingAudio(context).RunAsync([]);

        Assert.Equal("at128", (await context.Torrents.SingleAsync(t => t.Id == "at64")).ReplacedWithTorrentId);
        Assert.Null((await context.Torrents.SingleAsync(t => t.Id == "at128")).ReplacedWithTorrentId);
    }

    [Fact]
    public async Task RunAsync_WithoutReadingAudio_KeepsTheLargerCopy()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await AddLinkedMp3Async(context, "at128", Mp3(9, 300));
        await AddLinkedMp3Async(context, "at64", Mp3(5, 300, tagBytes: 400_000));

        await CreateCleaner(context).RunAsync([]);

        Assert.Equal("at64", (await context.Torrents.SingleAsync(t => t.Id == "at128")).ReplacedWithTorrentId);
    }

    [Fact]
    public async Task RunAsync_LengthsTooDifferent_LeavesBothCopies()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await AddLinkedMp3Async(context, "abridged", Mp3(9, 300));
        await AddLinkedMp3Async(context, "unabridged", Mp3(5, 900));

        var summary = await CreateCleanerReadingAudio(context).RunAsync([]);

        Assert.Equal(new CleanRunSummary(0, 0), summary);
        Assert.All(await context.Torrents.ToListAsync(), t => Assert.NotNull(t.LibraryPath));
    }

    [Fact]
    public async Task CleanOneAsync_LengthsTooDifferent_CleansNothing()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await AddLinkedMp3Async(context, "abridged", Mp3(9, 300));
        await AddLinkedMp3Async(context, "unabridged", Mp3(5, 900));

        Assert.False(await CreateCleanerReadingAudio(context).CleanOneAsync("abridged", []));
    }

    [Fact]
    public async Task RunAsync_DifferentBooksBySameAuthor_RetiresNeither()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var firstPath = Path.Combine(_root, "first");
        var secondPath = Path.Combine(_root, "second");
        await AddLinkedTorrentAsync(context, "first", "m4b", 100, firstPath, title: "The Way of Kings");
        await AddLinkedTorrentAsync(context, "second", "mp3", 100, secondPath, title: "Words of Radiance");

        var summary = await CreateCleaner(context).RunAsync([]);

        Assert.Equal(new CleanRunSummary(0, 0), summary);
        Assert.All(await context.Torrents.ToListAsync(), t => Assert.Null(t.ReplacedWithTorrentId));
        Assert.True(File.Exists(Path.Combine(secondPath, "second.mp3")));
    }

    [Fact]
    public async Task CleanOneAsync_DifferentBookBySameAuthor_LeavesBothLinked()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var firstPath = Path.Combine(_root, "first");
        var secondPath = Path.Combine(_root, "second");
        await AddLinkedTorrentAsync(context, "first", "m4b", 100, firstPath, title: "The Way of Kings");
        await AddLinkedTorrentAsync(context, "second", "mp3", 100, secondPath, title: "Words of Radiance");

        var cleaned = await CreateCleaner(context).CleanOneAsync("second", []);

        Assert.False(cleaned);
        Assert.True(File.Exists(Path.Combine(secondPath, "second.mp3")));
    }

    [Fact]
    public async Task RunAsync_BooksOfOneCollectionAlike_RetiresNone()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var first = await AddLinkedTorrentAsync(context, "hash-1", "m4b", 100, Path.Combine(_root, "first"));
        var second = await AddLinkedTorrentAsync(context, "hash-2", "mp3", 100, Path.Combine(_root, "second"));
        first.CollectionTorrentId = second.CollectionTorrentId = "hash";
        await context.SaveChangesAsync();

        var summary = await CreateCleaner(context).RunAsync([]);

        Assert.Equal(new CleanRunSummary(0, 0), summary);
        Assert.All(await context.Torrents.ToListAsync(), t => Assert.NotNull(t.LibraryPath));
    }

    [Fact]
    public async Task CleanOneAsync_BookOfACollection_IsNoCopyOfAnotherBookOfIt()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var first = await AddLinkedTorrentAsync(context, "hash-1", "m4b", 100, Path.Combine(_root, "first"));
        var second = await AddLinkedTorrentAsync(context, "hash-2", "mp3", 100, Path.Combine(_root, "second"));
        first.CollectionTorrentId = second.CollectionTorrentId = "hash";
        await context.SaveChangesAsync();

        Assert.False(await CreateCleaner(context).CleanOneAsync("hash-2", []));
    }

    [Fact]
    public async Task RunAsync_LowerRankedDuplicate_LogsWhatWasDone()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var loserPath = Path.Combine(_root, "loser");
        await AddLinkedTorrentAsync(context, "keeper", "m4b", 100, Path.Combine(_root, "keeper"));
        await AddLinkedTorrentAsync(context, "loser", "mp3", 100, loserPath);
        var logger = new ListLogger<Cleaner>();

        var summary = await new Cleaner(context, new EventStore(context), Formats, [], logger: logger).RunAsync([]);

        Assert.Equal(new CleanRunSummary(Retired: 1, Failed: 0), summary);
        var message = Assert.Single(logger.Messages(LogLevel.Information));
        Assert.StartsWith("Retired ", message, StringComparison.Ordinal);
        Assert.Contains("mp3", message);
        Assert.EndsWith($"removed 1 file from {loserPath}", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_NoDuplicates_LogsThatThereIsNothingToDo()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await AddLinkedTorrentAsync(context, "only", "m4b", 100, Path.Combine(_root, "only"));
        var logger = new ListLogger<Cleaner>();

        var summary = await new Cleaner(context, new EventStore(context), Formats, [], logger: logger).RunAsync([]);

        Assert.Equal(new CleanRunSummary(Retired: 0, Failed: 0), summary);
        Assert.Equal(["No duplicate copies to clean up"], logger.Messages(LogLevel.Information));
    }

    [Fact]
    public async Task RunAsync_EqualRank_TieBrokenByLargerLinkedSize()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var biggerPath = Path.Combine(_root, "bigger");
        var smallerPath = Path.Combine(_root, "smaller");
        await AddLinkedTorrentAsync(context, "bigger", "m4b", 200, biggerPath);
        await AddLinkedTorrentAsync(context, "smaller", "m4b", 50, smallerPath);

        var cleaner = CreateCleaner(context);
        await cleaner.RunAsync([]);

        var smaller = await context.Torrents.SingleAsync(t => t.Id == "smaller");
        Assert.Equal("bigger", smaller.ReplacedWithTorrentId);
    }

    [Fact]
    public async Task RunAsync_ReplacedTorrent_RemainsVisibleAndRelinkable()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var keeperPath = Path.Combine(_root, "keeper");
        var loserPath = Path.Combine(_root, "loser");
        await AddLinkedTorrentAsync(context, "keeper", "m4b", 100, keeperPath);
        await AddLinkedTorrentAsync(context, "loser", "mp3", 100, loserPath);

        var cleaner = CreateCleaner(context);
        await cleaner.RunAsync([]);

        var loser = await context.Torrents.SingleAsync(t => t.Id == "loser");
        Assert.NotNull(loser); // still present/visible, just marked replaced
        Assert.NotNull(loser.ReplacedWithTorrentId); // relinkable: no hard delete, record remains fully intact otherwise
    }

    [Fact]
    public async Task RunAsync_DuplicateInTheKeepersFolder_KeepsTheKeepersFilesAndMetadata()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var bookPath = Path.Combine(_root, "book");
        await AddLinkedTorrentAsync(context, "loser", "mp3", 100, bookPath);
        await AddLinkedTorrentAsync(context, "keeper", "m4b", 100, bookPath);

        await CreateCleaner(context).RunAsync([]);

        Assert.Equal("keeper", (await context.Torrents.SingleAsync(t => t.Id == "loser")).ReplacedWithTorrentId);
        Assert.False(File.Exists(Path.Combine(bookPath, "loser.mp3")));
        Assert.True(File.Exists(Path.Combine(bookPath, "keeper.m4b")));
        Assert.True(File.Exists(Path.Combine(bookPath, "metadata.json")));
    }

    [Fact]
    public async Task RunAsync_RetiredCopyListsTheKeepersFile_LeavesTheFileForTheKeeper()
    {
        // How libraries linked before files were compared look: the second copy found the first one's Book.m4b
        // already there and recorded it as its own.
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var bookPath = Path.Combine(_root, "book");
        Directory.CreateDirectory(bookPath);
        File.WriteAllText(Path.Combine(bookPath, "Book.m4b"), new string('x', 100));
        foreach (var (id, size) in new[] { ("keeper", 100L), ("loser", 50L) })
        {
            var metadata = OrganizerTestSupport.BuildMetadata();
            context.Torrents.Add(new TorrentEntity
            {
                Id = id,
                MamId = 1,
                NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
                Title = metadata.Title,
                MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
                CreatedAt = DateTimeOffset.UtcNow,
                LibraryPath = bookPath,
                LinkedFilesJson = System.Text.Json.JsonSerializer.Serialize(new List<LinkedFileRecord> { new("Book.m4b", size) }),
                ChosenAudioExtension = "m4b",
            });
        }

        await context.SaveChangesAsync();

        await CreateCleaner(context).RunAsync([]);

        Assert.Equal("keeper", (await context.Torrents.SingleAsync(t => t.Id == "loser")).ReplacedWithTorrentId);
        Assert.True(File.Exists(Path.Combine(bookPath, "Book.m4b")));
    }

    [Fact]
    public async Task RunAsync_ReplacedCopyLinkedAgain_IsRetiredAgain()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var loserPath = Path.Combine(_root, "loser");
        await AddLinkedTorrentAsync(context, "keeper", "m4b", 100, Path.Combine(_root, "keeper"));
        var loser = await AddLinkedTorrentAsync(context, "loser", "mp3", 100, loserPath);
        (loser.ReplacedWithTorrentId, loser.ReplacedAt) = ("keeper", DateTimeOffset.UtcNow);
        await context.SaveChangesAsync();

        var summary = await CreateCleaner(context).RunAsync([]);

        Assert.Equal(new CleanRunSummary(Retired: 1, Failed: 0), summary);
        var retired = await context.Torrents.SingleAsync(t => t.Id == "loser");
        Assert.Equal("keeper", retired.ReplacedWithTorrentId);
        Assert.Null(retired.LibraryPath);
        Assert.False(Directory.Exists(loserPath));
    }

    [Fact]
    public async Task UnlinkAsync_OnlyBookOfAnAuthor_RemovesTheEmptySeriesAndAuthorFoldersButNotTheLibrary()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var bookPath = Path.Combine(LibraryDir, "Author", "Series", "Book");
        await AddLinkedTorrentAsync(context, "hash1", "m4b", 100, bookPath);

        var result = await CreateCleaner(context).UnlinkAsync("hash1", []);

        Assert.True(result.Succeeded, result.Message);
        Assert.False(Directory.Exists(Path.Combine(LibraryDir, "Author")));
        Assert.True(Directory.Exists(LibraryDir));
    }

    [Fact]
    public async Task UnlinkAsync_AuthorWithAnotherBook_KeepsTheAuthorFolder()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await AddLinkedTorrentAsync(context, "hash1", "m4b", 100, Path.Combine(LibraryDir, "Author", "Series", "Book 1"));
        await AddLinkedTorrentAsync(context, "hash2", "m4b", 100, Path.Combine(LibraryDir, "Author", "Book 2"));

        await CreateCleaner(context).UnlinkAsync("hash1", []);

        Assert.False(Directory.Exists(Path.Combine(LibraryDir, "Author", "Series")));
        Assert.True(Directory.Exists(Path.Combine(LibraryDir, "Author", "Book 2")));
    }

    [Fact]
    public async Task UnlinkAsync_LinkedTorrent_RemovesItsFilesAndKeepsTheRecordMarkedUnlinked()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var bookPath = Path.Combine(_root, "book");
        await AddLinkedTorrentAsync(context, "hash1", "m4b", 100, bookPath);

        var result = await CreateCleaner(context).UnlinkAsync("hash1", []);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal($"Unlinked: removed 1 file from {bookPath}.", result.Message);
        Assert.False(Directory.Exists(bookPath));
        var unlinked = await context.Torrents.SingleAsync();
        Assert.NotNull(unlinked.UnlinkedAt);
        Assert.Null(unlinked.LibraryPath);
        Assert.Null(unlinked.ReplacedWithTorrentId);
        var unlinkedEvent = await context.Events.SingleAsync();
        Assert.Equal((EventKind.Unlinked, bookPath), (unlinkedEvent.Kind, unlinkedEvent.LibraryPath));
    }

    [Fact]
    public async Task UnlinkAsync_OnUnlinkedConfigured_SetsItsCategoryAndTagsInQBittorrent()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await AddLinkedTorrentAsync(context, "hash1", "m4b", 100, Path.Combine(_root, "book"));
        var bodies = new List<string>();
        var client = new QBittorrentClient(
            new HttpClient(new FakeHttpMessageHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.Contains("torrents/info"))
                {
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = System.Net.Http.Json.JsonContent.Create(new[] { new QBittorrentTorrent { Hash = "hash1", Name = "Book", SavePath = "/downloads", State = "uploading" } }),
                    };
                }

                if (path.Contains("setCategory") || path.Contains("addTags"))
                {
                    bodies.Add($"{path.Split('/')[^1]}: {Uri.UnescapeDataString(request.Content!.ReadAsStringAsync().Result)}");
                }

                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") };
            })),
            new QBittorrentClientOptions("http://localhost:8080", "admin", "adminadmin"));
        var connection = new QBittorrentConnection { OnUnlinked = new QBittorrentCategoryAndTags { Category = "unlinked", Tags = ["not-wanted"] } };

        var result = await CreateCleaner(context).UnlinkAsync("hash1", [(connection, client)]);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains("applied on_unlinked in qBittorrent", result.Message);
        Assert.Equal(["setCategory: hashes=hash1&category=unlinked", "addTags: hashes=hash1&tags=not-wanted"], bodies);
    }

    [Fact]
    public async Task UnlinkAsync_AlreadyUnlinked_ChangesNothing()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await AddLinkedTorrentAsync(context, "hash1", "m4b", 100, Path.Combine(_root, "book"));
        var cleaner = CreateCleaner(context);
        await cleaner.UnlinkAsync("hash1", []);

        var again = await cleaner.UnlinkAsync("hash1", []);

        Assert.False(again.Succeeded);
        Assert.Single(await context.Events.ToListAsync());
    }

    [Fact]
    public async Task UnlinkAsync_MetadataOnlyRecord_IsRefused()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await OrganizerTestSupport.SeedTorrentAsync(context, "mam:42", 42);

        var result = await CreateCleaner(context).UnlinkAsync("mam:42", []);

        Assert.False(result.Succeeded);
        Assert.Null((await context.Torrents.SingleAsync()).UnlinkedAt);
    }

    [Theory]
    [InlineData("SeedingUnsatisfied", true, true)]
    [InlineData("PastThePeriod", true, true)]
    [InlineData("Satisfied", true, false)]
    [InlineData(null, true, false)]
    [InlineData("SeedingUnsatisfied", false, false)]
    public async Task RunAsync_OnCleaned_IsHeldBackWhileTheRetiredCopyLooksUnsatisfied(string? seedingState, bool warnBeforeRemoval, bool held)
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await AddLinkedTorrentAsync(context, "keeper", "m4b", 100, Path.Combine(_root, "keeper"));
        var loser = await AddLinkedTorrentAsync(context, "loser", "mp3", 100, Path.Combine(_root, "loser"));
        (loser.SeedingState, loser.SeedingSeconds) = (seedingState, 36000);
        await context.SaveChangesAsync();
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [new QBittorrentTorrent { Hash = "loser", Name = "loser", SavePath = "/downloads", State = "stalledUP", Progress = 1 }],
            new Dictionary<string, List<QBittorrentFile>>());
        var connection = new QBittorrentConnection { OnCleaned = new QBittorrentCategoryAndTags { Category = "cleaned" } };
        var cleaner = new Cleaner(
            context, new EventStore(context), Formats, [new Library { LibraryDir = LibraryDir }],
            seedingHold: warnBeforeRemoval ? new SeedingHold(new SeedingRequirement(72, 30)) : null);

        await cleaner.RunAsync([(connection, client)]);

        var retired = await context.Torrents.AsNoTracking().SingleAsync(t => t.Id == "loser");
        Assert.Equal("keeper", retired.ReplacedWithTorrentId);
        Assert.Equal(held, retired.OnCleanedHeld);
    }
}
