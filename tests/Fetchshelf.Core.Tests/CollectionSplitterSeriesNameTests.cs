using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;

namespace Fetchshelf.Core.Tests;

/// <summary>The series a split collection's books get: chosen by hand, or with the collection's edition (plan <c>collection-series-name.md</c>).</summary>
public class CollectionSplitterSeriesNameTests
{
    private static readonly IReadOnlyList<string> EbookTypes = ["epub", "pdf", "cbz", "cbr"];

    private static TorrentMetadata Collection(string title, Series? series = null, Edition? edition = null, MediaType mediaType = MediaType.ComicBook) => new()
    {
        MamId = 4242,
        VipStatus = VipStatus.NotVip,
        MediaType = mediaType,
        LegacyCategory = LegacyCategory.EbookComicsGraphicNovels,
        Language = Language.English,
        Title = title,
        Authors = ["Ann Artist"],
        Series = series is null ? [] : [series],
        Edition = edition,
        MetadataSource = MetadataSource.Mam,
        UploadTime = DateTimeOffset.UtcNow,
    };

    private static List<TorrentFileEntry> Files(params string[] paths) => paths.Select(p => new TorrentFileEntry(p, 100)).ToList();

    /// <summary>A range from MAM: Lantern 1-3, one book each.</summary>
    private static readonly List<TorrentFileEntry> RangeFiles = Files("L/Lantern Book 01.cbz", "L/Lantern Book 02.cbz", "L/Lantern Book 03.cbz");

    private static List<string?> SeriesOf(CollectionSplit split) => split.Books!.Select(b => b.Metadata.Series.FirstOrDefault()?.Name).ToList();

    [Fact]
    public void WithoutANameOrAnEdition_TheSeriesStays()
    {
        var split = CollectionSplitter.Analyze(Collection("Lantern", SeriesParser.Parse("Lantern", "1-3")), RangeFiles, EbookTypes);

        Assert.Equal(["Lantern", "Lantern", "Lantern"], SeriesOf(split));
        Assert.Null(split.Renamed);
    }

    [Fact]
    public void AnEditionInTheTitle_GoesIntoTheSeries_KeepingTheNumbersAndTitles()
    {
        var split = CollectionSplitter.Analyze(
            Collection("Lantern", SeriesParser.Parse("Lantern", "1-3"), new Edition("Deluxe Edition", 0)), RangeFiles, EbookTypes);

        Assert.Equal(["Lantern (Deluxe Edition)", "Lantern (Deluxe Edition)", "Lantern (Deluxe Edition)"], SeriesOf(split));
        Assert.Equal(["1", "2", "3"], split.Books!.Select(b => b.Metadata.Series[0].Entries[0].Display));
        Assert.Equal(new SeriesRename("Lantern", "Lantern (Deluxe Edition)", ByHand: false), split.Renamed);
        Assert.All(split.Books!, b => Assert.Equal("Deluxe Edition", b.Metadata.Edition?.Label)); // the books keep their edition
    }

    [Fact]
    public void ANameByHand_WinsOverTheEdition()
    {
        var split = CollectionSplitter.Analyze(
            Collection("Lantern", SeriesParser.Parse("Lantern", "1-3"), new Edition("Deluxe Edition", 0)), RangeFiles, EbookTypes,
            seriesName: "  Lantern Deluxe ");

        Assert.Equal(["Lantern Deluxe", "Lantern Deluxe", "Lantern Deluxe"], SeriesOf(split));
        Assert.Equal(new SeriesRename("Lantern", "Lantern Deluxe", ByHand: true), split.Renamed);
    }

    [Fact]
    public void ANameByHand_ThatIsTheSeriesOwn_TurnsTheEditionOff()
    {
        var split = CollectionSplitter.Analyze(
            Collection("Lantern", SeriesParser.Parse("Lantern", "1-3"), new Edition("Deluxe Edition", 0)), RangeFiles, EbookTypes, seriesName: "Lantern");

        Assert.Equal(["Lantern", "Lantern", "Lantern"], SeriesOf(split));
        Assert.Null(split.Renamed);
    }

