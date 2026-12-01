using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Data.Tests;

/// <summary>A list's `mode`, on `[[hardcover_list]]`, `[[file_list]]` and `[[bookmarks_list]]`.</summary>
public sealed class ListModeConfigTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-list-mode-config-tests-").FullName;

    private string ConfigPath => Path.Combine(_tempDir, "config.toml");

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private FetchshelfSettings Load(string toml)
    {
        File.WriteAllText(ConfigPath, toml);
        return ConfigLoader.Load(ConfigPath);
    }

    private static string Config(string section, string? mode, string extra = "") => $"""
        [hardcover]
        token = "hc-token"

        [[{section}]]
        {extra}
        {(mode is null ? "" : $"mode = \"{mode}\"")}

        [[{section}.grab]]
        cost = "free"
        """;

    [Theory]
    [InlineData("hardcover_list", "status = \"want_to_read\"")]
    [InlineData("file_list", "path = \"wanted.txt\"")]
    [InlineData("bookmarks_list", "")]
    public void Load_Mode_IsReadForEachListKind_AutoWhenUnset(string section, string extra)
    {
        ListMode ModeOf(FetchshelfSettings settings) => section switch
        {
            "hardcover_list" => Assert.Single(settings.HardcoverList).Mode,
            "file_list" => Assert.Single(settings.FileList).Mode,
            _ => Assert.Single(settings.BookmarksList).Mode,
        };

        Assert.Equal(ListMode.Watch, ModeOf(Load(Config(section, "watch", extra))));
        Assert.Equal(ListMode.Auto, ModeOf(Load(Config(section, "auto", extra))));
        Assert.Equal(ListMode.Auto, ModeOf(Load(Config(section, null, extra))));
    }

    [Fact]
    public void Load_UnknownMode_IsRefused()
    {
        File.WriteAllText(ConfigPath, Config("hardcover_list", "follow", "status = \"want_to_read\""));

        var exception = Assert.Throws<ConfigurationException>(() => ConfigLoader.Load(ConfigPath));

        Assert.Contains("'follow' is not one of", exception.Message);
    }
}
