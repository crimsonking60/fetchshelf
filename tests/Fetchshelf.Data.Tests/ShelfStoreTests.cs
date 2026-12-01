using Fetchshelf.Core.Catalog;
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

    [Fact]
    public async Task AMagicShelf_KeepsItsRules_TakesNoBooks_AndIsLeftOutOfABooksShelves()
    {
        using var context = Context();
        await OrganizerTestSupport.SeedTorrentAsync(context, "a", 1);
        var store = new ShelfStore(context);
        var plain = await store.CreateAsync("Read next");
        var rules = new ShelfRuleGroup(ShelfRuleJoin.And, [new ShelfRule(ShelfRuleFields.Title, ShelfRuleFields.Contains, ["Moon"])]);
        var magic = await store.CreateMagicAsync("Moons", rules);

        Assert.Equal(0, await store.PutAsync(magic.Id, ["a"]));
        await store.SetShelvesAsync("a", new HashSet<int> { plain.Id, magic.Id });
        await Assert.ThrowsAsync<ShelfNameException>(() => store.CreateMagicAsync("read next", rules));

        var data = await store.ReadAsync();
        var read = data.Find(magic.Id)!;
        Assert.True(read.IsMagic);
        Assert.Equal("Moon", Assert.IsType<ShelfRule>(Assert.Single(read.Rules!.Rules)).Value);
        Assert.Empty(read.Items);
        Assert.Equal([plain.Id], data.Manual.Select(shelf => shelf.Id));
        Assert.Equal(["a"], data.Find(plain.Id)!.Items.Select(item => item.TorrentId));
    }

    [Fact]
    public async Task SaveMagic_ChangesNameAndRules_OfAMagicShelfOnly()
    {
        using var context = Context();
        var store = new ShelfStore(context);
        var plain = await store.CreateAsync("Read next");
        var magic = await store.CreateMagicAsync("Moons", ShelfRuleGroup.Empty);
        var rules = new ShelfRuleGroup(ShelfRuleJoin.Or, [new ShelfRule(ShelfRuleFields.Narrator, ShelfRuleFields.IsEmpty, [])]);

        Assert.True(await store.SaveMagicAsync(magic.Id, "Unread", rules));
        Assert.False(await store.SaveMagicAsync(plain.Id, "Plain", rules));

        var read = (await store.ReadAsync()).Find(magic.Id)!;
        Assert.Equal("Unread", read.Name);
        Assert.True(read.Rules!.IsOr);
    }

    [Fact]
    public async Task AMagicShelfsRulesThatCantBeRead_MatchNothing_AndSaySo()
    {
        using var context = Context();
        var store = new ShelfStore(context);
        var magic = await store.CreateMagicAsync("Moons", ShelfRuleGroup.Empty);
        var entity = await context.Shelves.SingleAsync(s => s.Id == magic.Id);
        entity.RulesJson = """{"rules":[{"field":"rating","operator":"equals","value":5}]}""";
        await context.SaveChangesAsync();

        var data = await store.ReadAsync();
        var shelf = data.Find(magic.Id)!;

        Assert.Null(shelf.Rules);
        Assert.Equal(["Its rules couldn't be read: Unknown field: rating."], data.ProblemsOf(shelf, new BookCatalog([], [])));
        Assert.Empty(data.BooksOf(shelf, new BookCatalog([], [])));
    }
}
