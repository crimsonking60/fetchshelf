using System.Text.Json;
using System.Text.RegularExpressions;
using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>A MAM torrent to match a list's book to by hand, or why it can't be.</summary>
/// <param name="Record">The torrent as MAM gave it; null when it couldn't be looked up.</param>
/// <param name="Metadata">The torrent's details, mapped.</param>
/// <param name="Side">The book's format the torrent is for: its own format.</param>
/// <param name="Status">What the format becomes: found, or already selected or in the library.</param>
/// <param name="Problem">Why the torrent can't be the book's match; null when it can.</param>
/// <param name="Note">
/// A warning that doesn't stop the match: the torrent's title or authors are far from the book's, as a run would have
/// turned it down.
/// </param>
public sealed record HandMatchResult(
    MamTorrentRecord? Record, TorrentMetadata? Metadata, FilterMainType? Side, string? Status, string? Problem, string? Note = null)
{
    internal static HandMatchResult Refused(string problem) => new(null, null, null, null, problem);
}

/// <summary>
/// A list's books as its page changes them, one format at a time: a found (or too dear) torrent downloaded by hand, a
/// found one dismissed, a dismissed one put back, or a format matched to a MAM torrent by hand. Mostly for followed lists (`mode = "follow"`), whose runs find but
/// don't select; a wanted torrent of any list can be downloaded the same way, a wedge spent on it by hand.
/// </summary>
public sealed partial class ListService(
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
            grabberName: list.JobName, byHand: true, cancellationToken: cancellationToken);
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

    /// <summary>
    /// The torrent a match by hand would set, for the page to show before anything is saved: MAM is asked for it by id
    /// (a search, as the search result page does), and nothing is written.
    /// </summary>
    public async Task<HandMatchResult> PreviewMatchAsync(string listId, string externalId, long mamId, CancellationToken cancellationToken = default) =>
        (await LookUpMatchAsync(listId, externalId, mamId, cancellationToken)).Result;

    /// <summary>
    /// Matches the book to a MAM torrent by hand, for the torrent's own format: that format becomes *found* with the
    /// torrent (or *selected* or *in the library* when it already is), and is marked as matched by hand, so the list's
    /// runs neither search for it nor replace or select it. The title and author check a run makes is skipped; the
    /// download, by hand, goes through the usual selection rules.
    /// </summary>
    public async Task<HandMatchResult> MatchByHandAsync(string listId, string externalId, long mamId, CancellationToken cancellationToken = default)
    {
        var (item, list, result) = await LookUpMatchAsync(listId, externalId, mamId, cancellationToken);
        if (result.Problem is not null || item is null || list is null || result is not { Side: { } side, Status: { } status, Record: { } record })
        {
            return result;
        }

        var now = _time.GetUtcNow();
        // The torrent it replaces, if that was still waiting to be downloaded, leaves the queue; the new one waits for a
        // Download, as any match by hand does.
        if (SideOf(item, side) is { Status: ListItemSideStatus.Selected, MamId: { } replaced } && replaced != mamId)
        {
            foreach (var waiting in await dbContext.SelectedTorrents
                .Where(s => s.MamId == replaced && s.RemovedAt == null && s.StartedAt == null).ToListAsync(cancellationToken))
            {
                waiting.RemovedAt = now;
            }
        }

        var size = MamSizeParser.ParseOrNull(record.SizeRaw);
        if (side == FilterMainType.Audio)
        {
            (item.AudioStatus, item.AudioMamId, item.AudioSizeBytes, item.AudioAt, item.AudioMatchedByHandAt) = (status, mamId, size, now, now);
        }
        else
        {
            (item.EbookStatus, item.EbookMamId, item.EbookSizeBytes, item.EbookAt, item.EbookMatchedByHandAt) = (status, mamId, size, now, now);
        }

        item.MissingSince = null;
        if (ListItemSideStatus.IsHadInPreferredFormat(item.PreferFormat, side.ToString(), status))
        {
            item.MarkedDoneAt ??= now;
        }

        // With the preferred format had, the other one is never wanted, as a run decides it; a find of it is left to look at.
        var other = side == FilterMainType.Audio ? FilterMainType.Ebook : FilterMainType.Audio;
        var otherStatus = SideOf(item, other).Status;
        if (list.PreferFormat == side && IsAllowed(item, other) && !ListItemSideStatus.IsResolved(otherStatus)
            && otherStatus != ListItemSideStatus.Found && MatchedByHand(item, other) is null)
        {
            SetSide(item, other, ListItemSideStatus.NotWanted);
        }

        await dbContext.SaveChangesAsync(CancellationToken.None);
        return result;
    }

    /// <summary>
    /// Undoes a match by hand: the format is not looked for yet again, without its torrent, and the list's next run
    /// searches for it. Under `prefer_format`, a book done for the preferred format matched by hand is no longer done, and
    /// the other format is wanted again. False when the format wasn't matched by hand, or is already selected.
    /// </summary>
    public async Task<bool> ClearMatchAsync(string listId, string externalId, FilterMainType side, CancellationToken cancellationToken = default)
    {
        var item = await dbContext.ListItems.FirstOrDefaultAsync(i => i.ListId == listId && i.ExternalId == externalId, cancellationToken);
        if (item is null || MatchedByHand(item, side) is null || SideOf(item, side).Status == ListItemSideStatus.Selected)
        {
            return false;
        }

        var now = _time.GetUtcNow();
        if (side == FilterMainType.Audio)
        {
            (item.AudioStatus, item.AudioMamId, item.AudioSizeBytes, item.AudioAt, item.AudioMatchedByHandAt) = (null, null, null, now, null);
        }
        else
        {
            (item.EbookStatus, item.EbookMamId, item.EbookSizeBytes, item.EbookAt, item.EbookMatchedByHandAt) = (null, null, null, now, null);
        }

        (item.LastSearchedAt, item.MissingSince) = (null, null);
        if (item.PreferFormat == side.ToString())
        {
            item.MarkedDoneAt = null;
            var other = side == FilterMainType.Audio ? FilterMainType.Ebook : FilterMainType.Audio;
            if (SideOf(item, other).Status == ListItemSideStatus.NotWanted)
            {
                SetSide(item, other, null);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// The MAM id in what was entered: the id itself, or a MAM torrent link (<c>…/t/123456</c>), with or without the
    /// rest of the address; null when there is none.
    /// </summary>
    public static long? ParseMamId(string? text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (long.TryParse(trimmed, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0)
        {
            return id;
        }

        return TorrentLinkPattern().Match(trimmed) is { Success: true } match
            && long.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var linked) && linked > 0
            ? linked
            : null;
    }

    [GeneratedRegex(@"/t/(\d+)(?:[/?#]|$)")]
    private static partial Regex TorrentLinkPattern();

    /// <summary>
    /// The book, its list and the torrent, checked for a match by hand: the book is still listed, the list configured, the
    /// torrent on MAM, of a format the list takes for the book, and that format open to a match.
    /// </summary>
    private async Task<(ListItemEntity? Item, ListDefinition? List, HandMatchResult Result)> LookUpMatchAsync(
        string listId, string externalId, long mamId, CancellationToken cancellationToken)
    {
        var item = await dbContext.ListItems.FirstOrDefaultAsync(i => i.ListId == listId && i.ExternalId == externalId, cancellationToken);
        if (item is null || item.RemovedAt is not null)
        {
            return (null, null, HandMatchResult.Refused("That book is no longer listed."));
        }

        if (listCatalog.Lists.FirstOrDefault(l => l.ListId == listId) is not { } list)
        {
            return (null, null, HandMatchResult.Refused("The list is no longer configured."));
        }

        MamTorrentRecord? record;
        using (var gate = await accessGate.TryAcquireAsync("Lists page", MamAccessGate.PageWait, cancellationToken))
        {
            if (gate is null)
            {
                return (null, null, HandMatchResult.Refused($"MAM is busy with {accessGate.Owner ?? "another job"}; try again in a moment."));
            }

            record = (await mamClient.SearchAsync(new MamSearchQuery { Id = mamId }, cancellationToken)).Data.FirstOrDefault();
        }

        if (record is null)
        {
            return (null, null, HandMatchResult.Refused($"MAM returned no torrent with id {mamId}."));
        }

        var metadata = MamTorrentMapper.Map(record);
        var side = FilterMainTypeMapper.FromMediaType(metadata.MediaType);
        var format = Format(side);
        if (!IsAllowed(item, side))
        {
            return (null, null, new HandMatchResult(record, metadata, side, null, $"It is an {format}, which the list doesn't take for this book: none of its grab blocks looks for {format}s."));
        }

        var (current, currentMamId) = SideOf(item, side);
        // A selection still waiting in the queue can be swapped for another torrent: matching takes it off the queue.
        var swapsWaiting = current == ListItemSideStatus.Selected && currentMamId is { } waitingId && waitingId != mamId
            && await IsWaitingAsync(dbContext, waitingId, cancellationToken);
        if (!ListItemSideStatus.CanMatchByHand(current) && !swapsWaiting)
        {
            var why = current switch
            {
                ListItemSideStatus.Selected when currentMamId == mamId => "already selected as this torrent",
                ListItemSideStatus.Selected => "already downloading, or downloaded",
                ListItemSideStatus.Existing => "already in the library",
                ListItemSideStatus.NotWanted => "not wanted, as the list prefers the other format",
                _ => "not open to a match",
            };
            return (null, null, new HandMatchResult(record, metadata, side, null, $"It is an {format}, and the book's {format} is {why}."));
        }

        var authors = JsonSerializer.Deserialize<List<string>>(item.AuthorsJson) ?? [];
        var note = ListLibraryMatcher.FindMatch(item.BookTitle, authors, side, [new ListCandidate<MamTorrentRecord> { Metadata = metadata, Payload = record }]) is null
            ? "Its title or authors are far from the book's, so a run wouldn't take it: check that it is the same book."
            : null;
        var status = await dbContext.Torrents.AnyAsync(t => t.MamId == mamId, cancellationToken)
            ? ListItemSideStatus.Existing
            : await dbContext.SelectedTorrents.AnyAsync(t => t.MamId == mamId && t.RemovedAt == null, cancellationToken)
            ? ListItemSideStatus.Selected
            : await ListLibraryLookup.FindAsync(dbContext, item, authors, side, cancellationToken) is not null
            ? ListItemSideStatus.Existing
            : ListItemSideStatus.Found;
        return (item, list, new HandMatchResult(record, metadata, side, status, null, note));
    }

    /// <summary>
    /// Whether a format with this status and torrent can be matched by hand: not looked for yet, not found, found, too
    /// dear or dismissed, or selected while its torrent still waits in the queue (the match takes it off).
    /// </summary>
    public static async Task<bool> IsOpenToMatchAsync(FetchshelfDbContext dbContext, string? status, long? mamId, CancellationToken cancellationToken = default) =>
        ListItemSideStatus.CanMatchByHand(status)
        || (status == ListItemSideStatus.Selected && mamId is { } id && await IsWaitingAsync(dbContext, id, cancellationToken));

    /// <summary>Whether the torrent's selection waits in the queue, not started: one a match by hand may still replace.</summary>
    public static Task<bool> IsWaitingAsync(FetchshelfDbContext dbContext, long mamId, CancellationToken cancellationToken = default) =>
        dbContext.SelectedTorrents.AnyAsync(s => s.MamId == mamId && s.RemovedAt == null && s.StartedAt == null, cancellationToken);

    private static DateTimeOffset? MatchedByHand(ListItemEntity item, FilterMainType side) =>
        side == FilterMainType.Audio ? item.AudioMatchedByHandAt : item.EbookMatchedByHandAt;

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
