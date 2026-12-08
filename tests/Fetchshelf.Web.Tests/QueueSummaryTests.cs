using Fetchshelf.Core.Metadata;
using Fetchshelf.Web.Pages.Queue;

namespace Fetchshelf.Web.Tests;

public class QueueSummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    private static SelectedTorrentViewModel Row(
        string cost, MediaType? mediaType, long size, string? grabber = "Saga", DateTimeOffset? createdAt = null, DateTimeOffset? startedAt = null) =>
        new(1, 1, "Lantern", cost, null, [], grabber, createdAt ?? Now, startedAt, MediaType: mediaType, SizeBytes: size);

    [Fact]
    public void Of_SplitsTheWaitingFromTheStarted_AndKnowsTheOldestWaiting()
    {
        var summary = QueueSummary.Of(
            [Row("Ratio", MediaType.Ebook, 10, createdAt: Now.AddDays(-2)), Row("Ratio", MediaType.Ebook, 20, createdAt: Now.AddDays(-1)),
                Row("Ratio", MediaType.Ebook, 40, createdAt: Now.AddDays(-3), startedAt: Now)],
            _ => "List");

        Assert.Equal(new QueueGroup("All", 3, 70), summary.All);
        Assert.Equal(new QueueGroup("Waiting", 2, 30), summary.Waiting);
        Assert.Equal(new QueueGroup("Started", 1, 40), summary.Started);
        Assert.Equal(Now.AddDays(-2), summary.OldestWaiting);
    }

    [Fact]
    public void Of_GroupsTheFreeCostsAsOne_InTheOrderOfWhatTheyCost()
    {
        var summary = QueueSummary.Of(
            [Row("Ratio", MediaType.Audiobook, 1), Row("Vip", MediaType.Audiobook, 2), Row("GlobalFreeleech", MediaType.Audiobook, 4),
                Row("TryWedge", MediaType.Audiobook, 8), Row("UseWedge", MediaType.Audiobook, 16)],
            _ => "List");

        Assert.Equal(
            [new("Free", 2, 6), new("Wedge", 1, 16), new("Wedge if one is left", 1, 8), new QueueGroup("Ratio", 1, 1)],
            summary.ByCost);
    }

    [Fact]
    public void Of_ByMediaTypeAndBySource_TheMostFirst_AndAnUnknownOneSaysSo()
    {
        var summary = QueueSummary.Of(
            [Row("Ratio", MediaType.Ebook, 1, "Saga"), Row("Ratio", MediaType.Audiobook, 2, "Follow: Dusk"), Row("Ratio", MediaType.Audiobook, 4, "Follow: Dusk"),
                Row("Ratio", null, 8, null)],
            name => name.StartsWith("Follow", StringComparison.Ordinal) ? "Follow" : "List");

        Assert.Equal([new("Audiobook", 2, 6), new("Ebook", 1, 1), new QueueGroup("Unknown", 1, 8)], summary.ByMediaType);
        Assert.Equal([new("Follow", 2, 6), new("List", 1, 1), new QueueGroup("Other", 1, 8)], summary.BySource);
    }

    [Fact]
    public void Of_NothingWaiting_HasNoOldest()
    {
        Assert.Null(QueueSummary.Of([Row("Ratio", MediaType.Ebook, 1, startedAt: Now)], _ => "List").OldestWaiting);
    }
}
