using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.AutoDownloader.Tests;

public class ListLibraryMatcherTests
{
    private static ListCandidate<string> Build(string payload, string title, IReadOnlyList<string> authors, MediaType mediaType = MediaType.Audiobook) => new()
    {
        Metadata = new TorrentMetadata
        {
            MamId = 1,
            VipStatus = VipStatus.NotVip,
            MediaType = mediaType,
            LegacyCategory = LegacyCategory.AudiobookGeneralFiction,
            Language = Language.English,
            Title = title,
            Authors = authors,
            MetadataSource = MetadataSource.Mam,
            UploadTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        },
        Payload = payload,
    };

    [Fact]
    public void ConfidentMatch_ReturnsCandidate()
    {
        var candidates = new[] { Build("match", "Mistborn", ["Brandon Sanderson"]) };

        var match = ListLibraryMatcher.FindMatch("Mistborn", ["Brandon Sanderson"], FilterMainType.Audio, candidates);

        Assert.NotNull(match);
        Assert.Equal("match", match.Payload);
    }

    [Fact]
    public void ListTitleWithASubtitle_MatchesAnUploadWithoutIt()
    {
        var candidates = new[] { Build("match", "Sky Lanterns", ["Ada Brightwater", "Tomas Reed"], MediaType.Ebook) };

        var match = ListLibraryMatcher.FindMatch(
            "Sky Lanterns: The Curious and Complete Chronicle of the Last Lamplighter", ["Tomas Reed"], FilterMainType.Ebook, candidates);

        Assert.Equal("match", match?.Payload);
    }

    [Fact]
    public void ListTitleWithASubtitle_StillNeedsTheAuthor()
    {
        var candidates = new[] { Build("no-match", "Sky Lanterns", ["Someone Else"], MediaType.Ebook) };

        Assert.Null(ListLibraryMatcher.FindMatch("Sky Lanterns: A Chronicle", ["Tomas Reed"], FilterMainType.Ebook, candidates));
    }

    [Fact]
    public void ListTitleWithASubtitle_DoesNotMatchAnotherBookSharingTheMainTitle()
    {
        var candidates = new[] { Build("no-match", "Mistborn: Secret History", ["Brandon Sanderson"]) };

        Assert.Null(ListLibraryMatcher.FindMatch("Mistborn: The Final Empire", ["Brandon Sanderson"], FilterMainType.Audio, candidates));
    }

    [Fact]
    public void ListTitleWithoutASubtitle_MatchesAnUploadWithOne()
    {
        var candidates = new[] { Build("match", "The Winter Tales: A Hundred Fireside Stories : The Complete Edition", ["Anonymous"], MediaType.Ebook) };

        var match = ListLibraryMatcher.FindMatch("The Winter Tales", ["Anonymous"], FilterMainType.Ebook, candidates);

        Assert.Equal("match", match?.Payload);
    }

    [Theory]
    [InlineData("Mistborn", "Mistborn: Secret History", "Mistborn", "3.5", true)]
    [InlineData("Mistborn", "Mistborn: The Final Empire", "Mistborn", "1", false)]
    [InlineData("Mistborn", "Mistborn: Secret History", "Cosmere", "3.5", false)]
    [InlineData("Mistborn", "Mistborn: Secret History", null, null, false)]
    [InlineData("Mistborn", "Mistborn", "Mistborn", "3.5", false)]
    public void IsAnotherBookOfTheSeries_OnlyWhenTheUploadsSubtitleWasLeftOutAndItsNumberDiffers(
        string listTitle, string candidateTitle, string? candidateSeries, string? candidateNumber, bool expected)
    {
        IReadOnlyList<Series> series = candidateSeries is null ? [] : [SeriesParser.Parse(candidateSeries, candidateNumber)];

        Assert.Equal(expected, ListLibraryMatcher.IsAnotherBookOfTheSeries(listTitle, ("Mistborn", 1), candidateTitle, series));
    }

    [Fact]
    public void IsAnotherBookOfTheSeries_WithoutTheListsSeries_IsFalse() =>
        Assert.False(ListLibraryMatcher.IsAnotherBookOfTheSeries("Mistborn", null, "Mistborn: Secret History", [SeriesParser.Parse("Mistborn", "3.5")]));

    [Fact]
    public void BookWithoutAuthors_MatchesOnTheTitleAlone()
    {
        var candidates = new[] { Build("match", "Mistborn", ["Brandon Sanderson"]) };

        var match = ListLibraryMatcher.FindMatch("Mistborn", [], FilterMainType.Audio, candidates);

        Assert.Equal("match", match?.Payload);
    }

    [Fact]
    public void BookWithoutAuthors_StillNeedsTheTitle()
    {
        var candidates = new[] { Build("no-match", "A Completely Different Book", ["Brandon Sanderson"]) };

        Assert.Null(ListLibraryMatcher.FindMatch("Mistborn", [], FilterMainType.Audio, candidates));
    }

    [Fact]
    public void TitleBelowThreshold_ReturnsNull()
    {
        var candidates = new[] { Build("no-match", "A Completely Different Book", ["Brandon Sanderson"]) };

        var match = ListLibraryMatcher.FindMatch("Mistborn", ["Brandon Sanderson"], FilterMainType.Audio, candidates);

        Assert.Null(match);
    }

    [Fact]
    public void AuthorBelowThreshold_ReturnsNull()
    {
        var candidates = new[] { Build("no-match", "Mistborn", ["A Totally Different Author"]) };

        var match = ListLibraryMatcher.FindMatch("Mistborn", ["Brandon Sanderson"], FilterMainType.Audio, candidates);

        Assert.Null(match);
    }

    [Fact]
    public void NoCandidates_ReturnsNull()
    {
        var match = ListLibraryMatcher.FindMatch<string>("Mistborn", ["Brandon Sanderson"], FilterMainType.Audio, []);

        Assert.Null(match);
    }

    [Fact]
    public void WrongMainType_IsSkipped()
    {
        var candidates = new[] { Build("no-match", "Mistborn", ["Brandon Sanderson"], MediaType.Ebook) };

        var match = ListLibraryMatcher.FindMatch("Mistborn", ["Brandon Sanderson"], FilterMainType.Audio, candidates);

        Assert.Null(match);
    }

    [Theory]
    [InlineData("R.T. de Vries", "R T de Vries")]
    [InlineData("R.T. de Vries", "R. T. de Vries")]
    [InlineData("Henry P. Dowd Jr.", "Henry P Dowd")]
    [InlineData("Henry P. Dowd, Jr.", "Henry P. Dowd Jr")]
    [InlineData("ann-marie quill", "Ann Marie Quill")]
    public void AnAuthorWrittenWithOtherPunctuationOrASuffix_Matches(string listAuthor, string mamAuthor)
    {
        var candidates = new[] { Build("match", "Slow Sky", [mamAuthor], MediaType.Ebook) };

        Assert.NotNull(ListLibraryMatcher.FindMatch("Slow Sky", [listAuthor], FilterMainType.Ebook, candidates));
    }

    [Fact]
    public void AnotherAuthorWithASimilarName_StillDoesntMatch()
    {
        var candidates = new[] { Build("other", "Slow Sky", ["R T de Vos"], MediaType.Ebook) };

        Assert.Null(ListLibraryMatcher.FindMatch("Slow Sky", ["R.T. de Vries"], FilterMainType.Ebook, candidates));
    }
}
