namespace Fetchshelf.Core.Catalog;

/// <summary>What a rule's value is entered as.</summary>
public enum ShelfRuleInput
{
    /// <summary>Free text.</summary>
    Text,

    /// <summary>A name of an author, a narrator or a series, with the catalog's as suggestions.</summary>
    Name,

    /// <summary>A number.</summary>
    Number,

    /// <summary>A date, for <c>in_between</c>; a number of days, weeks, months or years for the others.</summary>
    Date,

    /// <summary>One of the values the library has, such as a media type or a library.</summary>
    Pick,
}

/// <summary>How many values an operator takes.</summary>
public enum ShelfRuleShape
{
    /// <summary>None: <c>is_empty</c>, <c>is_not_empty</c>.</summary>
    None,

    /// <summary>One value.</summary>
    One,

    /// <summary>One or more, any of which (or all of which) is to be matched.</summary>
    Many,

    /// <summary>Two: from and to, both included.</summary>
    Range,

    /// <summary>A count and a <see cref="ShelfRuleFields.Units"/> unit.</summary>
    Duration,
}

/// <summary>An operator a rule can use, as the editor names it.</summary>
public sealed record ShelfRuleOperator(string Name, string Label, ShelfRuleShape Shape);

/// <summary>A field of a book a rule can test, with the operators it can use, the first the one a new rule starts with.</summary>
public sealed record ShelfRuleField(string Name, string Label, ShelfRuleInput Input, IReadOnlyList<ShelfRuleOperator> Operators)
{
    public ShelfRuleOperator? Operator(string? name) => Operators.FirstOrDefault(op => op.Name == name);
}

/// <summary>The fields and operators of a magic shelf's rules, from what the catalog knows of a book.</summary>
public static class ShelfRuleFields
{
    public const string Title = "title";
    public const string Description = "description";
    public const string Author = "author";
    public const string Narrator = "narrator";
    public const string Series = "series";
    public const string SeriesNumber = "series_number";
    public const string MediaType = "media_type";
    public const string Language = "language";
    public const string Genre = "genre";
    public const string Fiction = "fiction";
    public const string Library = "library";
    public const string Format = "format";
    public const string Size = "size";
    public const string Added = "added";
    public const string Shelf = "shelf";
    public const string List = "list";
    public const string CameFrom = "came_from";
    public const string SeriesGaps = "series_gaps";
    public const string Published = "published";

    /// <summary>The <see cref="CameFrom"/> value of a book Fetchshelf didn't grab.</summary>
    public const string NotGrabbed = "-";

    public const string Contains = "contains";
    public const string DoesNotContain = "does_not_contain";
    public const string EqualsOp = "equals";
    public const string NotEquals = "not_equals";
    public const string StartsWith = "starts_with";
    public const string IncludesAny = "includes_any";
    public const string IncludesAll = "includes_all";
    public const string ExcludesAll = "excludes_all";
    public const string IsEmpty = "is_empty";
    public const string IsNotEmpty = "is_not_empty";
    public const string LessThan = "less_than";
    public const string GreaterThan = "greater_than";
    public const string InBetween = "in_between";
    public const string WithinLast = "within_last";
    public const string OlderThan = "older_than";

    /// <summary>The units of <c>within_last</c> and <c>older_than</c>, the default first.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> Units =
    [
        ("months", "months"),
        ("days", "days"),
        ("weeks", "weeks"),
        ("years", "years"),
    ];

    private static ShelfRuleOperator Op(string name, string label, ShelfRuleShape shape) => new(name, label, shape);

    private static readonly IReadOnlyList<ShelfRuleOperator> TextOperators =
    [
        Op(Contains, "contains", ShelfRuleShape.One),
        Op(DoesNotContain, "doesn't contain", ShelfRuleShape.One),
        Op(EqualsOp, "is", ShelfRuleShape.One),
        Op(StartsWith, "starts with", ShelfRuleShape.One),
    ];

    private static readonly IReadOnlyList<ShelfRuleOperator> NameOperators =
    [
        Op(IncludesAny, "is any of", ShelfRuleShape.Many),
        Op(ExcludesAll, "is none of", ShelfRuleShape.Many),
        Op(Contains, "has a name containing", ShelfRuleShape.One),
        Op(IsEmpty, "is missing", ShelfRuleShape.None),
        Op(IsNotEmpty, "is there", ShelfRuleShape.None),
    ];

