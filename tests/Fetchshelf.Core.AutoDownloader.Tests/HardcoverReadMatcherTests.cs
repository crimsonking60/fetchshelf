using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.AutoDownloader.Tests;

public class HardcoverReadMatcherTests
{
    private static HardcoverReadCandidate Book(
        string id, string title = "The Hobbit", string author = "J. R. R. Tolkien", MediaType mediaType = MediaType.Ebook,
        string? identifier = null, long? lookedUp = null) =>
        new(id, title, [author], mediaType, BookIdentifiers.From([identifier]), lookedUp);

    private static HardcoverReadBook Read(long id = 7, string title = "The Hobbit", string author = "J.R.R. Tolkien", params string[] identifiers) =>
        new(id, title, [author], identifiers);

    [Fact]
    public void Match_ByTheLookupsHardcoverId_FindsItWhateverItsTitle()
    {
        var matcher = new HardcoverReadMatcher([Book("a", title: "There and Back Again", lookedUp: 7)]);

        Assert.Equal(["a"], matcher.Match(Read(7)));
    }

    [Theory]
    [InlineData("978-0-261-10221-7")]
    [InlineData("0261102214")]
    public void Match_ByIsbn_WithOrWithoutHyphensAndAsIsbn10(string mamIsbn)
    {
        var matcher = new HardcoverReadMatcher([Book("a", title: "Hobbit (Illustrated)", author: "Someone Else", identifier: mamIsbn)]);

        Assert.Equal(["a"], matcher.Match(Read(identifiers: "9780261102217")));
    }

    [Fact]
    public void Match_ByAsin_FindsTheAudiobook()
    {
        var matcher = new HardcoverReadMatcher([Book("a", title: "Hobbit", mediaType: MediaType.Audiobook, identifier: "B0099SKFOO")]);

        Assert.Equal(["a"], matcher.Match(Read(identifiers: "B0099SKFOO")));
    }

    [Fact]
    public void Match_ByTitleAndAuthor_FindsEveryFormatAndCopy()
    {
        var matcher = new HardcoverReadMatcher(
        [
            Book("ebook"),
            Book("audiobook", mediaType: MediaType.Audiobook),
            Book("second-ebook"),
            Book("other", title: "The Silmarillion"),
        ]);

        Assert.Equal(["ebook", "audiobook", "second-ebook"], matcher.Match(Read()));
    }

    [Fact]
    public void Match_AnotherAuthorOfTheSameTitle_IsNotTheBook()
    {
        var matcher = new HardcoverReadMatcher([Book("a", author: "Someone Else")]);

        Assert.Empty(matcher.Match(Read()));
    }

    [Fact]
    public void Match_ABookALookupMatchedToAnotherHardcoverBook_IsLeftOut()
    {
        // The same title and author, but the lookup says it is Hardcover's book 8, such as another book of that title.
        var matcher = new HardcoverReadMatcher([Book("a", lookedUp: 8, identifier: "9780261102217"), Book("b")]);

        Assert.Equal(["b"], matcher.Match(Read(7, identifiers: "9780261102217")));
    }

    [Fact]
    public void Match_FoundSeveralWays_IsListedOnce()
    {
        var matcher = new HardcoverReadMatcher([Book("a", identifier: "9780261102217", lookedUp: 7)]);

        Assert.Equal(["a"], matcher.Match(Read(7, identifiers: "9780261102217")));
    }

    [Fact]
    public void Match_NotInTheLibrary_FindsNothing()
    {
        var matcher = new HardcoverReadMatcher([Book("a", title: "The Silmarillion")]);

        Assert.Empty(matcher.Match(Read()));
    }
}
