using Fetchshelf.Clients.Mam;
using Fetchshelf.Clients.QBittorrent;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Tests;

public sealed class LinkRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-link-runner-tests-").FullName;

    private string DbPath => Path.Combine(_root, "test.db");
    private string DownloadsDir => Path.Combine(_root, "downloads");
    private string LibraryDir => Path.Combine(_root, "library");

    private static readonly FormatPreferenceLists Formats = new()
    {
        AudioTypes = ["m4b", "m4a", "mp3"],
        EbookTypes = ["epub", "pdf"],
        MusicTypes = ["flac", "mp3", "pdf"],
        RadioTypes = ["mp3"],
    };

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void WriteSourceFile(string relativePath, string content = "data")
    {
        var fullPath = Path.Combine(DownloadsDir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    // The lookups here answer at once, so the pause between batches would only make tests that link hundreds slow.
    private LinkRunner CreateRunner(FetchshelfDbContext context, IMetadataLookup lookup, IReadOnlyList<Library> libraries) =>
        new(context, new EventStore(context), lookup, libraries, Formats, new LinkRunnerOptions(ExcludeNarratorInLibraryDir: false, BatchYield: TimeSpan.Zero));

    private static Library CreateLibrary(string libraryDir, string category = "audiobooks") => new()
    {
        LibraryDir = libraryDir,
        Category = category,
        Method = LibraryLinkMethod.Hardlink,
    };

    private static Library CreateLibraryByDownloadDir(string libraryDir, string downloadDir) => new()
    {
        LibraryDir = libraryDir,
        DownloadDir = downloadDir,
        Method = LibraryLinkMethod.Hardlink,
    };

    private static QBittorrentTorrent FinishedTorrent(string hash, string savePath, string category = "audiobooks") => new()
    {
        Hash = hash,
        Name = "Some Torrent",
        SavePath = savePath,
        Category = category,
        State = "uploading",
        Progress = 1.0,
    };

    [Fact]
    public async Task RunAsync_UntrackedTorrentWithMetadataFound_LinksAndCreatesTorrentAndEvent()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var lookup = new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata());
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var runner = CreateRunner(context, lookup, libraries);
        var connection = new QBittorrentConnection();
        var torrent = FinishedTorrent("hash1", DownloadsDir);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [torrent], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        await runner.RunAsync(connection, client);

        var saved = await context.Torrents.SingleAsync();
        Assert.Equal("hash1", saved.Id);
        Assert.NotNull(saved.LibraryPath);
        Assert.True(File.Exists(Path.Combine(saved.LibraryPath!, "book.m4b")));
        Assert.True(File.Exists(Path.Combine(saved.LibraryPath!, "metadata.json")));
        var events = await context.Events.ToListAsync();
        Assert.Single(events);
        Assert.Equal(EventKind.Linked, events[0].Kind);
    }

    [Fact]
    public async Task RunAsync_CancelledPartWayThrough_KeepsWhatItLinkedAndRecordsNoErrorForTheRest()
    {
        WriteSourceFile("first/book.m4b");
        WriteSourceFile("second/book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        using var cancellation = new CancellationTokenSource();
        var lookup = new CancellingLookup(OrganizerTestSupport.BuildMetadata(), cancelOnLookup: 2, cancellation);
        var runner = CreateRunner(context, lookup, [CreateLibrary(LibraryDir)]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", Path.Combine(DownloadsDir, "first")), FinishedTorrent("hash2", Path.Combine(DownloadsDir, "second"))],
            new Dictionary<string, List<QBittorrentFile>>
            {
                ["hash1"] = [new() { Name = "book.m4b", Size = 4 }],
                ["hash2"] = [new() { Name = "book.m4b", Size = 4 }],
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(new QBittorrentConnection(), client, cancellation.Token));

        context.ChangeTracker.Clear();
        var linked = await context.Torrents.SingleAsync();
        Assert.Equal("hash1", linked.Id);
        Assert.NotNull(linked.LibraryPath);
        Assert.Equal(EventKind.Linked, (await context.Events.SingleAsync()).Kind);
        Assert.Empty(context.ErroredTorrents);
    }

    /// <summary>Finds the metadata, and on the given lookup cancels the run too, as the Cancel button would.</summary>
    private sealed class CancellingLookup(TorrentMetadata metadata, int cancelOnLookup, CancellationTokenSource cancellation) : IMetadataLookup
    {
        private int _lookups;

        public Task<TorrentMetadata?> TryLookupByInfoHashAsync(string infoHash, CancellationToken cancellationToken = default)
        {
            if (++_lookups == cancelOnLookup)
            {
                cancellation.Cancel();
            }

            return Task.FromResult<TorrentMetadata?>(metadata);
        }
    }

    [Fact]
    public async Task RunAsync_SameFileNameInTwoSubFolders_LinksAndRecordsBoth()
    {
        WriteSourceFile("Book/Part 1/01.mp3", "part one");
        WriteSourceFile("Book/Part 2/01.mp3", "part two, longer");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), [CreateLibrary(LibraryDir)]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)],
            new Dictionary<string, List<QBittorrentFile>>
            {
                ["hash1"] = [new() { Name = "Book/Part 1/01.mp3", Size = 8 }, new() { Name = "Book/Part 2/01.mp3", Size = 16 }],
            });

        await runner.RunAsync(new QBittorrentConnection(), client);

        var saved = await context.Torrents.SingleAsync();
        Assert.Equal("part one", File.ReadAllText(Path.Combine(saved.LibraryPath!, "Part 1 - 01.mp3")));
        Assert.Equal("part two, longer", File.ReadAllText(Path.Combine(saved.LibraryPath!, "Part 2 - 01.mp3")));
        var recorded = System.Text.Json.JsonSerializer.Deserialize<List<LinkedFileRecord>>(saved.LinkedFilesJson!)!;
        Assert.Equal(["Part 1 - 01.mp3", "Part 2 - 01.mp3"], recorded.Select(f => f.RelativePath));
    }

    [Fact]
    public async Task RunAsync_DifferentFileOfTheSameNameAlreadyInTheFolder_LinksUnderTheNextFreeNameAndRecordsIt()
    {
        WriteSourceFile("book.m4b", "the second upload, a different file");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), [CreateLibrary(LibraryDir)]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash2", DownloadsDir)],
            new Dictionary<string, List<QBittorrentFile>> { ["hash2"] = [new() { Name = "book.m4b", Size = 36 }] });
        var folder = FolderNameComputer.Compute(LibraryDir, OrganizerTestSupport.BuildMetadata(), false, Directory.Exists);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "book.m4b"), "the first upload");

        await runner.RunAsync(new QBittorrentConnection(), client);

        var saved = await context.Torrents.SingleAsync();
        Assert.Equal("the first upload", File.ReadAllText(Path.Combine(folder, "book.m4b")));
        Assert.Equal("the second upload, a different file", File.ReadAllText(Path.Combine(folder, "book (2).m4b")));
        Assert.Equal("book (2).m4b", System.Text.Json.JsonSerializer.Deserialize<List<LinkedFileRecord>>(saved.LinkedFilesJson!)!.Single().RelativePath);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task RunAsync_WritesTheMetadataFilesTheLibraryAsksFor(bool json, bool opf)
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var library = CreateLibrary(LibraryDir);
        library.MetadataJson = json;
        library.MetadataOpf = opf;
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), [library]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        await runner.RunAsync(new QBittorrentConnection(), client);

        var folder = (await context.Torrents.SingleAsync()).LibraryPath!;
        Assert.True(File.Exists(Path.Combine(folder, "book.m4b")));
        Assert.Equal(json, File.Exists(Path.Combine(folder, "metadata.json")));
        Assert.Equal(opf, File.Exists(Path.Combine(folder, "metadata.opf")));
    }

    [Fact]
    public async Task RunAsync_AuthorlessMetadata_RecordsLinkerErrorAndDoesNotLink()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var lookup = new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata(authors: []));
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var runner = CreateRunner(context, lookup, libraries);
        var connection = new QBittorrentConnection();
        var torrent = FinishedTorrent("hash1", DownloadsDir);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [torrent], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        await runner.RunAsync(connection, client);

        Assert.Empty(context.Torrents);
        var error = await context.ErroredTorrents.SingleAsync();
        Assert.Equal(ErrorStage.Linker, error.Stage);
        Assert.Equal("hash1", error.Key);
        Assert.Equal("Torrent has no author; cannot be linked.", error.ErrorText);
        Assert.NotNull(error.DisplayMetadataJson);
        Assert.Equal(
            OrganizerTestSupport.BuildMetadata(authors: []).Title,
            TorrentMetadataSerializer.Deserialize(error.DisplayMetadataJson).Title);
    }

    [Fact]
    public async Task RunAsync_MusicologyTorrentWithFlacAndPdf_LinksBothUsingMusicTypes()
    {
        WriteSourceFile("album/01.flac");
        WriteSourceFile("album/02.flac");
        WriteSourceFile("album/booklet.pdf");
        WriteSourceFile("album/cover.jpg");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var metadata = OrganizerTestSupport.BuildMetadata() with { MediaType = MediaType.Musicology, LegacyCategory = LegacyCategory.MusicologyMusicCompleteEditions };
        var runner = CreateRunner(context, new FakeMetadataLookup(metadata), [CreateLibrary(LibraryDir, category: "music")]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir, category: "music")],
            new Dictionary<string, List<QBittorrentFile>>
            {
                ["hash1"] =
                [
                    new() { Name = "album/01.flac", Size = 4 },
                    new() { Name = "album/02.flac", Size = 4 },
                    new() { Name = "album/booklet.pdf", Size = 4 },
                    new() { Name = "album/cover.jpg", Size = 4 },
                ],
            });

        await runner.RunAsync(new QBittorrentConnection(), client);

        Assert.Empty(context.ErroredTorrents);
        var saved = await context.Torrents.SingleAsync();
        Assert.Equal("flac", saved.ChosenAudioExtension);
        Assert.Equal("pdf", saved.ChosenEbookExtension);
        Assert.True(File.Exists(Path.Combine(saved.LibraryPath!, "01.flac")));
        Assert.True(File.Exists(Path.Combine(saved.LibraryPath!, "booklet.pdf")));
        Assert.False(File.Exists(Path.Combine(saved.LibraryPath!, "cover.jpg")));
    }

    [Fact]
    public async Task RunAsync_AudiobookWithOnlyFlac_IsNotLinkedBecauseFlacIsOnlyAMusicType()
    {
        WriteSourceFile("book.flac");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), [CreateLibrary(LibraryDir)]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.flac", Size = 4 }] });

        await runner.RunAsync(new QBittorrentConnection(), client);

        Assert.Empty(context.Torrents);
        Assert.Equal(ErrorStage.Linker, (await context.ErroredTorrents.SingleAsync()).Stage);
    }

    [Fact]
    public async Task RunAsync_SameTorrentFailsOnEveryRun_KeepsOneErrorRowNamedAfterTheTorrent()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata(authors: [])), [CreateLibrary(LibraryDir)]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        await runner.RunAsync(new QBittorrentConnection(), client);
        var firstOccurredAt = (await context.ErroredTorrents.SingleAsync()).OccurredAt;
        await runner.RunAsync(new QBittorrentConnection(), client);
        await runner.RunAsync(new QBittorrentConnection(), client);

        var error = await context.ErroredTorrents.SingleAsync();
        Assert.Equal("Some Torrent", error.Title);
        Assert.True(error.OccurredAt >= firstOccurredAt);
    }

    [Fact]
    public async Task RunAsync_TorrentLinksAfterAnEarlierFailure_ClearsItsError()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        await CreateRunner(context, new FakeMetadataLookup(result: null), libraries).RunAsync(new QBittorrentConnection(), client);
        var error = await context.ErroredTorrents.SingleAsync();
        error.OccurredAt -= LinkRunner.NotOnMamRetryAfter; // a day later, it is looked up again
        await context.SaveChangesAsync();

        await CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries).RunAsync(new QBittorrentConnection(), client);

        Assert.Empty(context.ErroredTorrents);
        Assert.NotNull((await context.Torrents.SingleAsync()).LibraryPath);
    }

    [Fact]
    public async Task RunAsync_LookupThrowsForOneTorrent_RecordsErrorAndStillLinksTheRest()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var lookup = new ThrowingForHashLookup("bad-hash", OrganizerTestSupport.BuildMetadata());
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var runner = CreateRunner(context, lookup, libraries);
        var connection = new QBittorrentConnection();
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("bad-hash", DownloadsDir), FinishedTorrent("good-hash", DownloadsDir)],
            new Dictionary<string, List<QBittorrentFile>>
            {
                ["bad-hash"] = [new() { Name = "book.m4b", Size = 4 }],
                ["good-hash"] = [new() { Name = "book.m4b", Size = 4 }],
            });

        var summary = await runner.RunAsync(connection, client);

        var error = await context.ErroredTorrents.SingleAsync();
        Assert.Equal(ErrorStage.Linker, error.Stage);
        Assert.Equal("bad-hash", error.Key);
        Assert.Contains("genre category", error.ErrorText);
        var linked = await context.Torrents.SingleAsync();
        Assert.Equal("good-hash", linked.Id);
        Assert.Equal(new LinkRunSummary(Linked: 1, Failed: 1), summary);
    }

    [Fact]
    public async Task RunAsync_AlreadyLinkedTorrent_CountsAsNeitherLinkedNorFailed()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), [CreateLibrary(LibraryDir)]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)],
            new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        await runner.RunAsync(new QBittorrentConnection(), client);

        var secondRun = await runner.RunAsync(new QBittorrentConnection(), client);

        Assert.Equal(new LinkRunSummary(Linked: 0, Failed: 0), secondRun);
    }

    private sealed class ThrowingForHashLookup(string badHash, TorrentMetadata result) : IMetadataLookup
    {
        public Task<TorrentMetadata?> TryLookupByInfoHashAsync(string infoHash, CancellationToken cancellationToken = default) =>
            infoHash == badHash
                ? throw new UnrecognizedReferenceDataException("genre category", 63)
                : Task.FromResult<TorrentMetadata?>(result);
    }

    [Fact]
    public async Task RunAsync_UntrackedTorrentMatchingNoLibrary_IsIgnoredWithoutMetadataLookup()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var lookup = new CountingLookup();
        var libraries = new List<Library> { CreateLibrary(LibraryDir, category: "audiobooks") };
        var runner = CreateRunner(context, lookup, libraries);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("other-hash", DownloadsDir, category: "movies")], new Dictionary<string, List<QBittorrentFile>>());

        await runner.RunAsync(new QBittorrentConnection(), client);

        Assert.Equal(0, lookup.Calls);
        Assert.Empty(context.Torrents);
        Assert.Empty(context.ErroredTorrents);
    }

    private static async Task SeedNotOnMamErrorAsync(FetchshelfDbContext context, string hash, TimeSpan ago)
    {
        context.ErroredTorrents.Add(new ErroredTorrentEntity
        {
            Stage = ErrorStage.Linker,
            Key = hash,
            Title = "Some Torrent",
            ErrorText = LinkRunner.NotOnMamError,
            OccurredAt = DateTimeOffset.UtcNow - ago,
        });
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task RunAsync_NotOnMamLessThanADayAgo_IsNotLookedUpAgain()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedNotOnMamErrorAsync(context, "hash1", TimeSpan.FromHours(23));
        var lookup = new CountingLookup();
        var runner = CreateRunner(context, lookup, [CreateLibrary(LibraryDir)]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>>());

        var summary = await runner.RunAsync(new QBittorrentConnection(), client);

        Assert.Equal(0, lookup.Calls);
        Assert.Equal(new LinkRunSummary(Linked: 0, Failed: 0, WaitingForMam: 1), summary);
        Assert.Single(context.ErroredTorrents);
    }

    [Fact]
    public async Task RunAsync_NotOnMamMoreThanADayAgo_IsLookedUpAgain()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await SeedNotOnMamErrorAsync(context, "hash1", TimeSpan.FromHours(25));
        var lookup = new CountingLookup();
        var runner = CreateRunner(context, lookup, [CreateLibrary(LibraryDir)]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>>());

        var summary = await runner.RunAsync(new QBittorrentConnection(), client);

        Assert.Equal(1, lookup.Calls);
        Assert.Equal(1, summary.Failed);
        var error = await context.ErroredTorrents.AsNoTracking().SingleAsync();
        Assert.True(DateTimeOffset.UtcNow - error.OccurredAt < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task RunAsync_OtherLinkerErrorLessThanADayAgo_IsStillTriedEveryRun()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        context.ErroredTorrents.Add(new ErroredTorrentEntity
        {
            Stage = ErrorStage.Linker,
            Key = "hash1",
            ErrorText = "MAM did not answer.",
            OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-10),
        });
        await context.SaveChangesAsync();
        var lookup = new CountingLookup();
        var runner = CreateRunner(context, lookup, [CreateLibrary(LibraryDir)]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>>());

        await runner.RunAsync(new QBittorrentConnection(), client);

        Assert.Equal(1, lookup.Calls);
    }

    [Fact]
    public async Task RunAsync_MoreUnknownTorrentsThanTheLookupLimit_LooksUpTheRestInTheNextRun()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var torrents = Enumerable.Range(0, LinkRunner.MaxLookupsPerRun + 5)
            .Select(i => FinishedTorrent($"unknown{i:D3}", DownloadsDir))
            .ToList();
        var client = OrganizerTestSupport.CreateQBittorrentClient(torrents, new Dictionary<string, List<QBittorrentFile>>());
        var lookup = new CountingLookup();

        var first = await CreateRunner(context, lookup, [CreateLibrary(LibraryDir)]).RunAsync(new QBittorrentConnection(), client);
        Assert.Equal(LinkRunner.MaxLookupsPerRun, lookup.Calls);
        Assert.Equal(5, first.WaitingForLookup);

        var second = await CreateRunner(context, lookup, [CreateLibrary(LibraryDir)]).RunAsync(new QBittorrentConnection(), client);
        Assert.Equal(LinkRunner.MaxLookupsPerRun + 5, lookup.Calls);
        // The counting lookup finds nothing, so the 200 from the first run now wait a day, and nothing waits for a lookup.
        Assert.Equal((0, LinkRunner.MaxLookupsPerRun, 0), (second.WaitingForLookup, second.WaitingForMam, second.Linked));
    }

    private sealed class CountingLookup : IMetadataLookup
    {
        public int Calls { get; private set; }

        public Task<TorrentMetadata?> TryLookupByInfoHashAsync(string infoHash, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<TorrentMetadata?>(null);
        }
    }

    [Fact]
    public async Task RunAsync_MetadataNotFound_RecordsLinkerError()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var lookup = new FakeMetadataLookup(result: null);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var runner = CreateRunner(context, lookup, libraries);
        var connection = new QBittorrentConnection();
        var torrent = FinishedTorrent("hash1", DownloadsDir);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [torrent], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        await runner.RunAsync(connection, client);

        Assert.Empty(context.Torrents);
        var error = await context.ErroredTorrents.SingleAsync();
        Assert.Equal(ErrorStage.Linker, error.Stage);
    }

    [Fact]
    public async Task RunAsync_AlreadyLinkedTorrent_SyncsCategoryAndFlagsMismatchOnMetadataChange()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var metadata = OrganizerTestSupport.BuildMetadata(title: "Old Title");
        // Matched by download_dir rather than category, so changing the reported category afterward
        // does not itself affect library matching - isolating the "category synced" assertion from
        // the "folder-affecting metadata change is flagged" assertion.
        var libraries = new List<Library> { CreateLibraryByDownloadDir(LibraryDir, DownloadsDir) };

        var firstLookup = new FakeMetadataLookup(metadata);
        var firstRunner = CreateRunner(context, firstLookup, libraries);
        var torrent = FinishedTorrent("hash1", DownloadsDir, category: "audiobooks");
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [torrent], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        await firstRunner.RunAsync(new QBittorrentConnection(), client);

        // Change the stored metadata (simulating a prior refresh) so the expected folder now differs,
        // then run again with an updated qBittorrent category to confirm sync + mismatch detection.
        var tracked = await context.Torrents.SingleAsync();
        tracked.MetadataJson = TorrentMetadataSerializer.Serialize(metadata with { Title = "New Title" });
        await context.SaveChangesAsync();

        var secondRunner = CreateRunner(context, new FakeMetadataLookup(), libraries);
        var changedCategoryTorrent = FinishedTorrent("hash1", DownloadsDir, category: "new-category");
        var secondClient = OrganizerTestSupport.CreateQBittorrentClient(
            [changedCategoryTorrent], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        await secondRunner.RunAsync(new QBittorrentConnection(), secondClient);

        var updated = await context.Torrents.SingleAsync();
        Assert.Equal("new-category", updated.QBittorrentCategory);
        Assert.Equal(nameof(LibraryMismatchState.NewPath), updated.LibraryMismatchState);
    }

    [Fact]
    public async Task RunAsync_ExcludeNarrator_LinkedBookIsNotToldToMoveIntoTheNarratorFolder()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var options = new LinkRunnerOptions(ExcludeNarratorInLibraryDir: true);
        var metadata = OrganizerTestSupport.BuildMetadata() with { Narrators = ["Michael Kramer"] };
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        await new LinkRunner(context, new EventStore(context), new FakeMetadataLookup(metadata), [CreateLibrary(LibraryDir)], Formats, options)
            .RunAsync(new QBittorrentConnection(), client);
        Assert.Equal(Path.Combine(LibraryDir, "Brandon Sanderson", "The Way of Kings"), (await context.Torrents.SingleAsync()).LibraryPath);

        await new LinkRunner(context, new EventStore(context), new FakeMetadataLookup(), [CreateLibrary(LibraryDir)], Formats, options)
            .RunAsync(new QBittorrentConnection(), client);

        Assert.Null((await context.Torrents.SingleAsync()).LibraryMismatchState);
    }

    [Fact]
    public async Task RunAsync_WaitsForTheLibraryWriteGate_BeforePlacingATorrentsFiles()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var gate = new LibraryWriteGate();
        var runner = new LinkRunner(
            context, new EventStore(context), new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), [CreateLibrary(LibraryDir)], Formats,
            new LinkRunnerOptions(ExcludeNarratorInLibraryDir: false), writeGate: gate);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        var held = await gate.AcquireAsync();

        var run = runner.RunAsync(new QBittorrentConnection(), client);
        await Task.Delay(300);
        Assert.False(run.IsCompleted);
        Assert.False(Directory.Exists(LibraryDir));

        held.Dispose();
        var summary = await run;
        Assert.Equal(1, summary.Linked);
        Assert.NotNull(gate.TryAcquire());
    }

    [Fact]
    public async Task RunAsync_PortableLibrary_LinksIntoThePortableFolder()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var library = CreateLibrary(LibraryDir);
        library.FolderNames = FileNameRules.Portable;
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata(title: "Dune: Part One?")), [library]);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        await runner.RunAsync(new QBittorrentConnection(), client);

        var saved = await context.Torrents.SingleAsync();
        Assert.Equal(Path.Combine(LibraryDir, "Brandon Sanderson", "Dune - Part One"), saved.LibraryPath);
        Assert.True(File.Exists(Path.Combine(saved.LibraryPath!, "book.m4b")));
    }

    [Fact]
    public async Task RunAsync_FolderSettingChanged_FlagsTheLinkedBookDifferentFolder()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var lookup = new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata(title: "Dune: Part One"));
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        await CreateRunner(context, lookup, [CreateLibrary(LibraryDir)]).RunAsync(new QBittorrentConnection(), client);
        Assert.Null((await context.Torrents.SingleAsync()).LibraryMismatchState);

        var portable = CreateLibrary(LibraryDir);
        portable.FolderNames = FileNameRules.Portable;
        await CreateRunner(context, new FakeMetadataLookup(), [portable]).RunAsync(new QBittorrentConnection(), client);
        Assert.Equal(nameof(LibraryMismatchState.NewPath), (await context.Torrents.SingleAsync()).LibraryMismatchState);

        var templated = CreateLibrary(LibraryDir);
        templated.TemplateLayout = FolderLayout.Parse("{title}");
        await CreateRunner(context, new FakeMetadataLookup(), [templated]).RunAsync(new QBittorrentConnection(), client);
        Assert.Equal(nameof(LibraryMismatchState.NewPath), (await context.Torrents.SingleAsync()).LibraryMismatchState);
    }

    [Fact]
    public async Task RefreshAsync_FieldChanged_RecordsUpdatedEventWithDiff()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var originalMetadata = OrganizerTestSupport.BuildMetadata(title: "Original Title");
        var runner = CreateRunner(context, new FakeMetadataLookup(originalMetadata), libraries);
        var torrent = FinishedTorrent("hash1", DownloadsDir);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [torrent], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        await runner.RunAsync(new QBittorrentConnection(), client);

        context.BookLookups.Add(new BookLookupEntity { TorrentId = "hash1", Source = "Hardcover", CheckedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync();
        var refreshLookup = new FakeMetadataLookup(originalMetadata with { Title = "Refreshed Title" });
        var refreshRunner = CreateRunner(context, refreshLookup, libraries);

        var outcome = await refreshRunner.RefreshAsync("hash1");

        Assert.Equal(RefreshOutcome.Changed, outcome);
        var updatedEvent = await context.Events.SingleAsync(e => e.Kind == EventKind.Updated);
        Assert.Contains("Refreshed Title", updatedEvent.FieldChangesJson);
        // Looked up again with the new title.
        Assert.Empty(context.BookLookups);
    }

    [Theory]
    [InlineData("missing", RelinkBlocker.NotInQBittorrent, null)]
    [InlineData("downloading", RelinkBlocker.NotFinished, "audiobooks")]
    [InlineData("missing-files", RelinkBlocker.MissingFiles, "DOWNLOADS")]
    [InlineData("other-category", RelinkBlocker.NoLibraryAccepts, "books-elsewhere")]
    [InlineData("no-author", RelinkBlocker.NoAuthor, "audiobooks")]
    [InlineData("fine", RelinkBlocker.None, "audiobooks")]
    public async Task RelinkBlockerAsync_SaysWhatWouldStopRelink_WithTheCategory(string kind, RelinkBlocker expected, string? category)
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var torrent = await OrganizerTestSupport.SeedTorrentAsync(context, "hash1", 1);
        if (kind == "no-author")
        {
            torrent.MetadataJson = TorrentMetadataSerializer.Serialize(OrganizerTestSupport.BuildMetadata() with { Authors = [] });
            await context.SaveChangesAsync();
        }

        var inClient = kind switch
        {
            "missing" => [],
            "downloading" => [FinishedTorrent("hash1", DownloadsDir) with { State = "downloading", Progress = 0.5 }],
            "missing-files" => [FinishedTorrent("hash1", DownloadsDir) with { State = "missingFiles", Progress = 0 }],
            "other-category" => [FinishedTorrent("hash1", DownloadsDir, category: "books-elsewhere")],
            _ => new List<QBittorrentTorrent> { FinishedTorrent("hash1", DownloadsDir) },
        };
        var client = OrganizerTestSupport.CreateQBittorrentClient(inClient, new Dictionary<string, List<QBittorrentFile>>());
        var runner = CreateRunner(context, new FakeMetadataLookup(), [CreateLibrary(LibraryDir)]);

        var (blocker, foundCategory) = await runner.RelinkBlockerAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.Equal((expected, category == "DOWNLOADS" ? DownloadsDir : category), (blocker, foundCategory));
    }

    [Fact]
    public async Task RelinkAsync_FilesMissingInQBittorrent_SaysSo_AndWhereItLooks()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        await OrganizerTestSupport.SeedTorrentAsync(context, "hash1", 1);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", "/data/seeds") with { State = "missingFiles", Progress = 0 }], new Dictionary<string, List<QBittorrentFile>>());

        var result = await CreateRunner(context, new FakeMetadataLookup(), libraries).RelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.False(result.Succeeded);
        Assert.Equal(
            "Not relinked: qBittorrent can't find its files in /data/seeds (Missing files): move them back there, or use Set location in qBittorrent, then Force recheck. Nothing was changed.",
            result.Message);
    }

    [Fact]
    public async Task RefreshAndRelink_LookAtTheCoverAgain()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir)], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        await runner.RunAsync(new QBittorrentConnection(), client);

        async Task<DateTimeOffset?> CoverCheckedAfter(Func<Task> action)
        {
            (await context.Torrents.SingleAsync()).CoverCheckedAt = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();
            await action();
            context.ChangeTracker.Clear();
            return (await context.Torrents.SingleAsync()).CoverCheckedAt;
        }

        Assert.Null(await CoverCheckedAfter(() => runner.RefreshAsync("hash1")));
        Assert.Null(await CoverCheckedAfter(() => runner.RelinkAsync("hash1", [(new QBittorrentConnection(), client)])));
    }

    [Fact]
    public async Task RefreshAndRelinkAsync_FolderChanged_MovesTheBookToTheNewFolder()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var originalMetadata = OrganizerTestSupport.BuildMetadata(title: "Original Title");
        var runner = CreateRunner(context, new FakeMetadataLookup(originalMetadata), libraries);
        var torrent = FinishedTorrent("hash1", DownloadsDir);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [torrent], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        await runner.RunAsync(new QBittorrentConnection(), client);
        var oldPath = (await context.Torrents.SingleAsync()).LibraryPath!;

        var refreshLookup = new FakeMetadataLookup(originalMetadata with { Title = "Brand New Title" });
        var refreshRunner = CreateRunner(context, refreshLookup, libraries);
        var result = await refreshRunner.RefreshAndRelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.True(result.Succeeded);
        var updated = await context.Torrents.SingleAsync();
        Assert.NotEqual(oldPath, updated.LibraryPath);
        Assert.False(Directory.Exists(oldPath));
        Assert.True(File.Exists(Path.Combine(updated.LibraryPath!, "book.m4b")));
    }

    [Fact]
    public async Task RelinkAsync_FolderChanged_CarriesTheCoverAndOtherImagesOver()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, oldPath) = await LinkOnceAsync(context, libraries);
        await File.WriteAllBytesAsync(Path.Combine(oldPath, "cover.jpg"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(oldPath, "folder.png"), [4, 5]);
        var stored = await context.Torrents.SingleAsync();
        stored.MetadataJson = TorrentMetadataSerializer.Serialize(OrganizerTestSupport.BuildMetadata(title: "Stored Title"));
        await context.SaveChangesAsync();

        var result = await CreateRunner(context, new FakeMetadataLookup(null), libraries)
            .RelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.True(result.Succeeded, result.Message);
        var newPath = (await context.Torrents.SingleAsync()).LibraryPath!;
        Assert.NotEqual(oldPath, newPath);
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(Path.Combine(newPath, "cover.jpg")));
        Assert.Equal([4, 5], await File.ReadAllBytesAsync(Path.Combine(newPath, "folder.png")));
        Assert.False(Directory.Exists(oldPath)); // no image left behind to keep it
    }

    [Fact]
    public async Task RelinkAsync_SameFolder_KeepsTheCover()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, path) = await LinkOnceAsync(context, libraries);
        await File.WriteAllBytesAsync(Path.Combine(path, "cover.webp"), [7]);

        var result = await CreateRunner(context, new FakeMetadataLookup(null), libraries)
            .RelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(path, (await context.Torrents.SingleAsync()).LibraryPath);
        Assert.Equal([7], await File.ReadAllBytesAsync(Path.Combine(path, "cover.webp")));
    }

    [Fact]
    public async Task RelinkAsync_FolderSharedWithAnotherBook_LeavesItsImagesThere()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, oldPath) = await LinkOnceAsync(context, libraries);
        await File.WriteAllBytesAsync(Path.Combine(oldPath, "cover.jpg"), [1]);
        var stored = await context.Torrents.SingleAsync();
        context.Torrents.Add(new TorrentEntity
        {
            Id = "other",
            MamId = 2,
            NormalizedTitleKey = stored.NormalizedTitleKey,
            Title = "Other format",
            MetadataJson = stored.MetadataJson,
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = oldPath,
        });
        stored.MetadataJson = TorrentMetadataSerializer.Serialize(OrganizerTestSupport.BuildMetadata(title: "Stored Title"));
        await context.SaveChangesAsync();

        var result = await CreateRunner(context, new FakeMetadataLookup(null), libraries)
            .RelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.True(result.Succeeded, result.Message);
        var newPath = (await context.Torrents.SingleAsync(t => t.Id == "hash1")).LibraryPath!;
        Assert.True(File.Exists(Path.Combine(oldPath, "cover.jpg")));
        Assert.False(File.Exists(Path.Combine(newPath, "cover.jpg")));
    }

    /// <summary>Links "hash1" (book.m4b) once and returns its qBittorrent client and library folder.</summary>
    private async Task<(QBittorrentClient Client, string LibraryPath)> LinkOnceAsync(
        FetchshelfDbContext context, IReadOnlyList<Library> libraries, string category = "audiobooks")
    {
        WriteSourceFile("book.m4b");
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir, category)],
            new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });
        await CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries)
            .RunAsync(new QBittorrentConnection(), client);
        return (client, (await context.Torrents.SingleAsync()).LibraryPath!);
    }

    [Fact]
    public async Task RefreshAndRelinkAsync_FolderDeletedByHand_LinksTheBookAgain()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, libraryPath) = await LinkOnceAsync(context, libraries);
        Directory.Delete(libraryPath, recursive: true);

        var result = await CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries)
            .RefreshAndRelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.True(result.Succeeded, result.Message);
        Assert.StartsWith("Hardlinked Some Torrent into ", result.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(libraryPath, "book.m4b")));
        Assert.True(File.Exists(Path.Combine(libraryPath, "metadata.json")));
    }

    [Fact]
    public async Task RefreshAndRelinkAsync_CategoryNowPointsToAnotherLibrary_MovesTheBookThere()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var otherLibraryDir = Path.Combine(_root, "other-library");
        var libraries = new List<Library> { CreateLibrary(LibraryDir), CreateLibrary(otherLibraryDir, category: "other") };
        var (_, oldPath) = await LinkOnceAsync(context, libraries);
        var recategorized = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir, category: "other")],
            new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        var result = await CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries)
            .RefreshAndRelinkAsync("hash1", [(new QBittorrentConnection(), recategorized)]);

        Assert.True(result.Succeeded, result.Message);
        var updated = await context.Torrents.SingleAsync();
        Assert.StartsWith(otherLibraryDir, updated.LibraryPath, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(updated.LibraryPath!, "book.m4b")));
        Assert.False(Directory.Exists(oldPath));
        Assert.Null(updated.LibraryMismatchState);
    }

    [Fact]
    public async Task SetManualMetadataAsync_RecordsWhatTheEditChangedAsAnUpdatedEventByHand()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await OrganizerTestSupport.SeedTorrentAsync(context, "hash1", 1);
        var stored = TorrentMetadataSerializer.Deserialize((await context.Torrents.SingleAsync()).MetadataJson);
        var runner = CreateRunner(context, new FakeMetadataLookup(null), []);

        await runner.SetManualMetadataAsync("hash1", stored with { Title = "Fixed Title", Series = [SeriesParser.ParseLine("Stormlight #1")] });
        await runner.SetManualMetadataAsync("hash1", TorrentMetadataSerializer.Deserialize((await context.Torrents.SingleAsync()).MetadataJson));

        var e = await context.Events.SingleAsync(); // the second save changed nothing, so it records nothing
        Assert.Equal((EventKind.Updated, (bool?)true, "hash1"), (e.Kind, e.EditedByHand, e.TorrentId));
        Assert.Equal(
            [new FieldChange("Title", "Book 1", "Fixed Title"), new FieldChange("Series", "", "Stormlight #1")],
            System.Text.Json.JsonSerializer.Deserialize<List<FieldChange>>(e.FieldChangesJson!));
    }

    [Fact]
    public async Task SetEditedPublishedYearAsync_KeepsTheYear_RecordingEachChangeByHand_AndLeavesMamsDetailsAsTheyWere()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        await OrganizerTestSupport.SeedTorrentAsync(context, "hash1", 1);
        var runner = CreateRunner(context, new FakeMetadataLookup(null), []);

        Assert.True(await runner.SetEditedPublishedYearAsync("hash1", 1937));
        Assert.True(await runner.SetEditedPublishedYearAsync("hash1", 1937)); // no change, no event
        Assert.True(await runner.SetEditedPublishedYearAsync("hash1", null));
        Assert.False(await runner.SetEditedPublishedYearAsync("unknown", 1937));

        var torrent = await context.Torrents.AsNoTracking().SingleAsync();
        Assert.Null(torrent.EditedPublishedYear);
        Assert.False(HandEdits.AreIn(TorrentMetadataSerializer.Deserialize(torrent.MetadataJson)));
        var changes = (await context.Events.AsNoTracking().OrderBy(e => e.Id).ToListAsync())
            .Select(e => (e.EditedByHand, System.Text.Json.JsonSerializer.Deserialize<List<FieldChange>>(e.FieldChangesJson!)!.Single()))
            .ToList();
        Assert.Equal(
            [((bool?)true, new FieldChange("FirstPublished", "", "1937")), ((bool?)true, new FieldChange("FirstPublished", "1937", ""))],
            changes);
    }

    [Fact]
    public async Task SetManualMetadataAsync_ATorrentWithoutARecord_IsComparedWithTheDetailsTheEditStartedFrom()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context, new FakeMetadataLookup(null), []);
        var fromMam = OrganizerTestSupport.BuildMetadata(title: "MAM Title", authors: []);

        await runner.SetManualMetadataAsync("hash1", fromMam with { Authors = ["Anne Writer"] }, fromMam);

        var e = await context.Events.SingleAsync();
        Assert.Equal([new FieldChange("Authors", "", "Anne Writer")], System.Text.Json.JsonSerializer.Deserialize<List<FieldChange>>(e.FieldChangesJson!));
    }

    [Fact]
    public async Task RefreshAndRelinkAsync_MetadataEditedByHand_LinksByTheEditedMetadata()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, oldPath) = await LinkOnceAsync(context, libraries);
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata(title: "MAM Title")), libraries);
        await runner.SetManualMetadataAsync("hash1", OrganizerTestSupport.BuildMetadata(title: "Fixed Title"));

        var result = await runner.RefreshAndRelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.True(result.Succeeded, result.Message);
        var updated = await context.Torrents.SingleAsync();
        Assert.EndsWith("Fixed Title", updated.LibraryPath, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(updated.LibraryPath!, "book.m4b")));
        Assert.False(Directory.Exists(oldPath));
        var stored = TorrentMetadataSerializer.Deserialize(updated.MetadataJson);
        Assert.Equal(("Fixed Title", MetadataSource.Manual), (stored.Title, stored.MetadataSource));
    }

    [Fact]
    public async Task RefreshAndRelinkAsync_NotInQBittorrent_ChangesNothing()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (_, libraryPath) = await LinkOnceAsync(context, libraries);
        var emptyClient = OrganizerTestSupport.CreateQBittorrentClient([], new Dictionary<string, List<QBittorrentFile>>());

        var result = await CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries)
            .RefreshAndRelinkAsync("hash1", [(new QBittorrentConnection(), emptyClient)]);

        Assert.False(result.Succeeded);
        Assert.Equal("Not relinked: It is not in qBittorrent, so there is nothing to link from. Nothing was changed.", result.Message);
        Assert.True(File.Exists(Path.Combine(libraryPath, "book.m4b")));
    }

    [Fact]
    public async Task RefreshAndRelinkAsync_SourceFilesMissing_LeavesTheLibraryAlone()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, libraryPath) = await LinkOnceAsync(context, libraries);
        File.Delete(Path.Combine(DownloadsDir, "book.m4b"));

        var result = await CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries)
            .RefreshAndRelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.False(result.Succeeded);
        Assert.Contains("1 of its files are not in", result.Message);
        Assert.True(File.Exists(Path.Combine(libraryPath, "book.m4b")));
    }

    [Fact]
    public async Task RelinkAsync_StoredTitleChanged_MovesTheBookWithoutAskingMam()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, oldPath) = await LinkOnceAsync(context, libraries);
        var stored = await context.Torrents.SingleAsync();
        stored.MetadataJson = TorrentMetadataSerializer.Serialize(OrganizerTestSupport.BuildMetadata(title: "Stored Title"));
        await context.SaveChangesAsync();

        var result = await CreateRunner(context, new FakeMetadataLookup(null), libraries)
            .RelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.True(result.Succeeded, result.Message);
        var updated = await context.Torrents.SingleAsync();
        Assert.EndsWith("Stored Title", updated.LibraryPath, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(updated.LibraryPath!, "book.m4b")));
        Assert.False(Directory.Exists(oldPath));
    }

    [Fact]
    public async Task RelinkAsync_ReplacedTorrent_IsLinkedAndNoLongerMarkedReplaced()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, libraryPath) = await LinkOnceAsync(context, libraries);
        var replaced = await context.Torrents.SingleAsync();
        LibraryFileRemover.Remove(libraryPath, [new("book.m4b", 4)], folderSharedWithAnotherTorrent: false);
        (replaced.LibraryPath, replaced.ReplacedWithTorrentId, replaced.ReplacedAt) = (null, "better", DateTimeOffset.UtcNow);
        await context.SaveChangesAsync();

        var result = await CreateRunner(context, new FakeMetadataLookup(null), libraries)
            .RelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.True(result.Succeeded, result.Message);
        var updated = await context.Torrents.SingleAsync();
        Assert.Equal(libraryPath, updated.LibraryPath);
        Assert.Null(updated.ReplacedWithTorrentId);
        Assert.True(File.Exists(Path.Combine(libraryPath, "book.m4b")));
    }

    [Fact]
    public async Task RunAsync_TorrentReplacedByTheCleaner_IsNotLinkedAgain()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, libraryPath) = await LinkOnceAsync(context, libraries);
        var replaced = await context.Torrents.SingleAsync();
        LibraryFileRemover.Remove(libraryPath, [new("book.m4b", 4)], folderSharedWithAnotherTorrent: false);
        (replaced.LibraryPath, replaced.LinkedFilesJson, replaced.ReplacedWithTorrentId) = (null, null, "better");
        await context.SaveChangesAsync();

        var summary = await CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries)
            .RunAsync(new QBittorrentConnection(), client);

        Assert.Equal(new LinkRunSummary(0, 0), summary);
        var after = await context.Torrents.SingleAsync();
        Assert.Null(after.LibraryPath);
        Assert.Equal("better", after.ReplacedWithTorrentId);
        Assert.False(Directory.Exists(libraryPath));
    }

    [Fact]
    public async Task RunAsync_UnlinkedTorrent_IsNotLinkedAgainUntilRelinked()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var (client, libraryPath) = await LinkOnceAsync(context, libraries);
        await new Cleaner(context, new EventStore(context), Formats, libraries).UnlinkAsync("hash1", []);
        var runner = CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries);

        await runner.RunAsync(new QBittorrentConnection(), client);
        var afterLinkRun = await context.Torrents.AsNoTracking().SingleAsync();
        var relinked = await runner.RelinkAsync("hash1", [(new QBittorrentConnection(), client)]);

        Assert.Null(afterLinkRun.LibraryPath);
        Assert.True(relinked.Succeeded, relinked.Message);
        var after = await context.Torrents.SingleAsync();
        Assert.Equal(libraryPath, after.LibraryPath);
        Assert.Null(after.UnlinkedAt);
    }

    [Fact]
    public async Task RunAsync_KnownTorrentNoLibraryAccepts_IsFlagged_UntilItsCategoryMatchesOne()
    {
        WriteSourceFile("book.m4b");
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var metadata = OrganizerTestSupport.BuildMetadata();
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash1",
            MamId = metadata.MamId,
            NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
            Title = metadata.Title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();
        var runner = CreateRunner(context, new FakeMetadataLookup(metadata), [CreateLibrary(LibraryDir)]);
        var files = new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] };

        await runner.RunAsync(new QBittorrentConnection(), OrganizerTestSupport.CreateQBittorrentClient([FinishedTorrent("hash1", DownloadsDir, "elsewhere")], files));
        var unclaimed = await context.Torrents.AsNoTracking().SingleAsync();
        await runner.RunAsync(new QBittorrentConnection(), OrganizerTestSupport.CreateQBittorrentClient([FinishedTorrent("hash1", DownloadsDir, "audiobooks")], files));
        var linked = await context.Torrents.AsNoTracking().SingleAsync();

        Assert.Null(unclaimed.LibraryPath);
        Assert.Equal(nameof(LibraryMismatchState.NoLibrary), unclaimed.LibraryMismatchState);
        Assert.Equal("elsewhere", unclaimed.QBittorrentCategory);
        Assert.NotNull(linked.LibraryPath);
        Assert.Null(linked.LibraryMismatchState);
    }

    [Fact]
    public async Task RunAsync_CategoryNowPointsToAnotherLibrary_KeepsTheLibraryItIsLinkedInto_AndFlagsTheMismatch()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var ebooksDir = Path.Combine(_root, "ebooks");
        var comicsDir = Path.Combine(_root, "comics");
        var ebooks = CreateLibrary(ebooksDir, "ebooks");
        ebooks.Name = "ebooks";
        var comics = CreateLibrary(comicsDir, "comics");
        comics.Name = "comics";
        var libraries = new List<Library> { ebooks, comics };
        var (_, libraryPath) = await LinkOnceAsync(context, libraries, category: "ebooks");
        // As an earlier version left it: the name of the library the category points to, not the one it is in.
        var stored = await context.Torrents.SingleAsync();
        stored.LinkerName = "comics";
        await context.SaveChangesAsync();
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [FinishedTorrent("hash1", DownloadsDir, "comics")],
            new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        await CreateRunner(context, new FakeMetadataLookup(OrganizerTestSupport.BuildMetadata()), libraries)
            .RunAsync(new QBittorrentConnection(), client);

        var after = await context.Torrents.AsNoTracking().SingleAsync();
        Assert.Equal(libraryPath, after.LibraryPath);
        Assert.Equal("ebooks", after.LinkerName);
        Assert.Equal("comics", after.QBittorrentCategory);
        Assert.Equal(nameof(LibraryMismatchState.NewLibraryDir), after.LibraryMismatchState);
    }

    [Fact]
    public async Task RunAsync_ManualSourceTorrent_MetadataUnchangedByPlainLinkRun()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var libraries = new List<Library> { CreateLibrary(LibraryDir) };
        var runner = CreateRunner(context, new FakeMetadataLookup(), libraries);
        var manualMetadata = OrganizerTestSupport.BuildMetadata(title: "Manual Title") with { MetadataSource = MetadataSource.Manual };
        await runner.SetManualMetadataAsync("hash1", manualMetadata);

        WriteSourceFile("book.m4b");
        var torrent = FinishedTorrent("hash1", DownloadsDir);
        var client = OrganizerTestSupport.CreateQBittorrentClient(
            [torrent], new Dictionary<string, List<QBittorrentFile>> { ["hash1"] = [new() { Name = "book.m4b", Size = 4 }] });

        // First run: links using the manual metadata (was tracked but not yet linked).
        await runner.RunAsync(new QBittorrentConnection(), client);
        var afterFirstRun = TorrentMetadataSerializer.Deserialize((await context.Torrents.SingleAsync()).MetadataJson);
        Assert.Equal(MetadataSource.Manual, afterFirstRun.MetadataSource);

        // Second run (already linked): must not overwrite the manual metadata.
        await runner.RunAsync(new QBittorrentConnection(), client);
        var afterSecondRun = TorrentMetadataSerializer.Deserialize((await context.Torrents.SingleAsync()).MetadataJson);
        Assert.Equal("Manual Title", afterSecondRun.Title);
        Assert.Equal(MetadataSource.Manual, afterSecondRun.MetadataSource);
    }

    /// <summary>Tracked torrents that only get their client status written: seeding before, stopped now.</summary>
    private async Task<List<QBittorrentTorrent>> SeedRetiredTorrentsAsync(FetchshelfDbContext context, int count)
    {
        var torrents = new List<QBittorrentTorrent>();
        for (var i = 0; i < count; i++)
        {
            var entity = await OrganizerTestSupport.SeedTorrentAsync(context, $"retired{i:D3}", mamId: 1000 + i);
            entity.ReplacedWithTorrentId = "keeper";
            entity.ClientStatus = "uploading";
            torrents.Add(FinishedTorrent(entity.Id, DownloadsDir) with { State = "stoppedUP" });
        }

        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return torrents;
    }

    [Fact]
    public async Task RunAsync_MoreTorrentsThanOneBatch_SavesEveryStatus()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var torrents = await SeedRetiredTorrentsAsync(context, 250);
        var runner = CreateRunner(context, new FakeMetadataLookup(), [CreateLibrary(LibraryDir)]);

        await runner.RunAsync(new QBittorrentConnection(), OrganizerTestSupport.CreateQBittorrentClient(torrents, new Dictionary<string, List<QBittorrentFile>>()));

        using var reader = OrganizerTestSupport.CreateContext(DbPath);
        Assert.Equal(250, await reader.Torrents.CountAsync(t => t.ClientStatus == "stoppedUP"));
    }

    [Fact]
    public async Task RunAsync_StoppedByMamRateLimit_KeepsTheStatusesWrittenBeforeIt()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var torrents = await SeedRetiredTorrentsAsync(context, 3);
        torrents.Add(FinishedTorrent("untracked", DownloadsDir));
        var runner = CreateRunner(context, new RateLimitedLookup(), [CreateLibrary(LibraryDir)]);

        await Assert.ThrowsAsync<MamRateLimitedException>(() =>
            runner.RunAsync(new QBittorrentConnection(), OrganizerTestSupport.CreateQBittorrentClient(torrents, new Dictionary<string, List<QBittorrentFile>>())));

        using var reader = OrganizerTestSupport.CreateContext(DbPath);
        Assert.Equal(3, await reader.Torrents.CountAsync(t => t.ClientStatus == "stoppedUP"));
    }

    [Fact]
    public async Task RunAsync_DuringAMamLookup_DoesNotHoldTheDatabaseWriteLock()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var torrents = await SeedRetiredTorrentsAsync(context, 3);
        torrents.Add(FinishedTorrent("untracked", DownloadsDir));
        var lookup = new WritingLookup($"Data Source={DbPath};Default Timeout=1");
        var runner = CreateRunner(context, lookup, [CreateLibrary(LibraryDir)]);

        await runner.RunAsync(new QBittorrentConnection(), OrganizerTestSupport.CreateQBittorrentClient(torrents, new Dictionary<string, List<QBittorrentFile>>()));

        Assert.True(lookup.Wrote);
    }

    [Fact]
    public async Task RunAsync_StateChangedWithinTheSameStage_LeavesTheStoredStatus()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var torrents = (await SeedRetiredTorrentsAsync(context, 2)).Select(t => t with { State = "stalledUP" }).ToList();
        var runner = CreateRunner(context, new FakeMetadataLookup(), [CreateLibrary(LibraryDir)]);

        await runner.RunAsync(new QBittorrentConnection(), OrganizerTestSupport.CreateQBittorrentClient(torrents, new Dictionary<string, List<QBittorrentFile>>()));

        using var reader = OrganizerTestSupport.CreateContext(DbPath);
        Assert.All(await reader.Torrents.ToListAsync(), t => Assert.Equal("uploading", t.ClientStatus));
    }

    private sealed class RateLimitedLookup : IMetadataLookup
    {
        public Task<TorrentMetadata?> TryLookupByInfoHashAsync(string infoHash, CancellationToken cancellationToken = default) =>
            throw new MamRateLimitedException("Too many requests.");
    }

    /// <summary>Writes to the database from another connection, as another job could while this lookup waits on MAM.</summary>
    private sealed class WritingLookup(string connectionString) : IMetadataLookup
    {
        public bool Wrote { get; private set; }

        public async Task<TorrentMetadata?> TryLookupByInfoHashAsync(string infoHash, CancellationToken cancellationToken = default)
        {
            var options = new DbContextOptionsBuilder<FetchshelfDbContext>().UseSqlite(connectionString).Options;
            using var other = new FetchshelfDbContext(options);
            other.Events.Add(new EventEntity { OccurredAt = DateTimeOffset.UtcNow, Kind = EventKind.Updated });
            await other.SaveChangesAsync(cancellationToken);
            Wrote = true;
            return null;
        }
    }

    [Fact]
    public async Task SetManualMetadataAsync_NewTorrent_CreatesRecordWithManualSource()
    {
        using var context = OrganizerTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context, new FakeMetadataLookup(), [CreateLibrary(LibraryDir)]);

        await runner.SetManualMetadataAsync("hash1", OrganizerTestSupport.BuildMetadata(title: "Manual Entry"));

        var saved = await context.Torrents.SingleAsync();
        var metadata = TorrentMetadataSerializer.Deserialize(saved.MetadataJson);
        Assert.Equal(MetadataSource.Manual, metadata.MetadataSource);
        Assert.Equal("Manual Entry", saved.Title);
    }
}
