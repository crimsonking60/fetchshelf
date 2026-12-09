using System.Net;
using System.Text.RegularExpressions;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>The Lists page's editor: adding, changing, removing and copying Hardcover lists set on the page.</summary>
public partial class ListEditorTests
{
    private const string Config = """
        mam_id = ""
        lists_in_ui = true
        languages = ["English"]

        [hardcover]
        token = "hc-token"

        [[hardcover_list]]
        name = "Saga"
        status = "want_to_read"

        [[hardcover_list.grab]]
        cost = "free"
        """;

    private const string LanternId = "hardcover:list:lantern-books";

    private static async Task<string> TokenAsync(HttpClient client, string url) =>
        AntiforgeryToken().Match(await client.GetStringAsync(url)).Groups[1].Value;

    /// <summary>A new list named <paramref name="name"/>, with one grab block; <paramref name="extra"/> adds or replaces fields.</summary>
    private static Dictionary<string, string> NewList(string token, string name = "Lantern", params (string Key, string Value)[] extra)
    {
        var form = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["op"] = "save",
            ["Form.Name"] = name,
            ["Form.Source"] = "list",
            ["Form.List"] = "lantern-books",
            ["Form.Mode"] = "auto",
            ["Form.Grabs[0].Cost"] = "wedge",
            ["Form.Grabs[0].Audio.Mode"] = "some",
            ["Form.Grabs[0].Audio.Names"] = "Fantasy",
            ["Form.Grabs[0].Ebook.Mode"] = "none",
            ["Form.Grabs[0].Musicology.Mode"] = "none",
            ["Form.Grabs[0].Radio.Mode"] = "none",
            ["Form.Grabs[0].LanguagesMode"] = "any",
            ["Form.Grabs[0].Flags[explicit]"] = "forbidden",
            ["Form.Grabs[0].MinSize"] = "50 MiB",
        };
        foreach (var (key, value) in extra)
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
    public async Task Editor_WithoutAHardcoverToken_IsntThere()
    {
        using var fixture = new FetchshelfWebAppFixture("mam_id = \"\"\nlists_in_ui = true\n");

        var response = await fixture.CreateClient().GetAsync("/Lists/Edit");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("add-hardcover-list", await fixture.CreateClient().GetStringAsync("/Lists"));
    }

    [Fact]
    public async Task Save_ANewList_KeepsItsBlockAndRunsIt()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var client = fixture.CreateNoRedirectClient();
        Assert.Contains("add-hardcover-list", await client.GetStringAsync("/Lists"));

        var response = await PostAsync(client, "/Lists/Edit", NewList(await TokenAsync(client, "/Lists/Edit")));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/Lists/Detail/{LanternId}", Uri.UnescapeDataString(response.Headers.Location!.OriginalString));
        var page = Assert.Single(await PageListsAsync(fixture));
        Assert.Equal(LanternId, page.ListId);
        Assert.Equal(PageListBlock.HardcoverList, page.Kind);
        Assert.Contains("name = \"Lantern\"", page.Toml);
        Assert.Contains("list = \"lantern-books\"", page.Toml);
        Assert.Contains("[[hardcover_list.grab]]", page.Toml);
        Assert.Contains("cost = \"wedge\"", page.Toml);
        Assert.Contains("categories = { audio = [\"Fantasy\"], ebook = false }", page.Toml);
        Assert.Contains("languages = []", page.Toml);
        Assert.Contains("flags = { explicit = false }", page.Toml);
        Assert.Contains("min_size = \"50 MiB\"", page.Toml);
        Assert.DoesNotContain("mode", page.Toml);

