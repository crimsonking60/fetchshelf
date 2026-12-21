using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public class ComicPageOrderTests
{
    [Fact]
    public void Pages_NumbersInNaturalOrder_CaseIgnored()
    {
        Assert.Equal(
            ["Page1.jpg", "page2.jpg", "page10.jpg"],
            ComicPageOrder.Pages(["page10.jpg", "page2.jpg", "Page1.jpg"]));
    }

    [Fact]
    public void Pages_LeadingZeros_SortByTheirValue()
    {
        Assert.Equal(["p01.png", "p2.png", "p003.png"], ComicPageOrder.Pages(["p003.png", "p2.png", "p01.png"]));
    }

    [Fact]
    public void Pages_AFoldersPagesStayTogether_BeforeANameThatOnlyStartsTheSame()
    {
        Assert.Equal(
            ["Saga/01.jpg", "Saga/02.jpg", "Saga 2/01.jpg", "Saga-x.jpg"],
            ComicPageOrder.Pages(["Saga-x.jpg", "Saga 2/01.jpg", "Saga/02.jpg", "Saga/01.jpg"]));
    }

    [Fact]
    public void Pages_MixedNames_NumbersInsideText()
    {
        Assert.Equal(
            ["Dusk 001 (2019)/cover.jpg", "Dusk 001 (2019)/Dusk 001-002.jpg", "Dusk 001 (2019)/Dusk 001-010.jpg"],
            ComicPageOrder.Pages(["Dusk 001 (2019)/Dusk 001-010.jpg", "Dusk 001 (2019)/cover.jpg", "Dusk 001 (2019)/Dusk 001-002.jpg"]));
    }

    [Theory]
    [InlineData("01.jpg", true)]
    [InlineData("a/01.JPEG", true)]
    [InlineData("01.avif", true)]
    [InlineData("01.svg", false)]
    [InlineData("ComicInfo.xml", false)]
    [InlineData("__MACOSX/._01.jpg", false)]
    [InlineData(".hidden.jpg", false)]
    [InlineData("a/.thumbs/01.jpg", false)]
    public void IsPage_ImagesThatArentHidden(string name, bool expected) =>
        Assert.Equal(expected, ComicPageOrder.IsPage(name));
}
