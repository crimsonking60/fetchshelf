using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public sealed class PublishedYearsTests
{
    [Theory]
    [InlineData(1889, PublishedYearCheck.Plausible)]
    [InlineData(1450, PublishedYearCheck.Plausible)]
    [InlineData(2027, PublishedYearCheck.Plausible)]
    [InlineData(19, PublishedYearCheck.Doubtful)]
    [InlineData(1449, PublishedYearCheck.Doubtful)]
    [InlineData(0, PublishedYearCheck.Impossible)]
    [InlineData(-800, PublishedYearCheck.Impossible)]
    [InlineData(2028, PublishedYearCheck.Impossible)]
    public void Check_TrustsYearsSincePrinting_UpToNextYear(int year, PublishedYearCheck expected)
    {
        Assert.Equal(expected, PublishedYears.Check(year, 2026));
    }
}
