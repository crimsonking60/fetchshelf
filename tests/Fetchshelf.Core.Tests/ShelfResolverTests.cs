using Fetchshelf.Core.Catalog;
using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public sealed class ShelfResolverTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static CatalogBook Book(string id) => new()
    {
        Id = id,
        Title = id,
        Authors = ["Ann Leckie"],
        Series = [],
        MediaType = MediaType.Ebook,
        Language = Language.English,
        Genres = [],
        AddedAt = Now,
        Folder = $"/books/{id}",
        LibraryIndex = 0,
        AudioFiles = [],
        EbookFiles = [new CatalogFile($"{id}.epub", 1, "epub")],
    };

    private static readonly BookCatalog Catalog = new([Book("justice"), Book("sword"), Book("mercy-better")], []);

    private static ShelfItem Item(string id, int minutesAgo) => new(id, Now.AddMinutes(-minutesAgo));

    [Fact]
    public void Resolve_TheLatestPutOnFirst()
    {
        var books = ShelfResolver.Resolve(Catalog, [Item("justice", 30), Item("sword", 5)], new Dictionary<string, string>());

        Assert.Equal(["sword", "justice"], books.Select(book => book.Id));
    }

    [Fact]
    public void Resolve_AReplacedCopy_ShowsAsTheOneThatReplacedIt_AndOnlyOnce()
    {
        var replacedBy = new Dictionary<string, string> { ["mercy"] = "mercy-middle", ["mercy-middle"] = "mercy-better" };

        var books = ShelfResolver.Resolve(Catalog, [Item("mercy", 10), Item("mercy-better", 20)], replacedBy);

        Assert.Equal(["mercy-better"], books.Select(book => book.Id));
    }

    [Fact]
    public void Resolve_ABookNotInTheCatalog_IsLeftOut()
    {
        var books = ShelfResolver.Resolve(Catalog, [Item("unlinked", 1), Item("justice", 2)], new Dictionary<string, string>());

        Assert.Equal(["justice"], books.Select(book => book.Id));
    }

    [Fact]
    public void Resolve_AReplacementLoop_StopsAfterTenSteps()
    {
        var replacedBy = new Dictionary<string, string> { ["a"] = "b", ["b"] = "a" };

        Assert.Empty(ShelfResolver.Resolve(Catalog, [Item("a", 1)], replacedBy));
    }
}
