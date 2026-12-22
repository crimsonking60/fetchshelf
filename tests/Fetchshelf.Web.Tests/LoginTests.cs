using System.Net;
using System.Text.RegularExpressions;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Login;
using Microsoft.Extensions.Time.Testing;

namespace Fetchshelf.Web.Tests;

/// <summary>
/// With `password_hash`, every page asks for the password first; the login page, the files it needs, `/health`, `/opds`
/// and `/metrics` don't. Without it nothing changes.
/// </summary>
public sealed partial class LoginTests : IDisposable
{
    private const string Password = "correct horse battery";

    private static readonly Lazy<string> PasswordHash = new(() => LoginPassword.Hash(Password));

    private readonly string _tempDir = Directory.CreateTempSubdirectory("fetchshelf-login-tests-").FullName;

    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    private static string LoginConfig(string extra = "") => $"""
        mam_id = ""
        password_hash = "{PasswordHash.Value}"
        {extra}
        """;

    [Fact]
    public void Hash_IsSaltedAndVerifiesOnlyItsOwnPassword()
    {
        var first = LoginPassword.Hash(Password);
        var second = LoginPassword.Hash(Password);

        Assert.NotEqual(first, second);
        Assert.True(LoginPassword.Verify(first, Password));
        Assert.True(LoginPassword.Verify(second, Password));
        Assert.False(LoginPassword.Verify(first, Password + "!"));
        Assert.False(LoginPassword.Verify(first, string.Empty));
    }

    [Fact]
    public void Stamp_DiffersBetweenHashes_AndDoesNotContainTheHash()
    {
        var hash = LoginPassword.Hash(Password);

        Assert.Equal(LoginPassword.Stamp(hash), LoginPassword.Stamp(hash));
        Assert.NotEqual(LoginPassword.Stamp(hash), LoginPassword.Stamp(LoginPassword.Hash(Password)));
        Assert.DoesNotContain(LoginPassword.Stamp(hash), hash, StringComparison.Ordinal);
    }

    [Fact]
    public void Config_AHashFromTheCommand_IsAccepted_AndTurnsTheLoginOn()
    {
        var settings = Load(LoginConfig());

        Assert.True(settings.LoginRequired);
        Assert.Equal(PasswordHash.Value, settings.PasswordHash);
    }

