using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Data.Tests;

public sealed class AudiobookshelfConfigTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-abs-config-tests-").FullName;

    private string ConfigPath => Path.Combine(_tempDir, "config.toml");

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    [Fact]
    public void Load_NoAudiobookshelfSection_IsNull()
    {
        File.WriteAllText(ConfigPath, "mam_id = \"\"\n");

        var settings = ConfigLoader.Load(ConfigPath);

        Assert.Null(settings.Audiobookshelf);
    }

    [Fact]
    public void Load_AudiobookshelfSectionWithoutInterval_DefaultsToTen()
    {
        File.WriteAllText(ConfigPath, """
            mam_id = ""

            [audiobookshelf]
            url = "http://abs.local"
            token = "secret-token"
            """);

        var abs = ConfigLoader.Load(ConfigPath).Audiobookshelf;

        Assert.NotNull(abs);
        Assert.Equal("http://abs.local", abs!.Url);
        Assert.Equal("secret-token", abs.Token);
        Assert.Equal(10, abs.Interval);
    }

    [Theory]
    [InlineData("token = \"secret-token\"", "url")]
    [InlineData("url = \"http://abs.local\"", "token")]
    [InlineData("url = \"http://abs.local\"\ntoken = \"\"", "token")]
    public void Load_AudiobookshelfSectionMissingUrlOrToken_StopsStartup(string body, string missing)
    {
        File.WriteAllText(ConfigPath, $"mam_id = \"\"\n\n[audiobookshelf]\n{body}\n");

        var exception = Assert.Throws<ConfigurationException>(() => ConfigLoader.Load(ConfigPath));

        Assert.StartsWith($"Invalid configuration: the [audiobookshelf] section is missing '{missing}'", exception.Message);
    }

    [Theory]
    [InlineData("", "http://abs.local/audiobookshelf/item/li_1")]
    [InlineData("browser_url = \"https://abs.example.net/\"\n", "https://abs.example.net/audiobookshelf/item/li_1")]
    public void ItemLink_IsAtBrowserUrl_OrUrlWithoutIt(string browserUrl, string expected)
    {
        File.WriteAllText(ConfigPath, $"mam_id = \"\"\n\n[audiobookshelf]\nurl = \"http://abs.local\"\ntoken = \"t\"\n{browserUrl}");

        Assert.Equal(expected, ConfigLoader.Load(ConfigPath).Audiobookshelf!.ItemLink("li_1"));
    }

    [Fact]
    public void Load_ABrowserUrlThatIsNoWebAddress_StopsStartup()
    {
        File.WriteAllText(ConfigPath, "mam_id = \"\"\n\n[audiobookshelf]\nurl = \"http://abs.local\"\ntoken = \"t\"\nbrowser_url = \"abs.example.net\"\n");

        var exception = Assert.Throws<ConfigurationException>(() => ConfigLoader.Load(ConfigPath));

        Assert.StartsWith("Invalid configuration: the [audiobookshelf] section's 'browser_url' must be an http or https address", exception.Message);
    }

    [Fact]
    public void Load_MediaType_KeepsOnlyThoseTypes_InAnyCase()
    {
        File.WriteAllText(ConfigPath, "mam_id = \"\"\n\n[audiobookshelf]\nurl = \"http://abs.local\"\ntoken = \"t\"\nmedia_type = [\"audiobook\", \"PeriodicalAudiobook\"]\n");

        var abs = ConfigLoader.Load(ConfigPath).Audiobookshelf!;

        Assert.Equal(["Audiobook", "PeriodicalAudiobook"], abs.MediaTypeNames()!.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Load_WithoutMediaType_KeepsEveryType()
    {
        File.WriteAllText(ConfigPath, "mam_id = \"\"\n\n[audiobookshelf]\nurl = \"http://abs.local\"\ntoken = \"t\"\n");

        Assert.Null(ConfigLoader.Load(ConfigPath).Audiobookshelf!.MediaTypeNames());
    }

    [Fact]
    public void Load_AnUnknownMediaType_StopsStartupNamingIt()
    {
        File.WriteAllText(ConfigPath, "mam_id = \"\"\n\n[audiobookshelf]\nurl = \"http://abs.local\"\ntoken = \"t\"\nmedia_type = [\"Audiobooks\"]\n");

        var exception = Assert.Throws<ConfigurationException>(() => ConfigLoader.Load(ConfigPath));

        Assert.StartsWith("Invalid configuration: the [audiobookshelf] section's media_type has an unknown media type 'Audiobooks'; known types: Audiobook, Ebook,", exception.Message);
    }
}
