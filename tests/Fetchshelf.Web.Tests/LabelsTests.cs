using System.Net;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Web.Pages;

namespace Fetchshelf.Web.Tests;

/// <summary>Media types, languages and costs are stored by their enum names; the pages show one label for each.</summary>
public class LabelsTests
{
    [Fact]
    public void MediaTypes_EachHaveALabel_ThatIsNotARunTogetherName() =>
        Assert.All(Enum.GetValues<MediaType>(), type =>
        {
            Assert.NotEqual("Unknown", MediaTypeLabels.Of(type));
            Assert.DoesNotMatch("[a-z][A-Z]", MediaTypeLabels.Of(type));
            Assert.Equal(MediaTypeLabels.Of(type), MediaTypeLabels.OfName(type.ToString()));
        });

    [Fact]
    public void Costs_EachHaveALabel_ThatIsNotARunTogetherName() =>
        Assert.All(Enum.GetValues<SelectedTorrentCost>(), cost => Assert.DoesNotMatch("[a-z][A-Z]", CostLabels.Of(cost.ToString())));

    [Theory]
    [InlineData("ComicBook", "Comic book")]
    [InlineData("PeriodicalEbook", "Periodical (ebook)")]
    [InlineData("SomethingNew", "SomethingNew")]
    [InlineData("99", "99")]
    public void MediaType_ByName(string name, string expected) => Assert.Equal(expected, MediaTypeLabels.OfName(name));

    [Theory]
    [InlineData("BrazilianPortuguese", "Brazilian Portuguese")]
    [InlineData("SomethingNew", "SomethingNew")]
    public void Language_ByName(string name, string expected) => Assert.Equal(expected, LanguageLabels.OfName(name));

    [Theory]
    [InlineData("Vip", "VIP")]
    [InlineData("UseWedge", "Wedge")]
    [InlineData("TryWedge", "Wedge if one is left")]
    [InlineData("Free", "Free")]
    public void Cost_ByName(string name, string expected) => Assert.Equal(expected, CostLabels.Of(name));

    [Fact]
    public async Task TorrentPages_ShowTheLabels_AndKeepTheStoredNamesInAddresses()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedTorrentAsync(fixture, "hash1", OrganizerTestSupport.BuildMetadata("A Comic", ["An Author"]) with
        {
            MediaType = MediaType.ComicBook,
            Language = Language.BrazilianPortuguese,
        });
        using var client = fixture.CreateClient();

        var list = WebUtility.HtmlDecode(await client.GetStringAsync("/torrents?MediaType=ComicBook"));
        var page = WebUtility.HtmlDecode(await client.GetStringAsync("/torrents/hash1"));
        var edit = WebUtility.HtmlDecode(await client.GetStringAsync("/torrents/edit/hash1"));

        Assert.Contains(">A Comic</a>", list);
        Assert.Contains("<option value=\"ComicBook\" selected=\"selected\">Comic book</option>", list);
        Assert.Contains("<option value=\"BrazilianPortuguese\">Brazilian Portuguese</option>", list);
        Assert.Contains("Media type: Comic book", list);
        Assert.Contains("<span class=\"value\">Comic book</span>", page);
        Assert.Contains("<span class=\"value\">Brazilian Portuguese</span>", page);
        Assert.Matches("<option (selected=\"selected\" )?value=\"BrazilianPortuguese\"( selected=\"selected\")?>Brazilian Portuguese</option>", edit);
        Assert.Matches("<option[^>]*selected=\"selected\"[^>]*>Brazilian Portuguese</option>", edit);
    }
}
