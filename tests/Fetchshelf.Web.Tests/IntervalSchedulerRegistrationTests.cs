namespace Fetchshelf.Web.Tests;

/// <summary>Confirms every timed job gets its own interval scheduler, not just the first one registered.</summary>
public class IntervalSchedulerRegistrationTests
{
    private const string ConfigToml = """
        mam_id = "test-mam-id"
        link_interval = 10
        search_interval = 15

        [[autograb]]
        name = "my-autograb"
        type = "bookmarks"
        search_interval = 20
        """;

    [Fact]
    public async Task Startup_SeveralTimedJobsConfigured_EachHasANextScheduledRun()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);
        var client = fixture.CreateClient();
        await client.GetAsync("/"); // forces the host to start, which starts the hosted schedulers

        Assert.NotNull(fixture.JobRegistry.Get("Link")!.NextScheduledRun);
        Assert.NotNull(fixture.JobRegistry.Get("Download")!.NextScheduledRun);
        Assert.NotNull(fixture.JobRegistry.Get("my-autograb")!.NextScheduledRun);
    }

    [Fact]
    public async Task Startup_DownloadIntervalZero_LeavesDownloadUnscheduledWhileTheSearchesRun()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml.Replace("search_interval = 15", "search_interval = 15\ndownload_interval = 0"));
        var client = fixture.CreateClient();
        await client.GetAsync("/");

        Assert.Null(fixture.JobRegistry.Get("Download")!.NextScheduledRun);
        Assert.NotNull(fixture.JobRegistry.Get("my-autograb")!.NextScheduledRun);
    }

    [Fact]
    public async Task Startup_DownloadIntervalSet_SchedulesDownloadWhenSearchIntervalIsZero()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml.Replace("search_interval = 15", "search_interval = 0\ndownload_interval = 5"));
        var client = fixture.CreateClient();
        await client.GetAsync("/");

        Assert.NotNull(fixture.JobRegistry.Get("Download")!.NextScheduledRun);
    }
}
