namespace Fetchshelf.Core.AutoDownloader.Tests;

public sealed class QueueOrderTests
{
    private static readonly int[] Queue = [1, 2, 3, 4, 5];

    [Fact]
    public void Top_PutsTheMovedFirst_InTheirOwnOrder() =>
        Assert.Equal([2, 4, 1, 3, 5], QueueOrder.Move(Queue, [4, 2], QueueMove.Top));

    [Fact]
    public void Bottom_PutsTheMovedLast_InTheirOwnOrder() =>
        Assert.Equal([1, 3, 5, 2, 4], QueueOrder.Move(Queue, [4, 2], QueueMove.Bottom));

    [Fact]
    public void Up_MovesEachOnePlace_PastTheNextOneNotMoved()
    {
        Assert.Equal([1, 3, 2, 4, 5], QueueOrder.Move(Queue, [3], QueueMove.Up));
        Assert.Equal([1, 3, 4, 2, 5], QueueOrder.Move(Queue, [3, 4], QueueMove.Up));
        Assert.Equal([1, 2, 3, 4, 5], QueueOrder.Move(Queue, [1], QueueMove.Up));
    }

    [Fact]
    public void Down_MovesEachOnePlace_PastTheNextOneNotMoved()
    {
        Assert.Equal([1, 2, 4, 3, 5], QueueOrder.Move(Queue, [3], QueueMove.Down));
        Assert.Equal([1, 4, 2, 3, 5], QueueOrder.Move(Queue, [2, 3], QueueMove.Down));
        Assert.Equal([1, 2, 3, 4, 5], QueueOrder.Move(Queue, [5], QueueMove.Down));
    }

    [Fact]
    public void IdsNotInTheQueue_AreIgnored() =>
        Assert.Equal(Queue, QueueOrder.Move(Queue, [9], QueueMove.Top));
}
