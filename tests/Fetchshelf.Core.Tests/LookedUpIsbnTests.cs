using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public class LookedUpIsbnTests
{
    [Theory]
    // An audiobook found by its ASIN: the edition is the audiobook, its ISBN is the book's.
    [InlineData(MediaType.Audiobook, null, "asin", "9781250000001", "9781250000001")]
    // MAM's ISBN field holding the ASIN is no ISBN.
    [InlineData(MediaType.Audiobook, "B00AAAAAAA", "asin", "9781250000001", "9781250000001")]
    // An audiobook found by title would get a printed edition's.
    [InlineData(MediaType.Audiobook, null, "title", "9781250000001", null)]
    // An ebook found by title: the print and ebook editions are the same text.
    [InlineData(MediaType.Ebook, null, "title", "9781250000001", "9781250000001")]
    // A book with an ISBN on MAM keeps its own.
    [InlineData(MediaType.Ebook, "9780000000002", "title", "9781250000001", null)]
    [InlineData(MediaType.Ebook, null, "isbn", "9781250000001", null)]
    // A comic is only ever found by its ISBN.
    [InlineData(MediaType.ComicBook, null, "title", "9781250000001", null)]
    [InlineData(MediaType.Ebook, null, "title", null, null)]
    public void Fill_OnlyForABookWithout_FromAnEditionOfItsFormat(MediaType mediaType, string? mamIsbn, string matchedBy, string? lookedUp, string? expected) =>
        Assert.Equal(expected, LookedUpIsbn.Fill(mediaType, mamIsbn, matchedBy, lookedUp));
}
