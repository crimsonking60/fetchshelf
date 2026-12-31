using Fetchshelf.Data;
using Microsoft.Extensions.DependencyInjection;
using Fetchshelf.Data.Entities;

namespace Fetchshelf.Web.Tests;

public class EventsPageTests
{
    /// <summary>The events table alone: the filter dropdowns above it name grabbers and libraries too.</summary>
    private static string Table(string html) =>
        html.Contains("<tbody>", StringComparison.Ordinal) ? html[html.IndexOf("<tbody>", StringComparison.Ordinal)..html.IndexOf("</tbody>", StringComparison.Ordinal)] : string.Empty;

    [Fact]
    public async Task Get_SeveralEvents_ListsNewestFirst()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            Kind = EventKind.Linked,
            TorrentId = "hash1",
            LinkerName = "Older Linker",
        });
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Cleaned,
            TorrentId = "hash2",
            LinkerName = "Newer Linker",
        });
        var client = fixture.CreateClient();

        var html = await (await client.GetAsync("/events")).Content.ReadAsStringAsync();

        Assert.True(html.IndexOf("Newer Linker", StringComparison.Ordinal) < html.IndexOf("Older Linker", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Get_EventsWithoutNames_DoNotShowDanglingBy()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Linked,
            TorrentId = "hash1",
            LibraryPath = "/lib/Author/Title",
        });
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Grabbed,
            TorrentId = "hash2",
            Cost = "Ratio",
        });
        var client = fixture.CreateClient();

        var html = await (await client.GetAsync("/events")).Content.ReadAsStringAsync();

        Assert.Contains("Linked to /lib/Author/Title", html);
        Assert.Contains("Grabbed (cost: Ratio)", html);
        Assert.DoesNotContain("Linked by", Table(html));
        Assert.DoesNotContain("Grabbed by", Table(html));
    }

    [Fact]
    public async Task Get_FilterByEventType_ShowsOnlyThatType()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Linked,
            TorrentId = "hash1",
            LinkerName = "Main Library",
        });
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Cleaned,
            TorrentId = "hash2",
            LinkerName = "Other Library",
        });
        var client = fixture.CreateClient();

        var html = await (await client.GetAsync("/events?Type=Linked")).Content.ReadAsStringAsync();

        Assert.Contains("Main Library", Table(html));
        Assert.DoesNotContain("Other Library", Table(html));
    }

    [Fact]
    public async Task Get_GrabberAndLibraryDropdowns_OfferTheNamesEventsRecorded()
    {
        using var fixture = new FetchshelfWebAppFixture();
        foreach (var (kind, grabber, linker) in new[]
        {
            (EventKind.Grabbed, "Freeleech", (string?)null),
            (EventKind.Grabbed, "Bookmarks", null),
            (EventKind.Grabbed, "Freeleech", null),
            (EventKind.Linked, null, "Audiobooks"),
        })
        {
            await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
            {
                OccurredAt = DateTimeOffset.UtcNow,
                Kind = kind,
                TorrentId = "hash",
                GrabberName = grabber,
                LinkerName = linker,
            });
        }

        var html = await fixture.CreateClient().GetStringAsync("/events?Grabber=Freeleech");

        Assert.Contains("<option value=\"\">Grabbed by any job</option><option value=\"Bookmarks\">Bookmarks</option><option value=\"Freeleech\" selected=\"selected\">Freeleech</option>",
            CollapseWhitespace(html));
        Assert.Contains("<option value=\"Audiobooks\">Audiobooks</option>", html);
        Assert.Equal(2, Table(html).Split("Grabbed by Freeleech").Length - 1);
    }

    [Fact]
    public async Task Get_FilterByField_MatchesTheChangedFieldNotAValueThatNamesIt()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Updated,
            TorrentId = "hash1",
            FieldChangesJson = System.Text.Json.JsonSerializer.Serialize(new[] { new Fetchshelf.Core.Metadata.FieldChange("Authors", "A. Writer", "Anne Writer") }),
        });
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Updated,
            TorrentId = "hash2",
            FieldChangesJson = System.Text.Json.JsonSerializer.Serialize(new[] { new Fetchshelf.Core.Metadata.FieldChange("Title", "Authors", "The Authors") }),
        });

        var html = await fixture.CreateClient().GetStringAsync("/events?Type=Updated&Field=Authors");

        Assert.Contains("Anne Writer", Table(html));
        Assert.DoesNotContain("The Authors", Table(html));
    }

    [Fact]
    public async Task FieldFilter_IsOfferedAndAppliedOnlyForUpdatedEvents()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Linked,
            TorrentId = "hash1",
            LinkerName = "Audiobooks",
        });
        var client = fixture.CreateClient();

        var all = await client.GetStringAsync("/events?Field=Title");
        var linked = await client.GetStringAsync("/events?Type=Linked&Field=Title");
        var updated = await client.GetStringAsync("/events?Type=Updated");

        Assert.DoesNotContain("name=\"Field\"", all);
        Assert.Contains("Linked by Audiobooks", Table(all)); // the field is ignored without the Updated type
        Assert.DoesNotContain("name=\"Field\"", linked);
        Assert.Contains("Linked by Audiobooks", Table(linked));
        Assert.Contains("name=\"Field\"", updated);
        Assert.Contains("<option value=\"LegacyCategory\">Category</option>", updated);
        Assert.Contains("<option value=\"Series\">Series</option>", updated);
    }

    [Fact]
    public async Task UpdatedEventEditedByHand_SaysSo()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Updated,
            TorrentId = "hash1",
            EditedByHand = true,
            FieldChangesJson = System.Text.Json.JsonSerializer.Serialize(new[] { new Fetchshelf.Core.Metadata.FieldChange("Title", "A", "B") }),
        });
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            Kind = EventKind.Updated,
            TorrentId = "hash2",
            FieldChangesJson = System.Text.Json.JsonSerializer.Serialize(new[] { new Fetchshelf.Core.Metadata.FieldChange("Title", "C", "D") }),
        });

        var table = Table(await fixture.CreateClient().GetStringAsync("/events"));

        Assert.Contains("Edited by hand: Title: A → B", System.Net.WebUtility.HtmlDecode(table));
        Assert.Contains("Title: C → D", System.Net.WebUtility.HtmlDecode(table));
        Assert.DoesNotContain("Edited by hand: Title: C", System.Net.WebUtility.HtmlDecode(table));
    }

    [Fact]
    public async Task ClearFilters_ShowsOnlyWithAFilter_AndKeepsThePageSize()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var client = fixture.CreateClient();

        var unfiltered = await client.GetStringAsync("/events?PageSize=50");
        var filtered = await client.GetStringAsync("/events?Type=Linked&PageSize=50");
        var fieldWithoutUpdated = await client.GetStringAsync("/events?Field=Title&PageSize=50");

        Assert.DoesNotContain("clear-filters", unfiltered);
        Assert.DoesNotContain("clear-filters", fieldWithoutUpdated);
        Assert.Contains("<a id=\"clear-filters\" href=\"/Events?PageSize=50&Sort=OccurredAt&Dir=desc\">Clear filters</a>", System.Net.WebUtility.HtmlDecode(filtered));
    }

    private static string CollapseWhitespace(string html) => System.Text.RegularExpressions.Regex.Replace(html, @">\s+<", "><");

    [Fact]
    public async Task Get_EventForTrackedTorrent_LinksWithTitleNotHash()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedTorrentAsync(
            fixture, "0123456789abcdef0123456789abcdef01234567", OrganizerTestSupport.BuildMetadata(title: "Eugene Onegin"));
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Grabbed,
            TorrentId = "0123456789abcdef0123456789abcdef01234567",
            GrabberName = "Search",
        });
        var client = fixture.CreateClient();

        var html = await (await client.GetAsync("/events")).Content.ReadAsStringAsync();

        Assert.Contains(">Eugene Onegin</a>", html);
        Assert.DoesNotContain(">0123456789abcdef0123456789abcdef01234567</a>", html);
    }

    [Fact]
    public async Task Get_EventForUntrackedTorrent_FallsBackToTorrentId()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.RemovedFromMam,
            TorrentId = "gone-hash",
        });
        var client = fixture.CreateClient();

        var html = await (await client.GetAsync("/events")).Content.ReadAsStringAsync();

        Assert.Contains(">gone-hash</a>", html);
    }

    [Fact]
    public async Task Get_RemovedFromMamEvent_ShowsReadableTypeNotEnumName()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.RemovedFromMam,
            TorrentId = "gone-hash",
        });
        var client = fixture.CreateClient();

        var html = await (await client.GetAsync("/events")).Content.ReadAsStringAsync();

        Assert.Contains("<td class=\"col-fit event-type\">Removed from MAM</td>", html);
        Assert.Contains("<option value=\"RemovedFromMam\">Removed from MAM</option>", html);
        Assert.DoesNotContain(">RemovedFromMam<", html);
    }

    [Fact]
    public async Task Get_BonusPurchaseEvent_SaysWhatWasBoughtAndThePoints()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.BonusPurchase,
            BonusSpend = "Upload",
            BonusUploadGb = 50,
            PointsBefore = 99_999,
            PointsAfter = 74_999.5,
        });
        var client = fixture.CreateClient();

        var html = await (await client.GetAsync("/events")).Content.ReadAsStringAsync();

        Assert.Contains("<td class=\"col-fit event-type\">Bonus purchase</td>", html);
        Assert.Contains("Bought 50 GB of upload credit with bonus points, 99,999 → 74,999", System.Net.WebUtility.HtmlDecode(html));
    }

    [Fact]
    public async Task Get_DetailsLongerThan200_ShowsTheFirst180AndAMoreButtonWithTheWhole()
    {
        var path = "/data/fs-audiobooks/" + new string('x', 200);
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Linked,
            LinkerName = "audiobooks",
            LibraryPath = path,
        });
        var client = fixture.CreateClient();

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/events"));

        var whole = $"Linked by audiobooks to {path}";
        Assert.Contains($"{whole[..180]}<button type=\"button\" class=\"link-button details-more\" data-details=\"{whole}\">... more</button>", html);
        Assert.Contains("<dialog id=\"details-dialog\"", html);
    }

    [Fact]
    public async Task Get_DetailsOf200OrLess_AreShownWhole()
    {
        const string path = "/data/fs-audiobooks/Terry Pratchett/Discworld/Terry Pratchett: The BBC Radio Drama";
        using var fixture = new FetchshelfWebAppFixture();
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Linked,
            LinkerName = "audiobooks",
            LibraryPath = path,
        });
        var client = fixture.CreateClient();

        var html = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/events"));

        Assert.Contains($"Linked by audiobooks to {path}", html);
        Assert.DoesNotContain("class=\"link-button details-more\"", html);
    }

    [Fact]
    public async Task Get_CleanedEvent_NamesTheBetterCopyWithItsFormat()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedRetiredPairAsync(fixture, markReplaced: false);
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Cleaned,
            TorrentId = "old",
            FilesRemovedJson = "[\"Old Copy.mobi\"]",
            ReplacedByTorrentId = "new",
        });
        var client = fixture.CreateClient();

        var table = Table(await (await client.GetAsync("/events")).Content.ReadAsStringAsync());

        Assert.Contains("removed files: Old Copy.mobi", table);
        Assert.Matches(@"Replaced by <a[^>]*href=""/torrents/new""[^>]*>The Better Copy</a> \(epub\)", table);
    }

    [Fact]
    public async Task Get_CleanedEventWrittenBeforeTheBetterCopyWasRecorded_TakesTheOneTheTorrentIsReplacedWith()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedRetiredPairAsync(fixture, markReplaced: true);
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Cleaned,
            TorrentId = "old",
            FilesRemovedJson = "[\"Old Copy.mobi\"]",
        });
        var client = fixture.CreateClient();

        var table = Table(await (await client.GetAsync("/events")).Content.ReadAsStringAsync());

        Assert.Contains("The Better Copy</a> (epub)", table);
    }

    [Fact]
    public async Task Get_UnlinkedEvent_NamesNoBetterCopy()
    {
        using var fixture = new FetchshelfWebAppFixture();
        await SeedRetiredPairAsync(fixture, markReplaced: false);
        await OrganizerTestSupport.SeedEventAsync(fixture, new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            Kind = EventKind.Unlinked,
            TorrentId = "old",
            FilesRemovedJson = "[\"Old Copy.mobi\"]",
        });
        var client = fixture.CreateClient();

        var table = Table(await (await client.GetAsync("/events")).Content.ReadAsStringAsync());

        Assert.DoesNotContain("Replaced by", table);
    }

    /// <summary>A retired copy "old" and the better copy "new", linked as epub.</summary>
    private static async Task SeedRetiredPairAsync(FetchshelfWebAppFixture fixture, bool markReplaced)
    {
        await OrganizerTestSupport.SeedTorrentAsync(fixture, "old", OrganizerTestSupport.BuildMetadata("The Older Copy"));
        await OrganizerTestSupport.SeedTorrentAsync(fixture, "new", OrganizerTestSupport.BuildMetadata("The Better Copy"), libraryPath: "/lib/Author/Title");
        using var scope = fixture.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
        (await dbContext.Torrents.FindAsync("new"))!.ChosenEbookExtension = "epub";
        if (markReplaced)
        {
            (await dbContext.Torrents.FindAsync("old"))!.ReplacedWithTorrentId = "new";
        }

        await dbContext.SaveChangesAsync();
    }

    [Fact]
    public async Task Get_FilterByCostAndPeriod_ShowsThoseGrabsWithTheirSizesAndTotal()
    {
        using var fixture = new FetchshelfWebAppFixture();
        var now = DateTimeOffset.UtcNow;
        using (var scope = fixture.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<FetchshelfDbContext>();
            // A linked torrent of 2 GiB, and a selection of 512 MiB that never became one.
            dbContext.Torrents.Add(new TorrentEntity
            {
                Id = "hash-dusk",
                MamId = 11,
                Title = "Dusk",
                NormalizedTitleKey = "dusk",
                MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(
                    OrganizerTestSupport.BuildMetadata("Dusk") with { MamId = 11, TotalSizeBytes = 2L * 1024 * 1024 * 1024 }),
                CreatedAt = now,
            });
            dbContext.SelectedTorrents.Add(new SelectedTorrentEntity
            {
                MamId = 12,
                DownloadLink = "dl12",
                CostDecision = "Ratio",
                MetadataJson = Fetchshelf.Core.Organizer.TorrentMetadataSerializer.Serialize(
                    OrganizerTestSupport.BuildMetadata("Tide Songs") with { MamId = 12, TotalSizeBytes = 512L * 1024 * 1024 }),
                NormalizedTitleKey = "tide songs",
                CreatedAt = now,
            });
            await dbContext.SaveChangesAsync();
        }

        EventEntity Grab(long mamId, string cost, DateTimeOffset at) =>
            new() { OccurredAt = at, Kind = EventKind.Grabbed, MamId = mamId, TorrentId = mamId == 11 ? "hash-dusk" : null, GrabberName = "Follow: Ada Quill", Cost = cost };
        await OrganizerTestSupport.SeedEventAsync(fixture, Grab(11, "Ratio", now.AddHours(-2)));
        await OrganizerTestSupport.SeedEventAsync(fixture, Grab(12, "Ratio", now.AddDays(-3)));
        await OrganizerTestSupport.SeedEventAsync(fixture, Grab(13, "Ratio", now.AddDays(-40)));
        await OrganizerTestSupport.SeedEventAsync(fixture, Grab(14, "UseWedge", now.AddHours(-1)));
        var client = fixture.CreateClient();

        var all = await client.GetStringAsync("/events");
        var ratio = await client.GetStringAsync("/events?Cost=Ratio");
        var week = await client.GetStringAsync("/events?Cost=Ratio&Days=7");
        var day = await client.GetStringAsync("/events?Days=1");

        // The costs grabs have, by name; without a cost or the Grabbed type chosen, no sizes.
        Assert.Contains("<option value=\"Ratio\">Ratio</option>", all);
        Assert.Contains("<option value=\"UseWedge\">Wedge</option>", all);
        Assert.DoesNotContain("grab-total", all);
        // The ratio's grabs, each with its size, and what they took in all, on every page.
        Assert.Contains("<p id=\"grab-total\">3 grabs, 2.5 GiB in all (1 of unknown size).</p>", ratio);
        Assert.Contains("<td class=\"col-fit nowrap event-size\">2.0 GiB</td>", ratio);
        Assert.Contains("<td class=\"col-fit nowrap event-size\">512.0 MiB</td>", ratio);
        Assert.DoesNotContain("cost: Wedge", Table(ratio));
        // The last 7 days leave out the grab of 40 days ago.
        Assert.Contains("<p id=\"grab-total\">2 grabs, 2.5 GiB in all.</p>", week);
        Assert.Contains("<option value=\"7\" selected=\"selected\">Last 7 days</option>", week);
        Assert.Contains("Clear filters", week);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(Table(day), "<tr>"));
    }
}
