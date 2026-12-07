using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>
/// A list's books as its page changes them, one format at a time: a found (or too dear) torrent downloaded by hand, a
/// found one dismissed, or a dismissed one put back. Mostly for followed lists (`mode = "follow"`), whose runs find but
/// don't select; a wanted torrent of any list can be downloaded the same way, a wedge spent on it by hand.
/// </summary>
public sealed class ListService(
    FetchshelfDbContext dbContext, MamClient mamClient, MamAccessGate accessGate, SelectionRunner selectionRunner, ListCatalog listCatalog,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>
    /// Selects the torrent found for one format of a book, as a find's Download does: MAM is asked for it again, so the
    /// cost is today's, and it goes through the usual selection rules with the list's category, client, save path and
    /// job name (so its own buffers apply). Selected, the format is *selected*, and under `prefer_format` the other one,
    /// still unresolved, is no longer wanted; already in the library, it is *in the library*; else it stays as it was.
    /// </summary>
    /// <param name="listId">The list, by its id.</param>
    /// <param name="externalId">The book, by its id at the list's source.</param>
    /// <param name="side">The format: <see cref="FilterMainType.Audio"/> or <see cref="FilterMainType.Ebook"/>.</param>
    /// <param name="wedge">Whether to spend a freeleech wedge on it, as <b>Wedge download</b> does.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <param name="waitForMam">
    /// Whether to wait for MAM however long another job holds it, as a bulk action in the background does; a page's button
    /// waits <see cref="MamAccessGate.PageWait"/> and then says MAM is busy.
    /// </param>
    public async Task<FindDownloadResult> DownloadAsync(
        string listId, string externalId, FilterMainType side, bool wedge, CancellationToken cancellationToken = default, bool waitForMam = false)
    {
        var item = await dbContext.ListItems.FirstOrDefaultAsync(i => i.ListId == listId && i.ExternalId == externalId, cancellationToken);
        if (item is null)
        {
            return new FindDownloadResult(null, null, "That book is no longer listed.");
        }

        var (status, mamId) = SideOf(item, side);
        if (!ListItemSideStatus.CanDownload(status) || mamId is not { } id)
        {
            return new FindDownloadResult(null, null, $"There is no {Format(side)} to download for it.");
        }

        // Lists set on the Lists page too, under the id they are stored with.
        if (listCatalog.Lists.FirstOrDefault(l => l.ListId == listId) is not { } list)
        {
            return new FindDownloadResult(null, null, "The list is no longer configured.");
        }

        using var gate = waitForMam
            ? await accessGate.AcquireAsync("Lists page bulk download", cancellationToken)
            : await accessGate.TryAcquireAsync("Lists page", MamAccessGate.PageWait, cancellationToken);
        if (gate is null)
        {
            return new FindDownloadResult(null, null, $"MAM is busy with {accessGate.Owner ?? "another job"}; try again in a moment.");
        }

        var lookup = await mamClient.SearchAsync(new MamSearchQuery { Id = id, ReturnDownloadLink = true }, cancellationToken);
        if (lookup.Data.FirstOrDefault() is not { } record)
        {
            return new FindDownloadResult(null, null, $"MAM returned no torrent with id {id}.");
        }

        var metadata = MamTorrentMapper.Map(record);
        var outcome = await selectionRunner.ProcessCandidateAsync(
            record, metadata, [], wedge ? ConfiguredCost.Wedge : ConfiguredCost.Ratio, placement: list.Placement,
            grabberName: list.JobName, cancellationToken: cancellationToken);
        var newStatus = outcome switch
        {
            SelectionOutcome.Selected or SelectionOutcome.SelectedAsUpgrade or SelectionOutcome.DuplicateOfSelected or SelectionOutcome.RefreshedSelected => ListItemSideStatus.Selected,
            SelectionOutcome.DuplicateOfLibrary or SelectionOutcome.RefreshedLibrary => ListItemSideStatus.Existing,
            _ => null,
        };
        if (newStatus is not null)
        {
            SetSide(item, side, newStatus);
            if (ListItemSideStatus.IsHadInPreferredFormat(item.PreferFormat, side.ToString(), newStatus))
            {
                (item.MarkedDoneAt, item.MissingSince) = (item.MarkedDoneAt ?? _time.GetUtcNow(), null);
            }

            // With the preferred format on its way, the other one is never wanted, as a run decides it.
            var other = side == FilterMainType.Audio ? FilterMainType.Ebook : FilterMainType.Audio;
            if (list.PreferFormat == side && !ListItemSideStatus.IsResolved(SideOf(item, other).Status) && IsAllowed(item, other))
            {
                SetSide(item, other, ListItemSideStatus.NotWanted);
            }

            await dbContext.SaveChangesAsync(CancellationToken.None);
        }

        return new FindDownloadResult(outcome, metadata, null);
    }

    /// <summary>Puts a found format aside: the list's runs no longer search for it. False when it wasn't found.</summary>
    public async Task<bool> DismissAsync(string listId, string externalId, FilterMainType side, CancellationToken cancellationToken = default)
    {
        var item = await dbContext.ListItems.FirstOrDefaultAsync(i => i.ListId == listId && i.ExternalId == externalId, cancellationToken);
        if (item is null || SideOf(item, side).Status != ListItemSideStatus.Found)
        {
            return false;
        }

        SetSide(item, side, ListItemSideStatus.Dismissed);
        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Puts a dismissed format back: found again when its torrent is known, else not looked for yet, so the list's next run
    /// searches for it. False when it wasn't dismissed.
    /// </summary>
    public async Task<bool> UndoDismissAsync(string listId, string externalId, FilterMainType side, CancellationToken cancellationToken = default)
    {
        var item = await dbContext.ListItems.FirstOrDefaultAsync(i => i.ListId == listId && i.ExternalId == externalId, cancellationToken);
        if (item is null || SideOf(item, side).Status != ListItemSideStatus.Dismissed)
        {
            return false;
        }

        if (SideOf(item, side).MamId is not null)
        {
            SetSide(item, side, ListItemSideStatus.Found);
        }
        else
        {
            SetSide(item, side, null);
            (item.LastSearchedAt, item.MissingSince) = (null, null);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static (string? Status, long? MamId) SideOf(ListItemEntity item, FilterMainType side) =>
        side == FilterMainType.Audio ? (item.AudioStatus, item.AudioMamId) : (item.EbookStatus, item.EbookMamId);

    private static bool IsAllowed(ListItemEntity item, FilterMainType side) => side == FilterMainType.Audio ? item.AllowAudio : item.AllowEbook;

    private void SetSide(ListItemEntity item, FilterMainType side, string? status)
    {
        var now = _time.GetUtcNow();
        if (side == FilterMainType.Audio)
        {
            (item.AudioStatus, item.AudioAt) = (status, now);
        }
        else
        {
            (item.EbookStatus, item.EbookAt) = (status, now);
        }
    }

    private static string Format(FilterMainType side) => side == FilterMainType.Audio ? "audiobook" : "ebook";
}
