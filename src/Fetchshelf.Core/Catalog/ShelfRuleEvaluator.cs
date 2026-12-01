using System.Globalization;
using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Catalog;

/// <summary>What the rules are tested against beside the book itself.</summary>
/// <param name="Now">The time <c>within_last</c> and <c>older_than</c> count back from.</param>
/// <param name="LibraryName">A library's name by its index.</param>
/// <param name="ShelfBooks">The plain shelves by id, each with the ids of the books on it (as shown, replacements followed).</param>
/// <param name="KnownLibraries">The configured libraries' names, to find a rule naming one that is gone; null to not check.</param>
/// <param name="ListBooks">The lists by id, each with the ids of its books in the catalog.</param>
/// <param name="KnownLists">The configured lists' ids, to find a rule naming one that is gone; null to not check.</param>
/// <param name="SeriesWithGaps">The series, by name, that have books missing between those in the catalog.</param>
public sealed record ShelfRuleContext(
    DateTimeOffset Now,
    Func<int, string?> LibraryName,
    IReadOnlyDictionary<int, IReadOnlySet<string>> ShelfBooks,
    IReadOnlySet<string>? KnownLibraries = null,
    IReadOnlyDictionary<string, IReadOnlySet<string>>? ListBooks = null,
    IReadOnlySet<string>? KnownLists = null,
    IReadOnlySet<string>? SeriesWithGaps = null)
{
    /// <summary>
    /// The series of these books, by name ignoring case, with books missing between those they have, as the Series page
    /// finds them: whole numbers from 1 to the highest, a range covering every number in it.
    /// </summary>
    public static IReadOnlySet<string> GapsIn(IEnumerable<CatalogBook> books) =>
        books.SelectMany(book => book.Series)
            .GroupBy(series => series.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => Metadata.SeriesGaps.Missing(group.SelectMany(series => series.Covers ?? [])
                .Select(cover => ((double)cover.First, (double)cover.Last))).Count > 0)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Tests books against a magic shelf's rules, in memory against the catalog, so the shelf is current whenever it is
/// opened. A rule that can't be tested (a value missing or not a number, a library or shelf that is gone) matches no
/// book; <see cref="ProblemOf"/> says why.
/// </summary>
public static class ShelfRuleEvaluator
{
    private const decimal Mebibyte = 1024 * 1024;

    /// <summary>The books of <paramref name="books"/> the rules match, in the same order.</summary>
    public static IReadOnlyList<CatalogBook> Select(IEnumerable<CatalogBook> books, ShelfRuleGroup rules, ShelfRuleContext context)
    {
        var matches = Compile(rules, context);
        return books.Where(matches).ToList();
    }

    /// <summary>Whether the rules match the book.</summary>
    public static bool Matches(CatalogBook book, ShelfRuleGroup rules, ShelfRuleContext context) => Compile(rules, context)(book);

    /// <summary>The rules as one test, each value parsed once.</summary>
    public static Func<CatalogBook, bool> Compile(ShelfRuleGroup group, ShelfRuleContext context)
    {
        var tests = group.Rules.Select(node => node switch
        {
            ShelfRuleGroup nested => Compile(nested, context),
            ShelfRule rule => CompileRule(rule, context),
            _ => _ => false,
        }).ToList();
        if (tests.Count == 0)
        {
            return _ => true;
        }

        return group.IsOr ? book => tests.Any(test => test(book)) : book => tests.All(test => test(book));
    }

    /// <summary>Every rule with a problem, and the problem, in order.</summary>
    public static IReadOnlyList<(ShelfRule Rule, string Problem)> Problems(ShelfRuleGroup rules, ShelfRuleContext context) =>
        rules.AllRules().Select(rule => (rule, ProblemOf(rule, context))).Where(pair => pair.Item2 is not null).Select(pair => (pair.rule, pair.Item2!)).ToList();

    /// <summary>Why the rule matches no book; null when it can be tested.</summary>
    public static string? ProblemOf(ShelfRule rule, ShelfRuleContext context)
    {
        if (ShelfRuleFields.Find(rule.Field) is not { } field)
        {
            return $"There is no field called {rule.Field}.";
        }

        if (field.Operator(rule.Operator) is not { } op)
        {
            return $"{field.Label} can't use {rule.Operator}.";
        }

        var values = Clean(rule.Values);
        switch (op.Shape)
        {
            case ShelfRuleShape.None:
                return null;
            case ShelfRuleShape.Duration:
                if (values.Count == 0 || !int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count <= 0)
                {
                    return $"{field.Label} needs a whole number above 0.";
                }

                return ShelfRuleFields.Units.Any(unit => unit.Value == rule.Unit) ? null : $"{field.Label} needs days, weeks, months or years.";
            case ShelfRuleShape.Range:
                if (values.Count == 0 || string.IsNullOrWhiteSpace(rule.ValueEnd))
                {
                    return $"{field.Label} needs both values.";
                }

                return field.Input == ShelfRuleInput.Date
                    ? (DateOf(values[0]) is null || DateOf(rule.ValueEnd) is null ? $"{field.Label} needs two dates." : null)
                    : (NumberOf(values[0]) is null || NumberOf(rule.ValueEnd) is null ? $"{field.Label} needs two numbers." : null);
        }

        if (values.Count == 0)
        {
            return op.Shape == ShelfRuleShape.Many ? $"{field.Label} needs at least one value." : $"{field.Label} needs a value.";
        }

        if (field.Input == ShelfRuleInput.Number && values.Any(value => NumberOf(value) is null))
        {
            return $"{field.Label} needs a number.";
        }

        return rule.Field switch
        {
            ShelfRuleFields.MediaType when values.FirstOrDefault(value => EnumOf<MediaType>(value) is null) is { } unknown => $"There is no media type called {unknown}.",
            ShelfRuleFields.Language when values.FirstOrDefault(value => EnumOf<Language>(value) is null) is { } unknown => $"There is no language called {unknown}.",
            ShelfRuleFields.Genre when values.FirstOrDefault(value => GenreOf(value) is null) is { } unknown => $"There is no genre {unknown}.",
            ShelfRuleFields.Fiction when values[0] is not (nameof(FictionCategory.Fiction) or nameof(FictionCategory.Nonfiction) or Neither) => $"There is no main category {values[0]}.",
            ShelfRuleFields.Library when context.KnownLibraries is { } known && values.FirstOrDefault(value => !known.Contains(value)) is { } gone =>
                $"There is no library called {gone} any more.",
            ShelfRuleFields.Shelf when values.Any(value => ShelfIdOf(value) is not { } id || !context.ShelfBooks.ContainsKey(id)) =>
                "A shelf it names was deleted, or is a magic shelf.",
            ShelfRuleFields.List when context.KnownLists is { } known && values.Any(value => !known.Contains(value)) =>
                "A list it names is no longer configured.",
            _ => null,
        };
    }

    /// <summary>The main category value of a book MAM gave neither.</summary>
    public const string Neither = "Neither";

    private static Func<CatalogBook, bool> CompileRule(ShelfRule rule, ShelfRuleContext context)
    {
        if (ProblemOf(rule, context) is not null)
        {
            return _ => false;
        }

        var values = Clean(rule.Values);
        var text = values.Count > 0 ? values[0] : string.Empty;
        return rule.Field switch
        {
            ShelfRuleFields.Title => TextTest(rule.Operator, text, book => book.Title),
            ShelfRuleFields.Description => TextTest(rule.Operator, text, book => book.Description ?? string.Empty),
            ShelfRuleFields.Author => NameTest(rule.Operator, values, book => book.Authors),
            ShelfRuleFields.Narrator => NameTest(rule.Operator, values, book => book.Narrators),
            ShelfRuleFields.Series => NameTest(rule.Operator, values, book => book.Series.Select(series => series.Name).ToList()),
            ShelfRuleFields.SeriesNumber => NumberTest(rule, values, book => book.Series.Select(series => series.Number).OfType<decimal>()),
            ShelfRuleFields.Size => NumberTest(rule, values, book => [CatalogSort.SizeOf(book) / Mebibyte]),
            ShelfRuleFields.MediaType => rule.Operator == ShelfRuleFields.NotEquals
                ? book => book.MediaType != EnumOf<MediaType>(text)
                : book => book.MediaType == EnumOf<MediaType>(text),
            ShelfRuleFields.Fiction => book => (book.FictionCategory?.ToString() ?? Neither) == text,
            ShelfRuleFields.Language => SetTest(rule.Operator, values.Select(EnumOf<Language>).OfType<Language>().ToHashSet(), book => [book.Language]),
            ShelfRuleFields.Genre => SetTest(rule.Operator, values.Select(GenreOf).OfType<GenreCategory>().ToHashSet(), book => book.GenreCategories),
            ShelfRuleFields.Library => SetTest(rule.Operator, values.ToHashSet(StringComparer.OrdinalIgnoreCase),
                book => context.LibraryName(book.LibraryIndex) is { } name ? [name] : []),
            ShelfRuleFields.Format => SetTest(rule.Operator, values.Select(value => value.TrimStart('.').ToLowerInvariant()).ToHashSet(),
                book => book.AudioFiles.Concat(book.EbookFiles).Select(file => file.Extension).ToHashSet()),
            ShelfRuleFields.Shelf => ShelfTest(rule.Operator, values.Select(value => context.ShelfBooks[ShelfIdOf(value)!.Value]).ToList()),
            ShelfRuleFields.Added => AddedTest(rule, values, context.Now),
            ShelfRuleFields.Published => rule.Operator switch
            {
                ShelfRuleFields.IsEmpty => book => book.PublishedYear is null,
                ShelfRuleFields.IsNotEmpty => book => book.PublishedYear is not null,
                _ => NumberTest(rule, values, book => book.PublishedYear is { } year ? [year] : []),
            },
            ShelfRuleFields.SeriesGaps => GapsTest(rule.Operator, context.SeriesWithGaps ?? new HashSet<string>()),
            ShelfRuleFields.List => ShelfTest(rule.Operator, values.Select(value => context.ListBooks?.GetValueOrDefault(value) ?? new HashSet<string>()).ToList()),
            ShelfRuleFields.CameFrom => CameFromTest(rule.Operator, values),
            _ => _ => false,
        };
    }

    private static Func<CatalogBook, bool> TextTest(string op, string value, Func<CatalogBook, string> of) => op switch
    {
        ShelfRuleFields.Contains => book => of(book).Contains(value, StringComparison.OrdinalIgnoreCase),
        ShelfRuleFields.DoesNotContain => book => !of(book).Contains(value, StringComparison.OrdinalIgnoreCase),
        ShelfRuleFields.EqualsOp => book => string.Equals(of(book).Trim(), value, StringComparison.OrdinalIgnoreCase),
        ShelfRuleFields.StartsWith => book => of(book).TrimStart().StartsWith(value, StringComparison.OrdinalIgnoreCase),
        _ => _ => false,
    };

    private static Func<CatalogBook, bool> NameTest(string op, IReadOnlyList<string> values, Func<CatalogBook, IReadOnlyList<string>> of)
    {
        var wanted = values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return op switch
        {
            ShelfRuleFields.IncludesAny => book => of(book).Any(wanted.Contains),
            ShelfRuleFields.ExcludesAll => book => !of(book).Any(wanted.Contains),
            ShelfRuleFields.Contains => book => of(book).Any(name => name.Contains(values[0], StringComparison.OrdinalIgnoreCase)),
            ShelfRuleFields.IsEmpty => book => !of(book).Any(name => !string.IsNullOrWhiteSpace(name)),
            ShelfRuleFields.IsNotEmpty => book => of(book).Any(name => !string.IsNullOrWhiteSpace(name)),
            _ => _ => false,
        };
    }

    private static Func<CatalogBook, bool> SetTest<T>(string op, HashSet<T> wanted, Func<CatalogBook, IEnumerable<T>> of) => op switch
    {
        ShelfRuleFields.IncludesAny => book => of(book).Any(wanted.Contains),
        ShelfRuleFields.IncludesAll => book => of(book).ToHashSet(wanted.Comparer).IsSupersetOf(wanted),
        ShelfRuleFields.ExcludesAll => book => !of(book).Any(wanted.Contains),
        _ => _ => false,
    };

    private static Func<CatalogBook, bool> ShelfTest(string op, IReadOnlyList<IReadOnlySet<string>> shelves) => op switch
    {
        ShelfRuleFields.IncludesAny => book => shelves.Any(shelf => shelf.Contains(book.Id)),
        ShelfRuleFields.ExcludesAll => book => !shelves.Any(shelf => shelf.Contains(book.Id)),
        _ => _ => false,
    };

    /// <summary>Whether a book's series has books missing; a book in no series is neither.</summary>
    private static Func<CatalogBook, bool> GapsTest(string op, IReadOnlySet<string> withGaps) => op switch
    {
        ShelfRuleFields.IsNotEmpty => book => book.Series.Any(series => withGaps.Contains(series.Name)),
        ShelfRuleFields.IsEmpty => book => book.Series.Count > 0 && !book.Series.Any(series => withGaps.Contains(series.Name)),
        _ => _ => false,
    };

    /// <summary>
    /// What grabbed the book: a name, <see cref="ShelfRuleFields.NotGrabbed"/> for none, or a name ending in a colon for
    /// every name it begins (<c>Follow:</c>, every follow).
    /// </summary>
    private static Func<CatalogBook, bool> CameFromTest(string op, IReadOnlyList<string> values)
    {
        bool Matches(string? grabbedBy) => values.Any(value =>
            value == ShelfRuleFields.NotGrabbed ? grabbedBy is null
            : grabbedBy is not null && (value.EndsWith(':')
                ? grabbedBy.StartsWith(value, StringComparison.OrdinalIgnoreCase)
                : string.Equals(grabbedBy, value, StringComparison.OrdinalIgnoreCase)));
        return op switch
        {
            ShelfRuleFields.IncludesAny => book => Matches(book.GrabbedBy),
            ShelfRuleFields.ExcludesAll => book => !Matches(book.GrabbedBy),
            _ => _ => false,
        };
    }

    /// <summary>A number rule: any of the book's numbers (a book can be in two series) passes it.</summary>
    private static Func<CatalogBook, bool> NumberTest(ShelfRule rule, IReadOnlyList<string> values, Func<CatalogBook, IEnumerable<decimal>> of)
    {
        var value = NumberOf(values[0])!.Value;
        Func<decimal, bool> passes = rule.Operator switch
        {
            ShelfRuleFields.EqualsOp => number => number == value,
            ShelfRuleFields.LessThan => number => number < value,
            ShelfRuleFields.GreaterThan => number => number > value,
            ShelfRuleFields.InBetween => Between(value, NumberOf(rule.ValueEnd)!.Value),
            _ => _ => false,
        };
        return book => of(book).Any(passes);
    }

    private static Func<decimal, bool> Between(decimal from, decimal to)
    {
        var (low, high) = from <= to ? (from, to) : (to, from);
        return number => number >= low && number <= high;
    }

    private static Func<CatalogBook, bool> AddedTest(ShelfRule rule, IReadOnlyList<string> values, DateTimeOffset now)
    {
        if (rule.Operator == ShelfRuleFields.InBetween)
        {
            var (from, to) = (DateOf(values[0])!.Value, DateOf(rule.ValueEnd)!.Value);
            var (low, high) = from <= to ? (from, to) : (to, from);
            return book => DateOnly.FromDateTime(book.AddedAt.UtcDateTime) is var day && day >= low && day <= high;
        }

        var count = int.Parse(values[0], CultureInfo.InvariantCulture);
        var since = rule.Unit switch
        {
            "days" => now.AddDays(-count),
            "weeks" => now.AddDays(-7 * count),
            "years" => now.AddYears(-count),
            _ => now.AddMonths(-count),
        };
        return rule.Operator == ShelfRuleFields.OlderThan ? book => book.AddedAt < since : book => book.AddedAt >= since;
    }

    private static List<string> Clean(IReadOnlyList<string> values) =>
        values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).ToList();

    private static decimal? NumberOf(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static DateOnly? DateOf(string? value) =>
        DateOnly.TryParseExact(value?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static T? EnumOf<T>(string? value)
        where T : struct, Enum =>
        Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !int.TryParse(value, out _) ? parsed : null;

    /// <summary>A genre by MAM's id, as the Books page's Genre filter has it.</summary>
    private static GenreCategory? GenreOf(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && Enum.IsDefined((GenreCategory)id) ? (GenreCategory)id : null;

    private static int? ShelfIdOf(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
}
