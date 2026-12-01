using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public sealed class SeriesSuggestionsTests
{
    private static Series Mam(string line) => SeriesParser.ParseLine(line);

    private static LookedUpSeries Found(string name, double? position, string? details = null) => new(name, position, details);

    private static List<string> Lines(IReadOnlyList<Series> mam, params LookedUpSeries[] found) =>
        SeriesSuggestions.Find(mam, found).Select(suggestion => suggestion.Line).ToList();

    [Fact]
    public void ASeriesMamLacks_IsSuggested()
    {
        var suggestion = Assert.Single(SeriesSuggestions.Find([], [Found("Discworld", 4, "4")]));

        Assert.Equal("Discworld #4", suggestion.Line);
        Assert.Null(suggestion.Replaces);
    }

    [Fact]
    public void TheSameSeriesWithOtherNumbers_IsSuggested_InMamsSpelling()
    {
        var suggestion = Assert.Single(SeriesSuggestions.Find([Mam("The Discworld #5")], [Found("Discworld", 4, "4")]));

        Assert.Equal(("The Discworld #4", "The Discworld"), (suggestion.Line, suggestion.Replaces));
    }

    [Theory]
    [InlineData("Discworld #4", "Discworld", 4.0, "4")]
    [InlineData("The Discworld #4", "Discworld", 4.0, "4")]
    [InlineData("Discworld #4", "Discworld (Rincewind)", 4.0, "4")]
    [InlineData("Discworld #1-3", "Discworld", 1.0, "1–3")]
    [InlineData("Discworld #4", "Discworld", 4.0, "Book 4")]
    [InlineData("Discworld #4", "Discworld", null, null)]
    public void TheSameSeriesAndNumbers_OrNoNumber_SuggestNothing(string mam, string name, double? position, string? details)
    {
        Assert.Empty(Lines([Mam(mam)], Found(name, position, details)));
    }

    [Fact]
    public void ADifferentSeries_IsSuggestedBesideMams()
    {
        Assert.Equal(["Rincewind #1"], Lines([Mam("Discworld #1")], Found("Rincewind", 1, "1")));
    }

    [Fact]
    public void Apply_SwapsTheSeriesItReplaces_OrAddsItLast()
    {
        IReadOnlyList<Series> mam = [Mam("The Discworld #5"), Mam("Rincewind #2")];
        var replace = Assert.Single(SeriesSuggestions.Find(mam, [Found("Discworld", 4, "4")]));
        var add = Assert.Single(SeriesSuggestions.Find(mam, [Found("Witches", 1, "1")]));

        Assert.Equal(["The Discworld #4", "Rincewind #2"], SeriesSuggestions.Apply(mam, replace).Select(SeriesParser.FormatLine));
        Assert.Equal(["The Discworld #5", "Rincewind #2", "Witches #1"], SeriesSuggestions.Apply(mam, add).Select(SeriesParser.FormatLine));
    }

    [Fact]
    public void Read_TakesTheStoredShape_AndNothingFromWhatIsntIt()
    {
        Assert.Equal(
            [new LookedUpSeries("Discworld", 4, "4")],
            SeriesSuggestions.Read("""[{"name":"Discworld","position":4,"details":"4"},{"name":"","position":1,"details":null}]"""));
        Assert.Empty(SeriesSuggestions.Read("{not json"));
        Assert.Empty(SeriesSuggestions.Read(null));
    }
}