    [Fact]
    public void ASeriesThatNamesTheEditionAlready_IsNotDoubled()
    {
        var split = CollectionSplitter.Analyze(
            Collection("Lantern", SeriesParser.Parse("Lantern Deluxe Edition", "1-3"), new Edition("Deluxe Edition", 0)), RangeFiles, EbookTypes);

        Assert.All(SeriesOf(split), s => Assert.Equal("Lantern Deluxe Edition", s));
        Assert.Null(split.Renamed);
    }

    [Fact]
    public void ASeriesNumberedInItsFileNames_IsRenamed_AndAnotherSeriesAmongTheFilesIsNot()
    {
        var split = CollectionSplitter.Analyze(
            Collection("Lantern Complete", edition: new Edition("Omnibus", 0)),
            Files("L/Lantern 001.cbr", "L/Lantern 002.cbr", "L/Lantern 003.cbr", "L/Lantern Annual 01.cbr"),
            EbookTypes);

        Assert.Equal(SplitStrategy.NumberedSeries, split.Strategy);
        Assert.Equal(["Lantern (Omnibus)", "Lantern (Omnibus)", "Lantern (Omnibus)", "Lantern Annual"], SeriesOf(split));
    }

    [Fact]
    public void AReadingOrder_IsRenamedByHand()
    {
        var split = CollectionSplitter.Analyze(
            Collection("Nightfall Reading Order"),
            Files("R/001_Saga 1.cbr", "R/002_Saga 2.cbr", "R/003_Saga 3.cbr", "R/004_Lantern - First Light.cbr"),
            EbookTypes,
            seriesName: "Nightfall in Order");

        Assert.Equal(SplitStrategy.ReadingOrder, split.Strategy);
        Assert.All(SeriesOf(split), s => Assert.Equal("Nightfall in Order", s));
    }

    [Fact]
    public void AMagazineRun_GetsNoEdition_ButANameByHand()
    {
        var run = Collection("Lantern Monthly", SeriesParser.Parse("Lantern Monthly", ""), new Edition("UK Edition", 0), MediaType.PeriodicalEbook);
        var files = Files("M/Lantern Monthly Issue 1.pdf", "M/Lantern Monthly Issue 2.pdf", "M/Lantern Monthly Issue 3.pdf");

        var plain = CollectionSplitter.Analyze(run, files, EbookTypes);
        var named = CollectionSplitter.Analyze(run, files, EbookTypes, seriesName: "Lantern Monthly UK");

        Assert.Equal(SplitStrategy.MagazineRun, plain.Strategy);
        Assert.All(SeriesOf(plain), s => Assert.Equal("Lantern Monthly", s));
        Assert.All(SeriesOf(named), s => Assert.Equal("Lantern Monthly UK", s));
    }

    [Fact]
    public void ABundle_HasNoSeriesToName()
    {
        var split = CollectionSplitter.Analyze(
            Collection("Illustrated Classics", edition: new Edition("Deluxe Edition", 0), mediaType: MediaType.Ebook) with
            {
                Authors = ["Jane Austen", "Charles Dickens", "George Eliot"],
            },
            Files("C/Austen, Jane - Emma.pdf", "C/Charles Dickens - Bleak House.pdf", "C/Eliot, George - Middlemarch.pdf"),
            EbookTypes,
            seriesName: "Classics");

        Assert.Equal(SplitStrategy.Bundle, split.Strategy);
        Assert.All(SeriesOf(split), Assert.Null);
        Assert.Null(split.Renamed);
    }

    [Fact]
    public void MainSeries_IsTheOneMostBooksAreIn()
    {
        static TorrentMetadata Book(string? series) =>
            Collection("x", series is null ? null : new Series { Name = series, Entries = [] });

        Assert.Equal("Lantern", CollectionSplitter.MainSeries([Book("Lantern Annual"), Book("Lantern"), Book("Lantern"), Book(null)]));
        Assert.Null(CollectionSplitter.MainSeries([Book(null)]));
    }
}
