using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader.Tests;

public sealed class SelectionRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-selection-runner-tests-").FullName;

    private string DbPath => Path.Combine(_root, "test.db");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static SelectionRunner CreateRunner(FetchshelfDbContext context, IReadOnlyList<TagRule>? tagRules = null) =>
        new(context, new EventStore(context), tagRules ?? [], SelectionTestSupport.PreferenceLists);

    private static Task<SelectionOutcome> Process(
        SelectionRunner runner,
        Fetchshelf.Clients.Mam.MamTorrentRecord record,
        ConfiguredCost cost = ConfiguredCost.Free,
        DownloadPlacement? placement = null,
        string? grabberName = "test-grabber") =>
        runner.ProcessCandidateAsync(record, MamTorrentMapper.Map(record), [], cost, placement ?? DownloadPlacement.None, grabberName);

    /// <summary>
    /// Two libraries on the "ebooks" category, split by fiction: novels in epub only, nonfiction in epub or pdf; and a
    /// "comics" library with pdf. The global list (<see cref="SelectionTestSupport.PreferenceLists"/>) has epub and pdf.
    /// </summary>
    private static SelectionLibraries Libraries(Func<string?, string, string>? mapSavePath = null) => new(
        [
            new SelectionLibrary(
                new LibraryMatchRule
                {
                    Category = "ebooks",
                    Genres = new GenreCondition(new HashSet<GenreCategory>(), new HashSet<GenreCategory>(), FictionCategory.Fiction),
                },
                new LibraryFormatLists(null, ["epub"])),
            new SelectionLibrary(
                new LibraryMatchRule { Category = "ebooks" },
                new LibraryFormatLists(null, ["epub", "pdf"])),
            new SelectionLibrary(
                new LibraryMatchRule { DownloadDir = "/downloads/comics" },
                new LibraryFormatLists(null, ["cbz", "pdf"])),
        ],
        mapSavePath ?? ((_, path) => path));

    private static MamTorrentRecord Ebook(long mamId, string fileType, MediaType mediaType = MediaType.Ebook, FictionCategory fiction = FictionCategory.Fiction) =>
        SelectionTestSupport.BuildRecord(mamId: mamId, fileTypes: [fileType]) with
        {
            MediaTypeId = (int)mediaType,
            LegacyCategoryId = (int)LegacyCategory.EbookGeneralFiction,
            FictionCategoryId = (int)fiction,
        };

    [Fact]
    public async Task ProcessCandidateAsync_AJobsSelection_GoesInAtTheBottom_OneByHand_AtTheTop()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);

        await Process(runner, Ebook(1, "epub") with { Title = "First" }, ConfiguredCost.Ratio);
        await Process(runner, Ebook(2, "epub") with { Title = "Second" }, ConfiguredCost.Ratio);
        var byHand = Ebook(3, "epub") with { Title = "Third" };
        await runner.ProcessCandidateAsync(byHand, MamTorrentMapper.Map(byHand), [], ConfiguredCost.Ratio, DownloadPlacement.None, "Manual search", byHand: true);

        Assert.Equal([3, 1, 2], (await SelectionQueue.PendingAsync(context)).Select(s => s.MamId));
    }

    [Fact]
    public async Task ProcessCandidateAsync_StoresWhetherItWasSelectedByHand()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);

        await Process(runner, Ebook(1, "epub") with { Title = "A job's" }, ConfiguredCost.Ratio);
        var byHand = Ebook(2, "epub") with { Title = "By hand" };
        await runner.ProcessCandidateAsync(byHand, MamTorrentMapper.Map(byHand), [], ConfiguredCost.Ratio, DownloadPlacement.None, "Follow: Someone", byHand: true);

        var selections = context.SelectedTorrents.AsNoTracking().ToDictionary(s => s.MamId, s => s.ByHand);
        Assert.False(selections[1]);
        Assert.True(selections[2]);
    }

    [Fact]
    public async Task ProcessCandidateAsync_ASelectionRemovedBefore_DoesntStopANewOne()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);
        await Process(runner, Ebook(1, "epub"), ConfiguredCost.Ratio);
        var first = context.SelectedTorrents.Single();
        first.RemovedAt = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync();

        var outcome = await Process(runner, Ebook(1, "epub"), ConfiguredCost.Ratio);

        Assert.Equal(SelectionOutcome.Selected, outcome);
        Assert.Equal(1, context.SelectedTorrents.Count(s => s.RemovedAt == null));
    }

    [Fact]
    public async Task ProcessCandidateAsync_AFormatItsLibraryDoesntLink_IsSkipped()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists, Libraries());

        var outcome = await Process(runner, Ebook(1, "pdf"), ConfiguredCost.Ratio, new DownloadPlacement(Category: "ebooks"));

        Assert.Equal(SelectionOutcome.NoPreferredFormat, outcome);
        Assert.Empty(context.SelectedTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_TheLibraryIsChosenByGenre_AsTheLinkJobChoosesIt()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists, Libraries());

        var novel = await Process(runner, Ebook(1, "epub"), ConfiguredCost.Ratio, new DownloadPlacement(Category: "ebooks"));
        var nonfiction = await Process(
            runner, Ebook(2, "pdf", fiction: FictionCategory.Nonfiction) with { Title = "Another Book" }, ConfiguredCost.Ratio, new DownloadPlacement(Category: "ebooks"));

        Assert.Equal((SelectionOutcome.Selected, SelectionOutcome.Selected), (novel, nonfiction));
    }

    [Theory]
    [InlineData("other", SelectionOutcome.Selected)]
    [InlineData(null, SelectionOutcome.NoPreferredFormat)]
    public async Task ProcessCandidateAsync_ALibraryBySavePath_IsFoundThroughTheClientsPathMapping(string? client, SelectionOutcome expected)
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        // Only the client "other" sees the comics folder as /qbt/comics. The global list has no cbz, the comics library has.
        var libraries = Libraries((name, path) => name == "other" ? path.Replace("/qbt", "/downloads", StringComparison.Ordinal) : path);
        var runner = new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists, libraries);
        var comic = Ebook(1, "cbz", MediaType.ComicBook) with { LegacyCategoryId = (int)LegacyCategory.EbookComicsGraphicNovels };

        var outcome = await Process(runner, comic, ConfiguredCost.Ratio, new DownloadPlacement(Client: client, SavePath: "/qbt/comics"));

        Assert.Equal(expected, outcome);
    }

    [Fact]
    public async Task ProcessCandidateAsync_NoLibraryTakesIt_UsesTheGlobalList()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = new SelectionRunner(context, new EventStore(context), [], SelectionTestSupport.PreferenceLists, Libraries());

        var outcome = await Process(runner, Ebook(1, "pdf"), ConfiguredCost.Ratio, new DownloadPlacement(Category: "elsewhere"));

        Assert.Equal(SelectionOutcome.Selected, outcome);
    }

    [Fact]
    public async Task ProcessCandidateAsync_IgnoredMamId_ReturnsIgnored()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 7);
        var runner = CreateRunner(context);

        var outcome = await runner.ProcessCandidateAsync(
            record, MamTorrentMapper.Map(record), [7], ConfiguredCost.Free, DownloadPlacement.None, null);

        Assert.Equal(SelectionOutcome.Ignored, outcome);
        Assert.Empty(context.SelectedTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_AlreadySelected_RefreshesInPlace()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 1, isVip: true);
        var metadata = MamTorrentMapper.Map(record);
        context.SelectedTorrents.Add(new SelectedTorrentEntity
        {
            MamId = 1,
            DownloadLink = "old",
            CostDecision = "Ratio",
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(metadata),
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(metadata.Title),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        var runner = CreateRunner(context);
        var outcome = await Process(runner, record);

        Assert.Equal(SelectionOutcome.RefreshedSelected, outcome);
        Assert.Single(context.SelectedTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_AlreadyInLibrary_RecordsUpdatedEventOnChange()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var oldRecord = SelectionTestSupport.BuildRecord(mamId: 1, title: "Old Title");
        var oldMetadata = MamTorrentMapper.Map(oldRecord);
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash1",
            MamId = 1,
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(oldMetadata.Title),
            Title = oldMetadata.Title,
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(oldMetadata),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        var newRecord = SelectionTestSupport.BuildRecord(mamId: 1, title: "New Title");
        var runner = CreateRunner(context);
        var outcome = await Process(runner, newRecord);

        Assert.Equal(SelectionOutcome.RefreshedLibrary, outcome);
        Assert.Single(context.Events);
        Assert.Equal("New Title", context.Torrents.Single().Title);
    }

    [Fact]
    public async Task ProcessCandidateAsync_AlreadyInLibraryWithDetailsEditedByHand_KeepsTheEdits()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 1);
        var edited = MamTorrentMapper.Map(record) with { Title = "Edited Title", MetadataSource = Fetchshelf.Core.Metadata.MetadataSource.Manual };
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash1",
            MamId = 1,
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(edited.Title),
            Title = edited.Title,
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(edited),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        var outcome = await Process(CreateRunner(context), record);

        Assert.Equal(SelectionOutcome.RefreshedLibrary, outcome);
        context.ChangeTracker.Clear();
        Assert.Equal("Edited Title", (await context.Torrents.SingleAsync()).Title);
        Assert.Empty(context.Events);
    }

    [Fact]
    public async Task ProcessCandidateAsync_MetadataOnlyAdd_NotInLibrary_CreatesEntry()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 1);
        var runner = CreateRunner(context);

        var outcome = await Process(runner, record, cost: ConfiguredCost.MetadataOnlyAdd);

        Assert.Equal(SelectionOutcome.MetadataOnlyCreated, outcome);
        var entry = Assert.Single(context.Torrents);
        Assert.Equal("mam:1", entry.Id);
    }

    [Fact]
    public async Task ProcessCandidateAsync_MetadataOnly_NotInLibrary_StopsWithoutCreating()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 1);
        var runner = CreateRunner(context);

        var outcome = await Process(runner, record, cost: ConfiguredCost.MetadataOnly);

        Assert.Equal(SelectionOutcome.MetadataOnlyStop, outcome);
        Assert.Empty(context.Torrents);
        Assert.Empty(context.SelectedTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_MetadataOnlyAdd_IgnoresBadFormat()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["exe"]);
        var runner = CreateRunner(context);

        var outcome = await Process(runner, record, cost: ConfiguredCost.MetadataOnlyAdd);

        Assert.Equal(SelectionOutcome.MetadataOnlyCreated, outcome);
    }

    [Fact]
    public async Task ProcessCandidateAsync_NoPreferredFormat_IsSkipped()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["exe"]);
        var runner = CreateRunner(context);

        var outcome = await Process(runner, record, cost: ConfiguredCost.Ratio);

        Assert.Equal(SelectionOutcome.NoPreferredFormat, outcome);
        Assert.Empty(context.SelectedTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_WorseDuplicateOfSelected_IsSkipped()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var existingRecord = SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["m4b"]);
        var existingMetadata = MamTorrentMapper.Map(existingRecord);
        context.SelectedTorrents.Add(new SelectedTorrentEntity
        {
            MamId = 1,
            DownloadLink = "x",
            CostDecision = "Ratio",
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(existingMetadata),
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(existingMetadata.Title),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        // A second author/narrator with worse-ranked format (mp3 ranks worse than m4b).
        var candidateRecord = SelectionTestSupport.BuildRecord(mamId: 2, fileTypes: ["mp3"]);
        var runner = CreateRunner(context);

        var outcome = await Process(runner, candidateRecord, cost: ConfiguredCost.Ratio);

        Assert.Equal(SelectionOutcome.DuplicateOfSelected, outcome);
        Assert.Single(context.DuplicateTorrents);
        Assert.Single(context.SelectedTorrents.Where(s => s.RemovedAt == null));
    }

    [Fact]
    public async Task ProcessCandidateAsync_BetterCandidate_ReplacesSelectedAndProceeds()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var existingRecord = SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["mp3"]);
        var existingMetadata = MamTorrentMapper.Map(existingRecord);
        context.SelectedTorrents.Add(new SelectedTorrentEntity
        {
            MamId = 1,
            DownloadLink = "x",
            CostDecision = "Ratio",
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(existingMetadata),
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(existingMetadata.Title),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        var candidateRecord = SelectionTestSupport.BuildRecord(mamId: 2, fileTypes: ["m4b"], isFree: true);
        var runner = CreateRunner(context);

        var outcome = await Process(runner, candidateRecord, cost: ConfiguredCost.Ratio);

        Assert.Equal(SelectionOutcome.Selected, outcome);
        Assert.Single(context.DuplicateTorrents);
        var activeSelections = context.SelectedTorrents.Where(s => s.RemovedAt == null).ToList();
        Assert.Single(activeSelections);
        Assert.Equal(2, activeSelections[0].MamId);
    }

    [Fact]
    public async Task ProcessCandidateAsync_DifferentRussianBookBySameAuthorInLibrary_IsSelected()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var libraryRecord = SelectionTestSupport.BuildRecord(mamId: 1, title: "Война и мир", authorName: "Лев Толстой", fileTypes: ["m4b"]);
        var libraryMetadata = MamTorrentMapper.Map(libraryRecord);
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash1",
            MamId = 1,
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(libraryMetadata.Title),
            Title = libraryMetadata.Title,
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(libraryMetadata),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        var candidateRecord = SelectionTestSupport.BuildRecord(mamId: 2, title: "Анна Каренина", authorName: "Лев Толстой", fileTypes: ["m4b"]);
        var outcome = await Process(CreateRunner(context), candidateRecord, cost: ConfiguredCost.Ratio);

        Assert.Equal(SelectionOutcome.Selected, outcome);
        Assert.Empty(context.DuplicateTorrents);
    }

    [Theory]
    [InlineData("linked", SelectionOutcome.SelectedAsUpgrade)]
    [InlineData("replaced", SelectionOutcome.Selected)]
    [InlineData("unlinked", SelectionOutcome.Selected)]
    [InlineData("not linked", SelectionOutcome.Selected)]
    public async Task ProcessCandidateAsync_BetterThanTheLibrarysCopy_IsSelectedAsAnUpgrade_OnlyOfACopyInTheLibrary(string state, SelectionOutcome expected)
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var libraryMetadata = MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["mp3"]));
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash1",
            MamId = 1,
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(libraryMetadata.Title),
            Title = libraryMetadata.Title,
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(libraryMetadata),
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = state is "linked" or "replaced" ? "/library/The Way of Kings" : null,
            UnlinkedAt = state == "unlinked" ? DateTimeOffset.UtcNow : null,
            ReplacedWithTorrentId = state == "replaced" ? "hash0" : null,
        });
        await context.SaveChangesAsync();

        var outcome = await Process(CreateRunner(context), SelectionTestSupport.BuildRecord(mamId: 2, fileTypes: ["m4b"]), cost: ConfiguredCost.Ratio);

        Assert.Equal(expected, outcome);
        Assert.True(outcome.IsSelected());
        Assert.Equal(2, Assert.Single(context.SelectedTorrents).MamId);
    }

    [Theory]
    [InlineData(new[] { "mp3", "m4b" }, false, SelectionOutcome.SelectedAsUpgrade)]
    [InlineData(new[] { "mp3" }, false, SelectionOutcome.NoPreferredFormat)]
    [InlineData(new[] { "mp3" }, true, SelectionOutcome.SelectedAsUpgrade)]
    public async Task ProcessCandidateAsync_ACopyInALibraryWithItsOwnList_IsComparedWithThatList(string[] globalAudio, bool passTheCopysList, SelectionOutcome expected)
    {
        // The library prefers m4b, the global list mp3: the m4b candidate is better than the library's mp3 copy.
        var libraryList = new[] { "m4b", "mp3" };
        var lists = SelectionTestSupport.PreferenceLists with
        {
            AudioTypes = globalAudio,
            Libraries = new Dictionary<string, LibraryFormatLists> { ["M4b First"] = new(libraryList, null) },
        };
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var libraryMetadata = MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["mp3"]));
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash1",
            MamId = 1,
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(libraryMetadata.Title),
            Title = libraryMetadata.Title,
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(libraryMetadata),
            MediaType = libraryMetadata.MediaType.ToString(),
            CreatedAt = DateTimeOffset.UtcNow,
            LibraryPath = "/library/The Way of Kings",
            LinkerName = "M4b First",
            ChosenAudioExtension = "mp3",
        });
        await context.SaveChangesAsync();
        var runner = new SelectionRunner(context, new EventStore(context), [], lists);
        var record = SelectionTestSupport.BuildRecord(mamId: 2, fileTypes: ["m4b"]);

        var outcome = await runner.ProcessCandidateAsync(
            record, MamTorrentMapper.Map(record), [], ConfiguredCost.Ratio, DownloadPlacement.None, "test-grabber", formatList: passTheCopysList ? libraryList : null);

        Assert.Equal(expected, outcome);
    }

    [Fact]
    public async Task ProcessCandidateAsync_DuplicateOfLibrary_IsSkipped()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var libraryRecord = SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["m4b"]);
        var libraryMetadata = MamTorrentMapper.Map(libraryRecord);
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash1",
            MamId = 1,
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(libraryMetadata.Title),
            Title = libraryMetadata.Title,
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(libraryMetadata),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();

        var candidateRecord = SelectionTestSupport.BuildRecord(mamId: 2, fileTypes: ["mp3"]);
        var runner = CreateRunner(context);

        var outcome = await Process(runner, candidateRecord, cost: ConfiguredCost.Ratio);

        Assert.Equal(SelectionOutcome.DuplicateOfLibrary, outcome);
        Assert.Single(context.DuplicateTorrents);
        Assert.Empty(context.SelectedTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_CategoryAndTags_ResolvedFromTagRules()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 1, isFree: true);
        var tagRule = new TagRule { Filter = new TorrentFilter(), Category = "rule-category", Tags = ["fiction"] };
        var runner = CreateRunner(context, [tagRule]);

        var outcome = await Process(runner, record, cost: ConfiguredCost.Ratio);

        Assert.Equal(SelectionOutcome.Selected, outcome);
        var selected = context.SelectedTorrents.Single();
        Assert.Equal("rule-category", selected.Category);
        Assert.Contains("fiction", selected.TagsJson!);
    }

    [Fact]
    public async Task ProcessCandidateAsync_ClientAndSavePath_StoredFromTheBlockElseTheRules()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 1, isFree: true);
        var tagRule = new TagRule { Filter = new TorrentFilter(), Client = "rule-client", SavePath = "/data/rule" };
        var runner = CreateRunner(context, [tagRule]);

        var outcome = await Process(runner, record, cost: ConfiguredCost.Ratio, placement: new DownloadPlacement(Client: "block-client"));

        Assert.Equal(SelectionOutcome.Selected, outcome);
        var selected = context.SelectedTorrents.Single();
        Assert.Equal("block-client", selected.ClientName);
        Assert.Equal("/data/rule", selected.SavePath);
    }

    [Fact]
    public async Task ProcessCandidateAsync_ConfiguredFreeAndNonFreeTorrent_RejectsIt()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var record = SelectionTestSupport.BuildRecord(mamId: 1, isVip: false, isPersonalFreeleech: false, isFree: false);
        var runner = CreateRunner(context);

        var outcome = await Process(runner, record, cost: ConfiguredCost.Free);

        Assert.Equal(SelectionOutcome.CostNotFree, outcome);
        Assert.Empty(context.SelectedTorrents);
    }

    [Fact]
    public async Task Details_ListWhatWasSelected_AndWhatWasTurnedDownForAReasonWorthSeeing()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);

        await Process(runner, SelectionTestSupport.BuildRecord(mamId: 1, title: "Free Book", isFree: true));
        await Process(runner, SelectionTestSupport.BuildRecord(mamId: 2, title: "Paid Book"));
        await Process(runner, SelectionTestSupport.BuildRecord(mamId: 3, title: "Odd Format", fileTypes: ["xyz"], isFree: true));
        await runner.ProcessCandidateAsync(SelectionTestSupport.BuildRecord(mamId: 4), MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: 4)), [4], ConfiguredCost.Free, DownloadPlacement.None, null);

        Assert.Equal(
            [
                "Selected: Free Book by Brandon Sanderson (m4b, 100.0 MiB) - MAM 1",
                "Skipped, not free: Paid Book by Brandon Sanderson (m4b, 100.0 MiB) - MAM 2",
                "Skipped, no preferred format: Odd Format by Brandon Sanderson (xyz, 100.0 MiB) - MAM 3",
            ],
            runner.Details);
    }

    [Fact]
    public async Task Details_ListingEveryCandidate_AlsoListThoseAlreadySelectedInTheLibraryOrIgnored()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var owned = MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: 5, title: "Owned Book"));
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash5",
            MamId = 5,
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(owned.Title),
            Title = owned.Title,
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(owned),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();
        var runner = CreateRunner(context);
        runner.ListsEveryCandidate = true;

        await Process(runner, SelectionTestSupport.BuildRecord(mamId: 1, title: "Free Book", isFree: true));
        await Process(runner, SelectionTestSupport.BuildRecord(mamId: 1, title: "Free Book", isFree: true));
        await Process(runner, SelectionTestSupport.BuildRecord(mamId: 5, title: "Owned Book", isFree: true));
        var ignored = SelectionTestSupport.BuildRecord(mamId: 4, title: "Ignored Book");
        await runner.ProcessCandidateAsync(ignored, MamTorrentMapper.Map(ignored), [4], ConfiguredCost.Free, DownloadPlacement.None, null);
        runner.AddSkippedDetail("could not be read (unknown category 999)", SelectionTestSupport.BuildRecord(mamId: 6, title: "Odd Book"), null);

        Assert.Equal(
            [
                "Selected: Free Book by Brandon Sanderson (m4b, 100.0 MiB) - MAM 1",
                "Skipped, already selected: Free Book by Brandon Sanderson (m4b, 100.0 MiB) - MAM 1",
                "Skipped, already in the library: Owned Book by Brandon Sanderson (m4b, 100.0 MiB) - MAM 5",
                "Skipped, in ignore_torrents: Ignored Book by Brandon Sanderson (m4b, 100.0 MiB) - MAM 4",
                "Skipped, could not be read (unknown category 999): Odd Book - MAM 6",
            ],
            runner.Details);
    }

    [Fact]
    public async Task Details_InADryRun_SayWouldSelect()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);

        await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 1, title: "Free Book", isFree: true));

        Assert.Equal(["Would select: Free Book by Brandon Sanderson (m4b, 100.0 MiB) - MAM 1"], runner.Details);
    }

    [Fact]
    public async Task Details_TurnedDownAreCappedAt50_AndTheRestCounted()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);

        for (var i = 1; i <= 60; i++)
        {
            await Process(runner, SelectionTestSupport.BuildRecord(mamId: i, title: $"Paid {i}"));
        }

        Assert.Equal(51, runner.Details.Count);
        Assert.Equal("And 10 more not listed.", runner.Details[^1]);
    }

    private static Task<SelectionOutcome> DryRun(SelectionRunner runner, MamTorrentRecord record, ConfiguredCost cost = ConfiguredCost.Ratio) =>
        runner.ProcessCandidateAsync(record, MamTorrentMapper.Map(record), [], cost, DownloadPlacement.None, "test-grabber", dryRun: true);

    private static async Task AddSelectedAsync(FetchshelfDbContext context, MamTorrentRecord record)
    {
        var metadata = MamTorrentMapper.Map(record);
        context.SelectedTorrents.Add(new SelectedTorrentEntity
        {
            MamId = record.MamId,
            DownloadLink = "x",
            CostDecision = "Ratio",
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(metadata),
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(metadata.Title),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task ProcessCandidateAsync_DryRunOfASelectableTorrent_ReturnsSelectedAndWritesNothing()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);

        var outcome = await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 1));

        Assert.Equal(SelectionOutcome.Selected, outcome);
        Assert.Empty(context.SelectedTorrents);
        Assert.Empty(context.DuplicateTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_DryRunOfANonFreeTorrentWithFreeCost_StillReportsCostNotFree()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);

        var outcome = await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 1), cost: ConfiguredCost.Free);

        Assert.Equal(SelectionOutcome.CostNotFree, outcome);
    }

    [Fact]
    public async Task ProcessCandidateAsync_DryRunOfAWorseDuplicate_RecordsNoDuplicate()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        await AddSelectedAsync(context, SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["m4b"]));
        var runner = CreateRunner(context);

        var outcome = await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 2, fileTypes: ["mp3"]));

        Assert.Equal(SelectionOutcome.DuplicateOfSelected, outcome);
        Assert.Empty(context.DuplicateTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_DryRunOfABetterCandidate_LeavesTheExistingSelectionInPlace()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        await AddSelectedAsync(context, SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["mp3"]));
        var runner = CreateRunner(context);

        var outcome = await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 2, fileTypes: ["m4b"]));

        Assert.Equal(SelectionOutcome.Selected, outcome);
        var selection = Assert.Single(context.SelectedTorrents.AsNoTracking());
        Assert.Equal(1, selection.MamId);
        Assert.Null(selection.RemovedAt);
        Assert.Empty(context.DuplicateTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_DryRunFindingTheSameBookTwiceInOneRun_ReportsTheSecondAsADuplicate()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);

        var first = await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["m4b"]));
        var second = await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 2, fileTypes: ["mp3"]));
        var sameIdAgain = await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 1, fileTypes: ["m4b"]));

        Assert.Equal(SelectionOutcome.Selected, first);
        Assert.Equal(SelectionOutcome.DuplicateOfSelected, second);
        Assert.Equal(SelectionOutcome.RefreshedSelected, sameIdAgain);
        Assert.Empty(context.SelectedTorrents);
    }

    [Fact]
    public async Task ProcessCandidateAsync_DryRunOfALibraryTorrentWithChangedMetadata_ChangesNothing()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var oldMetadata = MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: 1, title: "Old Title"));
        context.Torrents.Add(new TorrentEntity
        {
            Id = "hash1",
            MamId = 1,
            NormalizedTitleKey = Fetchshelf.Core.Metadata.TitleNormalizer.Normalize(oldMetadata.Title),
            Title = oldMetadata.Title,
            MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(oldMetadata),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();
        var runner = CreateRunner(context);

        var outcome = await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 1, title: "New Title"));

        Assert.Equal(SelectionOutcome.RefreshedLibrary, outcome);
        Assert.Equal("Old Title", context.Torrents.AsNoTracking().Single().Title);
        Assert.Empty(context.Events);
    }

    [Fact]
    public async Task ProcessCandidateAsync_DryRunWithMetadataOnlyAdd_CreatesNoEntry()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var runner = CreateRunner(context);

        var outcome = await DryRun(runner, SelectionTestSupport.BuildRecord(mamId: 1), cost: ConfiguredCost.MetadataOnlyAdd);

        Assert.Equal(SelectionOutcome.MetadataOnlyCreated, outcome);
        Assert.Empty(context.Torrents);
    }
}
