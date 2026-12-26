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

    [Fact]
    public async Task Startup_ReadStatusFromHardcover_SchedulesHardcoverReadAtItsOwnInterval()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml.Replace(
            "search_interval = 15", "search_interval = 0\nread_status = true\nread_status_from_hardcover = true\nhardcover_read_interval = 120")
            + "\n\n[hardcover]\ntoken = \"t\"\n");
        var client = fixture.CreateClient();
        await client.GetAsync("/");

        var job = fixture.JobRegistry.Get("Hardcover read");
        Assert.NotNull(job);
        Assert.NotNull(job.NextScheduledRun);
    }

    [Fact]
    public async Task Startup_HardcoverReadIntervalZero_RegistersTheJobUnscheduled()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml.Replace(
            "search_interval = 15", "search_interval = 15\nread_status = true\nread_status_from_hardcover = true\nhardcover_read_interval = 0")
            + "\n\n[hardcover]\ntoken = \"t\"\n");
        var client = fixture.CreateClient();
        await client.GetAsync("/");

        Assert.Null(fixture.JobRegistry.Get("Hardcover read")!.NextScheduledRun);
    }

    [Fact]
    public async Task Startup_ReadStatusFromHardcoverOff_HasNoHardcoverReadJob()
    {
        using var fixture = new FetchshelfWebAppFixture(ConfigToml);
        var client = fixture.CreateClient();
        await client.GetAsync("/");

        Assert.Null(fixture.JobRegistry.Get("Hardcover read"));
    }
}
