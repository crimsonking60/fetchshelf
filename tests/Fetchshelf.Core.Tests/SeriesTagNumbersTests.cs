using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public class SeriesTagNumbersTests
{
    private static string Line(IReadOnlyList<Series> series) => string.Join(" | ", series.Select(SeriesParser.FormatLine));

    private static IReadOnlyList<Series> Unnumbered(params string[] names) =>
        names.Select(name => new Series { Name = name, Entries = [] }).ToList();

    [Theory]
    [InlineData("The Tide Songs #2", "Tide Songs #2")]
    [InlineData("fantasy, romance, The Tide Songs #2", "Tide Songs #2")]
    [InlineData("tide songs # 2.5; fantasy", "Tide Songs #2.5")]
    [InlineData("Tide Songs #1-2", "Tide Songs #1-2")]
    [InlineData("Fantasy | The Tide Songs #2 | The Tide Songs #2", "Tide Songs #2")]
    public void Apply_TagNamingTheSeries_GivesItsNumber(string tags, string expected) =>
        Assert.Equal(expected, Line(SeriesTagNumbers.Apply(Unnumbered("Tide Songs"), tags)));

    [Theory]
    [InlineData("")]
    [InlineData("fantasy, romance")]
    [InlineData("Nightfall #2")]
    [InlineData("Tide Songs")]
    [InlineData("The Tide Songs #2, The Tide Songs #3")]
    [InlineData("Not The Tide Songs #2")]
    public void Apply_NoTagSettlingIt_LeavesTheSeriesUnnumbered(string tags) =>
        Assert.Equal("Tide Songs", Line(SeriesTagNumbers.Apply(Unnumbered("Tide Songs"), tags)));

    [Fact]
    public void Apply_SeriesWithANumber_KeepsMamsNumber()
    {
        var series = new[] { SeriesParser.Parse("Tide Songs", "1") };

        Assert.Equal("Tide Songs #1", Line(SeriesTagNumbers.Apply(series, "The Tide Songs #2")));
    }

    [Fact]
    public void Apply_NumberMamGaveButCouldNotBeRead_IsLeftAlone()
    {
        var series = new[] { SeriesParser.Parse("Tide Songs", "Book Two") };

        var applied = SeriesTagNumbers.Apply(series, "The Tide Songs #2");

        Assert.Empty(applied.Single().Entries);
        Assert.True(applied.Single().HadParseWarning);
    }

    [Fact]
    public void Apply_SeveralSeries_NumbersEachFromItsOwnTag() =>
        Assert.Equal(
            "Tide Songs #2 | Nightfall #4",
            Line(SeriesTagNumbers.Apply(Unnumbered("Tide Songs", "Nightfall"), "Nightfall #4, The Tide Songs #2")));
}
