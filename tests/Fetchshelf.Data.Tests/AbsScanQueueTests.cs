using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;

namespace Fetchshelf.Data.Tests;

/// <summary>The folders whose files changed, for an Audiobookshelf library scan: from the event store, and taken once.</summary>
public sealed class AbsScanQueueTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fetchshelf-abs-scan-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_dbPath);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static EventEntity Event(EventKind kind, string? libraryPath) => new()
    {
        OccurredAt = DateTimeOffset.UtcNow,
        Kind = kind,
        LibraryPath = libraryPath,
    };

    [Theory]
    [InlineData(EventKind.Linked)]
    [InlineData(EventKind.Cleaned)]
    [InlineData(EventKind.Unlinked)]
    [InlineData(EventKind.DeletedFromLibrary)]
    public async Task AppendAsync_AChangeToAFolder_IsQueued(EventKind kind)
    {
        using var context = OrganizerTestSupport.CreateContext(_dbPath);
        var queue = new AbsScanQueue(TimeProvider.System);

        await new EventStore(context, absScans: queue).AppendAsync(Event(kind, "/library/Author/Book"));

        Assert.Equal(["/library/Author/Book"], queue.Take());
    }

    [Theory]
    [InlineData(EventKind.Grabbed, "/library/Author/Book")]
    [InlineData(EventKind.Updated, "/library/Author/Book")]
    [InlineData(EventKind.Linked, null)]
    public async Task AppendAsync_OtherEvents_AreNotQueued(EventKind kind, string? libraryPath)
    {
        using var context = OrganizerTestSupport.CreateContext(_dbPath);
        var queue = new AbsScanQueue(TimeProvider.System);

        await new EventStore(context, absScans: queue).AppendAsync(Event(kind, libraryPath));

        Assert.Empty(queue.Take());
    }

    [Fact]
    public void Take_GivesEachFolderOnce_AndAFolderAddedAfterwardsWaitsForTheNextRound()
    {
        var time = new FixedTime(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        var queue = new AbsScanQueue(time);
        queue.Add("/a");
        queue.Add("/b");
        queue.Add("/a");
        Assert.Equal(time.GetUtcNow(), queue.LastAddedAt);

        Assert.Equal(["/a", "/b"], queue.Take().Order());
        Assert.Null(queue.LastAddedAt);

        queue.Add("/c");
        Assert.Equal(["/c"], queue.Take());
        Assert.Empty(queue.Take());
    }

    [Fact]
    public async Task WaitAsync_ReturnsOnceAFolderIsAdded()
    {
        var queue = new AbsScanQueue(TimeProvider.System);
        var waiting = queue.WaitAsync(CancellationToken.None);
        Assert.False(waiting.IsCompleted);

        queue.Add("/a");

        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
