using System.Net;
using Microsoft.Extensions.Logging;

namespace Fetchshelf.Clients.Mam.Tests;

/// <summary>`log_mam_calls`: each call to MAM as a line in the log, without secrets and without the answer.</summary>
public class MamClientCallLogTests
{
    private sealed class ListLogger : ILogger<MamClient>
    {
        public List<string> Lines { get; } = [];

        public IEnumerable<string> Calls => Lines.Where(line => line.StartsWith("MAM call: ", StringComparison.Ordinal));

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    private static (MamClient Client, ListLogger Log) ClientFor(Func<int, HttpResponseMessage> answer, bool logCalls = true)
    {
        var attempt = 0;
        var log = new ListLogger();
        var client = new MamClient(
            new HttpClient(new FakeHttpMessageHandler(_ => answer(++attempt))),
            new MamClientOptions { MamId = "secret-cookie", LogCalls = logCalls },
            delay: (_, _) => Task.CompletedTask,
            logger: log);
        return (client, log);
    }

    private static HttpResponseMessage Answer(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private const string NoResults = """{"perpage":5,"start":0,"total":0,"found":0,"data":[]}""";

    [Fact]
    public async Task Search_IsLoggedWithWhatItPostsAndTheStatusOnly()
    {
        var (client, log) = ClientFor(_ => Answer(NoResults));

        await client.SearchAsync(new MamSearchQuery { Text = "dune", MaxSeeders = 4, PerPage = 5 });

        Assert.Equal(
            "MAM call: POST https://www.myanonamouse.net/tor/js/loadSearchJSONbasic.php "
            + """{"description":true,"mediaInfo":false,"dlLink":false,"isbn":true,"thumbnail":false,"perpage":5,"tor":{"text":"dune","maxSeeders":4}}"""
            + " -> HTTP 200",
            Assert.Single(log.Calls));
        Assert.DoesNotContain(log.Lines, line => line.Contains("secret-cookie", StringComparison.Ordinal) || line.Contains("found", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Download_IsLoggedWithItsQueryButNotItsToken()
    {
        var (client, log) = ClientFor(_ => Answer("torrent"));

        await client.DownloadTorrentFileAsync("secrettoken", 12);

        Assert.Equal("MAM call: GET https://www.myanonamouse.net/tor/download.php/<hash>?tid=12 -> HTTP 200", Assert.Single(log.Calls));
    }

    [Fact]
    public async Task EachAttempt_IsLogged_WithWhyThereWasNoAnswer()
    {
        var (client, log) = ClientFor(attempt => attempt == 1
            ? throw new HttpRequestException("Connection reset by peer")
            : new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        await Assert.ThrowsAsync<MamRateLimitedException>(() => client.SearchAsync(new MamSearchQuery { Id = 1 }));

        Assert.Collection(
            log.Calls,
            line => Assert.EndsWith("\"tor\":{\"id\":1}} -> no answer (Connection failed)", line),
            line => Assert.EndsWith("\"tor\":{\"id\":1}} -> HTTP 429", line));
    }

    [Fact]
    public async Task Off_NothingIsLogged_UntilItIsTurnedOn()
    {
        var (client, log) = ClientFor(_ => Answer(NoResults), logCalls: false);

        await client.SearchAsync(new MamSearchQuery { Id = 1 });
        Assert.Empty(log.Calls);

        client.LogCalls = true;
        await client.SearchAsync(new MamSearchQuery { Id = 2 });
        client.LogCalls = false;
        await client.SearchAsync(new MamSearchQuery { Id = 3 });

        Assert.Contains("\"id\":2", Assert.Single(log.Calls));
    }
}
