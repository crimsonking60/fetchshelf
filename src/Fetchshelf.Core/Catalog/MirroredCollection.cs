namespace Fetchshelf.Core.Catalog;

/// <summary>What a collection elsewhere (an Audiobookshelf collection) needs to hold a shelf's books, in its order.</summary>
/// <param name="Add">Books to add, in the shelf's order.</param>
/// <param name="Remove">Books to take out.</param>
/// <param name="Reorder">Whether, with those done, the books are in another order than the shelf's.</param>
public sealed record MirroredCollectionChanges(IReadOnlyList<string> Add, IReadOnlyList<string> Remove, bool Reorder)
{
    public bool None => Add.Count == 0 && Remove.Count == 0 && !Reorder;
}

/// <summary>Keeps a collection elsewhere in step with a shelf.</summary>
public static class MirroredCollection
{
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
