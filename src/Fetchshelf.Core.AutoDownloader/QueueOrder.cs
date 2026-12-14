namespace Fetchshelf.Core.AutoDownloader;

/// <summary>Where a move on the Queue page takes the selections it moves.</summary>
public enum QueueMove
{
    Top,
    Up,
    Down,
    Bottom,
}

/// <summary>Moves in the download queue's order, worked out on the waiting selections' ids, first to start first.</summary>
public static class QueueOrder
{
    /// <summary>
    /// The queue after moving <paramref name="moved"/>: to the top or the bottom, keeping their order among themselves,
    /// or one place up or down, each past the next one not moved. Ids not in the queue are ignored.
    /// </summary>
    public static IReadOnlyList<int> Move(IReadOnlyList<int> queue, IReadOnlyCollection<int> moved, QueueMove move)
    {
        var movedSet = moved.ToHashSet();
        switch (move)
        {
            case QueueMove.Top:
                return [.. queue.Where(movedSet.Contains), .. queue.Where(id => !movedSet.Contains(id))];
            case QueueMove.Bottom:
                return [.. queue.Where(id => !movedSet.Contains(id)), .. queue.Where(movedSet.Contains)];
            case QueueMove.Up:
                {
                    var order = queue.ToList();
                    for (var i = 1; i < order.Count; i++)
                    {
                        if (movedSet.Contains(order[i]) && !movedSet.Contains(order[i - 1]))
                        {
                            (order[i - 1], order[i]) = (order[i], order[i - 1]);
                        }
                    }

                    return order;
                }

            default:
                {
                    var order = queue.ToList();
                    for (var i = order.Count - 2; i >= 0; i--)
                    {
                        if (movedSet.Contains(order[i]) && !movedSet.Contains(order[i + 1]))
                        {
                            (order[i + 1], order[i]) = (order[i], order[i + 1]);
                        }
                    }

                    return order;
                }
        }
    }
}
