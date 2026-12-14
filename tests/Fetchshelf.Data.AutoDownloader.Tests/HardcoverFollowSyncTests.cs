using Fetchshelf.Clients.Hardcover;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader.Tests;

/// <summary>`[follow] hardcover_authors` and `hardcover_series`: what is followed on Hardcover followed here, under MAM's names.</summary>
public sealed class HardcoverFollowSyncTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-hardcover-follow-sync-tests-").FullName;

    private string DbPath => Path.Combine(_root, "test.db");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeSource(params HardcoverFollow[] follows) : IHardcoverFollowSource
    {
        public List<HardcoverFollow> Follows { get; } = [.. follows];

        public Task<IReadOnlyList<HardcoverFollow>> GetFollowedAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HardcoverFollow>>(Follows.ToList());
    }

    private static HardcoverFollow Author(long id, string name) => new(HardcoverFollowKind.Author, id, name);

    private static HardcoverFollow Series(long id, string name) => new(HardcoverFollowKind.Series, id, name);

    private static FollowSettings Settings(
        FollowSyncMode authors = FollowSyncMode.Follow, FollowSyncMode series = FollowSyncMode.Auto, params HardcoverNameEntry[] names) =>
        new() { HardcoverAuthors = authors, HardcoverSeries = series, HardcoverName = [.. names] };

    private Task<HardcoverFollowSyncSummary> SyncAsync(FetchshelfDbContext context, FakeSource source, FollowSettings settings, bool dryRun = false) =>
        new HardcoverFollowSync(context, source, settings, new Clock()).SyncAsync(dryRun);

    /// <summary>A torrent in the library by this author, in this series: the library's spelling of their names.</summary>
    private static void AddLibraryBook(FetchshelfDbContext context, long mamId, string author, string? series = null)
    {
        var metadata = MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: mamId, title: $"Book {mamId}", authorName: author))
            with
        { Series = series is null ? [] : [SeriesParser.Parse(series, "1")] };
        context.Torrents.Add(new TorrentEntity
        {
            Id = $"hash{mamId}",
            MamId = mamId,
            Title = metadata.Title,
            NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = Now,
        });
        context.SaveChanges();
    }

    [Fact]
    public async Task FollowsWhatIsFollowedOnHardcover_EachKindInItsMode_MarkedAsFromHardcover()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);

        var summary = await SyncAsync(context, new FakeSource(Author(11, "Ada Quill"), Series(22, "Lantern")), Settings());

        Assert.Equal((2, 2, 0), (summary.Read, summary.Added, summary.Renamed));
        var follows = context.Follows.AsNoTracking().OrderBy(f => f.Kind).ToList();
        Assert.Equal(
            [(FollowKind.Series, "Lantern", FollowMode.Download, 22L), (FollowKind.Author, "Ada Quill", FollowMode.Watch, 11L)],
            follows.Select(f => (f.Kind, f.DisplayName, f.Mode, f.HardcoverId!.Value)));
        Assert.All(follows, f => Assert.Equal(FollowSource.Hardcover, f.Source));

        Assert.Equal(0, (await SyncAsync(context, new FakeSource(Author(11, "Ada Quill"), Series(22, "Lantern")), Settings())).Added);
    }

    [Fact]
    public async Task AKindWhoseSettingIsOff_IsLeftOut()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);

        var summary = await SyncAsync(context, new FakeSource(Author(11, "Ada Quill"), Series(22, "Lantern")), Settings(series: FollowSyncMode.Off));

        Assert.Equal((1, 1), (summary.Read, summary.Added));
        Assert.Equal(FollowKind.Author, Assert.Single(context.Follows).Kind);
    }

    [Fact]
    public async Task TheLibrarysSpelling_IsFollowed_AlsoForAnAuthorWithoutTheMiddleInitials()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        AddLibraryBook(context, 1, "Ada Quill-Dusk", "The Saga of Dusk");
        AddLibraryBook(context, 2, "Tide Nightfall");

        await SyncAsync(
            context, new FakeSource(Author(11, "Ada Quill Dusk"), Author(12, "Tide Q. Nightfall"), Series(22, "the saga of dusk")), Settings());

        Assert.Equal(
            ["Ada Quill-Dusk", "The Saga of Dusk", "Tide Nightfall"],
            context.Follows.AsNoTracking().Select(f => f.DisplayName).OrderBy(n => n).ToList());
    }

    [Fact]
    public async Task ANameBlock_GivesTheMamName_AndAnEmptyOne_LeavesItOut()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var settings = Settings(
            names:
            [
                new HardcoverNameEntry { Author = "a. quill", Mam = "Ada Quill" },
                new HardcoverNameEntry { Series = "The Lantern Cycle", Mam = "" },
            ]);

        await SyncAsync(context, new FakeSource(Author(11, "A. Quill"), Series(22, "The Lantern Cycle")), settings);

        var follow = Assert.Single(context.Follows.AsNoTracking());
        Assert.Equal(("Ada Quill", PersonNameKey.Of("Ada Quill"), 11L), (follow.DisplayName, follow.NameKey, follow.HardcoverId!.Value));
    }

    [Fact]
    public async Task AFollowThatExists_KeepsItsMode_AndOneStoppedByHand_IsNotFollowedAgain()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.Follows.Add(new FollowEntity
        {
            Kind = FollowKind.Series,
            NameKey = SeriesNameKey.Of("Lantern"),
            DisplayName = "Lantern",
            Mode = FollowMode.Ignore,
            CreatedAt = Now,
        });
        context.StoppedFollows.Add(new StoppedFollowEntity { Kind = FollowKind.Author, NameKey = PersonNameKey.Of("Ada Quill"), StoppedAt = Now });
        await context.SaveChangesAsync();

        var summary = await SyncAsync(context, new FakeSource(Author(11, "Ada Quill"), Series(22, "Lantern")), Settings());

        Assert.Equal(0, summary.Added);
        var follow = Assert.Single(context.Follows.AsNoTracking());
        Assert.Equal((FollowMode.Ignore, FollowSource.Manual), (follow.Mode, follow.Source));
    }

    [Fact]
    public async Task ANameBlockAddedLater_RenamesTheFollow_ForAFullSearch_AndDropsItsFindsToLookAt()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var source = new FakeSource(Author(11, "A. Quill"));
        await SyncAsync(context, source, Settings());
        var follow = context.Follows.Single();
        (follow.LastSearchedAt, follow.FullySearchedAt, follow.NothingOnMamAt) = (Now, Now, Now);
        context.FollowFinds.AddRange(
            new FollowFindEntity { FollowId = follow.Id, MamId = 1, Title = "Wrong", MediaSide = "Audio", Status = FollowFindStatus.New, FoundAt = Now, StatusAt = Now },
            new FollowFindEntity { FollowId = follow.Id, MamId = 2, Title = "Taken", MediaSide = "Audio", Status = FollowFindStatus.Selected, FoundAt = Now, StatusAt = Now });
        await context.SaveChangesAsync();

        var summary = await SyncAsync(context, source, Settings(names: [new HardcoverNameEntry { Author = "A. Quill", Mam = "Ada Quill" }]));

        Assert.Equal((0, 1), (summary.Added, summary.Renamed));
        var renamed = context.Follows.AsNoTracking().Single();
        Assert.Equal(("Ada Quill", PersonNameKey.Of("Ada Quill")), (renamed.DisplayName, renamed.NameKey));
        Assert.Equal((null, null, null), (renamed.LastSearchedAt, renamed.FullySearchedAt, renamed.NothingOnMamAt));
        Assert.Equal(2, context.FollowFinds.AsNoTracking().Single().MamId);
    }

    [Fact]
    public async Task ARenameOntoAFollowThatExists_DropsTheOneFromHardcover_AndTheOtherKeepsItsMode()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var source = new FakeSource(Author(11, "A. Quill"));
        await SyncAsync(context, source, Settings());
        context.Follows.Add(new FollowEntity
        {
            Kind = FollowKind.Author,
            NameKey = PersonNameKey.Of("Ada Quill"),
            DisplayName = "Ada Quill",
            Mode = FollowMode.Download,
            CreatedAt = Now,
        });
        await context.SaveChangesAsync();

        await SyncAsync(context, source, Settings(names: [new HardcoverNameEntry { Author = "A. Quill", Mam = "Ada Quill" }]));

        var kept = Assert.Single(context.Follows.AsNoTracking());
        Assert.Equal((FollowSource.Manual, FollowMode.Download), (kept.Source, kept.Mode));
    }

    [Fact]
    public async Task AFollowNoLongerOnHardcover_StaysFollowed_AndADryRunWritesNothing()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        await SyncAsync(context, new FakeSource(Author(11, "Ada Quill")), Settings());

        var dry = await SyncAsync(context, new FakeSource(Series(22, "Lantern")), Settings(), dryRun: true);

        Assert.Equal(1, dry.Added);
        Assert.Equal("Ada Quill", Assert.Single(context.Follows.AsNoTracking()).DisplayName);
    }

    [Fact]
    public async Task AnAuthorStoppedOnTheFollowingPage_IsNotFollowedAgain()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var source = new FakeSource(Author(11, "Ada Quill"));
        await SyncAsync(context, source, Settings());
        var service = new FollowService(
            context,
            new MamClient(new HttpClient(new FakeHttpMessageHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK))), new MamClientOptions { MamId = "c" }),
            new MamAccessGate(),
            new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists),
            Settings(),
            new Clock());

        await service.StopAsync(context.Follows.AsNoTracking().Single().Id);
        context.ChangeTracker.Clear();
        var summary = await SyncAsync(context, source, Settings());

        Assert.Equal(0, summary.Added);
        Assert.Empty(context.Follows);
        Assert.Equal(FollowKind.Author, Assert.Single(context.StoppedFollows).Kind);
    }
}
