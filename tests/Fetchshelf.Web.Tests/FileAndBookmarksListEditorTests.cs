using System.Net;
using System.Text.RegularExpressions;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>The list editor for list files and the bookmarks list.</summary>
public partial class FileAndBookmarksListEditorTests
{
    private const string Config = """
        mam_id = ""
        lists_in_ui = true
        """;

    private static async Task<string> TokenAsync(HttpClient client, string url) =>
        AntiforgeryToken().Match(await client.GetStringAsync(url)).Groups[1].Value;

    private static Dictionary<string, string> List(string token, string name, params (string Key, string Value)[] fields)
    {
        var form = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["op"] = "save",
            ["Form.Name"] = name,
            ["Form.Mode"] = "auto",
            ["Form.Grabs[0].Cost"] = "free",
            ["Form.Grabs[0].Audio.Mode"] = "all",
            ["Form.Grabs[0].Ebook.Mode"] = "all",
            ["Form.Grabs[0].Musicology.Mode"] = "none",
            ["Form.Grabs[0].Radio.Mode"] = "none",
            ["Form.Grabs[0].LanguagesMode"] = "inherit",
        };
        foreach (var (key, value) in fields)
        {
            form[key] = value;
        }

        return form;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, Dictionary<string, string> form)
    {
        using var content = new FormUrlEncodedContent(form);
        return await client.PostAsync(url, content);
    }

    private static async Task<List<PageListEntity>> PageListsAsync(FetchshelfWebAppFixture fixture)
    {
        using var scope = fixture.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().PageLists.AsNoTracking().ToListAsync();
    }

    private static ListCatalog Catalog(FetchshelfWebAppFixture fixture) => fixture.CreateScope().ServiceProvider.GetRequiredService<ListCatalog>();

    [Fact]
    public async Task ListFile_WithItsFileThere_IsSaved_WithItsPathUnderTheConfigFolder()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        Directory.CreateDirectory(Path.Combine(fixture.DataDirectory, "lists"));
        await File.WriteAllTextAsync(Path.Combine(fixture.DataDirectory, "lists", "nightfall.csv"), "Title,Author\nDusk,Saga Writer\n");
        var client = fixture.CreateNoRedirectClient();
        Assert.Contains("id=\"add-file-list\"", await client.GetStringAsync("/Lists"));
        const string url = "/Lists/Edit?kind=file_list";

        var response = await PostAsync(client, url, List(await TokenAsync(client, url), "Nightfall",
            ("Form.Path", "lists/nightfall.csv"), ("Form.Shelf", "to-read"), ("Form.PreferFormat", "ebook")));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var page = Assert.Single(await PageListsAsync(fixture));
        Assert.Equal(PageListBlock.FileList, page.Kind);
        Assert.Equal("file:Nightfall", page.ListId);
        Assert.StartsWith("[[file_list]]\nname = \"Nightfall\"\npath = \"lists/nightfall.csv\"\nshelf = \"to-read\"\n", page.Toml);
        Assert.Contains("prefer_format = \"ebook\"", page.Toml);
        var list = Catalog(fixture).Lists.Single(l => l.FromPage);
        Assert.Equal(Path.Combine(fixture.DataDirectory, "lists", "nightfall.csv"), ((FileListEntry)list.Entry!).FullPath);

        var html = await client.GetStringAsync($"/Lists/Edit?id={Uri.EscapeDataString(page.ListId)}");
        Assert.Contains("value=\"lists/nightfall.csv\"", html);
        Assert.Contains("value=\"to-read\"", html);
    }

    [Fact]
    public async Task ListFile_WhoseFileIsntThere_IsntSaved_AndSaysSoBesideThePath()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var client = fixture.CreateClient();
        const string url = "/Lists/Edit?kind=file_list";

        var response = await PostAsync(client, url, List(await TokenAsync(client, url), "Nightfall", ("Form.Path", "missing.csv")));
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Matches(@"name=""Form.Path""[^>]*/>\s*<\/label>\s*<span class=""field-error""[^>]*>[^<]*missing.csv", html);
        Assert.Empty(await PageListsAsync(fixture));
    }

    [Fact]
    public async Task BookmarksList_IsSavedWithoutAPreferredFormat_AndThenNotOfferedAgain()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var client = fixture.CreateNoRedirectClient();
        Assert.Contains("id=\"add-bookmarks-list\"", await client.GetStringAsync("/Lists"));
        const string url = "/Lists/Edit?kind=bookmarks_list";
        var form = await client.GetStringAsync(url);
        Assert.DoesNotContain("Form.PreferFormat", form);

        var response = await PostAsync(client, url, List(AntiforgeryToken().Match(form).Groups[1].Value, "Saga", ("Form.PreferFormat", "audio")));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var page = Assert.Single(await PageListsAsync(fixture));
        Assert.Equal((PageListBlock.BookmarksList, ListDefinition.BookmarksListId), (page.Kind, page.ListId));
        Assert.DoesNotContain("prefer_format", page.Toml);
        Assert.DoesNotContain("add-bookmarks-list", await client.GetStringAsync("/Lists"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task BookmarksList_WithOneInTheFile_IsntOffered()
    {
        using var fixture = new FetchshelfWebAppFixture(Config + "\n[[bookmarks_list]]\nname = \"Saga\"\n\n[[bookmarks_list.grab]]\ncost = \"free\"\n");

        Assert.DoesNotContain("add-bookmarks-list", await fixture.CreateClient().GetStringAsync("/Lists"));
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.CreateClient().GetAsync("/Lists/Edit?kind=bookmarks_list")).StatusCode);
    }

    [Fact]
    public async Task BookmarksList_BesideABookmarksAutograb_IsntOffered_AndThePageSaysWhy()
    {
        using var fixture = new FetchshelfWebAppFixture(Config + "\n[[autograb]]\nname = \"Free bookmarks\"\ntype = \"bookmarks\"\ncost = \"free\"\n");
        var client = fixture.CreateClient();

        var lists = WebUtility.HtmlDecode(await client.GetStringAsync("/Lists"));

        Assert.DoesNotContain("add-bookmarks-list", lists);
        Assert.Contains("id=\"add-file-list\"", lists);
        Assert.Contains(
            "The bookmarks list can't be added here: the [[autograb]] 'Free bookmarks' in config.toml already selects the bookmarked torrents",
            lists);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Lists/Edit?kind=bookmarks_list")).StatusCode);
    }

    [Fact]
    public async Task Copy_AListFile_KeepsItsPathAsWritten_AndItsBlockKindIsSaid()
    {
        using var fixture = new FetchshelfWebAppFixture(Config + "\n[[file_list]]\nname = \"Nightfall\"\npath = \"nightfall.csv\"\n\n[[file_list.grab]]\ncost = \"free\"\n");
        var client = fixture.CreateNoRedirectClient();
        var detail = "/Lists/Detail/file:Nightfall";
        var html = await client.GetStringAsync(detail);

        await PostAsync(client, $"{detail}?handler=Copy", new() { ["__RequestVerificationToken"] = AntiforgeryToken().Match(html).Groups[1].Value });

        var page = Assert.Single(await PageListsAsync(fixture));
        Assert.Equal("file:Nightfall", page.ListId);
        Assert.Contains("path = \"nightfall.csv\"", page.Toml);
        Assert.Contains("[[file_list]] block is removed", await client.GetStringAsync(detail));
    }

    [GeneratedRegex(@"name=""__RequestVerificationToken""[^>]*value=""([^""]*)""")]
    private static partial Regex AntiforgeryToken();
}
