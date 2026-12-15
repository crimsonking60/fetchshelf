using System.Net;

namespace Fetchshelf.Clients.Mam.Tests;

public class MamClientAccountStateTests
{
    // Representative response shape.
    private const string ResponseJson = """
        {
            "classname": "Power User",
            "downloaded_bytes": 107374182400,
            "ratio": "5",
            "seedbonus": 1000,
            "snatch_summary": {
                "unsat": {"count": 3, "limit": 50, "name": "Unsatisfied", "size": 3000}
            },
            "uid": 1,
            "uploaded_bytes": 536870912000,
            "username": "example",
            "wedges": 2
        }
        """;

    private static MamClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> handler, TimeProvider? timeProvider = null) =>
        new(new HttpClient(new FakeHttpMessageHandler(handler)), new MamClientOptions { MamId = "cookie" }, timeProvider);

    [Fact]
    public async Task GetAccountStateAsync_FullResponse_ParsesAllDocumentedFields()
    {
        var client = CreateClient(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ResponseJson) });

        var state = await client.GetAccountStateAsync();

        Assert.Equal(5, state.Ratio);
        Assert.Equal(536870912000, state.UploadedBytes);
        Assert.Equal(107374182400, state.DownloadedBytes);
        Assert.Equal(2, state.Wedges);
        Assert.Equal(1, state.Uid);
        Assert.Equal(3, state.UnsatCount);
        Assert.Equal(50, state.UnsatLimit);
    }

    [Fact]
    public async Task GetAccountStateAsync_RepeatedCallWithinWindow_ReturnsCachedValueWithoutNewRequest()
    {
        var requestCount = 0;
        var timeProvider = new ManualTimeProvider();
        var client = CreateClient(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ResponseJson) };
        }, timeProvider);

        await client.GetAccountStateAsync();
        timeProvider.Advance(TimeSpan.FromSeconds(59));
        await client.GetAccountStateAsync();

        Assert.Equal(1, requestCount);
    }

    [Fact]
    public async Task GetAccountStateAsync_CallAfterWindowExpires_IssuesNewRequest()
    {
        var requestCount = 0;
        var timeProvider = new ManualTimeProvider();
        var client = CreateClient(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ResponseJson) };
        }, timeProvider);

        await client.GetAccountStateAsync();
        timeProvider.Advance(TimeSpan.FromSeconds(61));
        await client.GetAccountStateAsync();

        Assert.Equal(2, requestCount);
    }

    /// <summary>A client whose account reads answer with <paramref name="unsatCount"/>'s current value, and whose torrent fetches succeed.</summary>
    private static MamClient CountingClient(Func<long> unsatCount, TimeProvider timeProvider, Action? onAccountRead = null) =>
        new(
            new HttpClient(new FakeHttpMessageHandler(request =>
            {
                if (request.RequestUri!.AbsolutePath.StartsWith("/tor/download.php", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) };
                }

                onAccountRead?.Invoke();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(ResponseJson.Replace("\"count\": 3", $"\"count\": {unsatCount()}", StringComparison.Ordinal)),
                };
            })),
            new MamClientOptions { MamId = "cookie" },
            timeProvider,
            (_, _) => Task.CompletedTask);

    [Fact]
    public async Task GetAccountStateAsync_AfterATorrentIsFetched_ReadsMamAgain_AndCountsItUntilMamDoes()
    {
        var timeProvider = new ManualTimeProvider();
        var (reads, mamCount) = (0, 189L);
        var client = CountingClient(() => mamCount, timeProvider, () => reads++);

        await client.GetAccountStateAsync();
        await client.DownloadTorrentFileAsync("hash", 1);
        timeProvider.Advance(TimeSpan.FromSeconds(30));
        var beforeMamCounts = await client.GetAccountStateAsync();
        await client.DownloadTorrentFileAsync("hash", 2);
        var afterTwo = await client.GetAccountStateAsync();
        mamCount = 191;
        timeProvider.Advance(TimeSpan.FromSeconds(61));
        var mamCaughtUp = await client.GetAccountStateAsync();
        mamCount = 190; // a torrent was satisfied
        timeProvider.Advance(TimeSpan.FromSeconds(61));
        var satisfied = await client.GetAccountStateAsync();

        Assert.Equal(5, reads); // each read after a fetch goes to MAM, and so do those after the cache runs out
        Assert.Equal(190, beforeMamCounts.UnsatCount);
        Assert.Equal(191, afterTwo.UnsatCount);
        Assert.Equal(191, mamCaughtUp.UnsatCount);
        Assert.Equal(190, satisfied.UnsatCount);
    }

    [Fact]
    public async Task GetAccountStateAsync_AFetchedTorrentMamNeverCounts_IsCountedOnlyForTheCatchUpWindow()
    {
        var timeProvider = new ManualTimeProvider();
        var client = CountingClient(() => 189, timeProvider);

        await client.GetAccountStateAsync();
        await client.DownloadTorrentFileAsync("hash", 1);
        timeProvider.Advance(MamClient.UnsatCatchUpWindow - TimeSpan.FromSeconds(1));
        var within = await client.GetAccountStateAsync();
        timeProvider.Advance(TimeSpan.FromSeconds(61));
        var after = await client.GetAccountStateAsync();

        Assert.Equal(190, within.UnsatCount);
        Assert.Equal(189, after.UnsatCount);
    }

    [Fact]
    public async Task GetAccountStateAsync_ATorrentFetchedAgain_AsWithAWedge_IsCountedOnce()
    {
        var timeProvider = new ManualTimeProvider();
        var client = CountingClient(() => 185, timeProvider);

        await client.GetAccountStateAsync();
        await client.DownloadTorrentFileAsync("hash", 1);
        await client.DownloadTorrentFileAsync("hash", 1, wedge: true);
        await client.DownloadTorrentFileAsync("hash", 2);

        Assert.Equal(187, (await client.GetAccountStateAsync()).UnsatCount);
    }

    [Fact]
    public async Task GetAccountStateAsync_AFetchedTorrentNotAdded_StopsBeingCounted()
    {
        var timeProvider = new ManualTimeProvider();
        var client = CountingClient(() => 185, timeProvider);

        await client.GetAccountStateAsync();
        await client.DownloadTorrentFileAsync("hash", 1);
        await client.DownloadTorrentFileAsync("hash", 2);
        client.TorrentNotAdded(1);
        client.TorrentNotAdded(3); // never fetched: changes nothing

        Assert.Equal(186, (await client.GetAccountStateAsync()).UnsatCount);
    }
}
