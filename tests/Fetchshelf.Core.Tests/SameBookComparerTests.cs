using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public class SameBookComparerTests
{
    private static TorrentMetadata Build(
        MediaType mediaType = MediaType.Audiobook,
        Language language = Language.English,
        Edition? edition = null,
        IReadOnlyList<string>? authors = null,
        IReadOnlyList<string>? narrators = null) => new()
        {
            MamId = 1,
            VipStatus = VipStatus.NotVip,
            MediaType = mediaType,
            LegacyCategory = LegacyCategory.AudiobookGeneralFiction,
            Language = language,
            Title = "Some Title",
            Edition = edition,
            Authors = authors ?? ["Jane Doe"],
            Narrators = narrators ?? [],
            MetadataSource = MetadataSource.Mam,
            UploadTime = DateTimeOffset.UtcNow,
        };

    [Fact]
    public void AreSameBook_EbookAndComicBook_AreInterchangeable()
    {
        var a = Build(mediaType: MediaType.Ebook);
        var b = Build(mediaType: MediaType.ComicBook);

        Assert.True(SameBookComparer.AreSameBook(a, b));
    }

    [Fact]
    public void AreSameBook_DifferentEditionNumbers_AreNotSameBook()
    {
        var a = Build(edition: new Edition("2nd Edition", 2));
        var b = Build(edition: new Edition("3rd Edition", 3));

        Assert.False(SameBookComparer.AreSameBook(a, b));
    }

    [Fact]
    public void AreSameBook_ANumberedEditionAndNone_AreNotSameBook()
    {
        var a = Build(edition: new Edition("2nd Edition", 2));
        var b = Build(edition: null);

        Assert.False(SameBookComparer.AreSameBook(a, b));
    }

    [Theory]
    [InlineData("UK Edition", "US Edition")]
    [InlineData("Revised Edition", null)]
    [InlineData("Illustrated Edition", null)]
    [InlineData("2020 Edition", "Deluxe Edition")]
    [InlineData("Tenth Anniversary Edition", null)]
    [InlineData("30th Anniversary Edition", "UK Edition")]
    public void AreSameBook_EditionLabelsWithoutAnEditionNumber_AreSameBook(string label, string? otherLabel)
    {
        static Edition? EditionOf(string? label) => label is null ? null : new Edition(label, EditionNumberIn(label));
        var a = Build(edition: EditionOf(label));
        var b = Build(edition: EditionOf(otherLabel));

        Assert.True(SameBookComparer.AreSameBook(a, b));
        Assert.True(SameBookComparer.AreSameBook(b, a));
    }

    [Fact]
    public void AreSameBook_ANumberedEditionAndALabelOnly_AreNotSameBook()
    {
        var a = Build(edition: new Edition("2nd Edition", 2));
        var b = Build(edition: new Edition("UK Edition", 0));

        Assert.False(SameBookComparer.AreSameBook(a, b));
    }

    /// <summary>The number an anniversary's label carries, as the edition extractor gives it ("30th" is 30).</summary>
    private static int EditionNumberIn(string label) => label switch
    {
        "Tenth Anniversary Edition" => 10,
        "30th Anniversary Edition" => 30,
        _ => 0,
    };

    [Fact]
    public void AreSameBook_EditionNumberZeroWithMatchingLabel_AreSameBook()
    {
        var a = Build(edition: new Edition("UK Edition", 0));
        var b = Build(edition: new Edition("UK Edition", 0));

        Assert.True(SameBookComparer.AreSameBook(a, b));
    }

    [Fact]
    public void AreSameBook_DifferentLanguages_AreNotSameBook()
    {
        var a = Build(language: Language.English);
        var b = Build(language: Language.French);

        Assert.False(SameBookComparer.AreSameBook(a, b));
    }

    [Fact]
    public void AreSameBook_NoSharedAuthor_AreNotSameBook()
    {
        var a = Build(authors: ["Jane Doe"]);
        var b = Build(authors: ["John Smith"]);

        Assert.False(SameBookComparer.AreSameBook(a, b));
    }

    [Fact]
    public void AreSameBook_BothHaveNoNarrators_AreSameBook()
    {
        var a = Build(narrators: []);
        var b = Build(narrators: []);

        Assert.True(SameBookComparer.AreSameBook(a, b));
    }

    [Fact]
    public void AreSameBook_SharedNarrator_AreSameBook()
    {
        var a = Build(narrators: ["Narrator One", "Narrator Two"]);
        var b = Build(narrators: ["Narrator Two"]);

        Assert.True(SameBookComparer.AreSameBook(a, b));
    }

    [Fact]
    public void AreSameBook_OneHasNarratorOtherDoesNot_AreNotSameBook()
    {
        var a = Build(narrators: ["Narrator One"]);
        var b = Build(narrators: []);

        Assert.False(SameBookComparer.AreSameBook(a, b));
    }

    [Theory]
    [InlineData("J. R. R. Tolkien", "J.R.R. Tolkien")]
    [InlineData("Ursula K. Le Guin", "ursula k. leguin")]
    public void AreSameBook_AuthorsSpelledDifferently_StillShareTheAuthor(string a, string b)
    {
        Assert.True(SameBookComparer.AreSameBook(Build(authors: [a]), Build(authors: [b])));
    }

    [Fact]
    public void AreSameBook_NarratorsSpelledDifferently_StillAgree()
    {
        Assert.True(SameBookComparer.AreSameBook(Build(narrators: ["Michael Kramer"]), Build(narrators: ["michael  kramer"])));
    }

    [Fact]
    public void AreSameBook_AuthorsWithNoLettersAtAll_DontMatch()
    {
        Assert.False(SameBookComparer.AreSameBook(Build(authors: ["?"]), Build(authors: ["?"])));
    }
}
