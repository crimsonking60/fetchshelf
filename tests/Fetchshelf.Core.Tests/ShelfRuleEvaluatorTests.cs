using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public sealed class ShelfRuleEvaluatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static CatalogBook Book(
        string id, MediaType mediaType = MediaType.Ebook, string[]? authors = null, string[]? narrators = null, CatalogSeries[]? series = null,
        int daysAgo = 1, int library = 0, long size = 1024 * 1024, GenreCategory[]? genres = null, FictionCategory? fiction = null,
        Language language = Language.English, string? description = null) =>
        new()
        {
            Id = id,
            Title = id,
            Authors = authors ?? ["Ann Leckie"],
            Narrators = narrators ?? [],
            Series = series ?? [],
            Description = description,
            MediaType = mediaType,
            Language = language,
            Genres = [],
            GenreCategories = (genres ?? []).ToHashSet(),
            FictionCategory = fiction,
            AddedAt = Now.AddDays(-daysAgo),
            Folder = $"/books/{id}",
            LibraryIndex = library,
            AudioFiles = mediaType == MediaType.Audiobook ? [new CatalogFile($"{id}.m4b", size, "m4b")] : [],
            EbookFiles = mediaType == MediaType.Audiobook ? [] : [new CatalogFile($"{id}.epub", size, "epub")],
        };

    private static ShelfRuleContext Context(Dictionary<int, IReadOnlySet<string>>? shelves = null, string[]? libraries = null) =>
        new(Now, index => index switch { 0 => "Ebooks", 1 => "Audiobooks", _ => null }, shelves ?? [], libraries?.ToHashSet(StringComparer.OrdinalIgnoreCase));

    private static ShelfRule Rule(string field, string op, params string[] values) => new(field, op, values);

    private static ShelfRuleGroup All(params ShelfRuleNode[] rules) => new(ShelfRuleJoin.And, rules);

    private static ShelfRuleGroup Any(params ShelfRuleNode[] rules) => new(ShelfRuleJoin.Or, rules);

    private static List<string> Ids(IEnumerable<CatalogBook> books, ShelfRuleGroup rules, ShelfRuleContext? context = null) =>
        ShelfRuleEvaluator.Select(books, rules, context ?? Context()).Select(book => book.Id).ToList();

    [Fact]
    public void AnEmptyGroup_MatchesEveryBook()
    {
        Assert.Equal(["a", "b"], Ids([Book("a"), Book("b")], ShelfRuleGroup.Empty));
    }

    [Theory]
    [InlineData(ShelfRuleFields.Contains, "Moon", new[] { "The Moon Pool", "Moonfall" })]
    [InlineData(ShelfRuleFields.DoesNotContain, "moon", new[] { "Dune" })]
    [InlineData(ShelfRuleFields.EqualsOp, "dune", new[] { "Dune" })]
    [InlineData(ShelfRuleFields.StartsWith, "moon", new[] { "Moonfall" })]
    public void Title_ByEachOperator_IgnoringCase(string op, string value, string[] expected)
    {
        Assert.Equal(expected, Ids([Book("The Moon Pool"), Book("Moonfall"), Book("Dune")], All(Rule(ShelfRuleFields.Title, op, value))));
    }

    [Fact]
    public void Description_ABookWithoutOne_DoesNotContainAnything()
    {
        var books = new[] { Book("a", description: "A space opera."), Book("b") };

        Assert.Equal(["a"], Ids(books, All(Rule(ShelfRuleFields.Description, ShelfRuleFields.Contains, "space"))));
        Assert.Equal(["b"], Ids(books, All(Rule(ShelfRuleFields.Description, ShelfRuleFields.DoesNotContain, "space"))));
    }

    [Fact]
    public void Names_AnyOf_NoneOf_PartOfAName_AndMissing()
    {
        var books = new[]
        {
            Book("a", MediaType.Audiobook, authors: ["Ann Leckie"], narrators: ["Adjoa Andoh"]),
            Book("b", authors: ["Frank Herbert", "Brian Herbert"]),
            Book("c", authors: []),
        };

        Assert.Equal(["a", "b"], Ids(books, All(Rule(ShelfRuleFields.Author, ShelfRuleFields.IncludesAny, "ann leckie", "Brian Herbert"))));
        Assert.Equal(["a", "c"], Ids(books, All(Rule(ShelfRuleFields.Author, ShelfRuleFields.ExcludesAll, "Frank Herbert"))));
        Assert.Equal(["b"], Ids(books, All(Rule(ShelfRuleFields.Author, ShelfRuleFields.Contains, "herb"))));
        Assert.Equal(["c"], Ids(books, All(Rule(ShelfRuleFields.Author, ShelfRuleFields.IsEmpty))));
        Assert.Equal(["a"], Ids(books, All(Rule(ShelfRuleFields.Narrator, ShelfRuleFields.IsNotEmpty))));
    }

    [Fact]
    public void Series_AndItsNumber_AnyOfTheBooksSeries()
    {
        var books = new[]
        {
            Book("one", series: [new CatalogSeries("Imperial Radch", 1, "1")]),
            Book("three", series: [new CatalogSeries("Imperial Radch", 3, "3"), new CatalogSeries("Radch Universe", 5, "5")]),
            Book("none"),
        };

        Assert.Equal(["one", "three"], Ids(books, All(Rule(ShelfRuleFields.Series, ShelfRuleFields.IncludesAny, "Imperial Radch"))));
        Assert.Equal(["none"], Ids(books, All(Rule(ShelfRuleFields.Series, ShelfRuleFields.IsEmpty))));
        Assert.Equal(["three"], Ids(books, All(Rule(ShelfRuleFields.SeriesNumber, ShelfRuleFields.GreaterThan, "4"))));
        Assert.Equal(["one"], Ids(books, All(Rule(ShelfRuleFields.SeriesNumber, ShelfRuleFields.EqualsOp, "1"))));
        Assert.Equal(["one", "three"], Ids(books, All(new ShelfRule(ShelfRuleFields.SeriesNumber, ShelfRuleFields.InBetween, ["3"], "1"))));
    }

    [Fact]
    public void Picks_MediaTypeLanguageFictionLibraryAndFormat()
    {
        var books = new[]
        {
            Book("audio", MediaType.Audiobook, library: 1, fiction: FictionCategory.Fiction),
            Book("ebook", fiction: FictionCategory.Nonfiction, language: Language.Norwegian),
            Book("comic", MediaType.ComicBook),
        };

        Assert.Equal(["audio"], Ids(books, All(Rule(ShelfRuleFields.MediaType, ShelfRuleFields.EqualsOp, "Audiobook"))));
        Assert.Equal(["audio", "ebook"], Ids(books, All(Rule(ShelfRuleFields.MediaType, ShelfRuleFields.NotEquals, "ComicBook"))));
        Assert.Equal(["ebook"], Ids(books, All(Rule(ShelfRuleFields.Language, ShelfRuleFields.IncludesAny, "Norwegian"))));
        Assert.Equal(["comic"], Ids(books, All(Rule(ShelfRuleFields.Fiction, ShelfRuleFields.EqualsOp, ShelfRuleEvaluator.Neither))));
        Assert.Equal(["ebook", "comic"], Ids(books, All(Rule(ShelfRuleFields.Library, ShelfRuleFields.ExcludesAll, "audiobooks"))));
        Assert.Equal(["audio"], Ids(books, All(Rule(ShelfRuleFields.Format, ShelfRuleFields.IncludesAny, "M4B"))));
    }

    [Fact]
    public void Genres_AnyAllAndNone()
    {
        var fantasy = ((int)GenreCategory.Fantasy).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var horror = ((int)GenreCategory.Horror).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var books = new[] { Book("both", genres: [GenreCategory.Fantasy, GenreCategory.Horror]), Book("fantasy", genres: [GenreCategory.Fantasy]), Book("none") };

        Assert.Equal(["both", "fantasy"], Ids(books, All(Rule(ShelfRuleFields.Genre, ShelfRuleFields.IncludesAny, fantasy))));
        Assert.Equal(["both"], Ids(books, All(Rule(ShelfRuleFields.Genre, ShelfRuleFields.IncludesAll, fantasy, horror))));
        Assert.Equal(["fantasy", "none"], Ids(books, All(Rule(ShelfRuleFields.Genre, ShelfRuleFields.ExcludesAll, horror))));
    }

    [Fact]
    public void Size_InMebibytes()
    {
        var books = new[] { Book("small", size: 2 * 1024 * 1024), Book("large", size: 800L * 1024 * 1024) };

        Assert.Equal(["large"], Ids(books, All(Rule(ShelfRuleFields.Size, ShelfRuleFields.GreaterThan, "100"))));
        Assert.Equal(["small"], Ids(books, All(new ShelfRule(ShelfRuleFields.Size, ShelfRuleFields.InBetween, ["1"], "2"))));
    }

    [Fact]
    public void Added_CountsBackFromTheClock_OrBetweenDates()
    {
        var books = new[] { Book("week", daysAgo: 7), Book("year", daysAgo: 400) };

        Assert.Equal(["week"], Ids(books, All(new ShelfRule(ShelfRuleFields.Added, ShelfRuleFields.WithinLast, ["2"], Unit: "weeks"))));
        Assert.Equal(["year"], Ids(books, All(new ShelfRule(ShelfRuleFields.Added, ShelfRuleFields.OlderThan, ["6"], Unit: "months"))));
        Assert.Equal(["week"], Ids(books, All(new ShelfRule(ShelfRuleFields.Added, ShelfRuleFields.InBetween, ["2026-11-24"], "2026-11-20"))));
    }

    [Fact]
    public void Shelf_TestsThePlainShelvesBooks()
    {
        var context = Context(new Dictionary<int, IReadOnlySet<string>> { [3] = new HashSet<string>(["a"]) });
        var books = new[] { Book("a"), Book("b") };

        Assert.Equal(["a"], Ids(books, All(Rule(ShelfRuleFields.Shelf, ShelfRuleFields.IncludesAny, "3")), context));
        Assert.Equal(["b"], Ids(books, All(Rule(ShelfRuleFields.Shelf, ShelfRuleFields.ExcludesAll, "3")), context));
    }

    [Fact]
    public void AndOr_AndNestedGroups()
    {
        var books = new[] { Book("audio-new", MediaType.Audiobook, daysAgo: 1), Book("audio-old", MediaType.Audiobook, daysAgo: 900), Book("ebook-new", daysAgo: 1) };
        var audiobook = Rule(ShelfRuleFields.MediaType, ShelfRuleFields.EqualsOp, "Audiobook");
        var recent = new ShelfRule(ShelfRuleFields.Added, ShelfRuleFields.WithinLast, ["1"], Unit: "months");

        Assert.Equal(["audio-new"], Ids(books, All(audiobook, recent)));
        Assert.Equal(["audio-new", "audio-old", "ebook-new"], Ids(books, Any(audiobook, recent)));
        Assert.Equal(["audio-new", "audio-old"], Ids(books, All(audiobook, Any(recent, Rule(ShelfRuleFields.Title, ShelfRuleFields.Contains, "old")))));
        // An empty nested group matches every book, as the top one does.
        Assert.Equal(["audio-new", "audio-old"], Ids(books, All(audiobook, Any())));
    }

    [Fact]
    public void ARuleNamingSomethingGone_MatchesNoBook_AndSaysWhy()
    {
        var context = Context(libraries: ["Ebooks", "Audiobooks"]);
        var goneLibrary = Rule(ShelfRuleFields.Library, ShelfRuleFields.ExcludesAll, "Kids");
        var goneShelf = Rule(ShelfRuleFields.Shelf, ShelfRuleFields.ExcludesAll, "9");

        Assert.Empty(Ids([Book("a")], All(goneLibrary), context));
        Assert.Empty(Ids([Book("a")], All(goneShelf), context));
        Assert.Equal(
            ["There is no library called Kids any more.", "A shelf it names was deleted, or is a magic shelf."],
            ShelfRuleEvaluator.Problems(All(goneLibrary, goneShelf), context).Select(problem => problem.Problem));
    }

    [Theory]
    [InlineData(ShelfRuleFields.Title, ShelfRuleFields.Contains, null, "Title needs a value.")]
    [InlineData(ShelfRuleFields.Size, ShelfRuleFields.LessThan, "big", "Size (MiB) needs a number.")]
    [InlineData(ShelfRuleFields.Author, ShelfRuleFields.IncludesAny, null, "Author needs at least one value.")]
    [InlineData(ShelfRuleFields.Added, ShelfRuleFields.WithinLast, "0", "Added to the library needs a whole number above 0.")]
    [InlineData(ShelfRuleFields.MediaType, ShelfRuleFields.EqualsOp, "Scroll", "There is no media type called Scroll.")]
    public void AnIncompleteRule_MatchesNoBook_AndSaysWhy(string field, string op, string? value, string problem)
    {
        var rule = new ShelfRule(field, op, value is null ? [] : [value], Unit: "months");

        Assert.Equal(problem, ShelfRuleEvaluator.ProblemOf(rule, Context()));
        Assert.Empty(Ids([Book("a")], All(rule)));
    }

    [Fact]
    public void ARuleWithoutAValueToTest_HasNoProblem()
    {
        Assert.Null(ShelfRuleEvaluator.ProblemOf(Rule(ShelfRuleFields.Narrator, ShelfRuleFields.IsEmpty), Context()));
    }
}
