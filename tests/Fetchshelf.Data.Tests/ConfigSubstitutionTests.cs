using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Data.Tests;

public sealed class ConfigSubstitutionTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-config-substitution-tests-").FullName;

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private static readonly Dictionary<string, string> Variables = new()
    {
        ["QB_PASSWORD"] = "s3cret",
        ["QUI_KEY"] = "k3y",
        ["EMPTY"] = "",
        ["_under_score9"] = "u",
    };

    private static string? Lookup(string name) => Variables.GetValueOrDefault(name);

    private static string Resolve(string value) => ConfigSubstitution.Resolve(value, "setting", Lookup);

    [Theory]
    [InlineData("${QB_PASSWORD}", "s3cret")]
    [InlineData("http://qui:7476/proxy/${QUI_KEY}", "http://qui:7476/proxy/k3y")]
    [InlineData("${QB_PASSWORD}-${QUI_KEY}", "s3cret-k3y")]
    [InlineData("${_under_score9}", "u")]
    [InlineData("${EMPTY}", "")]
    [InlineData("plain", "plain")]
    [InlineData("cost $5 and $ alone", "cost $5 and $ alone")]
    [InlineData("$${QB_PASSWORD}", "${QB_PASSWORD}")]
    [InlineData("a $${ b", "a ${ b")]
    [InlineData("}{$", "}{$")]
    public void Resolve_ReplacesReferences(string value, string expected) => Assert.Equal(expected, Resolve(value));

    [Fact]
    public void Resolve_File_ReadsItWithoutTheSurroundingWhitespace()
    {
        var path = Path.Combine(_tempDir, "password");
        File.WriteAllText(path, "from-file\n");

        Assert.Equal("pw=from-file", Resolve($"pw=${{file:{path}}}"));
    }

    [Fact]
    public void Resolve_UnsetVariable_NamesTheSettingAndTheVariable()
    {
        var ex = Assert.Throws<ConfigurationException>(() => ConfigSubstitution.Resolve("${MISSING}", "qbittorrent[1].password", Lookup));

        Assert.Equal(
            "Invalid configuration: 'qbittorrent[1].password' uses ${MISSING}, but the environment variable MISSING is not set.", ex.Message);
    }

    [Theory]
    [InlineData("${UNCLOSED", "isn't closed")]
    [InlineData("${}", "neither")]
    [InlineData("${1ABC}", "neither")]
    [InlineData("${has space}", "neither")]
    [InlineData("${file:relative/path}", "must be a full path")]
    public void Resolve_Malformed_IsAnErrorNamingTheSetting(string value, string expected)
    {
        var ex = Assert.Throws<ConfigurationException>(() => ConfigSubstitution.Resolve(value, "audiobookshelf.token", Lookup));

        Assert.Contains("'audiobookshelf.token'", ex.Message);
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Resolve_MissingFile_NamesThePath()
    {
        var path = Path.Combine(_tempDir, "nope");

        var ex = Assert.Throws<ConfigurationException>(() => Resolve($"${{file:{path}}}"));

        Assert.Contains(path, ex.Message);
        Assert.Contains("does not exist", ex.Message);
    }

    [Fact]
    public void Resolve_AnError_NeverHoldsAValueAlreadyPutIn()
    {
        var ex = Assert.Throws<ConfigurationException>(() => Resolve("${QB_PASSWORD}${MISSING}"));

        Assert.DoesNotContain("s3cret", ex.Message);
    }

    [Fact]
    public void Apply_ReachesNestedTablesArraysAndArraysOfTables_AndLeavesKeysAndOtherValues()
    {
        var document = new Dictionary<object, object?>
        {
            ["mam_id"] = "${QB_PASSWORD}",
            ["web_port"] = 3157L,
            ["allowed_hosts"] = new List<object?> { "a", "${QUI_KEY}" },
            ["audiobookshelf"] = new Dictionary<object, object?>
            {
                ["token"] = "${QB_PASSWORD}",
                ["path_mapping"] = new Dictionary<object, object?> { ["${QUI_KEY}"] = "/x" },
            },
            ["qbittorrent"] = new List<object?>
            {
                new Dictionary<object, object?> { ["password"] = "plain" },
                new Dictionary<object, object?> { ["password"] = "${QB_PASSWORD}" },
            },
        };

        ConfigSubstitution.Apply(document, Lookup);

        Assert.Equal("s3cret", document["mam_id"]);
        Assert.Equal(3157L, document["web_port"]);
        Assert.Equal(new List<object?> { "a", "k3y" }, document["allowed_hosts"]);
        var abs = (Dictionary<object, object?>)document["audiobookshelf"]!;
        Assert.Equal("s3cret", abs["token"]);
        Assert.True(((Dictionary<object, object?>)abs["path_mapping"]!).ContainsKey("${QUI_KEY}"));
        var clients = (List<object?>)document["qbittorrent"]!;
        Assert.Equal("plain", ((Dictionary<object, object?>)clients[0]!)["password"]);
        Assert.Equal("s3cret", ((Dictionary<object, object?>)clients[1]!)["password"]);
    }

    [Fact]
    public void Apply_AnError_NamesTheSettingByItsPlaceInTheFile()
    {
        var document = new Dictionary<object, object?>
        {
            ["qbittorrent"] = new List<object?>
            {
                new Dictionary<object, object?> { ["password"] = "plain" },
                new Dictionary<object, object?> { ["password"] = "${MISSING}" },
            },
        };

        var ex = Assert.Throws<ConfigurationException>(() => ConfigSubstitution.Apply(document, Lookup));

        Assert.Contains("'qbittorrent[1].password'", ex.Message);
    }
}
