using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Jobs;
using Fetchshelf.Data;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Fetchshelf.Web.Pages.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fetchshelf.Web.Tests;

/// <summary>What the Upgrade and Follow jobs will search and when: their runs page and the torrent page.</summary>
public class SearchSchedulePageTests
{
    // Timers off, so no run starts during a test; the forecast with a timer is tested on SearchSchedule itself.
    private const string UpgradeConfig = "mam_id = \"\"\nsearch_interval = 0\n\n[upgrade]\nsearches_per_run = 2\n";

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private static async Task SeedCopyAsync(FetchshelfWebAppFixture fixture, string id, string title, DateTimeOffset? searchedAt)
    {
        await OrganizerTestSupport.SeedTorrentAsync(fixture, id, OrganizerTestSupport.BuildMetadata(title));
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        var entity = await dbContext.Torrents.SingleAsync(t => t.Id == id);
        (entity.LibraryPath, entity.ChosenAudioExtension, entity.UpgradeSearchedAt) = ($"/library/{id}", "mp3", searchedAt);
        await dbContext.SaveChangesAsync();
    }

    [Fact]
    public async Task UpgradeRunsPage_ShowsWhatARunWouldSearch_WhatComesDueLater_AndWhatWasSearched()
    {
        using var fixture = new FetchshelfWebAppFixture(UpgradeConfig);
        var now = DateTimeOffset.UtcNow;
        await SeedCopyAsync(fixture, "hash1", "Never Searched", null);
        await SeedCopyAsync(fixture, "hash2", "Searched Long Ago", now.AddDays(-40));
        await SeedCopyAsync(fixture, "hash3", "Searched Lately", now.AddDays(-2));
        using var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/Jobs/History?job=Upgrade");

        Assert.Contains("id=\"search-schedule\"", html);
        Assert.Contains("3 books searched, up to 2 a run.", html);
        Assert.Contains("a run now would search 2:", html);
        var nextRun = html[html.IndexOf("id=\"next-run\"", StringComparison.Ordinal)..html.IndexOf("id=\"due-later\"", StringComparison.Ordinal)];
        Assert.Contains(">Never Searched</a>", nextRun);
        Assert.Contains(">Searched Long Ago</a>", nextRun);
        Assert.DoesNotContain("Searched Lately", nextRun);
        Assert.Contains("id=\"recently-searched\"", html);
        Assert.Contains("href=\"/torrents/hash3\"", html);
    }

    [Fact]
    public async Task OtherJobsRunsPages_HaveNoSchedule()
    {
        using var fixture = new FetchshelfWebAppFixture(UpgradeConfig);
        using var client = fixture.CreateClient();

        var html = await client.GetStringAsync("/Jobs/History?job=Link");

        Assert.DoesNotContain("id=\"search-schedule\"", html);
    }

    [Fact]
    public async Task Schedule_WithATimer_ForecastsTheRunThatSearchesEachBook()
    {
        using var fixture = new FetchshelfWebAppFixture(UpgradeConfig);
        await SeedCopyAsync(fixture, "hash1", "One", null);
        await SeedCopyAsync(fixture, "hash2", "Two", null);
        await SeedCopyAsync(fixture, "hash3", "Three", null);
        // Due in ten days, then in eleven: two books a run, every six hours.
        await SeedCopyAsync(fixture, "hash4", "Four", Now.AddDays(-20));
        await SeedCopyAsync(fixture, "hash5", "Five", Now.AddDays(-19));
        var registry = new JobRegistry();
        registry.Register(JobNames.Upgrade, _ => Task.CompletedTask);
        var nextRun = Now.AddHours(2);
        registry.SetNextScheduledRun(JobNames.Upgrade, nextRun);
        var settings = new FetchshelfSettings { Upgrade = new UpgradeSettings { SearchInterval = 360, SearchesPerRun = 2 } };
        using var scope = fixture.CreateScope();

        var schedule = await SearchSchedule.ForAsync(
            JobNames.Upgrade, scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>(), settings,
            scope.ServiceProvider.GetRequiredService<FormatPreferenceLists>(), registry, Now);

        Assert.NotNull(schedule);
        Assert.Equal(nextRun, schedule.NextRun);
        Assert.Equal(["One", "Two"], schedule.NextRunItems.Select(i => i.Name));
        Assert.Equal(
            [(Now, 1, (DateTimeOffset?)(nextRun + TimeSpan.FromHours(6))),
             (Now.AddDays(10), 1, nextRun + TimeSpan.FromHours(6 * 40)),
             (Now.AddDays(11), 1, nextRun + TimeSpan.FromHours(6 * 44))],
            schedule.Later.Select(d => (d.FirstDue, d.Count, d.SearchedBy)));
    }

