using Fetchshelf.Core.Catalog;

namespace Fetchshelf.Core.Tests;

public class MirroredCollectionTests
{
    [Fact]
    public void Changes_InStep_AreNone() =>
        Assert.True(MirroredCollection.Changes(["a", "b"], ["a", "b"]).None);

    [Fact]
    public void Changes_NewBooksAtTheEnd_AreAddedWithoutReordering()
    {
        var changes = MirroredCollection.Changes(["a", "b", "c"], ["a", "b"]);
        Assert.Equal(["c"], changes.Add);
        Assert.Empty(changes.Remove);
        Assert.False(changes.Reorder);
    }

    [Fact]
    public void Changes_ANewBookFirst_IsAddedThenTheOrderSet()
    {
        var changes = MirroredCollection.Changes(["c", "a", "b"], ["a", "b", "x"]);
        Assert.Equal(["c"], changes.Add);
        Assert.Equal(["x"], changes.Remove);
        Assert.True(changes.Reorder);
    }

    [Fact]
    public void Changes_TheSameBooksInAnotherOrder_AreReordered()
    {
        var changes = MirroredCollection.Changes(["b", "a"], ["a", "b"]);
        Assert.Empty(changes.Add);
        Assert.Empty(changes.Remove);
        Assert.True(changes.Reorder);
    }

    [Fact]
    public void Changes_ABookTwiceOnTheShelf_CountsOnce() =>
        Assert.True(MirroredCollection.Changes(["a", "b", "a"], ["a", "b"]).None);
}
