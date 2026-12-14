using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Entities;

namespace Fetchshelf.Data.AutoDownloader.Tests;

/// <summary>The queries over selections that the Download job, the runners and the Account page share.</summary>
public sealed class SelectionQueueTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fetchshelf-selection-queue-tests-").FullName;

    private string DbPath => Path.Combine(_root, "test.db");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static SelectedTorrentEntity Selection(
        long mamId, SelectedTorrentCost cost, long sizeBytes = 100, bool started = true, bool withWedge = false, bool removed = false,
        string? grabberName = "grabber", double position = 0, bool paused = false, DateTimeOffset? createdAt = null) => new()
        {
            Position = position,
            PausedAt = paused ? DateTimeOffset.UtcNow : null,
            MamId = mamId,
            DownloadLink = $"dl{mamId}",
            CostDecision = cost.ToString(),
            MetadataJson = TorrentMetadataSerializer.Serialize(MamTorrentMapper.Map(SelectionTestSupport.BuildRecord(mamId: mamId, title: $"Book {mamId}", authorName: "Someone")) with { TotalSizeBytes = sizeBytes }),
            NormalizedTitleKey = $"book {mamId}",
            GrabberName = grabberName,
            CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
            StartedAt = started ? DateTimeOffset.UtcNow : null,
            StartedWithWedge = withWedge,
            RemovedAt = removed ? DateTimeOffset.UtcNow : null,
        };

    [Fact]
    public async Task InFlightBytes_CountsOnlyWhatDownloadsOnRatio()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.AddRange(
            Selection(1, SelectedTorrentCost.Ratio, 100),
            Selection(2, SelectedTorrentCost.TryWedge, 800),
            Selection(3, SelectedTorrentCost.UseWedge, 200, withWedge: true),
            Selection(4, SelectedTorrentCost.TryWedge, 400, withWedge: true),
            Selection(5, SelectedTorrentCost.GlobalFreeleech, 1_600),
            Selection(6, SelectedTorrentCost.Ratio, 3_200, removed: true),
            Selection(7, SelectedTorrentCost.Ratio, 6_400, started: false),
            // Started before StartedWithWedge was kept, so marked false: a wedge cost never downloads on ratio anyway.
            Selection(8, SelectedTorrentCost.UseWedge, 12_800));
        await context.SaveChangesAsync();

        Assert.Equal(900, await SelectionQueue.InFlightBytesAsync(context));
    }

    [Fact]
    public async Task ActiveForGrabber_CountsWaitingSelections_ByNameOrPrefix()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.AddRange(
            Selection(1, SelectedTorrentCost.Ratio, started: false, grabberName: "Want to Read"),
            Selection(2, SelectedTorrentCost.Ratio, started: false, grabberName: "Want to Read"),
            Selection(3, SelectedTorrentCost.Ratio, started: true, grabberName: "Want to Read"),
            Selection(4, SelectedTorrentCost.Ratio, started: false, removed: true, grabberName: "Want to Read"),
            Selection(5, SelectedTorrentCost.Ratio, started: false, grabberName: "Follow: Discworld"),
            Selection(6, SelectedTorrentCost.Ratio, started: false, grabberName: "Follow: The Expanse"),
            Selection(7, SelectedTorrentCost.Ratio, started: false, grabberName: null));
        await context.SaveChangesAsync();

        Assert.Equal(2, await SelectionQueue.ActiveForGrabberAsync(context, "Want to Read"));
        Assert.Equal(2, await SelectionQueue.ActiveForGrabberAsync(context, FollowRunner.GrabberPrefix, isPrefix: true));
        Assert.Equal(0, await SelectionQueue.ActiveForGrabberAsync(context, "Follow: "));
        Assert.Equal(0, await SelectionQueue.ActiveForGrabberAsync(context, "Upgrade"));
    }

    [Fact]
    public async Task Pending_FollowsThePositions_ThenTheAge_AndLeavesPausedOnesOut()
    {
        var old = DateTimeOffset.UtcNow.AddDays(-1);
        using var context = SelectionTestSupport.CreateContext(DbPath);
        context.SelectedTorrents.AddRange(
            Selection(1, SelectedTorrentCost.Ratio, started: false, position: 3, createdAt: old),
            Selection(2, SelectedTorrentCost.Ratio, started: false, position: 1),
            Selection(3, SelectedTorrentCost.Ratio, started: false, position: 2),
            Selection(4, SelectedTorrentCost.Ratio, started: false, position: 2, createdAt: old),
            Selection(5, SelectedTorrentCost.Ratio, started: false, position: 0, paused: true),
            Selection(6, SelectedTorrentCost.Ratio, started: true, position: 0));
        await context.SaveChangesAsync();

        var pending = await SelectionQueue.PendingAsync(context);
        var waiting = await SelectionQueue.WaitingAsync(context);

        Assert.Equal([2, 4, 3, 1], pending.Select(s => s.MamId));
        Assert.Equal([5, 2, 4, 3, 1], waiting.Select(s => s.MamId));
        Assert.Equal(1, await SelectionQueue.PausedCountAsync(context));
    }

    [Fact]
    public async Task NewPosition_IsAboveTheWaiting_ByHand_AndBelowThem_ForAJob()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        Assert.Equal(1, await SelectionQueue.NewPositionAsync(context, atTop: true));

        context.SelectedTorrents.AddRange(
            Selection(1, SelectedTorrentCost.Ratio, started: false, position: 2),
            Selection(2, SelectedTorrentCost.Ratio, started: false, position: 5, paused: true),
            Selection(3, SelectedTorrentCost.Ratio, started: true, position: -10),
            Selection(4, SelectedTorrentCost.Ratio, started: false, position: 50, removed: true));
        await context.SaveChangesAsync();

        Assert.Equal(1, await SelectionQueue.NewPositionAsync(context, atTop: true));
        Assert.Equal(6, await SelectionQueue.NewPositionAsync(context, atTop: false));
    }

    [Fact]
    public async Task Move_RenumbersTheWaiting_InTheirNewOrder_PausedOnesToo()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var (a, b, c) = (
            Selection(1, SelectedTorrentCost.Ratio, started: false, position: 1),
            Selection(2, SelectedTorrentCost.Ratio, started: false, position: 1, paused: true),
            Selection(3, SelectedTorrentCost.Ratio, started: false, position: 7));
        var started = Selection(4, SelectedTorrentCost.Ratio, started: true, position: 4);
        context.SelectedTorrents.AddRange(a, b, c, started);
        await context.SaveChangesAsync();

        await SelectionQueue.MoveAsync(context, [c.Id, started.Id], QueueMove.Top);

        Assert.Equal([3, 1, 2], (await SelectionQueue.WaitingAsync(context)).Select(s => s.MamId));
        Assert.Equal([1d, 2d, 3d], (await SelectionQueue.WaitingAsync(context)).Select(s => s.Position));
        Assert.Equal(4, started.Position);
    }

    [Fact]
    public async Task SetPaused_PausesAndResumesWaitingOnes_AndLeavesStartedOnes()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var waiting = Selection(1, SelectedTorrentCost.Ratio, started: false);
        var started = Selection(2, SelectedTorrentCost.Ratio, started: true);
        context.SelectedTorrents.AddRange(waiting, started);
        await context.SaveChangesAsync();
        var at = DateTimeOffset.UtcNow;

        Assert.Equal(1, await SelectionQueue.SetPausedAsync(context, [waiting.Id, started.Id], paused: true, at));
        Assert.Equal(at, waiting.PausedAt);
        Assert.Null(started.PausedAt);
        Assert.True(await SelectionQueue.IsPausedAsync(context, 1));
        Assert.Empty(await SelectionQueue.PendingAsync(context));
        // Still waiting for its block's max_active_downloads: pausing doesn't make room for more of the same block.
        Assert.Equal(1, await SelectionQueue.ActiveForGrabberAsync(context, "grabber"));

        Assert.Equal(1, await SelectionQueue.SetPausedAsync(context, [waiting.Id], paused: false, at));
        Assert.Null(waiting.PausedAt);
        Assert.False(await SelectionQueue.IsPausedAsync(context, 1));
    }

    [Fact]
    public async Task MovingOrResuming_ForgetsWhatTheLastDownloadRunFound()
    {
        using var context = SelectionTestSupport.CreateContext(DbPath);
        var (moved, resumed, other) = (
            Selection(1, SelectedTorrentCost.Ratio, started: false, position: 2),
            Selection(2, SelectedTorrentCost.Ratio, started: false, position: 3, paused: true),
            Selection(3, SelectedTorrentCost.Ratio, started: false, position: 1));
        foreach (var selection in new[] { moved, resumed, other })
        {
            (selection.LastOutcome, selection.LastOutcomeAt) = ("NoLongerFree", DateTimeOffset.UtcNow);
        }

        context.SelectedTorrents.AddRange(moved, resumed, other);
        await context.SaveChangesAsync();

        await SelectionQueue.MoveAsync(context, [moved.Id], QueueMove.Top);
        await SelectionQueue.SetPausedAsync(context, [resumed.Id], paused: false, DateTimeOffset.UtcNow);

        Assert.Equal((null, null), (moved.LastOutcome, moved.LastOutcomeAt));
        Assert.Null(resumed.LastOutcome);
        Assert.Equal("NoLongerFree", other.LastOutcome);
    }
}