    [Fact]
    public async Task Schedule_ForFollow_TakesTheFollowsNotIgnored_TheLongestWaitingFirst()
    {
        using var fixture = new FetchshelfWebAppFixture("mam_id = \"\"\nsearch_interval = 0\n\n[follow]\n\n[[follow.grab]]\ncost = \"free\"\n");
        using (var seed = fixture.CreateScope())
        {
            var dbContext = seed.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            FollowEntity Follow(string name, FollowMode mode, DateTimeOffset? searched) => new()
            {
                Kind = FollowKind.Series,
                NameKey = name.ToLowerInvariant(),
                DisplayName = name,
                Mode = mode,
                CreatedAt = Now.AddDays(-30),
                LastSearchedAt = searched,
            };
            dbContext.Follows.AddRange(
                Follow("Lately", FollowMode.Watch, Now.AddHours(-1)),
                Follow("Ignored", FollowMode.Ignore, null),
                Follow("Long Ago", FollowMode.Download, Now.AddDays(-3)));
            await dbContext.SaveChangesAsync();
        }

        using var scope = fixture.CreateScope();
        var schedule = await SearchSchedule.ForAsync(
            JobNames.Follow, scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>(),
            scope.ServiceProvider.GetRequiredService<FetchshelfSettings>(), scope.ServiceProvider.GetRequiredService<FormatPreferenceLists>(),
            new JobRegistry(), Now);

        Assert.NotNull(schedule);
        Assert.Null(schedule.NextRun);
        Assert.Equal(2, schedule.Total);
        Assert.Equal(["Long Ago"], schedule.NextRunItems.Select(i => i.Name));
        Assert.Equal([(Now.AddHours(23), 1)], schedule.Later.Select(d => (d.FirstDue, d.Count)));
        Assert.Equal(["Lately", "Long Ago"], schedule.Recent.Select(i => i.Name));
    }

    [Fact]
    public async Task Schedule_ForFollow_PutsFirstTheFollowsOnAutoWithFindsToLookAt_DueByTheNextRun()
    {
        using var fixture = new FetchshelfWebAppFixture("mam_id = \"\"\nsearch_interval = 0\n\n[follow]\n\n[[follow.grab]]\ncost = \"free\"\n");
        using (var seed = fixture.CreateScope())
        {
            var dbContext = seed.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            FollowEntity Follow(string name, DateTimeOffset searched) => new()
            {
                Kind = FollowKind.Series,
                NameKey = name.ToLowerInvariant(),
                DisplayName = name,
                Mode = FollowMode.Download,
                CreatedAt = Now.AddDays(-30),
                LastSearchedAt = searched,
            };
            // Due an hour from now, before the next run, with a find to look at.
            var withFind = Follow("With A Find", Now.AddHours(-23));
            dbContext.Follows.AddRange(Follow("Long Ago", Now.AddDays(-3)), withFind);
            await dbContext.SaveChangesAsync();
            dbContext.FollowFinds.Add(new FollowFindEntity
            {
                FollowId = withFind.Id,
                MamId = 1,
                Title = "A Book",
                MediaSide = "Audio",
                Status = FollowFindStatus.New,
                FoundAt = Now.AddDays(-5),
                StatusAt = Now.AddDays(-5),
            });
            await dbContext.SaveChangesAsync();
        }

        var registry = new JobRegistry();
        registry.Register(JobNames.Follow, _ => Task.CompletedTask);
        registry.SetNextScheduledRun(JobNames.Follow, Now.AddHours(2));
        var settings = new FetchshelfSettings
        {
            Follow = new FollowSettings { SearchInterval = 360, SearchesPerRun = 1, Grab = [new GrabEntry { Cost = ConfiguredCost.Free }] },
        };
        using var scope = fixture.CreateScope();
        var schedule = await SearchSchedule.ForAsync(
            JobNames.Follow, scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>(), settings,
            scope.ServiceProvider.GetRequiredService<FormatPreferenceLists>(), registry, Now);

        Assert.NotNull(schedule);
        Assert.Equal(["With A Find"], schedule.NextRunItems.Select(i => i.Name));
    }

    [Fact]
    public async Task TorrentPage_SaysWhenTheUpgradeJobLastSearched_AndWhenItIsDueAgain()
    {
        using var fixture = new FetchshelfWebAppFixture(UpgradeConfig);
        await SeedCopyAsync(fixture, "hash1", "Searched Book", new DateTimeOffset(2026, 11, 2, 8, 30, 0, TimeSpan.Zero));
        await SeedCopyAsync(fixture, "hash2", "Unsearched Book", null);
        using var client = fixture.CreateClient();

        var searched = await client.GetStringAsync("/torrents/hash1");
        var unsearched = await client.GetStringAsync("/torrents/hash2");

        Assert.Contains("id=\"upgrade-search\"", searched);
        Assert.Contains("datetime=\"2026-11-02T08:30:00Z\"", searched);
        Assert.Contains("datetime=\"2026-12-02T08:30:00Z\"", searched);
        Assert.Contains("href=\"/Jobs/History?job=Upgrade\"", searched);
        Assert.Contains("Not searched yet, due now", unsearched);
    }
}
