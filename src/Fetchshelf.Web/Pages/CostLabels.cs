using Fetchshelf.Core.AutoDownloader;

namespace Fetchshelf.Web.Pages;

/// <summary>What a torrent costs, stored as a <see cref="SelectedTorrentCost"/> name, as every page names it.</summary>
public static class CostLabels
{
    /// <summary>The label of a stored cost; a name that isn't one is shown as it is.</summary>
    public static string Of(string cost) =>
        Enum.TryParse<SelectedTorrentCost>(cost, out var known)
            ? known switch
            {
                SelectedTorrentCost.Vip => "VIP",
                SelectedTorrentCost.PersonalFreeleech => "Personal freeleech",
                SelectedTorrentCost.GlobalFreeleech => "Global freeleech",
                SelectedTorrentCost.UseWedge => "Wedge",
                SelectedTorrentCost.TryWedge => "Wedge if one is left",
                SelectedTorrentCost.Ratio => "Ratio",
                _ => cost,
            }
            : cost;
}
