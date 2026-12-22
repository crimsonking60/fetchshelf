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

    [Fact]
    public void Edits_FindWhatWasAddedAndTakenOutThere()
    {
        var edits = MirroredCollection.Edits(["a", "x", "c"], ["a", "b", "c"]);
        Assert.Equal(["x"], edits.Added);
        Assert.Equal(["b"], edits.Removed);
    }

    [Fact]
    public void Edits_WithoutTheLastSync_CountEveryBookAsAdded_AndNoneAsTakenOut()
    {
        var edits = MirroredCollection.Edits(["a", "b"], null);
        Assert.Equal(["a", "b"], edits.Added);
        Assert.Empty(edits.Removed);
    }

    [Fact]
    public void Wanted_IsTheShelf_ThenBooksAddedThere_WithoutThoseTheShelfLost()
    {
        // b was put there by the last sync and has left the shelf; x was added there.
        Assert.Equal(["c", "a", "x"], MirroredCollection.Wanted(["c", "a"], ["a", "b", "x"], ["a", "b"]));
        Assert.Equal(["a", "b", "x"], MirroredCollection.Wanted(["a"], ["a", "b", "x"], null));
    }
}
