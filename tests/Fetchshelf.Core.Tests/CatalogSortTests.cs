using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

/// <summary>The Books page's sorts: the Sort dropdown's and the list layout's column headings'.</summary>
public sealed class CatalogSortTests
{
    private static readonly DateTimeOffset Day = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static CatalogBook Book(
        string id, string? author = "Ann Leckie", string? series = null, decimal? number = null, MediaType mediaType = MediaType.Ebook,
        Language language = Language.English, int library = 0, long size = 100, int daysAgo = 0) => new()
        {
            Id = id,
            Title = id,
            Authors = author is null ? [] : [author],
            Series = series is null ? [] : [new CatalogSeries(series, number, number?.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            MediaType = mediaType,
            Language = language,
            Genres = [],
            AddedAt = Day.AddDays(-daysAgo),
            Folder = $"/books/{id}",
            LibraryIndex = library,
            AudioFiles = [],
            EbookFiles = [new CatalogFile($"{id}.epub", size, "epub")],
        };

    private static List<string> Ids(IReadOnlyList<CatalogBook> books, string sort, bool? descending = null, string? series = null, Func<int, string>? libraryName = null) =>
        CatalogSort.Apply(books, sort, descending, series, libraryName).Select(book => book.Id).ToList();

    [Fact]
    public void Author_ByTheFirst_IgnoringCase_BooksWithoutOneLastEitherWay()
    {
        IReadOnlyList<CatalogBook> books = [Book("none", author: null), Book("b", "brandon"), Book("a", "Ann Leckie")];

        Assert.Equal(["a", "b", "none"], Ids(books, CatalogSort.Author));
        Assert.Equal(["b", "a", "none"], Ids(books, CatalogSort.Author, descending: true));
    }

    [Fact]
    public void Series_ByNameThenNumber_BooksInNoneLast_AndOnASeriesPageItsOwnNumber()
    {
        IReadOnlyList<CatalogBook> books =
            [Book("radch-2", series: "Imperial Radch", number: 2), Book("alone"), Book("radch-1", series: "Imperial Radch", number: 1), Book("dune", series: "Dune", number: 1)];

        Assert.Equal(["dune", "radch-1", "radch-2", "alone"], Ids(books, CatalogSort.Series));
        Assert.Equal(["radch-2", "radch-1", "dune", "alone"], Ids(books, CatalogSort.Series, descending: true));
        // Only the series' own number counts there: a book of another series is as one in none.
        Assert.Equal(["radch-1", "radch-2", "alone", "dune"], Ids(books, CatalogSort.Series, series: "Imperial Radch"));
    }

    [Fact]
    public void SizeAndRecent_LargestAndNewestFirst_UnlessReversed()
    {
        IReadOnlyList<CatalogBook> books = [Book("small", size: 10, daysAgo: 1), Book("large", size: 1000, daysAgo: 3), Book("middle", size: 100, daysAgo: 2)];

        Assert.Equal(["large", "middle", "small"], Ids(books, CatalogSort.Size));
        Assert.Equal(["small", "middle", "large"], Ids(books, CatalogSort.Size, descending: false));
        Assert.Equal(["small", "middle", "large"], Ids(books, CatalogSort.Recent));
        Assert.Equal(["large", "middle", "small"], Ids(books, CatalogSort.Recent, descending: false));
    }

    [Fact]
    public void TypeLanguageAndLibrary_InTheirOrders()
    {
        IReadOnlyList<CatalogBook> books =
        [
            Book("swedish-ebook", mediaType: MediaType.Ebook, language: Language.Swedish, library: 1),
            Book("english-audiobook", mediaType: MediaType.Audiobook, language: Language.English, library: 0),
        ];
        string Name(int index) => index == 0 ? "Zebra" : "Alpha";

        Assert.Equal(["english-audiobook", "swedish-ebook"], Ids(books, CatalogSort.Type));
        Assert.Equal(["english-audiobook", "swedish-ebook"], Ids(books, CatalogSort.Language));
        Assert.Equal(["swedish-ebook", "english-audiobook"], Ids(books, CatalogSort.Library, libraryName: Name));
        Assert.Equal(["english-audiobook", "swedish-ebook"], Ids(books, CatalogSort.Library, descending: true, libraryName: Name));
    }

    [Fact]
    public void Ties_KeepTheViewsOwnOrder_InBothDirections()
    {
        IReadOnlyList<CatalogBook> books = [Book("first"), Book("second"), Book("third")];

        Assert.Equal(["first", "second", "third"], Ids(books, CatalogSort.Language));
        Assert.Equal(["first", "second", "third"], Ids(books, CatalogSort.Language, descending: true));
        Assert.Equal(["first", "second", "third"], Ids(books, CatalogSort.Size));
    }

    [Fact]
    public void KnownSorts_AndTheirNaturalDirections()
    {
        Assert.All(new[] { "recent", "title", "author", "series", "type", "language", "library", "size", "published" }, sort => Assert.True(CatalogSort.IsKnown(sort)));
        Assert.False(CatalogSort.IsKnown("rating"));
        Assert.False(CatalogSort.IsNaturallyDescending(CatalogSort.Published));
        Assert.True(CatalogSort.IsNaturallyDescending(CatalogSort.Size));
        Assert.False(CatalogSort.IsNaturallyDescending(CatalogSort.Title));
    }

    [Fact]
    public void Published_OldestFirstOrNewest_BooksWithoutAYearLast_TheNewestAddedFirstAmongThem()
    {
        IReadOnlyList<CatalogBook> books =
        [
            Book("none-old", daysAgo: 5),
            Book("1965") with { PublishedYear = 1965 },
            Book("none-new", daysAgo: 1),
            Book("1937") with { PublishedYear = 1937 },
        ];

        Assert.Equal(["1937", "1965", "none-new", "none-old"], Ids(books, CatalogSort.Published));
        Assert.Equal(["1965", "1937", "none-new", "none-old"], Ids(books, CatalogSort.Published, descending: true));
    }

    [Fact]
    public void Pages_FewestFirstOrMost_BooksWithoutThemLast_TheNewestAddedFirstAmongThem()
    {
        IReadOnlyList<CatalogBook> books =
        [
            Book("none-old", daysAgo: 5),
            Book("412") with { Pages = 412 },
            Book("none-new", daysAgo: 1),
            Book("96") with { Pages = 96 },
        ];

        Assert.True(CatalogSort.IsKnown(CatalogSort.Pages));
        Assert.Equal(["96", "412", "none-new", "none-old"], Ids(books, CatalogSort.Pages));
        Assert.Equal(["412", "96", "none-new", "none-old"], Ids(books, CatalogSort.Pages, descending: true));
    }
}
