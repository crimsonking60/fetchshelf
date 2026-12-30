using Fetchshelf.Data.Entities;
using Fetchshelf.Web.Pages.Following;

namespace Fetchshelf.Web.Pages;

/// <summary>Where a MAM torrent's buttons are, which decides where the answer to a press is shown.</summary>
public enum ResultActionsPlace
{
    /// <summary>A result's row on the Search page.</summary>
    Row,

    /// <summary>The details dialog over the Search page: it closes on the answer, which the page shows as for the row's own buttons.</summary>
    SearchDialog,

    /// <summary>The details dialog over another page, such as Duplicates: the answer is shown in the dialog.</summary>
    OtherDialog,

    /// <summary>The details' own page: a plain post, which goes on to the Search page or the follow's.</summary>
    Page,
}

/// <summary>
/// The Import, Download, Wedge download and Dismiss buttons of a MAM torrent, by the same rules in a result's row and in
/// its details (<c>_ResultActionsPartial</c>).
/// </summary>
/// <param name="Result">The torrent, with where it stands in Fetchshelf and qBittorrent.</param>
public sealed record ResultActionsViewModel(SearchResultViewModel Result, ResultActionsPlace Place)
{
    /// <summary>The follow's find the details were opened from, whose own download and dismissal the buttons then are.</summary>
    public FollowFindEntity? Find { get; init; }

    /// <summary>Where a find's buttons come back to.</summary>
    public string? ReturnUrl { get; init; }

    /// <summary>The search to come back to, for the dialog, whose own address doesn't have it; null for the request's.</summary>
    public IReadOnlyList<KeyValuePair<string, string>>? SearchState { get; init; }

    /// <summary>qBittorrent has it already: downloading again makes no sense, recording it does.</summary>
    public bool OffersImport => Result.InQBittorrent == true && Result.Status is MamResultStatus.None or MamResultStatus.Selected;

    /// <summary>A find already selected, had or dismissed isn't offered for download, as in its row.</summary>
    private bool MayDownload => Result.InQBittorrent != true && (Find is null || FindListViewModel.IsWaiting(Find));

    /// <summary>Why it can't be downloaded, shown in place of the buttons: selecting it would fail on its formats.</summary>
    public string? CannotDownloadReason => MayDownload ? Result.CannotDownloadReason : null;

    public bool OffersDownload => MayDownload && Result.CannotDownloadReason is null;

    public bool OffersDismiss => Find is not null && FindListViewModel.IsWaiting(Find);

    public bool OffersUndoDismiss => Find is { Status: FollowFindStatus.Dismissed };

    public bool OffersAnything => OffersImport || OffersDownload || CannotDownloadReason is not null || OffersDismiss || OffersUndoDismiss;
}
