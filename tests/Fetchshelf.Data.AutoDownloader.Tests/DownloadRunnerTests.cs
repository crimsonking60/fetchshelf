using System.Net;
using System.Text;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Clients.QBittorrent;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Fetchshelf.Data.AutoDownloader.Tests;

public sealed class DownloadRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-download-runner-tests-").FullName;

    private static readonly byte[] TorrentBytes1 =
        Encoding.ASCII.GetBytes("d8:announce10:tracker://4:infod6:lengthi10e4:name4:testee");
    private const string TorrentHash1 = "e17c544bb145b9ec529225aeb904f53b22eedbf0";

    private static readonly byte[] TorrentBytes2 =
        Encoding.ASCII.GetBytes("d8:announce10:tracker://4:infod6:lengthi20e4:name5:test2ee");
    private const string TorrentHash2 = "3186d688772f06feafadfa22585aa2e84aa462a7";

    private string DbPath => Path.Combine(_root, "test.db");

    private static readonly SafetyBuffers NoBuffers = new(0, 0, []);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static SelectedTorrentEntity BuildSelected(
        long mamId, SelectedTorrentCost cost, string downloadLink = "dl1") => new()
        {
            MamId = mamId,
            DownloadLink = downloadLink,
            CostDecision = cost.ToString(),
            MetadataJson = TorrentMetadataSerializer.Serialize(Metadata(mamId)),
            NormalizedTitleKey = TitleNormalizer.Normalize("T"),
            GrabberName = "grabber",
            CreatedAt = DateTimeOffset.UtcNow,
        };

    private static TorrentMetadata Metadata(long mamId, long sizeBytes = 100) => new()
    {
        MamId = mamId,
        VipStatus = VipStatus.NotVip,
        MediaType = MediaType.Audiobook,
        LegacyCategory = LegacyCategory.AudiobookGeneralFiction,
        Language = Language.English,
        Title = "T",
        Authors = ["Some Author"],
        TotalSizeBytes = sizeBytes,
        MetadataSource = MetadataSource.Mam,
        UploadTime = DateTimeOffset.UtcNow,
    };

    private static HttpResponseMessage DownloadResponse(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    [Fact]
    public async Task RunAsync_ApprovedRatioTorrent_StartsAndWritesGrabbedEvent()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();

        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(1, started);
        var torrent = Assert.Single(context.Torrents);
        Assert.Equal(TorrentHash1, torrent.Id);
        var @event = Assert.Single(context.Events);
        Assert.Equal(EventKind.Grabbed, @event.Kind);
        Assert.False(@event.WedgeUsed);
        Assert.NotNull(context.SelectedTorrents.Single().StartedAt);
    }

    /// <summary>A queued audiobook of the selection test book, as m4b or mp3, with the library's copy, if any, in another.</summary>
    private static SelectedTorrentEntity QueuedCopy(long mamId, string fileType)
    {
        var metadata = MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: mamId, fileTypes: [fileType]));
        return new SelectedTorrentEntity
        {
            MamId = mamId,
            DownloadLink = $"dl{mamId}",
            CostDecision = SelectedTorrentCost.Ratio.ToString(),
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
            GrabberName = "Wishlist",
            CreatedAt = DateTimeOffset.UtcNow,
        };
    }

    private static TorrentEntity LibraryCopy(long mamId, string fileType)
    {
        var metadata = MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: mamId, fileTypes: [fileType]));
        return new TorrentEntity
        {
            Id = $"hash{mamId}",
            MamId = mamId,
            NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
            Title = metadata.Title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
        };
    }

    private static DownloadRunner LibraryCheckingRunner(FetchshelfDbContext context, List<string> mamPaths) =>
        new(context, new EventStore(context),
            DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            {
                mamPaths.Add(request.RequestUri!.AbsolutePath);
                return null;
            }),
            new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers,
            libraryCheck: new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists));

    [Fact]
    public async Task RunAsync_ABookTheLibraryCameToHave_LeavesTheQueue_PausedToo_WithoutAskingMam()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        // The library has the book as m4b now; an mp3 copy and the m4b copy itself, recorded since, wait in the queue.
        context.Torrents.Add(LibraryCopy(1, "m4b"));
        var worse = QueuedCopy(2, "mp3");
        worse.PausedAt = DateTimeOffset.UtcNow;
        context.SelectedTorrents.AddRange(worse, QueuedCopy(1, "m4b"));
        context.ListItems.Add(new ListItemEntity
        {
            ListId = "file:wishlist",
            ExternalId = "1",
            BookTitle = "A Book",
            AuthorsJson = "[]",
            AllowAudio = true,
            AudioStatus = ListItemSideStatus.Selected,
            AudioMamId = 2,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();
        var mamPaths = new List<string>();

        var summary = await LibraryCheckingRunner(context, mamPaths).RunAsync();

        Assert.Equal((0, 0, 2), (summary.Started, summary.Queued, summary.AlreadyInLibrary));
        Assert.All(context.SelectedTorrents.AsNoTracking(), s => Assert.NotNull(s.RemovedAt));
        Assert.Empty(mamPaths);
        Assert.Equal(2, Assert.Single(context.DuplicateTorrents).MamId);
        Assert.Equal(ListItemSideStatus.Existing, context.ListItems.AsNoTracking().Single().AudioStatus);
    }

    [Fact]
    public async Task RunAsync_ABetterCopyThanTheLibrarys_StaysQueued()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.Torrents.Add(LibraryCopy(1, "mp3"));
        context.SelectedTorrents.Add(QueuedCopy(2, "m4b"));
        await context.SaveChangesAsync();

        var summary = await LibraryCheckingRunner(context, []).RunAsync();

        Assert.Equal(0, summary.AlreadyInLibrary);
        Assert.Null(context.SelectedTorrents.AsNoTracking().Single().RemovedAt);
        Assert.Empty(context.DuplicateTorrents);
    }

    [Fact]
    public async Task RunAsync_APausedSelection_IsLeft_AndCountedAsPaused()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var paused = BuildSelected(1, SelectedTorrentCost.Ratio);
        paused.PausedAt = DateTimeOffset.UtcNow;
        context.SelectedTorrents.Add(paused);
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var summary = await runner.RunAsync();

        Assert.Equal((0, 0, 1), (summary.Started, summary.Queued, summary.Paused));
        Assert.Null(context.SelectedTorrents.Single().StartedAt);
        Assert.Empty(context.Torrents);
    }

    [Fact]
    public async Task RunAsync_SelectionForTheSecondClient_IsAddedThereWithItsSavePath()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var selected = BuildSelected(1, SelectedTorrentCost.Ratio);
        selected.ClientName = "Second";
        selected.SavePath = "/data/audiobooks";
        context.SelectedTorrents.Add(selected);
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var (addedFirst, addedSecond, savePaths) = (new List<byte[]>(), new List<byte[]>(), new List<string?>());
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(),
            [DownloadTestSupport.CreateQBittorrentClient([], addedFirst, "first"), DownloadTestSupport.CreateQBittorrentClient([], addedSecond, "second", savePaths)],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        Assert.Equal(1, (await runner.RunAsync()).Started);

        Assert.Empty(addedFirst);
        Assert.Single(addedSecond);
        Assert.Equal(["/data/audiobooks"], savePaths);
        Assert.Equal("second", Assert.Single(context.Events).ClientName);
    }

    [Fact]
    public async Task RunAsync_SelectionForAClientNoLongerConfigured_GoesToTheFirstWithAWarning()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var selected = BuildSelected(1, SelectedTorrentCost.Ratio);
        selected.ClientName = "gone";
        context.SelectedTorrents.Add(selected);
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var (addedFirst, addedSecond, savePaths) = (new List<byte[]>(), new List<byte[]>(), new List<string?>());
        var logger = new ListLogger<DownloadRunner>();
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(),
            [DownloadTestSupport.CreateQBittorrentClient([], addedFirst, "first", savePaths), DownloadTestSupport.CreateQBittorrentClient([], addedSecond, "second")],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers, logger);

        Assert.Equal(1, (await runner.RunAsync()).Started);

        Assert.Single(addedFirst);
        Assert.Empty(addedSecond);
        Assert.Equal([null], savePaths);
        var warning = Assert.Single(logger.Messages(LogLevel.Warning));
        Assert.Contains("gone", warning);
        Assert.Contains("first", warning);
    }

    [Fact]
    public async Task RunAsync_SelectionForOneClient_StillFindsTheTorrentInAnother()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var selected = BuildSelected(1, SelectedTorrentCost.Ratio);
        selected.ClientName = "first";
        context.SelectedTorrents.Add(selected);
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var existing = new QBittorrentTorrent { Hash = TorrentHash1, Name = "T", SavePath = "/x", State = "downloading", Progress = 0.5 };
        var (addedFirst, addedSecond) = (new List<byte[]>(), new List<byte[]>());
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(),
            [DownloadTestSupport.CreateQBittorrentClient([], addedFirst, "first"), DownloadTestSupport.CreateQBittorrentClient([existing], addedSecond, "second")],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        Assert.Equal(0, (await runner.RunAsync()).Started);

        Assert.Empty(addedFirst);
        Assert.Empty(addedSecond);
        Assert.Equal(TorrentHash1, Assert.Single(context.Torrents).Id);
    }

    [Fact]
    public async Task RunAsync_CancelledBeforeATorrentFileIsInHand_StopsWithTheTorrentStillQueued()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();
        using var cancellation = new CancellationTokenSource();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("jsonLoad.php"))
            {
                cancellation.Cancel(); // the Cancel button, pressed before any torrent file is fetched
            }

            return request.RequestUri.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null;
        });
        var added = new List<byte[]>();
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], added)],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(cancellation.Token));

        Assert.Empty(added);
        context.ChangeTracker.Clear();
        Assert.Null(context.SelectedTorrents.Single().StartedAt);
        Assert.Empty(context.ErroredTorrents);
    }

    [Fact]
    public async Task RunAsync_CancelledWhileAWedgeIsSpent_AddsAndRecordsThatTorrentThenStops()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.UseWedge, "dl1"));
        await Task.Delay(1);
        context.SelectedTorrents.Add(BuildSelected(2, SelectedTorrentCost.UseWedge, "dl2"));
        await context.SaveChangesAsync();
        using var cancellation = new CancellationTokenSource();
        var downloads = new List<string>();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (!path.Contains("download.php"))
            {
                return null;
            }

            var withWedge = request.RequestUri.Query.Contains("&fl");
            downloads.Add(path.Split("download.php/")[1] + (withWedge ? " with wedge" : ""));
            if (withWedge)
            {
                cancellation.Cancel(); // the Cancel button, pressed while the wedge is being spent
            }

            return DownloadResponse(path.EndsWith("dl1", StringComparison.Ordinal) ? TorrentBytes1 : TorrentBytes2);
        });
        var added = new List<byte[]>();
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], added)],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(cancellation.Token));

        Assert.Equal(["dl1", "dl1 with wedge"], downloads);
        Assert.Single(added);
        context.ChangeTracker.Clear();
        Assert.Equal(TorrentHash1, Assert.Single(context.Torrents).Id);
        Assert.NotNull(context.SelectedTorrents.Single(s => s.MamId == 1).StartedAt);
        Assert.Null(context.SelectedTorrents.Single(s => s.MamId == 2).StartedAt);
        Assert.True(Assert.Single(context.Events).WedgeUsed);
    }

    [Fact(Timeout = 10_000)]
    public async Task RunAsync_AddingHangsAfterTheRunIsCancelled_GivesUpAfterTheGraceAndSaysAWedgeMayBeSpent()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.UseWedge));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var adding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var qb = new QBittorrentClient(
            new HttpClient(new HangingAddHandler(adding)), new QBittorrentClientOptions("http://localhost:8080", "admin", "adminadmin"));
        var logger = new ListLogger<DownloadRunner>();
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false, FinishAfterCancel: TimeSpan.FromMilliseconds(100)),
            safetyBuffers: NoBuffers, logger);
        using var cancellation = new CancellationTokenSource();

        var run = runner.RunAsync(cancellation.Token);
        await adding.Task; // qBittorrent takes the torrent and never answers
        await cancellation.CancelAsync(); // Fetchshelf stopping

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Contains(
            logger.Messages(LogLevel.Warning),
            m => m.Contains("was cut short", StringComparison.Ordinal) && m.Contains("A wedge may have been spent", StringComparison.Ordinal));
        context.ChangeTracker.Clear();
        Assert.Null(context.SelectedTorrents.Single().StartedAt);
    }

    [Fact(Timeout = 10_000)]
    public async Task RunAsync_QBittorrentTakesTheTorrentAfterTheGrace_RecordsItAll_TheWedgeTheEventAndTheStart()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.UseWedge));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var adding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var qb = new QBittorrentClient(
            new HttpClient(new SlowAddHandler(adding, TimeSpan.FromMilliseconds(300))), new QBittorrentClientOptions("http://localhost:8080", "admin", "adminadmin"));
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false, FinishAfterCancel: TimeSpan.FromMilliseconds(50)),
            safetyBuffers: NoBuffers);
        using var cancellation = new CancellationTokenSource();

        var run = runner.RunAsync(cancellation.Token);
        await adding.Task;
        await cancellation.CancelAsync(); // Fetchshelf stopping while qBittorrent is slow to answer, as it does take the torrent
        try
        {
            await run;
        }
        catch (OperationCanceledException)
        {
        }

        // qBittorrent has it, so it is recorded: the next run would otherwise find it there and never record the grab.
        context.ChangeTracker.Clear();
        Assert.Equal(TorrentHash1, Assert.Single(context.Torrents).Id);
        Assert.NotNull(context.SelectedTorrents.Single().StartedAt);
        Assert.True(Assert.Single(context.Events).WedgeUsed);
    }

    /// <summary>A qBittorrent that logs in, lists nothing and takes a torrent, answering the add only after a while.</summary>
    private sealed class SlowAddHandler(TaskCompletionSource adding, TimeSpan answerAfter) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("auth/login"))
            {
                var login = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
                login.Headers.Add("Set-Cookie", "SID=abc123; path=/; HttpOnly");
                return login;
            }

            if (path.Contains("torrents/add"))
            {
                adding.TrySetResult();
                await Task.Delay(answerAfter, CancellationToken.None);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        }
    }

    /// <summary>A qBittorrent that logs in and lists nothing, and whose add never answers until cancelled.</summary>
    private sealed class HangingAddHandler(TaskCompletionSource adding) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("auth/login"))
            {
                var login = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
                login.Headers.Add("Set-Cookie", "SID=abc123; path=/; HttpOnly");
                return login;
            }

            if (path.Contains("torrents/add"))
            {
                adding.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        }
    }

    [Fact]
    public async Task RunAsync_GateHeldByAnotherJob_WaitsBeforeAskingMam()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();
        var mamCalls = 0;
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            mamCalls++;
            return request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null;
        });
        var gate = new MamAccessGate();
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, gate, [DownloadTestSupport.CreateQBittorrentClient([], [])], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);
        var otherJob = await gate.AcquireAsync("another job");

        var runTask = runner.RunAsync();

        Assert.False(runTask.IsCompleted);
        Assert.Equal(0, mamCalls);

        otherJob.Dispose();
        Assert.Equal(1, (await runTask).Started);
        Assert.NotEqual(0, mamCalls);
    }

    [Fact]
    public async Task RunAsync_NothingQueued_LogsSoWithoutAskingMam()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var mamCalls = 0;
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, _ =>
        {
            mamCalls++;
            return null;
        });
        var logger = new ListLogger<DownloadRunner>();
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers, logger);

        var summary = await runner.RunAsync();

        Assert.Equal(new DownloadRunSummary(Started: 0, Failed: 0, Queued: 0), summary);
        Assert.Equal(0, mamCalls);
        Assert.Equal(["No selected torrents are waiting to be downloaded"], logger.Messages(LogLevel.Information));
    }

    [Fact]
    public async Task RunAsync_ApprovedRatioTorrent_LogsTitleAndAuthor()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var logger = new ListLogger<DownloadRunner>();
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers, logger);

        await runner.RunAsync();

        Assert.Equal(
            [
                "Ratio budget for this run: 488.2 KiB (uploaded 976.6 KiB, downloaded 100 B, 0 B in flight, min_ratio 2)",
                "Added T by Some Author to qBittorrent (cost Ratio, category none)",
            ],
            logger.Messages(LogLevel.Information));
    }

    [Fact]
    public async Task RunAsync_QBittorrentRefusesOneTorrent_LogsErrorKeepsItQueuedAndStartsTheRest()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var first = BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "dl1");
        var second = BuildSelected(2, SelectedTorrentCost.Ratio, downloadLink: "dl2");
        second.CreatedAt = first.CreatedAt.AddSeconds(1);
        context.SelectedTorrents.AddRange(first, second);
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php")
                ? DownloadResponse(request.RequestUri.AbsolutePath.Contains("dl1") ? TorrentBytes1 : TorrentBytes2)
                : null);
        var adds = 0;
        var qb = new QBittorrentClient(
            new HttpClient(new FakeHttpMessageHandler(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.Contains("torrents/info"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
                }

                if (path.Contains("torrents/add"))
                {
                    return ++adds == 1
                        ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                        : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
                }

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Ok.") };
            })),
            new QBittorrentClientOptions("http://localhost:8080", "admin", "adminadmin"));
        var logger = new ListLogger<DownloadRunner>();
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers, logger);

        var summary = await runner.RunAsync();

        Assert.Equal((1, 1), (summary.Started, summary.Failed));
        var failed = context.SelectedTorrents.AsNoTracking().Single(s => s.StartedAt == null);
        Assert.Equal(SelectedTorrentEntity.FailedOutcome, failed.LastOutcome);
        Assert.False(string.IsNullOrEmpty(failed.LastOutcomeDetail));
        Assert.Null(context.SelectedTorrents.AsNoTracking().Single(s => s.StartedAt != null).LastOutcome);
        Assert.StartsWith("Could not download T by Some Author: ", Assert.Single(logger.Messages(LogLevel.Error)), StringComparison.Ordinal);
        var selections = await context.SelectedTorrents.AsNoTracking().OrderBy(s => s.MamId).ToListAsync();
        Assert.Null(selections[0].StartedAt);
        // On the Errors page, under its MAM id, as staying queued: no retry is offered, as it is still in the queue.
        var error = Assert.Single(context.ErroredTorrents);
        Assert.Equal((ErrorStage.Grabber, "1", "T by Some Author"), (error.Stage, error.Key, error.Title));
        Assert.EndsWith("It stays queued for the next run.", error.ErrorText, StringComparison.Ordinal);
        Assert.Null(error.DisplayMetadataJson);
        Assert.NotNull(selections[1].StartedAt);
        Assert.Equal(TorrentHash2, Assert.Single(context.Torrents).Id);
    }

    [Fact]
    public async Task RunAsync_StaleLinkRefreshedOnce_Succeeds()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "stale-link"));
        await context.SaveChangesAsync();

        var attempt = 0;
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                attempt++;
                return attempt == 1 ? new HttpResponseMessage(HttpStatusCode.NotFound) : DownloadResponse(TorrentBytes1);
            }

            if (path.Contains("loadSearchJSONbasic.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(DownloadTestSupport.TorrentRecordJson(1, "fresh-link")),
                };
            }

            return null;
        });
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(1, started);
        Assert.Single(context.Torrents);
    }

    [Fact]
    public async Task RunAsync_StillStaleAfterRefresh_RemovesSelectionAndRecordsError()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "stale-link"));
        await context.SaveChangesAsync();

        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (path.Contains("loadSearchJSONbasic.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(DownloadTestSupport.TorrentRecordJson(1, "fresh-link")),
                };
            }

            return null;
        });
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var summary = await runner.RunAsync();

        Assert.Equal((0, 1), (summary.Started, summary.Failed));
        Assert.Empty(context.Torrents);
        Assert.NotNull(context.SelectedTorrents.Single().RemovedAt);
        var error = Assert.Single(context.ErroredTorrents);
        Assert.Equal(ErrorStage.Grabber, error.Stage);
        Assert.Equal(TorrentMetadataSerializer.Deserialize(context.SelectedTorrents.Single().MetadataJson).Title, error.Title);
    }

    private DownloadRunner RunnerFor(FetchshelfDbContext context, MamClient mam, QBittorrentClient? qb = null) =>
        new(context, new EventStore(context), mam, new MamAccessGate(), [qb ?? DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

    private static HttpResponseMessage SearchResponse(long mamId, string downloadLink) =>
        new(HttpStatusCode.OK) { Content = new StringContent(DownloadTestSupport.TorrentRecordJson(mamId, downloadLink)) };

    private static HttpResponseMessage NoSearchResults() =>
        new(HttpStatusCode.OK) { Content = new StringContent("""{"perpage":0,"start":0,"total":0,"found":0,"data":[]}""") };

    private static HttpResponseMessage NotATorrentFile() =>
        new(HttpStatusCode.OK) { Content = new StringContent("<html>Torrent not found</html>") };

    [Fact]
    public async Task RunAsync_ConnectionFailsOnEveryAttempt_KeepsTheSelectionQueuedAndGoesOn()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var first = BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "dl1");
        var second = BuildSelected(2, SelectedTorrentCost.Ratio, downloadLink: "dl2");
        second.CreatedAt = first.CreatedAt.AddSeconds(1);
        context.SelectedTorrents.AddRange(first, second);
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php/dl1"))
            {
                throw new HttpRequestException("Connection reset by peer");
            }

            return path.Contains("download.php/dl2") ? DownloadResponse(TorrentBytes2) : null;
        });

        var summary = await RunnerFor(context, mam).RunAsync();

        Assert.Equal((1, 1), (summary.Started, summary.Failed));
        var queued = context.SelectedTorrents.Single(s => s.MamId == 1);
        Assert.Null(queued.RemovedAt);
        Assert.Null(queued.StartedAt);
        Assert.Equal("dl1", queued.DownloadLink);
        // Still queued, so no retry is offered; the Errors page says what happened, and a later start clears it.
        Assert.Null(Assert.Single(context.ErroredTorrents).DisplayMetadataJson);
        Assert.NotNull(context.SelectedTorrents.Single(s => s.MamId == 2).StartedAt);
    }

    [Fact]
    public async Task RunAsync_ServerErrorFetchingTheFile_KeepsTheSelectionQueued()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null);

        await RunnerFor(context, mam).RunAsync();

        Assert.Null(context.SelectedTorrents.Single().RemovedAt);
        // Still queued, so no retry is offered; the Errors page says what happened, and a later start clears it.
        Assert.Null(Assert.Single(context.ErroredTorrents).DisplayMetadataJson);
    }

    [Fact]
    public async Task RunAsync_AnswerIsNotATorrentFile_RefreshesTheLinkAndStarts()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "stale-link"));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php/stale-link"))
            {
                return NotATorrentFile();
            }

            if (path.Contains("download.php/fresh-link"))
            {
                return DownloadResponse(TorrentBytes1);
            }

            return path.Contains("loadSearchJSONbasic.php") ? SearchResponse(1, "fresh-link") : null;
        });

        var summary = await RunnerFor(context, mam).RunAsync();

        Assert.Equal(1, summary.Started);
        Assert.Equal("fresh-link", context.SelectedTorrents.Single().DownloadLink);
    }

    [Fact]
    public async Task RunAsync_RefreshedLinkIsNotATorrentFileEither_RemovesTheSelectionRestorably()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "stale-link"));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                return NotATorrentFile();
            }

            return path.Contains("loadSearchJSONbasic.php") ? SearchResponse(1, "fresh-link") : null;
        });

        var summary = await RunnerFor(context, mam).RunAsync();

        Assert.Equal((0, 1), (summary.Started, summary.Failed));
        Assert.NotNull(context.SelectedTorrents.Single().RemovedAt);
        var error = Assert.Single(context.ErroredTorrents);
        Assert.Equal("Download link is stale and could not be refreshed.", error.ErrorText);
        Assert.NotNull(error.DisplayMetadataJson);
    }

    [Fact]
    public async Task RunAsync_LookupReturnsTheSameLink_RemovesTheSelectionAsStale()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "stale-link"));
        await context.SaveChangesAsync();
        var downloads = 0;
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                downloads++;
                return NotATorrentFile();
            }

            return path.Contains("loadSearchJSONbasic.php") ? SearchResponse(1, "stale-link") : null;
        });

        await RunnerFor(context, mam).RunAsync();

        Assert.Equal(1, downloads);
        Assert.NotNull(context.SelectedTorrents.Single().RemovedAt);
        Assert.Equal("Download link is stale and could not be refreshed.", Assert.Single(context.ErroredTorrents).ErrorText);
    }

    [Fact]
    public async Task RunAsync_MamNoLongerHasTheTorrent_RemovesTheSelectionSayingSoWithoutRetry()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "stale-link"));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return path.Contains("loadSearchJSONbasic.php") ? NoSearchResults() : null;
        });

        var summary = await RunnerFor(context, mam).RunAsync();

        Assert.Equal((0, 1), (summary.Started, summary.Failed));
        Assert.NotNull(context.SelectedTorrents.Single().RemovedAt);
        var error = Assert.Single(context.ErroredTorrents);
        Assert.StartsWith("MAM no longer has this torrent", error.ErrorText);
        Assert.Null(error.DisplayMetadataJson);
    }

    [Fact]
    public async Task RunAsync_ConnectionFailsAfterTheLinkWasRefreshed_StaysQueuedWithTheNewLink()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "stale-link"));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php/stale-link"))
            {
                return NotATorrentFile();
            }

            if (path.Contains("download.php/fresh-link"))
            {
                throw new HttpRequestException("Connection reset by peer");
            }

            return path.Contains("loadSearchJSONbasic.php") ? SearchResponse(1, "fresh-link") : null;
        });

        await RunnerFor(context, mam).RunAsync();

        var selected = context.SelectedTorrents.Single();
        Assert.Null(selected.RemovedAt);
        Assert.Equal("fresh-link", selected.DownloadLink);
        // Still queued, so no retry is offered; the Errors page says what happened, and a later start clears it.
        Assert.Null(Assert.Single(context.ErroredTorrents).DisplayMetadataJson);
    }

    [Fact]
    public async Task RunAsync_ForbiddenFetchingTheFile_StopsTheRunAndKeepsEverySelection()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var first = BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "dl1");
        var second = BuildSelected(2, SelectedTorrentCost.Ratio, downloadLink: "dl2");
        second.CreatedAt = first.CreatedAt.AddSeconds(1);
        context.SelectedTorrents.AddRange(first, second);
        await context.SaveChangesAsync();
        var downloads = 0;
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            if (!request.RequestUri!.AbsolutePath.Contains("download.php"))
            {
                return null;
            }

            downloads++;
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        });

        var summary = await RunnerFor(context, mam).RunAsync();

        Assert.Equal((0, 1, true), (summary.Started, summary.Failed, summary.StoppedByMam));
        Assert.Equal(1, downloads);
        Assert.All(context.SelectedTorrents, s => Assert.Null(s.RemovedAt));
        Assert.Empty(context.ErroredTorrents);
        var outcomes = context.SelectedTorrents.AsNoTracking().OrderBy(s => s.MamId).Select(s => new { s.LastOutcome, s.LastOutcomeDetail }).ToList();
        Assert.Equal(SelectedTorrentEntity.FailedOutcome, outcomes[0].LastOutcome);
        Assert.Equal(SelectedTorrentEntity.NotReachedOutcome, outcomes[1].LastOutcome);
        Assert.StartsWith("the run stopped at ", outcomes[1].LastOutcomeDetail);
    }

    [Fact]
    public async Task RunAsync_AlreadyFinishedInClient_CreatesRecordAndDropsSelection()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();

        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var existingTorrent = new QBittorrentTorrent { Hash = TorrentHash1, Name = "T", SavePath = "/x", State = "uploading", Progress = 1.0 };
        var qb = DownloadTestSupport.CreateQBittorrentClient([existingTorrent], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(0, started);
        Assert.Equal("uploading", Assert.Single(context.Torrents).ClientStatus);
        Assert.NotNull(context.SelectedTorrents.Single().RemovedAt);
        Assert.Empty(context.Events);
    }

    [Fact]
    public async Task RunAsync_AlreadyDownloadingInClient_RecordsItAndMarksStarted()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();

        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var existingTorrent = new QBittorrentTorrent { Hash = TorrentHash1, Name = "T", SavePath = "/x", State = "downloading", Progress = 0.5 };
        var qb = DownloadTestSupport.CreateQBittorrentClient([existingTorrent], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(0, started);
        var torrent = Assert.Single(context.Torrents);
        Assert.Equal(TorrentHash1, torrent.Id);
        Assert.Equal("downloading", torrent.ClientStatus);
        Assert.NotNull(context.SelectedTorrents.Single().StartedAt);
        Assert.Null(context.SelectedTorrents.Single().RemovedAt);
    }

    [Fact]
    public async Task RunAsync_AlreadyLinkedInLibrary_DropsSelection()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        context.Torrents.Add(new TorrentEntity
        {
            Id = TorrentHash1,
            MamId = 1,
            NormalizedTitleKey = "t",
            Title = "T",
            MetadataJson = TorrentMetadataSerializer.Serialize(Metadata(1)),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(0, started);
        Assert.NotNull(context.SelectedTorrents.Single().RemovedAt);
    }

    [Fact]
    public async Task RunAsync_OverRatioBudget_SkipsRatioCostTorrent()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();

        // uploaded - downloaded is tiny, so the ratio budget in bytes is far below the torrent's size.
        const string tightAccountJson = """
            {"ratio":2.0,"uploaded_bytes":10,"downloaded_bytes":0,"wedges":10,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(tightAccountJson, _ => null);
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(0, started);
        Assert.Null(context.SelectedTorrents.Single().StartedAt);
    }

    [Fact]
    public async Task RunAsync_RatioCostTorrentThatWouldTakeTheRatioBelowMinRatio_StaysQueued()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();

        // Ratio 1000/450 = 2.2. The 100-byte torrent would take it to 1000/550 = 1.8, below min_ratio 2: the budget
        // is 1000/2 - 450 = 50 bytes.
        const string accountJson = """
            {"ratio":2.2,"uploaded_bytes":1000,"downloaded_bytes":450,"wedges":10,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, _ => null);
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(0, started);
        Assert.Null(context.SelectedTorrents.Single().StartedAt);
    }

    [Fact]
    public async Task RunAsync_UnsatBufferExhausted_SkipsTorrent()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();

        // unsat count 15, limit 20 -> only 5 free slots, less than the buffer of 10.
        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":10,"uid":1,"snatch_summary":{"unsat":{"count":15,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, _ => null);
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(10, 0, []));

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(0, started);
        // Kept for the Queue page, as written past the run's tracked changes.
        var kept = context.SelectedTorrents.AsNoTracking().Single();
        Assert.Equal((nameof(DownloadOutcome.NoUnsatSlot), (string?)null), (kept.LastOutcome, kept.LastOutcomeDetail));
        Assert.NotNull(kept.LastOutcomeAt);
    }

    [Fact]
    public async Task RunAsync_RightAfterARunTookTheLastSlot_StartsNothingThoughMamDoesNotCountItYet()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();

        // 9 of 20 in use and unsat_buffer 10: one slot. MAM keeps answering 9, as it does until the client has started
        // the torrent.
        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":10,"uid":1,"snatch_summary":{"unsat":{"count":9,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php")
                ? DownloadResponse(request.RequestUri.AbsolutePath.Contains("dl1") ? TorrentBytes1 : TorrentBytes2)
                : null);
        DownloadRunner Runner() => new(
            context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(10, 0, []));

        var first = await Runner().RunAsync();
        context.SelectedTorrents.Add(BuildSelected(2, SelectedTorrentCost.Ratio, "dl2"));
        await context.SaveChangesAsync();
        var second = await Runner().RunAsync();

        Assert.Equal(1, first.Started);
        Assert.Equal((0, "no unsatisfied-snatch slot is free (10 of 20 in use, unsat_buffer 10)"), (second.Started, second.LimitedBy));
    }

    [Fact]
    public async Task RunAsync_OverRatioBudget_ReportsWhatItLeftQueuedAndWhichBudgetDidIt()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await Task.Delay(1);
        context.SelectedTorrents.Add(BuildSelected(2, SelectedTorrentCost.Ratio, "dl2"));
        await context.SaveChangesAsync();
        const string accountJson = """
            {"ratio":2.01,"uploaded_bytes":10,"downloaded_bytes":0,"wedges":10,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, _ => null);
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var summary = await runner.RunAsync();

        Assert.Equal((0, 2, 2), (summary.Started, summary.Queued, summary.LeftQueued));
        // As it stood when the first was held back: its own size against what was left.
        Assert.Equal("the ratio budget left is 5 B, less than the 100 B the first of them needs (min_ratio 2)", summary.LimitedBy);
    }

    [Fact]
    public async Task RunAsync_NoFreeUnsatSlot_ReportsWhatItLeftQueuedAndTheSlotsInUse()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();
        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":10,"uid":1,"snatch_summary":{"unsat":{"count":15,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, _ => null);
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(10, 0, []));

        var summary = await runner.RunAsync();

        Assert.Equal((1, "no unsatisfied-snatch slot is free (15 of 20 in use, unsat_buffer 10)"), (summary.LeftQueued, summary.LimitedBy));
    }

    [Fact]
    public async Task RunAsync_WaitsForSeveralReasons_CountsEveryOne_AndSaysHowManyEachHeldBack()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.UseWedge));
        await Task.Delay(1);
        context.SelectedTorrents.Add(BuildSelected(2, SelectedTorrentCost.Ratio, "dl2"));
        await Task.Delay(1);
        context.SelectedTorrents.Add(BuildSelected(3, SelectedTorrentCost.Ratio, "dl3"));
        await context.SaveChangesAsync();
        const string accountJson = """
            {"ratio":2.01,"uploaded_bytes":10,"downloaded_bytes":0,"wedges":5,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, _ => null);
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(0, 5, []));

        var summary = await runner.RunAsync();

        Assert.Equal((0, 3, 3), (summary.Started, summary.Queued, summary.LeftQueued));
        Assert.Equal(
            "1 because no freeleech wedge is left to spare (5 left, wedge_buffer 5); "
            + "2 because the ratio budget left is 5 B, less than the 100 B the first of them needs (min_ratio 2)",
            summary.LimitedBy);
    }

    [Fact]
    public async Task RunAsync_EverythingStarted_LeavesNothingQueued()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var runner = new DownloadRunner(
            context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var summary = await runner.RunAsync();

        Assert.Equal((1, 0, (string?)null), (summary.Started, summary.LeftQueued, summary.LimitedBy));
    }

    [Fact]
    public async Task RunAsync_ItsAutograbKeepsMoreSlotsFree_HoldsTheTorrentBack()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio)); // queued by "grabber"
        await context.SaveChangesAsync();

        // 5 free slots: enough for the global buffer of 0, not for the autograb's own 10.
        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":10,"uid":1,"snatch_summary":{"unsat":{"count":15,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, _ => null);
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var buffers = new SafetyBuffers(0, 0, [new BlockBuffers("grabber", UnsatBuffer: 10, WedgeBuffer: null)]);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: buffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(0, started);
    }

    /// <summary>An account whose ratio budget is spent: uploaded / min_ratio 2 is less than downloaded.</summary>
    private const string RatioBudgetSpentAccountJson = """
        {"ratio":1.5,"uploaded_bytes":1500,"downloaded_bytes":1000,"wedges":10,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
        """;

    [Fact]
    public async Task RunAsync_RatioBudgetSpent_StartsAWedgeTorrentWithAWedge()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.UseWedge));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(RatioBudgetSpentAccountJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var summary = await runner.RunAsync();

        Assert.Equal(1, summary.Started);
        var selected = context.SelectedTorrents.Single();
        Assert.NotNull(selected.StartedAt);
        Assert.True(selected.StartedWithWedge);
        Assert.True(Assert.Single(context.Events).WedgeUsed);
    }

    [Fact]
    public async Task RunAsync_RatioBudgetSpentAndNoWedgeAboveTheBuffer_KeepsAWedgeTorrentQueued_NeverOnRatio()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.UseWedge));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(RatioBudgetSpentAccountJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(0, 10, []));

        var summary = await runner.RunAsync();

        Assert.Equal(0, summary.Started);
        Assert.Null(context.SelectedTorrents.Single().StartedAt);
        Assert.Empty(context.Torrents);
    }

    [Fact]
    public async Task RunAsync_RatioBudgetSpent_HoldsATryWedgeTorrentBack()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.TryWedge));
        await context.SaveChangesAsync();
        var mam = DownloadTestSupport.CreateMamClient(RatioBudgetSpentAccountJson, _ => null);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var summary = await runner.RunAsync();

        Assert.Equal((0, 1), (summary.Started, summary.LeftQueued));
    }

    [Fact]
    public async Task RunAsync_UseWedgeAtBuffer_WaitsWithoutAskingMamWhetherItIsFree()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.UseWedge));
        await context.SaveChangesAsync();

        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":5,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
            """;
        var searches = 0;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("loadSearchJSONbasic.php"))
            {
                searches++;
            }

            return null;
        });
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(0, 5, []));

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(0, started);
        Assert.Equal(0, searches);
    }

    [Fact]
    public async Task RunAsync_TryWedgeAlreadyFree_SkipsWedgeAndStarts()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.TryWedge));
        await context.SaveChangesAsync();

        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":5,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                return DownloadResponse(TorrentBytes1);
            }

            if (path.Contains("loadSearchJSONbasic.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(DownloadTestSupport.TorrentRecordJson(1, "dl1", isFree: true)),
                };
            }

            return null;
        });
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(0, 5, []));

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(1, started);
        var @event = Assert.Single(context.Events);
        Assert.False(@event.WedgeUsed);
    }

    [Fact]
    public async Task RunAsync_UseWedgeAlreadyFree_SkipsWedgeAndStarts()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.UseWedge));
        await context.SaveChangesAsync();

        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":5,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
            """;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                return DownloadResponse(TorrentBytes1);
            }

            if (path.Contains("loadSearchJSONbasic.php"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(DownloadTestSupport.TorrentRecordJson(1, "dl1", isFree: true)),
                };
            }

            return null;
        });
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(0, 0, []));

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(1, started);
        var @event = Assert.Single(context.Events);
        Assert.False(@event.WedgeUsed);
    }

    /// <summary>MAM's answers for one torrent: its search record, free or not, and its file; the paths asked are kept.</summary>
    private static (Fetchshelf.Clients.Mam.MamClient Client, List<string> Asked) FreenessMam(bool isFree, bool found = true)
    {
        var asked = new List<string>();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                asked.Add("download");
                return DownloadResponse(TorrentBytes1);
            }

            if (path.Contains("loadSearchJSONbasic.php"))
            {
                asked.Add("search");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(found
                        ? DownloadTestSupport.TorrentRecordJson(1, "dl1", isFree: isFree)
                        : """{"perpage":100,"start":0,"total":0,"found":0,"data":[]}"""),
                };
            }

            return null;
        });
        return (mam, asked);
    }

    private DownloadRunner FreenessRunner(FetchshelfDbContext context, Fetchshelf.Clients.Mam.MamClient mam) =>
        new(context, new EventStore(context), mam, new MamAccessGate(), [DownloadTestSupport.CreateQBittorrentClient([], [])],
            new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

    [Fact]
    public async Task RunAsync_NoLongerFree_SelectedByHand_StaysQueued_WithoutFetchingTheFile()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var selection = BuildSelected(1, SelectedTorrentCost.GlobalFreeleech);
        selection.ByHand = true;
        context.SelectedTorrents.Add(selection);
        await context.SaveChangesAsync();
        var (mam, asked) = FreenessMam(isFree: false);

        var summary = await FreenessRunner(context, mam).RunAsync();

        Assert.Equal(0, summary.Started);
        Assert.Equal(1, summary.LeftQueued);
        Assert.Equal(0, summary.RemovedNoLongerFree);
        Assert.Equal("no longer free on MAM", summary.LimitedBy);
        Assert.Equal(["search"], asked);
        Assert.Empty(context.Torrents);
        var kept = context.SelectedTorrents.AsNoTracking().Single();
        Assert.Null(kept.RemovedAt);
        Assert.Equal(nameof(DownloadOutcome.NoLongerFree), kept.LastOutcome);
    }

    [Theory]
    [InlineData(SelectedTorrentCost.GlobalFreeleech)]
    [InlineData(SelectedTorrentCost.PersonalFreeleech)]
    [InlineData(SelectedTorrentCost.Vip)]
    public async Task RunAsync_NoLongerFree_SelectedByAJob_IsRemovedFromTheQueue_WithoutFetchingTheFile(SelectedTorrentCost cost)
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, cost));
        await context.SaveChangesAsync();
        var (mam, asked) = FreenessMam(isFree: false);

        var summary = await FreenessRunner(context, mam).RunAsync();

        Assert.Equal(0, summary.Started);
        Assert.Equal(0, summary.LeftQueued);
        Assert.Equal(0, summary.Failed);
        Assert.Equal(1, summary.RemovedNoLongerFree);
        Assert.Equal(["search"], asked);
        Assert.NotNull(context.SelectedTorrents.AsNoTracking().Single().RemovedAt);
        Assert.Empty(context.ErroredTorrents); // not an error
    }

    [Fact]
    public async Task RunAsync_StillFree_StartsIt_AskingForTheRecordOnce_BeforeTheFile()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.GlobalFreeleech));
        await context.SaveChangesAsync();
        var (mam, asked) = FreenessMam(isFree: true);

        var summary = await FreenessRunner(context, mam).RunAsync();

        Assert.Equal(1, summary.Started);
        Assert.Equal(["search", "download"], asked);
    }

    [Fact]
    public async Task RunAsync_RatioCost_AsksForNoRecord()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        await context.SaveChangesAsync();
        var (mam, asked) = FreenessMam(isFree: false);

        var summary = await FreenessRunner(context, mam).RunAsync();

        Assert.Equal(1, summary.Started);
        Assert.Equal(["download"], asked);
    }

    [Fact]
    public async Task RunAsync_FreeCost_NotFoundBySearch_IsLeftToTheFileFetch()
    {
        // The search finds nothing, but the file comes: whether it is free can't be told, so it isn't started.
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.GlobalFreeleech));
        await context.SaveChangesAsync();
        var (mam, asked) = FreenessMam(isFree: true, found: false);

        var summary = await FreenessRunner(context, mam).RunAsync();

        Assert.Equal(0, summary.Started);
        Assert.Equal(1, summary.RemovedNoLongerFree);
        Assert.Equal(["search", "download"], asked);
    }

    [Fact]
    public async Task RunAsync_AccountBlocked406OnThirdOfFive_AbortsRemainingSelections()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        for (var i = 1; i <= 5; i++)
        {
            context.SelectedTorrents.Add(BuildSelected(i, SelectedTorrentCost.Ratio, downloadLink: $"dl{i}"));
            await Task.Delay(1); // ensure distinct CreatedAt ordering
        }

        await context.SaveChangesAsync();

        var attempted = new List<long>();
        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                var tid = long.Parse(request.RequestUri!.Query.Split("tid=")[1].Split('&')[0]);
                attempted.Add(tid);
                return attempted.Count switch
                {
                    3 => new HttpResponseMessage((HttpStatusCode)406),
                    1 => DownloadResponse(TorrentBytes1),
                    _ => DownloadResponse(TorrentBytes2),
                };
            }

            return null;
        });
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(2, started);
        Assert.Equal([1, 2, 3], attempted);
    }

    [Fact]
    public async Task RunAsync_TryWedgeTorrentsInOneRun_StopUsingWedgesAtTheBuffer()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.TryWedge, downloadLink: "dl1"));
        await Task.Delay(1);
        context.SelectedTorrents.Add(BuildSelected(2, SelectedTorrentCost.TryWedge, downloadLink: "dl2"));
        await context.SaveChangesAsync();

        // 6 wedges and a buffer of 5: only one wedge may be used.
        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":6,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
            """;
        var wedgedDownloads = new List<string>();
        var mam = DownloadTestSupport.CreateMamClient(accountJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("download.php"))
            {
                var dlHash = path.Split("download.php/")[1];
                if (request.RequestUri.Query.Contains("&fl"))
                {
                    wedgedDownloads.Add(dlHash);
                }

                return DownloadResponse(dlHash == "dl1" ? TorrentBytes1 : TorrentBytes2);
            }

            return path.Contains("loadSearchJSONbasic.php")
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(DownloadTestSupport.TorrentRecordJson(1, "dl1")) }
                : null;
        });
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(0, 5, []));

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(2, started);
        Assert.Equal(["dl1"], wedgedDownloads);
    }

    [Fact]
    public async Task RunAsync_TorrentAlreadyInClient_SpendsNoWedge_SoTheNextOneGetsIt()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.UseWedge, downloadLink: "dl1"));
        await Task.Delay(1);
        context.SelectedTorrents.Add(BuildSelected(2, SelectedTorrentCost.UseWedge, downloadLink: "dl2"));
        await context.SaveChangesAsync();

        // 6 wedges and a buffer of 5: only one wedge may be used.
        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":6,"uid":1,"snatch_summary":{"unsat":{"count":0,"limit":20}}}
            """;
        var downloads = new List<string>();
        var mam = DownloadTestSupport.CreateMamClient(accountJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (!path.Contains("download.php"))
            {
                return null;
            }

            var dlHash = path.Split("download.php/")[1];
            downloads.Add(request.RequestUri.Query.Contains("&fl") ? $"{dlHash} with wedge" : dlHash);
            return DownloadResponse(dlHash == "dl1" ? TorrentBytes1 : TorrentBytes2);
        });

        // The first torrent is in qBittorrent already, in a category Fetchshelf knows nothing about.
        var existingTorrent = new QBittorrentTorrent { Hash = TorrentHash1, Name = "T", SavePath = "/x", State = "downloading", Progress = 0.5, Category = "other" };
        var qb = DownloadTestSupport.CreateQBittorrentClient([existingTorrent], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(0, 5, []));

        await runner.RunAsync();

        Assert.Equal(["dl1", "dl2", "dl2 with wedge"], downloads);
        Assert.NotNull(context.SelectedTorrents.Single(s => s.MamId == 2).StartedAt);
    }

    [Fact]
    public async Task RunAsync_SecondTorrentInSameRun_SeesFirstsUnsatConsumption_WithoutSecondAccountFetch()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio, downloadLink: "dl1"));
        await Task.Delay(1);
        context.SelectedTorrents.Add(BuildSelected(2, SelectedTorrentCost.Ratio, downloadLink: "dl2"));
        await context.SaveChangesAsync();

        // 2 free slots with a buffer of 1: the first torrent fits (2 > 1), and starting it leaves 1, which no longer does.
        const string accountJson = """
            {"ratio":5.0,"uploaded_bytes":1000000,"downloaded_bytes":0,"wedges":10,"uid":1,"snatch_summary":{"unsat":{"count":18,"limit":20}}}
            """;
        var accountStateFetchCount = 0;
        var mam = DownloadTestSupport.CreateMamClient(accountJson, request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("jsonLoad.php"))
            {
                accountStateFetchCount++;
            }

            if (!path.Contains("download.php"))
            {
                return null;
            }

            var dlHash = path.Split("download.php/")[1].Split('?')[0];
            return DownloadResponse(dlHash == "dl1" ? TorrentBytes1 : TorrentBytes2);
        });
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: new SafetyBuffers(1, 0, []));

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(1, started);
        Assert.Equal(1, accountStateFetchCount);
    }

    [Fact]
    public async Task RunAsync_SuccessfulRetry_ClearsPriorGrabberError()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.Add(BuildSelected(1, SelectedTorrentCost.Ratio));
        context.ErroredTorrents.Add(new ErroredTorrentEntity
        {
            Stage = ErrorStage.Grabber,
            Key = "1",
            ErrorText = "previous failure",
            OccurredAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        var mam = DownloadTestSupport.CreateMamClient(DownloadTestSupport.DefaultAccountStateJson, request =>
            request.RequestUri!.AbsolutePath.Contains("download.php") ? DownloadResponse(TorrentBytes1) : null);
        var qb = DownloadTestSupport.CreateQBittorrentClient([], []);
        var runner = new DownloadRunner(context, new EventStore(context), mam, new MamAccessGate(), [qb], new DownloadRunnerOptions(MinRatio: 2, AddTorrentsStopped: false), safetyBuffers: NoBuffers);

        var started = (await runner.RunAsync()).Started;

        Assert.Equal(1, started);
        Assert.Empty(context.ErroredTorrents);
    }
}