        var lantern = Catalog(fixture).Lists.Single(list => list.FromPage);
        Assert.Equal("Lantern", lantern.JobName);
        Assert.Empty(((HardcoverListEntry)lantern.Entry!).Grab.Single().Languages!);
        var lists = WebUtility.HtmlDecode(await client.GetStringAsync("/Lists"));
        Assert.Contains("Lantern", lists);
        Assert.Contains("set on this page", lists);
    }

    [Fact]
    public async Task Save_AProblem_IsShownBesideItsSetting_AndNothingIsSaved()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var client = fixture.CreateClient();

        var response = await PostAsync(client, "/Lists/Edit", NewList(await TokenAsync(client, "/Lists/Edit"), extra: ("Form.Grabs[0].MaxSize", "10 MiB")));
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Matches(@"id=""grab-1""[\s\S]*class=""field-error""[^>]*>[^<]*'min_size'", html);
        Assert.Contains("value=\"50 MiB\"", html);
        Assert.Empty(await PageListsAsync(fixture));
    }

    [Fact]
    public async Task Save_ANameTaken_IsShownBesideTheName()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var client = fixture.CreateClient();

        var response = await PostAsync(client, "/Lists/Edit", NewList(await TokenAsync(client, "/Lists/Edit"), name: "Saga"));
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Matches(@"name=""Form.Name""[^>]*/>\s*<\/label>\s*<span class=""field-error""", html);
        Assert.Empty(await PageListsAsync(fixture));
    }

    [Fact]
    public async Task AddAndRemoveGrabBlock_ChangeTheForm_AndSaveNothing()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var client = fixture.CreateClient();
        var token = await TokenAsync(client, "/Lists/Edit");

        var added = await (await PostAsync(client, "/Lists/Edit", NewList(token, extra: ("op", "add-grab")))).Content.ReadAsStringAsync();
        Assert.Contains("id=\"grab-2\"", added);

        var removed = await (await PostAsync(client, "/Lists/Edit", NewList(token, extra: ("op", "remove-grab:0")))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("id=\"grab-1\"", removed);
        Assert.Empty(await PageListsAsync(fixture));
    }

    [Fact]
    public async Task Edit_ShowsTheListAsSaved_AndSavesAChange()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var client = fixture.CreateNoRedirectClient();
        await PostAsync(client, "/Lists/Edit", NewList(await TokenAsync(client, "/Lists/Edit")));
        var url = $"/Lists/Edit?id={Uri.EscapeDataString(LanternId)}";

        var html = await client.GetStringAsync(url);
        Assert.Contains("value=\"Lantern\"", html);
        Assert.Contains("value=\"lantern-books\"", html);
        Assert.Matches(@"value=""Fantasy"" checked", html);
        Assert.Matches(@"<option value=""forbidden"" selected", html);

        var response = await PostAsync(client, url, NewList(AntiforgeryToken().Match(html).Groups[1].Value, name: "Nightfall", ("Form.Mode", "follow")));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var page = Assert.Single(await PageListsAsync(fixture));
        Assert.Equal(LanternId, page.ListId);
        Assert.Contains("name = \"Nightfall\"", page.Toml);
        Assert.Contains("mode = \"follow\"", page.Toml);
        Assert.Equal("Nightfall", Catalog(fixture).Lists.Single(list => list.FromPage).JobName);
    }

    [Fact]
    public async Task Remove_TakesTheListWithItsBooks()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var client = fixture.CreateNoRedirectClient();
        await PostAsync(client, "/Lists/Edit", NewList(await TokenAsync(client, "/Lists/Edit")));
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            db.Lists.Add(new ListEntity { Id = LanternId, Name = "Lantern", ListType = "Hardcover", CreatedAt = DateTimeOffset.UtcNow });
            db.ListItems.Add(new ListItemEntity { ListId = LanternId, ExternalId = "1", BookTitle = "Dusk", AuthorsJson = "[]", CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var detail = $"/Lists/Detail/{LanternId}";
        var html = await client.GetStringAsync(detail);
        Assert.Contains("id=\"edit-list\"", html);
        var response = await PostAsync(client, $"{detail}?handler=Remove", new() { ["__RequestVerificationToken"] = AntiforgeryToken().Match(html).Groups[1].Value });

        Assert.Equal("/Lists", response.Headers.Location!.OriginalString);
        Assert.Empty(await PageListsAsync(fixture));
        using (var scope = fixture.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            Assert.Empty(await db.ListItems.ToListAsync());
            Assert.Empty(await db.Lists.ToListAsync());
        }

        Assert.DoesNotContain(Catalog(fixture).Lists, list => list.FromPage);
    }

    [Fact]
    public async Task Copy_AFileList_IsKeptOnThePage_WaitingForTheFilesBlockToGo()
    {
        using var fixture = new FetchshelfWebAppFixture(Config);
        var client = fixture.CreateNoRedirectClient();
        const string sagaId = "hardcover:status:want_to_read";
        var detail = $"/Lists/Detail/{sagaId}";
        var html = await client.GetStringAsync(detail);
        Assert.Contains("id=\"copy-list\"", html);
        Assert.DoesNotContain("id=\"edit-list\"", html);

        await PostAsync(client, $"{detail}?handler=Copy", new() { ["__RequestVerificationToken"] = AntiforgeryToken().Match(html).Groups[1].Value });

        var page = Assert.Single(await PageListsAsync(fixture));
        Assert.Equal(sagaId, page.ListId);
        Assert.Contains("name = \"Saga\"", page.Toml);
        Assert.Contains("status = \"want_to_read\"", page.Toml);
        Assert.Contains("cost = \"free\"", page.Toml);
        // The top-level languages the file's grab block gets aren't written into the copy.
        Assert.DoesNotContain("languages", page.Toml);
        Assert.True(Assert.Single(Catalog(fixture).Problems).WaitingForFile);
        var after = await client.GetStringAsync(detail);
        Assert.Contains("id=\"list-copy-waiting\"", after);
        Assert.DoesNotContain("id=\"copy-list\"", after);
        // The file's block, read with the copy in place of it, is a list the page takes.
        Assert.Null(ListCatalog.Of(ConfigLoader.Load(Path.Combine(fixture.DataDirectory, "config.toml")), []).Check(page.Toml.Replace("Saga", "Saga 2", StringComparison.Ordinal).Replace("want_to_read", "read", StringComparison.Ordinal)));
    }

    [GeneratedRegex(@"name=""__RequestVerificationToken""[^>]*value=""([^""]*)""")]
    private static partial Regex AntiforgeryToken();
}