    [Theory]
    [InlineData("correct horse battery")]
    [InlineData("AQAAAAIAAYagAAAAE")]
    [InlineData("bm90IGEgaGFzaA==")]
    public void Config_SomethingThatIsNotAHash_IsRefused_SayingHowToMakeOne(string value)
    {
        var ex = Assert.Throws<ConfigurationException>(() => Load($"mam_id = \"\"\npassword_hash = \"{value}\"\n"));

        Assert.Contains("--hash-password", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Config_EmptyHash_IsTheSameAsNone()
    {
        var settings = Load("mam_id = \"\"\npassword_hash = \"\"\n");

        Assert.False(settings.LoginRequired);
        Assert.Null(settings.PasswordHash);
    }

    [Fact]
    public void Config_WithTheLogin_WarnsOfWhatStillAnswersWithoutIt()
    {
        var library = Directory.CreateDirectory(Path.Combine(_tempDir, "ebooks")).FullName;
        var settings = Load(LoginConfig($"""
            metrics = true

            [[library]]
            name = "Ebooks"
            category = "ebooks"
            library_dir = "{library}"

            [opds]
            """));

        Assert.Contains(settings.Warnings, w => w.Contains("OPDS catalog", StringComparison.Ordinal));
        Assert.Contains(settings.Warnings, w => w.Contains("/metrics", StringComparison.Ordinal));
    }

    [Fact]
    public void Throttle_FiveWrongPasswords_TurnTheAddressAwayUntilTheFirstIsAQuarterOfAnHourOld()
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-11-30T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var throttle = new LoginThrottle(time);
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            Assert.Null(throttle.WaitFor("10.0.0.5"));
            throttle.Failed("10.0.0.5");
            time.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Equal(TimeSpan.FromMinutes(10), throttle.WaitFor("10.0.0.5"));
        Assert.Null(throttle.WaitFor("10.0.0.6"));

        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Null(throttle.WaitFor("10.0.0.5"));
    }

    [Fact]
    public void Throttle_ALogin_ForgetsTheWrongPasswordsBeforeIt()
    {
        var throttle = new LoginThrottle(new FakeTimeProvider());
        for (var i = 0; i < LoginThrottle.MaxFailures - 1; i++)
        {
            throttle.Failed("10.0.0.5");
        }

        throttle.Succeeded("10.0.0.5");
        throttle.Failed("10.0.0.5");

        Assert.Null(throttle.WaitFor("10.0.0.5"));
    }

    [Fact]
    public void HashPasswordCommand_FromAPipe_PrintsACommentedPasswordHashLineForTheLine()
    {
        var output = new StringWriter();

        var exitCode = PasswordHashCommand.Run(new StringReader(Password + "\n"), output, new StringWriter(), interactive: false);

        Assert.Equal(0, exitCode);
        var lines = output.ToString().TrimEnd('\n').Split('\n');
        Assert.All(lines[..^1], line => Assert.StartsWith("# ", line, StringComparison.Ordinal));
        Assert.StartsWith("password_hash = \"", lines[^1], StringComparison.Ordinal);

        // As printed, it is a valid configuration of its own, whose hash is that of the password.
        var settings = Load("mam_id = \"\"\n" + output);
        Assert.True(settings.LoginRequired);
        Assert.True(LoginPassword.Verify(settings.PasswordHash!, Password));
    }

    [Fact]
    public void HashPasswordCommand_ShortPassword_PrintsNothing()
    {
        var output = new StringWriter();
        var prompts = new StringWriter();

        var exitCode = PasswordHashCommand.Run(new StringReader("short\n"), output, prompts, interactive: false);

        Assert.Equal(1, exitCode);
        Assert.Empty(output.ToString());
        Assert.Contains("at least 8", prompts.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pages_WithoutTheLogin_SendTheBrowserToTheLoginPage_AndBackAfterwards()
    {
        using var fixture = new FetchshelfWebAppFixture(LoginConfig());
        var client = fixture.CreateNoRedirectClient();

        var page = await client.GetAsync("/torrents?q=dune");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Equal("/login?returnUrl=%2Ftorrents%3Fq%3Ddune", page.Headers.Location?.PathAndQuery);

        var login = await LogInAsync(client, Password, returnUrl: "/torrents?q=dune");
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("/torrents?q=dune", login.Headers.Location?.OriginalString);

        var after = await client.GetAsync("/torrents");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Contains("Log out", await after.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoginPage_ShowsNoMenus_AndRefusesAWrongPassword()
    {
        using var fixture = new FetchshelfWebAppFixture(LoginConfig());
        var client = fixture.CreateNoRedirectClient();

        var page = await (await client.GetAsync("/login")).Content.ReadAsStringAsync();
        Assert.Contains("id=\"login-form\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"site-nav\"", page, StringComparison.Ordinal);

        var wrong = await LogInAsync(client, "not the password");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Contains("That isn't the password.", WebUtility.HtmlDecode(await wrong.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/torrents")).StatusCode);
    }

    [Fact]
    public async Task LoginPage_AfterFiveWrongPasswords_RefusesEvenTheRightOne()
    {
        using var fixture = new FetchshelfWebAppFixture(LoginConfig());
        var client = fixture.CreateNoRedirectClient();
        for (var i = 0; i < LoginThrottle.MaxFailures; i++)
        {
            await LogInAsync(client, "guess " + i);
        }

        var right = await LogInAsync(client, Password);

        Assert.Equal(HttpStatusCode.TooManyRequests, right.StatusCode);
        Assert.Contains("Too many wrong passwords", await right.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://elsewhere.example/")]
    [InlineData("//elsewhere.example/")]
    [InlineData("/login")]
    public async Task LoginPage_ReturnAddressElsewhere_GoesHomeInstead(string returnUrl)
    {
        using var fixture = new FetchshelfWebAppFixture(LoginConfig());
        var client = fixture.CreateNoRedirectClient();

        var login = await LogInAsync(client, Password, returnUrl);

        Assert.Equal("/", login.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/books/some-book/audio/0")]
    [InlineData("/books/some-book/audio.zip")]
    [InlineData("/books/some-book/ebook/0")]
    [InlineData("/books/some-book/ebook/0/read")]
    [InlineData("/books/some-book/ebook/0/content/OEBPS/text/ch1.xhtml")]
    [InlineData("/books/some-book/ebook/0/comic")]
    [InlineData("/books/some-book/ebook/0/page/1")]
    [InlineData("/books/some-book/cover")]
    public async Task BooksPageDownloadsAndCovers_AskForTheLogin_EvenWithAnOpdsLogin(string path)
    {
        using var fixture = new FetchshelfWebAppFixture(LoginConfig("[opds]\nusername = \"reader\"\npassword = \"s3cret\"\n"));
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("reader:s3cret")));

        var response = await fixture.CreateNoRedirectClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/login?returnUrl=", response.Headers.Location?.PathAndQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LogOut_EndsTheLogin()
    {
        using var fixture = new FetchshelfWebAppFixture(LoginConfig());
        var client = fixture.CreateNoRedirectClient();
        await LogInAsync(client, Password);
        var token = AntiforgeryToken(await (await client.GetAsync("/torrents")).Content.ReadAsStringAsync());

        var logout = await client.PostAsync("/login?handler=Logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
        }));

        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/torrents")).StatusCode);
    }

    [Fact]
    public async Task HtmxRequest_WithoutTheLogin_SendsTheWholePageToTheLoginInstead()
    {
        using var fixture = new FetchshelfWebAppFixture(LoginConfig());
        var client = fixture.CreateNoRedirectClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/jobs?handler=List");
        request.Headers.Add("HX-Request", "true");
        request.Headers.Add("HX-Current-URL", "http://localhost/jobs");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("/login?returnUrl=%2Fjobs", response.Headers.GetValues("HX-Redirect").Single());
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/css/site.css")]
    [InlineData("/favicon.svg")]
    public async Task WhatTheLoginPageAndMonitoringNeed_AnswersWithoutTheLogin(string path)
    {
        using var fixture = new FetchshelfWebAppFixture(LoginConfig());
        var client = fixture.CreateNoRedirectClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Opds_KeepsItsOwnLogin_RatherThanThePages()
    {
        var library = Directory.CreateDirectory(Path.Combine(_tempDir, "ebooks")).FullName;
        using var fixture = new FetchshelfWebAppFixture(LoginConfig($"""

            [[library]]
            name = "Ebooks"
            category = "ebooks"
            library_dir = "{library}"

            [opds]
            username = "reader"
            password = "opds-secret"
            """));
        var client = fixture.CreateNoRedirectClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/opds")).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/opds");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("reader:opds-secret")));
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task WithoutAPasswordHash_PagesAskForNothing_AndTheLoginPageSendsTheBrowserOn()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var client = fixture.CreateNoRedirectClient();

        var page = await client.GetAsync("/torrents");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.DoesNotContain("Log out", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/login")).StatusCode);
    }

    [Fact]
    public async Task ConfigPage_SaysTheLoginIsOn_WithoutShowingTheHash()
    {
        using var fixture = new FetchshelfWebAppFixture(LoginConfig());
        var client = fixture.CreateNoRedirectClient();
        await LogInAsync(client, Password);

        var page = await (await client.GetAsync("/config")).Content.ReadAsStringAsync();

        Assert.Contains("the pages ask for a password", page, StringComparison.Ordinal);
        Assert.DoesNotContain(PasswordHash.Value, page, StringComparison.Ordinal);
    }

    private FetchshelfSettings Load(string toml)
    {
        var path = Path.Combine(_tempDir, $"config-{Guid.NewGuid():N}.toml");
        File.WriteAllText(path, toml);
        return ConfigLoader.Load(path);
    }

    private static async Task<HttpResponseMessage> LogInAsync(HttpClient client, string password, string? returnUrl = null)
    {
        var token = AntiforgeryToken(await (await client.GetAsync("/login")).Content.ReadAsStringAsync());
        var fields = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Password"] = password,
        };
        if (returnUrl is not null)
        {
            fields["ReturnUrl"] = returnUrl;
        }

        return await client.PostAsync("/login", new FormUrlEncodedContent(fields));
    }

    private static string AntiforgeryToken(string html)
    {
        var match = AntiforgeryTokenPattern().Match(html);
        return match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
    }

    [GeneratedRegex(@"name=""__RequestVerificationToken""[^>]*value=""([^""]*)""|value=""([^""]*)""[^>]*name=""__RequestVerificationToken""")]
    private static partial Regex AntiforgeryTokenPattern();
}
