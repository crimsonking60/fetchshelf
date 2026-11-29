using Fetchshelf.Core.AutoDownloader;

namespace Fetchshelf.Core.AutoDownloader.Tests;

public class SearchForecastTests
{
    private static readonly DateTimeOffset Run = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan SixHours = TimeSpan.FromHours(6);

    [Fact]
    public void ItemsDueNow_FillEachRunInTurn()
    {
        var estimates = SearchForecast.Estimate([null, null, null, Run.AddHours(-1), null], Run, SixHours, perRun: 2);

        Assert.Equal([Run, Run, Run + SixHours, Run + SixHours, Run + 2 * SixHours], estimates);
    }

    [Fact]
    public void AnItemDueLater_WaitsForTheFirstRunAfterItIsDue_AndRunsWithNothingDueAreSkipped()
    {
        var estimates = SearchForecast.Estimate(
            [null, Run.AddHours(1), Run.AddHours(6), Run.AddDays(10).AddMinutes(1), Run.AddDays(10).AddMinutes(2)], Run, SixHours, perRun: 20);

        Assert.Equal([Run, Run + SixHours, Run + SixHours, Run.AddDays(10) + SixHours, Run.AddDays(10) + SixHours], estimates);
    }

    [Fact]
    public void ABacklogComingDueAtOnce_TakesAsManyRunsAsItNeeds()
    {
        var due = Enumerable.Repeat<DateTimeOffset?>(Run.AddDays(13), 100).ToList();

        var estimates = SearchForecast.Estimate(due, Run, SixHours, perRun: 20);

        Assert.Equal(Run.AddDays(13), estimates[0]);
        Assert.Equal(Run.AddDays(13) + 4 * SixHours, estimates[^1]);
    }

    [Fact]
    public void WithoutATimer_NothingIsForecast()
    {
        Assert.Equal([null, null], SearchForecast.Estimate([null, Run], nextRun: null, SixHours, perRun: 5));
    }

    [Fact]
    public void NextDueText_GivesTheFirstDueTime_AndHowManyThatDay()
    {
        var first = new DateTimeOffset(2026, 12, 14, 9, 39, 0, TimeSpan.Zero);

        var text = NextDueText.For([first.AddDays(1), first.AddHours(14), first, null, first.AddHours(1)], "book", "books");

        Assert.Equal("the next is due 2026-12-14 09:39 UTC, 3 books that day", text);
        Assert.Equal("no follow is due later", NextDueText.For([null], "follow", "follows"));
    }
}
