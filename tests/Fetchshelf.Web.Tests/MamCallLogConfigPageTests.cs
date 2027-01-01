using System.Net;
using System.Text.RegularExpressions;
using Fetchshelf.Clients.Mam;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>`log_mam_calls` and its button on the Config page.</summary>
public sealed partial class MamCallLogConfigPageTests
{
    private static async Task<string> SectionAsync(HttpClient client)
    {
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/Config"));
        var start = html.IndexOf("id=\"mam-call-log\"", StringComparison.Ordinal);
        return html[start..html.IndexOf("</section>", start, StringComparison.Ordinal)];
    }

    /// <summary>Presses the button the page shows: posts the form with the fields it has.</summary>
    private static async Task PressAsync(HttpClient client)
    {
        var section = await SectionAsync(client);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["enabled"] = EnabledField().Match(section).Groups[1].Value,
            ["__RequestVerificationToken"] = AntiforgeryToken().Match(section).Groups[1].Value,
        });
        (await client.PostAsync("/Config?handler=LogMamCalls", form)).EnsureSuccessStatusCode();
    }

    private static bool LogsCalls(FetchshelfWebAppFixture fixture)
    {
        using var scope = fixture.CreateScope();
        return scope.ServiceProvider.GetRequiredService<MamClient>().LogCalls;
    }

    [Fact]
    public async Task OffByDefault_TheButtonTurnsItOnAndOffAgain()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var client = fixture.CreateClient();

        var section = await SectionAsync(client);
        Assert.Contains("<strong>Off</strong>.", section);
        Assert.Contains(">Enable</button>", section);
        Assert.False(LogsCalls(fixture));

        await PressAsync(client);
        section = await SectionAsync(client);
        Assert.Contains("<strong>On</strong> until the next restart; log_mam_calls is false.", section);
        Assert.Contains(">Disable</button>", section);
        Assert.True(LogsCalls(fixture));

        await PressAsync(client);
        Assert.Contains("<strong>Off</strong>.", await SectionAsync(client));
        Assert.False(LogsCalls(fixture));
    }

    [Fact]
    public async Task LogMamCallsTrue_IsOnFromTheStart_AndCanBeTurnedOff()
    {
        using var fixture = new FetchshelfWebAppFixture("mam_id = \"\"\nlog_mam_calls = true\n");
        var client = fixture.CreateClient();

        Assert.Contains("<strong>On</strong>.", await SectionAsync(client));
        Assert.True(LogsCalls(fixture));

        await PressAsync(client);
        Assert.Contains("<strong>Off</strong> until the next restart; log_mam_calls is true.", await SectionAsync(client));
        Assert.False(LogsCalls(fixture));
    }

    [GeneratedRegex("name=\"enabled\" value=\"(true|false)\"")]
    private static partial Regex EnabledField();

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]* value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryToken();
}
