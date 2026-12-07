using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Data.Tests;

/// <summary>A list block written as TOML reads back as the same table.</summary>
public class TomlBlockWriterTests
{
    [Fact]
    public void Write_ReadsBackAsTheSameTable()
    {
        var table = new Dictionary<string, object?>
        {
            ["name"] = "Lantern \"Saga\" \\ one\ttwo",
            ["list"] = "@someone/lantern-books",
            ["search_interval"] = 60L,
            ["dry_run"] = true,
            ["unset"] = null,
            ["grab"] = new List<object?>
            {
                new Dictionary<string, object?>
                {
                    ["cost"] = "wedge",
                    ["categories"] = new Dictionary<string, object?> { ["audio"] = new List<object?> { "Fantasy", "Crime/Thriller" }, ["ebook"] = false },
                    ["languages"] = new List<object?>(),
                },
                new Dictionary<string, object?> { ["cost"] = "free" },
            },
        };

        var toml = TomlBlockWriter.Write("hardcover_list", table);
        var read = Assert.Single(ConfigLoader.TablesOf(toml, "hardcover_list"));

        Assert.StartsWith("[[hardcover_list]]\n", toml);
        Assert.Equal(table["name"], read["name"]);
        Assert.Equal("@someone/lantern-books", read["list"]);
        Assert.Equal(60L, read["search_interval"]);
        Assert.Equal(true, read["dry_run"]);
        Assert.False(read.ContainsKey("unset"));
        var grabs = Assert.IsAssignableFrom<IEnumerable<object?>>(read["grab"]).Cast<IReadOnlyDictionary<string, object?>>().ToList();
        Assert.Equal(2, grabs.Count);
        var categories = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(grabs[0]["categories"]);
        Assert.Equal(["Fantasy", "Crime/Thriller"], Assert.IsAssignableFrom<IEnumerable<object?>>(categories["audio"]));
        Assert.Equal(false, categories["ebook"]);
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable<object?>>(grabs[0]["languages"]));
        Assert.Equal("free", grabs[1]["cost"]);
    }

    [Fact]
    public void TablesOf_ASectionNotThere_IsEmpty() => Assert.Empty(ConfigLoader.TablesOf("mam_id = \"\"\n", "hardcover_list"));
}
