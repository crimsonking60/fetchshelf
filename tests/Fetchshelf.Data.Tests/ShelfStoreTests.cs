using Fetchshelf.Data.Catalog;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.Tests;

public sealed class ShelfStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-shelf-store-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private FetchshelfDbContext Context() => OrganizerTestSupport.CreateContext(Path.Combine(_root, "test.db"));

    [Fact]
    public async Task Create_TrimsTheName_PutsItLast_AndRefusesAnEmptyLongOrTakenOne()
    {
        using var context = Context();
        var store = new ShelfStore(context);

        var first = await store.CreateAsync("  Read next ");
        var second = await store.CreateAsync("Holiday");

        Assert.Equal(("Read next", 1, 2), (first.Name, first.Position, second.Position));
        Assert.Equal("There is a shelf called READ NEXT already.", (await Assert.ThrowsAsync<ShelfNameException>(() => store.CreateAsync("READ NEXT"))).Message);
        await Assert.ThrowsAsync<ShelfNameException>(() => store.CreateAsync("   "));
        await Assert.ThrowsAsync<ShelfNameException>(() => store.CreateAsync(new string('x', ShelfStore.MaxNameLength + 1)));
        await Assert.ThrowsAsync<ShelfNameException>(() => store.RenameAsync(second.Id, "read next"));
        Assert.True(await store.RenameAsync(second.Id, "Summer"));
        Assert.Equal(["Read next", "Summer"], (await store.ReadAsync()).Shelves.Select(s => s.Name));
    }

    [Fact]
    public async Task Put_AddsWhatIsntOnIt_LeavesOutRecordsThatAreGone_AndKeepsWhenEachWasPutOn()
    {
        using var context = Context();
        await OrganizerTestSupport.SeedTorrentAsync(context, "a", 1);
        await OrganizerTestSupport.SeedTorrentAsync(context, "b", 2);
        var store = new ShelfStore(context);
        var shelf = await store.CreateAsync("Read next");

        Assert.Equal(1, await store.PutAsync(shelf.Id, ["a"]));
        var firstAdded = (await store.ReadAsync()).Shelves[0].Items[0].AddedAt;
        Assert.Equal(1, await store.PutAsync(shelf.Id, ["a", "b", "gone"]));

        var items = (await store.ReadAsync()).Shelves[0].Items;
        Assert.Equal(["a", "b"], items.Select(i => i.TorrentId).Order());
        Assert.Equal(firstAdded, items.Single(i => i.TorrentId == "a").AddedAt);
    }

    [Fact]
    public async Task TakeOffAndSetShelves_WorkOnTheCopyShown_WhenTheOnePutOnWasReplaced()
    {
        using var context = Context();
        var old = await OrganizerTestSupport.SeedTorrentAsync(context, "old", 1);
        await OrganizerTestSupport.SeedTorrentAsync(context, "better", 2);
        old.ReplacedWithTorrentId = "better";
        await context.SaveChangesAsync();
        var store = new ShelfStore(context);
        var shelf = await store.CreateAsync("Read next");
        var other = await store.CreateAsync("Holiday");
        await store.PutAsync(shelf.Id, ["old"]);

        Assert.Equal([shelf.Id], ShelfStore.ShelvesOf(await store.ReadAsync(), "better"));

        await store.SetShelvesAsync("better", new HashSet<int> { other.Id });
        var data = await store.ReadAsync();
        Assert.Equal([other.Id], ShelfStore.ShelvesOf(data, "better"));
        Assert.Empty(data.Find(shelf.Id)!.Items);

        await store.TakeOffAsync(other.Id, "better");
        Assert.Empty((await store.ReadAsync()).Find(other.Id)!.Items);
    }

    [Fact]
    public async Task DeletingAShelf_KeepsTheBooks_AndRemovingARecord_TakesItOffItsShelves()
    {
        using var context = Context();
        await OrganizerTestSupport.SeedTorrentAsync(context, "a", 1);
        await OrganizerTestSupport.SeedTorrentAsync(context, "b", 2);
        var store = new ShelfStore(context);
        var keep = await store.CreateAsync("Keep");
        var drop = await store.CreateAsync("Drop");
        await store.PutAsync(keep.Id, ["a", "b"]);
        await store.PutAsync(drop.Id, ["a"]);

        await store.DeleteAsync(drop.Id);
        await context.Torrents.Where(t => t.Id == "b").ExecuteDeleteAsync();

        Assert.Equal(1, await context.Torrents.CountAsync());
        Assert.Equal(["a"], await context.ShelfItems.Select(i => i.TorrentId).ToListAsync());
        Assert.Equal(["Keep"], await context.Shelves.Select(s => s.Name).ToListAsync());
    }

    [Fact]
    public async Task Sort_OnlyAKnownOne_ElseTheDefault()
    {
        using var context = Context();
        var store = new ShelfStore(context);
        var shelf = await store.CreateAsync("Read next");

        await store.SetSortAsync(shelf.Id, "title");
        Assert.Equal("title", (await store.ReadAsync()).Shelves[0].Sort);
        await store.SetSortAsync(shelf.Id, "rating");
        Assert.Null((await store.ReadAsync()).Shelves[0].Sort);
    }
}
