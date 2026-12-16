namespace Fetchshelf.Core.Catalog;

/// <summary>What a collection elsewhere (an Audiobookshelf collection) needs to hold a shelf's books, in its order.</summary>
/// <param name="Add">Books to add, in the shelf's order.</param>
/// <param name="Remove">Books to take out.</param>
/// <param name="Reorder">Whether, with those done, the books are in another order than the shelf's.</param>
public sealed record MirroredCollectionChanges(IReadOnlyList<string> Add, IReadOnlyList<string> Remove, bool Reorder)
{
    public bool None => Add.Count == 0 && Remove.Count == 0 && !Reorder;
}

/// <summary>What was done to a collection elsewhere since Fetchshelf last left it in step with its shelf.</summary>
/// <param name="Added">Books put in the collection there, in its order.</param>
/// <param name="Removed">Books taken out of it there.</param>
public sealed record MirroredCollectionEdits(IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

/// <summary>
/// Keeps a collection elsewhere in step with a shelf, both ways: what was added or taken out there since the last sync is
/// found by comparing the collection with what the sync left in it.
/// </summary>
public static class MirroredCollection
{
    /// <summary>What was added to and taken out of the collection since the last sync left it holding <paramref name="lastSynced"/>.</summary>
    /// <param name="collection">The collection's books now.</param>
    /// <param name="lastSynced">
    /// The shelf's books the last sync left in it; null when not known (a collection made before they were kept): then
    /// every book in it counts as added there, and none as taken out.
    /// </param>
    public static MirroredCollectionEdits Edits(IReadOnlyList<string> collection, IReadOnlyList<string>? lastSynced)
    {
        var have = collection.ToHashSet(StringComparer.Ordinal);
        var last = (lastSynced ?? []).ToHashSet(StringComparer.Ordinal);
        return new MirroredCollectionEdits(
            collection.Where(id => !last.Contains(id)).Distinct(StringComparer.Ordinal).ToList(),
            (lastSynced ?? []).Where(id => !have.Contains(id)).Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// What the collection should hold: the shelf's books in its order, then the books added there that aren't on the
    /// shelf, such as one Fetchshelf has no record of, in the collection's order. Books the last sync put there and the
    /// shelf no longer has are left out: taken off the shelf, they come out of the collection.
    /// </summary>
    public static IReadOnlyList<string> Wanted(IReadOnlyList<string> shelf, IReadOnlyList<string> collection, IReadOnlyList<string>? lastSynced)
    {
        var want = shelf.Distinct(StringComparer.Ordinal).ToList();
        var wantSet = want.ToHashSet(StringComparer.Ordinal);
        var last = (lastSynced ?? []).ToHashSet(StringComparer.Ordinal);
        return [.. want, .. collection.Where(id => !wantSet.Contains(id) && !last.Contains(id)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The changes that make <paramref name="existing"/> hold <paramref name="wanted"/>, in that order.</summary>
    /// <param name="wanted">The shelf's books, by their ids there, in the shelf's order; duplicates count once.</param>
    /// <param name="existing">The collection's books, in its order.</param>
    public static MirroredCollectionChanges Changes(IReadOnlyList<string> wanted, IReadOnlyList<string> existing)
    {
        var want = wanted.Distinct(StringComparer.Ordinal).ToList();
        var wantSet = want.ToHashSet(StringComparer.Ordinal);
        var haveSet = existing.ToHashSet(StringComparer.Ordinal);
        var add = want.Where(id => !haveSet.Contains(id)).ToList();
        var remove = existing.Where(id => !wantSet.Contains(id)).Distinct(StringComparer.Ordinal).ToList();
        // Added books go at the end: unless they belong there, the order needs setting afterwards.
        var after = existing.Where(wantSet.Contains).Distinct(StringComparer.Ordinal).Concat(add).ToList();
        return new MirroredCollectionChanges(add, remove, !after.SequenceEqual(want, StringComparer.Ordinal));
    }
}
