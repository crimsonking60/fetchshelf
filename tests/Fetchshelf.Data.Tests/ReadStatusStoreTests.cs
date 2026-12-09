using Fetchshelf.Data.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Tests;

public sealed class ReadStatusStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-read-status-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private FetchshelfDbContext Context() => OrganizerTestSupport.CreateContext(Path.Combine(_root, "test.db"));

    [Fact]
    public async Task Set_MarksAndUnmarks_AndLeavesOutRecordsThatAreGone()
    {
        using var context = Context();
        await OrganizerTestSupport.SeedTorrentAsync(context, "a", 1);
        await OrganizerTestSupport.SeedTorrentAsync(context, "b", 2);
        var store = new ReadStatusStore(context);

        await store.SetAsync("a", read: true);
        await store.SetAsync("a", read: true);
        await store.SetAsync("gone", read: true);

        Assert.Equal(["a"], await store.ReadAsync());
        Assert.True(await store.IsReadAsync("a"));
        Assert.False(await store.IsReadAsync("b"));
        Assert.Equal(1, await context.ReadBooks.CountAsync());

        await store.SetAsync("a", read: false);
        Assert.Empty(await store.ReadAsync());
    }

    [Fact]
    public async Task ACopyThatReplacedOneRead_IsRead_AndUnmarkingItUnmarksTheOldOne()
    {
        using var context = Context();
        var old = await OrganizerTestSupport.SeedTorrentAsync(context, "old", 1);
        await OrganizerTestSupport.SeedTorrentAsync(context, "better", 2);
        var store = new ReadStatusStore(context);
        await store.SetAsync("old", read: true);
        old.ReplacedWithTorrentId = "better";
        await context.SaveChangesAsync();

        Assert.Equal(["better"], await store.ReadAsync());

        await store.SetAsync("better", read: true);
        Assert.Equal(1, await context.ReadBooks.CountAsync());

        await store.SetAsync("better", read: false);
        Assert.Empty(await store.ReadAsync());
        Assert.Equal(0, await context.ReadBooks.CountAsync());
    }

    [Fact]
    public async Task RemovingTheRecord_RemovesItsReadStatus()
    {
        using var context = Context();
        var torrent = await OrganizerTestSupport.SeedTorrentAsync(context, "a", 1);
        await new ReadStatusStore(context).SetAsync("a", read: true);

        context.Torrents.Remove(torrent);
        await context.SaveChangesAsync();

        Assert.Equal(0, await context.ReadBooks.CountAsync());
    }

    [Fact]
    public async Task SetMany_MarksThoseNotReadYet_AndUnmarksTheirOldCopies()
    {
        using var context = Context();
        var old = await OrganizerTestSupport.SeedTorrentAsync(context, "old", 1);
        await OrganizerTestSupport.SeedTorrentAsync(context, "better", 2);
        await OrganizerTestSupport.SeedTorrentAsync(context, "c", 3);
        var store = new ReadStatusStore(context);
        await store.SetAsync("old", read: true);
        old.ReplacedWithTorrentId = "better";
        await context.SaveChangesAsync();

        await store.SetAsync(["better", "c", "gone"], read: true);
        Assert.Equal(["better", "c"], (await store.ReadAsync()).Order());
        Assert.Equal(2, await context.ReadBooks.CountAsync());

        await store.SetAsync(["better", "c"], read: false);
        Assert.Empty(await store.ReadAsync());
    }
}
