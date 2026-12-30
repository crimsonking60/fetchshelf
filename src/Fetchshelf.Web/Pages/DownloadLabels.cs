using Fetchshelf.Data.Configuration;

namespace Fetchshelf.Web.Pages;

/// <summary>
/// The buttons that pick a torrent for download, on the Search, Following and Lists pages: <b>Download</b>, or
/// <b>Select</b> with <c>download_after_selection = false</c>, as the torrent then only goes into the queue.
/// </summary>
public static class DownloadLabels
{
    public static string Plain(FetchshelfSettings settings) => settings.DownloadAfterSelection ? "Download" : "Select";

    /// <summary>With a no-break space, so the button stays on one line.</summary>
    public static string Wedge(FetchshelfSettings settings) => settings.DownloadAfterSelection ? "Wedge\u00a0download" : "Wedge\u00a0select";
}