    private static readonly IReadOnlyList<ShelfRuleOperator> PickOperators =
    [
        Op(IncludesAny, "is any of", ShelfRuleShape.Many),
        Op(ExcludesAll, "is none of", ShelfRuleShape.Many),
    ];

    /// <summary>Every field, in the order the editor offers them.</summary>
    public static readonly IReadOnlyList<ShelfRuleField> All =
    [
        new(Title, "Title", ShelfRuleInput.Text, TextOperators),
        new(Author, "Author", ShelfRuleInput.Name, NameOperators),
        new(Narrator, "Narrator", ShelfRuleInput.Name, NameOperators),
        new(Series, "Series", ShelfRuleInput.Name, NameOperators),
        new(SeriesNumber, "Number in the series", ShelfRuleInput.Number,
        [
            Op(EqualsOp, "is", ShelfRuleShape.One),
            Op(LessThan, "is less than", ShelfRuleShape.One),
            Op(GreaterThan, "is more than", ShelfRuleShape.One),
            Op(InBetween, "is between", ShelfRuleShape.Range),
        ]),
        new(MediaType, "Media type", ShelfRuleInput.Pick, [Op(EqualsOp, "is", ShelfRuleShape.One), Op(NotEquals, "is not", ShelfRuleShape.One)]),
        new(Language, "Language", ShelfRuleInput.Pick, PickOperators),
        new(Genre, "Genre", ShelfRuleInput.Pick,
        [
            Op(IncludesAny, "is any of", ShelfRuleShape.Many),
            Op(IncludesAll, "is all of", ShelfRuleShape.Many),
            Op(ExcludesAll, "is none of", ShelfRuleShape.Many),
        ]),
        new(Fiction, "Main category", ShelfRuleInput.Pick, [Op(EqualsOp, "is", ShelfRuleShape.One)]),
        new(Library, "Library", ShelfRuleInput.Pick, PickOperators),
        new(Format, "File format", ShelfRuleInput.Pick, PickOperators),
        new(Size, "Size (MiB)", ShelfRuleInput.Number,
        [
            Op(LessThan, "is less than", ShelfRuleShape.One),
            Op(GreaterThan, "is more than", ShelfRuleShape.One),
            Op(InBetween, "is between", ShelfRuleShape.Range),
        ]),
        new(Added, "Added to the library", ShelfRuleInput.Date,
        [
            Op(WithinLast, "in the last", ShelfRuleShape.Duration),
            Op(OlderThan, "longer ago than", ShelfRuleShape.Duration),
            Op(InBetween, "between", ShelfRuleShape.Range),
        ]),
        new(Published, "First published", ShelfRuleInput.Number,
        [
            Op(EqualsOp, "in", ShelfRuleShape.One),
            Op(LessThan, "before", ShelfRuleShape.One),
            Op(GreaterThan, "after", ShelfRuleShape.One),
            Op(InBetween, "between", ShelfRuleShape.Range),
            Op(IsEmpty, "is unknown", ShelfRuleShape.None),
            Op(IsNotEmpty, "is known", ShelfRuleShape.None),
        ]),
        new(SeriesGaps, "Its series", ShelfRuleInput.Pick,
        [
            Op(IsNotEmpty, "has books missing", ShelfRuleShape.None),
            Op(IsEmpty, "has none missing", ShelfRuleShape.None),
        ]),
        new(Shelf, "On the shelf", ShelfRuleInput.Pick, PickOperators),
        new(List, "On the list", ShelfRuleInput.Pick, PickOperators),
        new(CameFrom, "Grabbed by", ShelfRuleInput.Pick, PickOperators),
        new(Description, "Description", ShelfRuleInput.Text, [Op(Contains, "contains", ShelfRuleShape.One), Op(DoesNotContain, "doesn't contain", ShelfRuleShape.One)]),
    ];

    public static ShelfRuleField? Find(string? name) => All.FirstOrDefault(field => field.Name == name);

    /// <summary>A new rule of a field: its first operator and no value yet.</summary>
    public static ShelfRule NewRule(string field = Title) =>
        Find(field) is { } known
            ? new ShelfRule(known.Name, known.Operators[0].Name, [], Unit: known.Operators[0].Shape == ShelfRuleShape.Duration ? Units[0].Value : null)
            : NewRule();
}
