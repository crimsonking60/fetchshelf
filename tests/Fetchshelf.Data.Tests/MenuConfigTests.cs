using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Data.Tests;

/// <summary>`menu` and `home_page`.</summary>
public sealed class MenuConfigTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-menu-config-tests-").FullName;

    private string ConfigPath => Path.Combine(_tempDir, "config.toml");

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private FetchshelfSettings Load(string toml)
    {
        File.WriteAllText(ConfigPath, "mam_id = \"\"\n" + toml);
        return ConfigLoader.Load(ConfigPath);
    }

    private string Error(string toml) => Assert.Throws<ConfigurationException>(() => Load(toml)).Message;

    [Fact]
    public void Load_WithoutMenu_LeavesTheDefault()
    {
        var settings = Load("");

        Assert.Null(settings.Menu);
        Assert.Null(settings.HomePage);
    }

    [Fact]
    public void Load_AMixedArrayOfPagesAndTables_ReadsEachItem()
    {
        var settings = Load("""
            menu = [
              { section = "Library", pages = ["books", { page = "series", label = "All series" }] },
              "search",
              { page = "torrents", label = "Everything" },
            ]
            home_page = "search"
            """);

        Assert.Equal(
            [
                new MenuSection("Library", [new MenuPage("books"), new MenuPage("series", "All series")]),
                new MenuPage("search"),
                new MenuPage("torrents", "Everything"),
            ],
            settings.Menu!,
            new MenuItemComparer());
        Assert.Equal("search", settings.HomePage);
    }

    [Theory]
    [InlineData("menu = [\"librarycheck\"]", "menu: unknown page \"librarycheck\"; known pages: books, following,")]
    [InlineData("menu = [{ section = \"A\", pages = [\"bookz\"] }]", "menu: unknown page \"bookz\"")]
    [InlineData("menu = [\"books\", { section = \"A\", pages = [\"books\"] }]", "the page \"books\" is listed twice")]
    [InlineData("menu = [{ section = \"A\", pages = [\"books\", \"books\"] }]", "the page \"books\" is listed twice")]
    [InlineData("menu = [{ pages = [\"books\"] }]", "a section has no name")]
    [InlineData("menu = [{ section = \"A\", pages = [] }]", "section A has no pages")]
    [InlineData("menu = [{ section = \"A\" }]", "section A has no pages")]
    [InlineData("menu = [{ section = \"A\", pages = [\"books\"] }, { section = \"A\", pages = [\"series\"] }]", "two sections are called A")]
    [InlineData("menu = [{ section = \"Others\", pages = [\"books\"] }]", "Others is kept for the pages menu leaves out")]
    [InlineData("menu = [{ section = \"A\", pages = [{ section = \"B\", pages = [\"books\"] }] }]", "a section can't be inside a section")]
    [InlineData("menu = [{ page = \"books\", colour = \"red\" }]", "unknown key \"colour\"")]
    [InlineData("menu = [{ section = \"A\", page = \"books\", pages = [\"series\"] }]", "a section has only section and pages")]
    [InlineData("menu = [{ label = \"Books\" }]", "a table without page")]
    [InlineData("menu = [[\"books\"]]", "neither a page name nor a table")]
    [InlineData("home_page = \"serch\"", "home_page: unknown page \"serch\"; known pages: books,")]
    public void Load_AMistake_StopsWithWhatIsWrong(string toml, string expected)
    {
        var message = Error(toml);

        Assert.StartsWith("Invalid configuration: ", message);
        Assert.Contains(expected, message);
    }

    [Theory]
    [InlineData("following", "a [follow] section")]
    [InlineData("unsatisfied", "a [seeding] section")]
    [InlineData("account", "a MAM account")]
    public void Load_AHomePageThisConfigurationDoesNotShow_IsAWarning(string page, string missing)
    {
        var settings = Load($"home_page = \"{page}\"\n");

        Assert.Equal(page, settings.HomePage);
        var warning = Assert.Single(settings.Warnings);
        Assert.Contains($"home_page: the page \"{page}\" needs {missing}", warning);
    }

    [Fact]
    public void Load_AMenuPageThisConfigurationDoesNotShow_IsNoMistake()
    {
        var settings = Load("menu = [\"following\", \"books\"]\nhome_page = \"books\"\n");

        Assert.Equal(2, settings.Menu!.Count);
        Assert.Empty(settings.Warnings);
    }

    private sealed class MenuItemComparer : IEqualityComparer<MenuItem>
    {
        public bool Equals(MenuItem? x, MenuItem? y) => (x, y) switch
        {
            (MenuSection a, MenuSection b) => a.Name == b.Name && a.Pages.SequenceEqual(b.Pages),
            _ => object.Equals(x, y),
        };

        public int GetHashCode(MenuItem obj) => 0;
    }
}
