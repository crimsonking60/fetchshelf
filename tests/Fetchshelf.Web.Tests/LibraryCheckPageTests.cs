using System.Text.RegularExpressions;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

public sealed class LibraryCheckPageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-library-check-page-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string LibraryDir => Path.Combine(_root, "library");

    private FetchshelfWebAppFixture Fixture() => new($"""
        mam_id = ""

        [[library]]
        name = "Audiobooks"
        category = "audiobooks"
        library_dir = "{LibraryDir}"
        """);

    /// <summary>Two libraries: Audiobooks by name, and an ebook library without one, which goes by its folder.</summary>
    private FetchshelfWebAppFixture TwoLibraries() => new($"""
        mam_id = ""

        [[library]]
        name = "Audiobooks"
        category = "audiobooks"
        library_dir = "{LibraryDir}"

        [[library]]
        category = "ebooks"
        library_dir = "{EbookDir}"
        """);

    private string EbookDir => Path.Combine(_root, "ebooks");

    private void SetFindingsInBoth(FetchshelfWebAppFixture fixture) => Results(fixture).Set(
        [
            new LibraryFinding(LibraryFindingKind.UnknownFolder, "/lib/Author/Old audio", "Audiobooks"),
            new LibraryFinding(LibraryFindingKind.UnknownFolder, "/lib/Author/Old ebook", EbookDir),
        ],
        DateTimeOffset.UtcNow);

    private static LibraryCheckResults Results(FetchshelfWebAppFixture fixture) =>
        fixture.CreateScope().ServiceProvider.GetRequiredService<LibraryCheckResults>();

    private static string Token(string html)
    {
        var match = Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]*)""|value=""([^""]*)""[^>]*name=""__RequestVerificationToken""");
        return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
    }

    private static async Task<string> PostAsync(HttpClient client, string handler, params int[] ids)
    {
        var html = await client.GetStringAsync("/LibraryCheck");
        var form = ids.Select(id => new KeyValuePair<string, string>("selectedIds", id.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .Append(new("__RequestVerificationToken", Token(html)));
        using var content = new FormUrlEncodedContent(form);
        // The redirect after the post is followed: the page it comes back to carries a refusal's message once.
        var response = await client.PostAsync($"/LibraryCheck?handler={handler}", content);
        html = await response.Content.ReadAsStringAsync();
        // Delete and Relink run in the background: the page is read again until they have ended, and shows how they went.
        var deadline = DateTime.UtcNow.AddSeconds(120);
        while ((html.Contains("data-state=\"waiting\"", StringComparison.Ordinal) || html.Contains("data-state=\"running\"", StringComparison.Ordinal))
            && DateTime.UtcNow < deadline)
        {
            await Task.Delay(200);
            html = await client.GetStringAsync("/LibraryCheck");
        }

        return System.Net.WebUtility.HtmlDecode(html);
    }

    private string MakeFolder(string relative)
    {
        var path = Path.Combine(LibraryDir, relative);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "book.m4b"), "x");
        return path;
    }

    [Fact]
    public async Task BeforeACheck_SaysSo_AndTheMenuEntryHasNoBadge()
    {
        using var fixture = Fixture();

        var html = await fixture.CreateClient().GetStringAsync("/LibraryCheck");

        Assert.Contains("Not checked since Fetchshelf started.", html);
        Assert.Contains("href=\"/LibraryCheck\"", html);
        Assert.DoesNotContain("library-check-badge", html);
    }

    [Fact]
    public async Task TwoLibraries_OfferAllLibrariesFirst_ThenEachByNameOrFolder()
    {
        using var fixture = TwoLibraries();
        SetFindingsInBoth(fixture);

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/LibraryCheck"));

        var options = Regex.Matches(html[html.IndexOf("id=\"library-filter\"", StringComparison.Ordinal)..], @"<option value=""([^""]*)""[^>]*>([^<]+)</option>")
            .Take(3).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        Assert.Equal([("", "Any library"), ("Audiobooks", "Audiobooks"), (EbookDir, EbookDir)], options);
        Assert.Contains("/lib/Author/Old audio", html);
        Assert.Contains("/lib/Author/Old ebook", html);
    }

    [Fact]
    public async Task ALibraryChosen_ShowsOnlyItsFindings()
    {
        using var fixture = TwoLibraries();
        SetFindingsInBoth(fixture);

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/LibraryCheck?Library=Audiobooks"));

        Assert.Contains("/lib/Author/Old audio", html);
        Assert.DoesNotContain("/lib/Author/Old ebook", html);
        Assert.Contains("<option value=\"Audiobooks\" selected=\"selected\">", html);
        Assert.Contains("<a id=\"clear-filters\" href=\"/LibraryCheck\">Clear filters</a>", html);
    }

    [Fact]
    public async Task ALibraryWithNothing_SaysTheOthersHaveFindings()
    {
        using var fixture = TwoLibraries();
        Results(fixture).Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, "/lib/Author/Old ebook", EbookDir)], DateTimeOffset.UtcNow);

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/LibraryCheck?Library=Audiobooks"));

        Assert.Contains("Audiobooks matches the records. The other libraries have findings", html);
    }

    [Fact]
    public async Task AnAction_ComesBackToTheChosenLibrary()
    {
        using var fixture = TwoLibraries();
        SetFindingsInBoth(fixture);
        var client = fixture.CreateNoRedirectClient();
        var page = await client.GetStringAsync("/LibraryCheck?Library=Audiobooks");
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Library"] = "Audiobooks",
            ["__RequestVerificationToken"] = Token(page),
        });

        // No findings ticked: the page only comes back, saying so, which is enough to see where it comes back to.
        var response = await client.PostAsync("/LibraryCheck?handler=Delete", form);

        Assert.Equal("/LibraryCheck?Library=Audiobooks", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task OneLibrary_HasNoLibraryChoice()
    {
        using var fixture = Fixture();
        Results(fixture).Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, "/lib/Author/Old", "Audiobooks")], DateTimeOffset.UtcNow);

        Assert.DoesNotContain("library-filter", await fixture.CreateClient().GetStringAsync("/LibraryCheck"));
    }

    [Fact]
    public async Task WithFindings_ListsThem_AndTheMenuShowsHowMany()
    {
        using var fixture = Fixture();
        Results(fixture).Set(
            [
                new LibraryFinding(LibraryFindingKind.UnknownFolder, "/lib/Author/Old", "Audiobooks") { Files = 2, Bytes = 2048 },
                new LibraryFinding(LibraryFindingKind.FilesMissing, "/lib/Author/Book", "Audiobooks") { TorrentId = "hash1", Title = "The Book", MissingFiles = ["02.mp3"] },
            ],
            DateTimeOffset.UtcNow);

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/LibraryCheck"));

        Assert.Contains("/lib/Author/Old (2 files)", html);
        Assert.Contains(">The Book</a>", html);
        Assert.Contains("1 file (02.mp3)", html);
        Assert.Matches("<span id=\"library-check-badge\"[^>]*>2</span>", html);
    }

    [Fact]
    public async Task ACollectionNotSplit_IsListedWithItsBooks_AndCanBeRelinked()
    {
        using var fixture = Fixture();
        Results(fixture).Set(
            [new LibraryFinding(LibraryFindingKind.CollectionNotSplit, "/lib/Comics/Nightfall", "Audiobooks") { TorrentId = "hash1", Title = "Nightfall Reading Order", Books = 120 }],
            DateTimeOffset.UtcNow);

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/LibraryCheck"));

        Assert.Contains("<h3>Collections not split</h3>", html);
        Assert.Contains(">Nightfall Reading Order</a>", html);
        Assert.Matches("<td class=\"nowrap\">120</td>", html);
        Assert.Matches("<div class=\"bulk-bar\" data-bulk-bar>\\s*<span class=\"bulk-count\" data-bulk-count>Nothing selected</span>\\s*<button[^>]*>Relink selected</button>", html);
        Assert.DoesNotContain("The library matches the records", html);
    }

    [Fact]
    public async Task Delete_RemovesTheFolder_TheFinding_AndRecordsAnEvent()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        var folder = MakeFolder("Author/Old");
        Results(fixture).Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, folder, "Audiobooks")], DateTimeOffset.UtcNow);

        var html = await PostAsync(client, "Delete", Results(fixture).Findings[0].Id);

        Assert.False(Directory.Exists(Path.Combine(LibraryDir, "Author")));
        Assert.Empty(Results(fixture).Findings);
        Assert.Contains("Deleted 1 finding.", html);
        using var scope = fixture.CreateScope();
        Assert.Equal(folder, (await scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().Events.SingleAsync(e => e.Kind == EventKind.DeletedFromLibrary)).LibraryPath);
    }

    [Fact]
    public async Task AnEmptyFolder_IsShownAsEmpty_AndDeletedWithTheEmptyFoldersInIt()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        var folder = Path.Combine(LibraryDir, "Author");
        Directory.CreateDirectory(Path.Combine(folder, "Series"));
        Results(fixture).Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, folder, "Audiobooks")], DateTimeOffset.UtcNow);

        var page = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/LibraryCheck"));
        var html = await PostAsync(client, "Delete", Results(fixture).Findings[0].Id);

        Assert.Contains($"{folder} (empty)", page);
        Assert.False(Directory.Exists(folder));
        Assert.Contains("Deleted 1 finding.", html);
    }

    [Fact]
    public async Task Delete_AFolderABookUsesNow_IsRefusedAndKept()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        await client.GetAsync("/Jobs"); // starts the host, which creates the database
        var folder = MakeFolder("Author/Old");
        Results(fixture).Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, folder, "Audiobooks")], DateTimeOffset.UtcNow);
        await OrganizerTestSupport.SeedTorrentAsync(fixture, "hash1", libraryPath: folder);

        var html = await PostAsync(client, "Delete", Results(fixture).Findings[0].Id);

        Assert.True(Directory.Exists(folder));
        Assert.Contains("A book is linked in", html);
        Assert.Single(Results(fixture).Findings);
    }

    [Fact]
    public async Task RemoveRecord_ForgetsTheBook_AndTheFinding()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        await client.GetAsync("/Jobs");
        await OrganizerTestSupport.SeedTorrentAsync(fixture, "hash1", libraryPath: Path.Combine(LibraryDir, "Author/Gone"));
        Results(fixture).Set(
            [new LibraryFinding(LibraryFindingKind.FolderMissing, Path.Combine(LibraryDir, "Author/Gone"), "Audiobooks") { TorrentId = "hash1", Title = "Gone" }],
            DateTimeOffset.UtcNow);

        await PostAsync(client, "RemoveRecord", Results(fixture).Findings[0].Id);

        using var scope = fixture.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().Torrents);
        Assert.Empty(Results(fixture).Findings);
    }

    [Fact]
    public async Task WhileACheckRuns_SaysTheFindingsAreThePreviousChecks_AndRefusesToActOnThem()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        var folder = MakeFolder("Author/Old");
        Results(fixture).Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, folder, "Audiobooks")], DateTimeOffset.UtcNow);
        var started = new TaskCompletionSource();
        fixture.JobRegistry.Register(Fetchshelf.Data.Configuration.JobNames.LibraryCheck, async ct =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        var run = fixture.JobRegistry.TriggerAsync(Fetchshelf.Data.Configuration.JobNames.LibraryCheck);
        await started.Task;

        var page = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/LibraryCheck"));
        var afterDelete = await PostAsync(client, "Delete", Results(fixture).Findings[0].Id);
        var status = await client.GetAsync("/LibraryCheck?handler=Status");

        Assert.Contains("Until then, the findings below are from the previous check", page);
        Assert.Contains("hx-get=\"?handler=Status\"", page);
        Assert.Matches("<button type=\"submit\" class=\"danger\" disabled=\"disabled\"[^>]*>Delete selected</button>", page);
        Assert.Contains("The Library check is running, so these are the previous check's findings.", afterDelete);
        Assert.True(Directory.Exists(folder));
        Assert.Equal(System.Net.HttpStatusCode.NoContent, status.StatusCode);

        fixture.JobRegistry.Cancel(Fetchshelf.Data.Configuration.JobNames.LibraryCheck);
        await run;
        var ended = await client.GetAsync("/LibraryCheck?handler=Status");
        Assert.Equal("true", ended.Headers.GetValues("HX-Refresh").Single());
    }

    [Fact]
    public async Task RunTheCheck_AQuickCheck_ComesBackWithItsFindings_NotSayingItRuns()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        var results = Results(fixture);
        fixture.JobRegistry.Register(Fetchshelf.Data.Configuration.JobNames.LibraryCheck, _ =>
        {
            results.Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, "/lib/Author/Old", "Audiobooks")], DateTimeOffset.UtcNow);
            return Task.CompletedTask;
        });

        var html = await PostAsync(client, "Run");

        Assert.Contains("/lib/Author/Old", html);
        Assert.Contains("Last checked", html);
        Assert.DoesNotContain("running", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunTheCheck_ALongCheck_ComesBackSayingItRuns()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        fixture.JobRegistry.Register(Fetchshelf.Data.Configuration.JobNames.LibraryCheck, ct => Task.Delay(Timeout.Infinite, ct));

        var html = await PostAsync(client, "Run");

        Assert.Contains("The check is running; the page shows what it finds when it ends.", html);
        Assert.DoesNotContain("Until then", html);
        fixture.JobRegistry.Cancel(Fetchshelf.Data.Configuration.JobNames.LibraryCheck);
    }

    [Fact]
    public async Task Delete_FindingsANewerCheckReplaced_DoesNothingAndSaysSo()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        var folder = MakeFolder("Author/Old");
        var finding = new LibraryFinding(LibraryFindingKind.UnknownFolder, folder, "Audiobooks");
        Results(fixture).Set([finding], DateTimeOffset.UtcNow);
        var oldId = Results(fixture).Findings[0].Id;
        var html = await client.GetStringAsync("/LibraryCheck");
        Results(fixture).Set([finding], DateTimeOffset.UtcNow); // a newer check, with new ids

        using var content = new FormUrlEncodedContent([new("selectedIds", oldId.ToString(System.Globalization.CultureInfo.InvariantCulture)), new("__RequestVerificationToken", Token(html))]);
        var answer = System.Net.WebUtility.HtmlDecode(await (await client.PostAsync("/LibraryCheck?handler=Delete", content)).Content.ReadAsStringAsync());

        Assert.Contains("1 of the ticked findings is from an earlier check", answer);
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public async Task Relink_ABookItCannotRelink_StaysWithTheReason()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        await client.GetAsync("/Jobs"); // starts the host, which creates the database
        var folder = Path.Combine(LibraryDir, "Author/Gone");
        await OrganizerTestSupport.SeedTorrentAsync(fixture, "hash1", libraryPath: folder);
        Results(fixture).Set(
            [new LibraryFinding(LibraryFindingKind.FolderMissing, folder, "Audiobooks") { TorrentId = "hash1", Title = "Gone" }],
            DateTimeOffset.UtcNow);

        var html = await PostAsync(client, "Relink", Results(fixture).Findings[0].Id);

        Assert.Contains("Relinked 0 of 1 book.", html);
        Assert.Contains("not relinked; the What to do column says why.", html);
        Assert.Contains("qBittorrent no longer has the torrent, so Relink has nothing to link from.", html);
        Assert.DoesNotContain("finding-note", html); // the reason is the What to do, not repeated as a note
        Assert.Equal(RelinkBlocker.NotInQBittorrent, Assert.Single(Results(fixture).Findings).Finding.Blocker);
    }

    [Fact]
    public async Task BooksFindings_SayWhatToDo_WithLinksToWhereItIsDone()
    {
        using var fixture = Fixture();
        LibraryFinding Missing(string id, RelinkBlocker blocker, string? detail = null) =>
            new(LibraryFindingKind.FolderMissing, $"/lib/{id}", "Audiobooks") { TorrentId = id, Title = id, Blocker = blocker, BlockerDetail = detail };
        Results(fixture).Set(
            [
                Missing("ready", RelinkBlocker.None), Missing("category", RelinkBlocker.NoLibraryAccepts, "mouse"),
                Missing("author", RelinkBlocker.NoAuthor), Missing("gone", RelinkBlocker.NotInQBittorrent),
            ],
            DateTimeOffset.UtcNow);

        var html = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/LibraryCheck"));

        Assert.Contains("<strong>Relink</strong>: qBittorrent has the torrent and a library accepts it.", html);
        Assert.Contains("No library accepts its qBittorrent category (mouse), save path or tags. Give it a library's category on its <a href=\"/torrents/category\">torrent page</a>", html);
        Assert.Contains("The book has no author, which its folder name needs. Add one on its <a href=\"/torrents/author/edit\">Edit page</a>", html);
        Assert.Contains("qBittorrent no longer has the torrent", html);
    }

    [Fact]
    public async Task JobsPage_LinksTheJobToItsFindings_AfterRunNow()
    {
        using var fixture = new FetchshelfWebAppFixture();
        fixture.JobRegistry.Register(Fetchshelf.Data.Configuration.JobNames.LibraryCheck, _ => Task.CompletedTask);
        Results(fixture).Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, "/lib/Author/Old", "Audiobooks")], DateTimeOffset.UtcNow);

        var html = await fixture.CreateClient().GetStringAsync("/Jobs");

        Assert.Matches("Run now</button>\\s*</form>\\s*<a id=\"library-check-findings\" href=\"/LibraryCheck\">Findings</a>", html);
    }

    [Fact]
    public async Task JobsPage_WithoutFindings_StillLinksThePage()
    {
        using var fixture = new FetchshelfWebAppFixture();
        fixture.JobRegistry.Register(Fetchshelf.Data.Configuration.JobNames.LibraryCheck, _ => Task.CompletedTask);

        Assert.Contains("<a id=\"library-check-findings\" href=\"/LibraryCheck\">Open</a>", await fixture.CreateClient().GetStringAsync("/Jobs"));
    }

    [Fact]
    public async Task DeleteSelected_AsksFirst()
    {
        using var fixture = Fixture();
        Results(fixture).Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, MakeFolder("Author/Old"), "Audiobooks")], DateTimeOffset.UtcNow);

        var page = System.Net.WebUtility.HtmlDecode(await fixture.CreateClient().GetStringAsync("/LibraryCheck"));

        Assert.Matches("data-confirm=\"Delete \\{n\\} from the disk\\? This can't be undone.\"[^>]*>Delete selected</button>", page);
    }

    private static List<LibraryCheckIgnoreEntity> Ignores(FetchshelfWebAppFixture fixture)
    {
        using var scope = fixture.CreateScope();
        return scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>().LibraryCheckIgnores.AsNoTracking().OrderBy(i => i.Path).ToList();
    }

    private static async Task<string> StopIgnoringAsync(HttpClient client, params int[] ids)
    {
        var html = await client.GetStringAsync("/LibraryCheck");
        var form = ids.Select(id => new KeyValuePair<string, string>("ignoreIds", id.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .Append(new("__RequestVerificationToken", Token(html)));
        using var content = new FormUrlEncodedContent(form);
        var response = await client.PostAsync("/LibraryCheck?handler=StopIgnoring", content);
        return System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task IgnoreSelected_WritesTheRows_AndTakesTheFindingsOffTheList_LeavingTheDiskAlone()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        var folder = MakeFolder("Hand Placed");
        var file = Path.Combine(LibraryDir, "readme.txt");
        File.WriteAllText(file, "x");
        Results(fixture).Set(
            [
                new LibraryFinding(LibraryFindingKind.UnknownFolder, folder, "Audiobooks"),
                new LibraryFinding(LibraryFindingKind.UnknownFile, file, "Audiobooks"),
                new LibraryFinding(LibraryFindingKind.UnknownFolder, Path.Combine(LibraryDir, "Author/Old"), "Audiobooks"),
            ],
            DateTimeOffset.UtcNow);
        var ids = Results(fixture).Findings.Take(2).Select(f => f.Id).ToArray();

        var page = await PostAsync(client, "Ignore", ids);

        Assert.Contains("Ignored 2 folders or files; the next checks leave them out.", page);
        Assert.Equal([(folder, true, "Audiobooks"), (file, false, "Audiobooks")], Ignores(fixture).Select(i => (i.Path, i.IsFolder, i.LibraryName)));
        Assert.Equal([Path.Combine(LibraryDir, "Author/Old")], Results(fixture).Findings.Select(f => f.Finding.Path));
        Assert.True(Directory.Exists(folder));
        Assert.True(File.Exists(file));
        Assert.Contains("<details id=\"ignored\"", page);
        Assert.Contains("Ignored (2)", page);
    }

    [Fact]
    public async Task IgnoreSelected_WhileACheckRuns_IsRefused()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        Results(fixture).Set([new LibraryFinding(LibraryFindingKind.UnknownFolder, MakeFolder("Hand Placed"), "Audiobooks")], DateTimeOffset.UtcNow);
        var started = new TaskCompletionSource();
        fixture.JobRegistry.Register(Fetchshelf.Data.Configuration.JobNames.LibraryCheck, async ct =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        var run = fixture.JobRegistry.TriggerAsync(Fetchshelf.Data.Configuration.JobNames.LibraryCheck);
        await started.Task;

        var page = await PostAsync(client, "Ignore", Results(fixture).Findings[0].Id);

        Assert.Contains("The Library check is running, so these are the previous check's findings.", page);
        Assert.Empty(Ignores(fixture));
        Assert.Single(Results(fixture).Findings);
        fixture.JobRegistry.Cancel(Fetchshelf.Data.Configuration.JobNames.LibraryCheck);
        await run;
    }

    [Fact]
    public async Task TheIgnoredList_MarksAPathNoLongerThere_AndStopIgnoringSelectedDeletesTheRows()
    {
        using var fixture = Fixture();
        var client = fixture.CreateClient();
        var kept = MakeFolder("Hand Placed");
        var gone = Path.Combine(LibraryDir, "Gone");
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            dbContext.LibraryCheckIgnores.AddRange(
                new LibraryCheckIgnoreEntity { Path = kept, IsFolder = true, LibraryName = "Audiobooks", IgnoredAt = DateTimeOffset.UtcNow },
                new LibraryCheckIgnoreEntity { Path = gone, IsFolder = true, LibraryName = "Audiobooks", IgnoredAt = DateTimeOffset.UtcNow });
            await dbContext.SaveChangesAsync();
        }

        var page = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/LibraryCheck"));
        var keptRow = page[page.IndexOf($"Select {kept}\"", StringComparison.Ordinal)..];
        var goneRow = page[page.IndexOf($"Select {gone}\"", StringComparison.Ordinal)..];
        var after = await StopIgnoringAsync(client, Ignores(fixture).Select(i => i.Id).ToArray());

        Assert.DoesNotContain("no longer there", keptRow[..keptRow.IndexOf("</tr>", StringComparison.Ordinal)]);
        Assert.Contains("no longer there", goneRow[..goneRow.IndexOf("</tr>", StringComparison.Ordinal)]);
        Assert.Contains("Stopped ignoring 2 folders or files; the next check lists them again if still unknown.", after);
        Assert.Empty(Ignores(fixture));
        Assert.DoesNotContain("<details id=\"ignored\"", after);
    }

    [Fact]
    public async Task TheIgnoredList_FollowsTheLibraryFilter()
    {
        using var fixture = TwoLibraries();
        var client = fixture.CreateClient();
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            dbContext.LibraryCheckIgnores.AddRange(
                new LibraryCheckIgnoreEntity { Path = "/lib/audio extras", IsFolder = true, LibraryName = "Audiobooks", IgnoredAt = DateTimeOffset.UtcNow },
                new LibraryCheckIgnoreEntity { Path = "/lib/ebook extras", IsFolder = true, LibraryName = EbookDir, IgnoredAt = DateTimeOffset.UtcNow });
            await dbContext.SaveChangesAsync();
        }

        var audio = await client.GetStringAsync("/LibraryCheck?Library=Audiobooks");
        var all = await client.GetStringAsync("/LibraryCheck");

        Assert.Contains("/lib/audio extras", audio);
        Assert.DoesNotContain("/lib/ebook extras", audio);
        Assert.Contains("Ignored (2)", all);
    }
}
