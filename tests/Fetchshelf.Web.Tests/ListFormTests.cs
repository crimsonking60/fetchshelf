using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Pages.Lists;

namespace Fetchshelf.Web.Tests;

/// <summary>The list editor's form, read from a block as written by hand and written back.</summary>
public class ListFormTests
{
    private const string HandWritten = """
        [[hardcover_list]]
        name = "Lantern"
        status = "read"
        prefer_format = "Audio"
        client = "Dusk"
        max_active_downloads = 3

        [[hardcover_list.grab]]
        cost = "all"
        media_type = ["audiobook"]
        categories = { audio = ["internet", "fantasy"], radio = true }
        languages = ["english", "brazilian"]
        flags = { crude = false, lgbt = true }
        exclude_uploader = ["Nightfall", "Saga"]
        min_seeders = 0
        """;

    private static HardcoverListForm Read(string toml) =>
        HardcoverListForm.FromTable(ConfigLoader.TablesOf(toml, PageListBlock.HardcoverList).Single());

    [Fact]
    public void FromTable_ReadsEverySpellingTheFileAccepts_AsTheFormOffersIt()
    {
        var form = Read(HandWritten);

        Assert.Equal(("Lantern", HardcoverListForm.FromStatus, "read"), (form.Name, form.Source, form.Status));
        Assert.Equal("audio", form.PreferFormat);
        Assert.Equal(3, form.MaxActiveDownloads);
        var grab = Assert.Single(form.Grabs);
        Assert.Equal("ratio", grab.Cost);
        Assert.Equal(["Audiobook"], grab.MediaTypes);
        Assert.Equal(CategoryChoice.Picked, grab.Audio.Mode);
        Assert.Equal(["Computer/Internet", "Fantasy"], grab.Audio.Names);
        Assert.Equal(CategoryChoice.All, grab.Ebook.Mode);
        Assert.Equal(CategoryChoice.None, grab.Musicology.Mode);
        Assert.Equal(CategoryChoice.All, grab.Radio.Mode);
        Assert.Equal(GrabForm.LanguagesPicked, grab.LanguagesMode);
        Assert.Equal(["English", "Brazilian Portuguese"], grab.Languages);
        Assert.Equal(GrabForm.Forbidden, grab.Flags["crude_language"]);
        Assert.Equal(GrabForm.Required, grab.Flags["lgbt"]);
        Assert.Equal("Nightfall, Saga", grab.ExcludeUploader);
        Assert.Equal(0, grab.MinSeeders);
    }

    [Fact]
    public void ToTable_WritesBackWhatItRead_InTheFormsSpelling()
    {
        var toml = TomlBlockWriter.Write(PageListBlock.HardcoverList, Read(HandWritten).ToTable());

        Assert.Equal(Read(HandWritten).ToTable().Count, Read(toml).ToTable().Count);
        Assert.Contains("cost = \"ratio\"", toml);
        Assert.Contains("categories = { audio = [\"Computer/Internet\", \"Fantasy\"], radio = true }", toml);
        Assert.Contains("flags = { crude_language = false, lgbt = true }", toml);
        Assert.Contains("exclude_uploader = [\"Nightfall\", \"Saga\"]", toml);
        Assert.Contains("min_seeders = 0", toml);
        Assert.DoesNotContain("mode", toml);
        Assert.Equal(toml, TomlBlockWriter.Write(PageListBlock.HardcoverList, Read(toml).ToTable()));
    }

    [Fact]
    public void ANewForm_IsAListOfWantToRead_WithOneFreeGrabBlock_AndNothingElse()
    {
        var toml = TomlBlockWriter.Write(PageListBlock.HardcoverList, new HardcoverListForm { Name = "Lantern" }.ToTable());

        Assert.Equal("[[hardcover_list]]\nname = \"Lantern\"\nstatus = \"want_to_read\"\n\n[[hardcover_list.grab]]\ncost = \"free\"\n", toml);
    }
}
