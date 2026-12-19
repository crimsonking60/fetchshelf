using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Core.Tests;

public class DescriptionTextTests
{
    [Fact]
    public void From_DropsTagsScriptsAndExtraBlankLines()
    {
        var text = DescriptionText.From("<p>One</p><style>p{}</style><p>Two &lt;3</p><br><br><br><br>Three");

        Assert.Equal("One\nTwo <3\n\nThree", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("<p> </p><br>")]
    public void From_NothingLeft_IsNull(string? html) => Assert.Null(DescriptionText.From(html));

    [Fact]
    public void ToHtml_EscapesMarkupAndKeepsLines()
    {
        var html = DescriptionText.ToHtml("  Fish & <chips>\r\nSecond line  \n\nThird\n ");

        Assert.Equal("Fish &amp; &lt;chips&gt;<br />Second line<br /><br />Third", html);
        Assert.Equal("Fish & <chips>\nSecond line\n\nThird", DescriptionText.From(html));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n ")]
    [InlineData(null)]
    public void ToHtml_BlankText_IsNull(string? text) => Assert.Null(DescriptionText.ToHtml(text));
}
