using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Data;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Web.Pages.Lists;

/// <summary>
/// A list's book carried along to the Search page (<c>ForList</c> and <c>ForBook</c> in the query string), to be matched
/// by hand to one of the results: the banner names it, and results of a format it still misses get <b>This is the one</b>.
/// </summary>
public sealed record ListMatchTarget(string ListId, string ExternalId, string BookTitle, string ListName, bool AudioOpen, bool EbookOpen)
{
    /// <summary>"the audiobook", "the ebook" or "the audiobook or the ebook": what the book still misses.</summary>
    public string OpenFormats => (AudioOpen, EbookOpen) switch
    {
        (true, true) => "the audiobook or the ebook",
        (true, false) => "the audiobook",
        _ => "the ebook",
    };

    /// <summary>Whether a torrent of <paramref name="mediaType"/> can be matched to the book: of a format it still misses.</summary>
    public bool Takes(MediaType mediaType) => SideOf(mediaType) switch
    {
        FilterMainType.Audio => AudioOpen,
        FilterMainType.Ebook => EbookOpen,
        _ => false,
    };

    /// <summary>Whether a torrent of MAM's media type id can be matched to the book.</summary>
    public bool Takes(int mamMediaTypeId) => Enum.IsDefined((MediaType)mamMediaTypeId) && Takes((MediaType)mamMediaTypeId);

    /// <summary>
    /// The book, when it is on the list and a format of it can still be matched by hand (as the list's page offers
    /// <b>Match by hand</b>); null otherwise, and then the Search page shows nothing of it.
    /// </summary>
    public static async Task<ListMatchTarget?> LoadAsync(
        FetchshelfDbContext dbContext, string? listId, string? externalId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(listId) || string.IsNullOrEmpty(externalId))
        {
            return null;
        }

        var item = await dbContext.ListItems.AsNoTracking()
            .FirstOrDefaultAsync(i => i.ListId == listId && i.ExternalId == externalId, cancellationToken);
        if (item is not { RemovedAt: null })
        {
            return null;
        }

        var audioOpen = item.AllowAudio && await ListService.IsOpenToMatchAsync(dbContext, item.AudioStatus, item.AudioMamId, cancellationToken);
        var ebookOpen = item.AllowEbook && await ListService.IsOpenToMatchAsync(dbContext, item.EbookStatus, item.EbookMamId, cancellationToken);
        if (!audioOpen && !ebookOpen)
        {
            return null;
        }

        var listName = await dbContext.Lists.AsNoTracking().Where(l => l.Id == listId).Select(l => l.Name).FirstOrDefaultAsync(cancellationToken);
        return new ListMatchTarget(listId, externalId, item.BookTitle, listName ?? listId, audioOpen, ebookOpen);
    }

    /// <summary>The list side a media type is for, as a match by hand takes it; null for one no list looks for.</summary>
    private static FilterMainType? SideOf(MediaType mediaType) => mediaType switch
    {
        MediaType.Audiobook or MediaType.PeriodicalAudiobook => FilterMainType.Audio,
        MediaType.Ebook or MediaType.ComicBook or MediaType.Manga or MediaType.PeriodicalEbook => FilterMainType.Ebook,
        _ => null,
    };
}
