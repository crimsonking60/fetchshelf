using System.Net;
using System.Text.Json;
using Fetchshelf.Clients.Abs;
using Fetchshelf.Data.Organizer;
using Fetchshelf.Web.Audiobookshelf;
using Microsoft.Extensions.Logging;

namespace Fetchshelf.Web.Tests;

/// <summary>The scans asked of Audiobookshelf for the folders whose files changed: one per library, after a quiet moment.</summary>
public sealed class AbsScanSenderTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Audiobookshelf with two libraries, answering a scan with <paramref name="scanStatus"/>; the scans asked are kept.</summary>
    private sealed class Abs(HttpStatusCode scanStatus = HttpStatusCode.OK, bool reachable = true)
    {
        public List<string> Scanned { get; } = [];

        public AbsClient Client() => new(new HttpClient(new FakeHttpMessageHandler(request =>
        {
            if (!reachable)
            {
                throw new HttpRequestException("Connection refused");
            }

            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/libraries")
            {
                var libraries = new
                {
                    libraries = new[]
                    {
                        new { id = "lib-audio", name = "Audiobooks", folders = new[] { new { id = "f1", fullPath = "/audiobooks" } } },
                        new { id = "lib-comics", name = "Comics", folders = new[] { new { id = "f2", fullPath = "/comics" } } },
                    },
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(libraries)) };
            }

            Scanned.Add(path);
            return new HttpResponseMessage(scanStatus);
        })), new AbsClientOptions { BaseUrl = "http://abs", Token = "t" });
    }

    private sealed class Logs : ILogger<AbsScanSender>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    // Fetchshelf sees the audiobooks at /data/library/audiobooks, Audiobookshelf at /audiobooks.
    private static readonly AbsMatcherOptions Options = new(new Dictionary<string, string>
    {
        ["/data/library/audiobooks"] = "/audiobooks",
        ["/data/library/comics"] = "/comics",
    });

    private static AbsScanSender Sender(AbsScanQueue queue, Abs abs, TimeProvider time, Logs? logs = null) =>
        new(queue, abs.Client(), Options, time, logs ?? new Logs());

    [Fact]
    public async Task ScanAsync_AsksOnceForEachLibraryHoldingAChangedFolder()
    {
        var abs = new Abs();
        var logs = new Logs();
        var sender = Sender(new AbsScanQueue(TimeProvider.System), abs, TimeProvider.System, logs);

        var asked = await sender.ScanAsync(
            ["/data/library/audiobooks/A/One", "/data/library/audiobooks/B/Two", "/data/library/comics/C/Three"], CancellationToken.None);

        Assert.Equal(2, asked);
        Assert.Equal(["/api/libraries/lib-audio/scan", "/api/libraries/lib-comics/scan"], abs.Scanned.Order());
        Assert.Contains(logs.Entries, e => e is (LogLevel.Information, "Asked Audiobookshelf to scan the library Audiobooks, for 2 changed folders"));
    }

    [Fact]
    public async Task ScanAsync_AFolderInNoLibrary_AsksNothing()
    {
        var abs = new Abs();

        var asked = await Sender(new AbsScanQueue(TimeProvider.System), abs, TimeProvider.System)
            .ScanAsync(["/data/library/ebooks/A/One"], CancellationToken.None);

        Assert.Equal(0, asked);
        Assert.Empty(abs.Scanned);
    }

    [Fact]
    public async Task ScanAsync_RefusedAsNotAnAdmin_IsAWarningThatSaysSo()
    {
        var logs = new Logs();

        var asked = await Sender(new AbsScanQueue(TimeProvider.System), new Abs(HttpStatusCode.Forbidden), TimeProvider.System, logs)
            .ScanAsync(["/data/library/audiobooks/A/One"], CancellationToken.None);

        Assert.Equal(0, asked);
        var warning = Assert.Single(logs.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains("needs the token of an admin user", warning.Message);
    }

    [Fact]
    public async Task ScanAsync_AudiobookshelfUnreachable_IsAWarning()
    {
        var logs = new Logs();

        var asked = await Sender(new AbsScanQueue(TimeProvider.System), new Abs(reachable: false), TimeProvider.System, logs)
            .ScanAsync(["/data/library/audiobooks/A/One"], CancellationToken.None);

        Assert.Equal(0, asked);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Connection refused", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WaitForQuietAsync_WaitsUntilNoFolderHasChangedForThirtySeconds_ANewChangeRestartingTheWait()
    {
        var time = new CountingFakeTime(Start);
        var queue = new AbsScanQueue(time);
        var sender = Sender(queue, new Abs(), time);
        queue.Add("/data/library/audiobooks/A/One");

        var waiting = sender.WaitForQuietAsync(CancellationToken.None);
        await time.WaitForTimersAsync(1);
        time.Advance(TimeSpan.FromSeconds(20));
        Assert.False(waiting.IsCompleted);

        // A change 20 s in: the wait now ends 30 s after it.
        queue.Add("/data/library/audiobooks/B/Two");
        time.Advance(TimeSpan.FromSeconds(10)); // the first timer ends; a new one is set for the rest
        await time.WaitForTimersAsync(2);
        Assert.False(waiting.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(20));
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
