using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Data.Tests;

/// <summary>Lists set on the Lists page: their block alone, and read with the file as if it were added at its end.</summary>
public sealed class PageListConfigTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-page-list-config-tests-").FullName;

    private string ConfigPath => Path.Combine(_tempDir, "config.toml");

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private const string File = """
        mam_id = ""

        [[qbittorrent]]
        url = "http://qbittorrent:8080"
        username = "admin"
        password = "secret"

        [hardcover]
        token = "t"

        [[hardcover_list]]
        name = "Saga"
        status = "want_to_read"

        [[hardcover_list.grab]]
        cost = "free"

        [bonus]
        keep_points = 1000
        """;

    private const string Lantern = """
        [[hardcover_list]]
        name = "Lantern"
        list = "lantern-books"

        [[hardcover_list.grab]]
        cost = "wedge"
        """;

    private FetchshelfSettings LoadFile(string toml = File)
    {
        System.IO.File.WriteAllText(ConfigPath, toml);
        return ConfigLoader.Load(ConfigPath);
    }

    [Fact]
    public void LoadWith_ABlocksValues_AreReadAsTheyAre_WithoutSubstitution()
    {
        const string block = """
            [[file_list]]
            name = "Costs ${NOT_SET_ANYWHERE}"
            path = "/lists/books.txt"

            [[file_list.grab]]
            cost = "free"
            """;

        var settings = ConfigLoader.LoadWith(LoadFile(), [block]);

        Assert.Equal("Costs ${NOT_SET_ANYWHERE}", settings.FileList.Single().Name);
    }

    [Fact]
    public void LoadWith_ABlockAfterTheFile_IsAListAfterTheFilesOwn()
    {
        var settings = ConfigLoader.LoadWith(LoadFile(), [Lantern]);

        Assert.Equal(["Saga", "Lantern"], settings.HardcoverList.Select(list => list.Name));
        Assert.Equal("lantern-books", settings.HardcoverList[1].List);
        Assert.Equal(ConfiguredCost.Wedge, settings.HardcoverList[1].Grab.Single().Cost);
        // The file's grab block stays with its own list, though a table comes between it and the end.
        Assert.Single(settings.HardcoverList[0].Grab);
        Assert.Equal(1000, settings.Bonus!.KeepPoints);
    }

    [Fact]
    public void LoadWith_DoesntReadTheFileAgain()
    {
        var fileSettings = LoadFile();
        System.IO.File.WriteAllText(ConfigPath, "mam_id = \"\"\n");

        var settings = ConfigLoader.LoadWith(fileSettings, [Lantern]);

        Assert.Equal(2, settings.HardcoverList.Count);
    }

    [Fact]
    public void LoadWith_ABlockTheFileTurnsDown_SaysWhy()
    {
        var exception = Assert.Throws<ConfigurationException>(() => ConfigLoader.LoadWith(LoadFile(), ["""
            [[hardcover_list]]
            name = "Lantern"
            list = "lantern-books"
            client = "Nightfall"

            [[hardcover_list.grab]]
            cost = "free"
            """]));

        Assert.Contains("Nightfall", exception.Message);
    }

    [Fact]
    public void LoadWith_ANameTheFileHas_IsTurnedDown()
    {
        var exception = Assert.Throws<ConfigurationException>(() => ConfigLoader.LoadWith(LoadFile(), [Lantern.Replace("\"Lantern\"", "\"Saga\"", StringComparison.Ordinal)]));

        Assert.Contains("Saga", exception.Message);
    }

    [Fact]
    public void LoadWith_AFileListsRelativePath_IsUnderTheConfigFilesFolder()
    {
        var settings = ConfigLoader.LoadWith(LoadFile(), ["""
            [[file_list]]
            name = "Nightfall"
            path = "lists/nightfall.csv"

            [[file_list.grab]]
            cost = "free"
            """]);

        Assert.Equal(Path.Combine(_tempDir, "lists", "nightfall.csv"), settings.FileList.Single().FullPath);
    }

    [Theory]
    [InlineData("[[hardcover_list]]\nname = \"a\"\nstatus = \"read\"\n", "hardcover_list")]
    [InlineData("[[file_list]]\nname = \"a\"\npath = \"a.csv\"\n[[file_list.grab]]\ncost = \"free\"\n", "file_list")]
    [InlineData("[[bookmarks_list]]\nname = \"a\"\n", "bookmarks_list")]
    public void KindOf_OneListBlock_IsItsSection(string toml, string kind) => Assert.Equal(kind, PageListBlock.KindOf(toml));

    [Theory]
    [InlineData("min_ratio = 0\n[[hardcover_list]]\nname = \"a\"\nstatus = \"read\"\n")]
    [InlineData("[[hardcover_list]]\nname = \"a\"\nstatus = \"read\"\n[bonus]\nkeep_points = 1\n")]
    [InlineData("[[hardcover_list]]\nname = \"a\"\nstatus = \"read\"\n[[hardcover_list]]\nname = \"b\"\nstatus = \"read\"\n")]
    [InlineData("[[autograb]]\nname = \"a\"\n")]
    [InlineData("[[hardcover_list]\n")]
    public void KindOf_AnythingButOneListBlock_IsTurnedDown(string toml) =>
        Assert.Throws<ConfigurationException>(() => PageListBlock.KindOf(toml));
}
