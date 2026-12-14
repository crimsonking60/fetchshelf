using Fetchshelf.Core.Metadata;

namespace Fetchshelf.Data.Configuration;

/// <summary>
/// The optional `[follow]` section: how the Follow job searches MAM for followed series and authors, and what it may
/// take. Which series and authors are followed is chosen in the web UI, not here. Absent (null on
/// <see cref="FetchshelfSettings.Follow"/>) means no Follow job and no follow buttons.
/// </summary>
public sealed class FollowSettings
{
    /// <summary>Minutes between runs; unset means the top-level `search_interval`, 0 means only from the Jobs page.</summary>
    public int? SearchInterval { get; set; }

    /// <summary>MAM searches one run makes at most: one per followed series or author.</summary>
    public int SearchesPerRun { get; set; } = DefaultSearchesPerRun;

    /// <summary>Hours before the same series or author is searched again.</summary>
    public int SearchAgainAfter { get; set; } = DefaultSearchAgainAfterHours;

    /// <summary>Restricted to <see cref="FilterMainType.Audio"/>/<see cref="FilterMainType.Ebook"/> (enforced by `ConfigLoader`).</summary>
    public FilterMainType? PreferFormat { get; set; }

    /// <summary>qBittorrent category for everything the job downloads, as an autograb's `category`. Overrides `[[tag]]` rules.</summary>
    public string? Category { get; set; }

    /// <summary>`client`: the `name` of the `[[qbittorrent]]` that receives everything the job downloads; unset means the first one.</summary>
    public string? Client { get; set; }

    /// <summary>`save_path`: the folder qBittorrent saves everything the job downloads in, as qBittorrent sees it; unset leaves it to qBittorrent.</summary>
    public string? SavePath { get; set; }

    public bool DryRun { get; set; }

    /// <summary>Overrides the top-level `unsat_buffer` for what this block selects, as an autograb's does.</summary>
    public int? UnsatBuffer { get; set; }

    /// <summary>Overrides the top-level `wedge_buffer` for what this block selects, as an autograb's does.</summary>
    public int? WedgeBuffer { get; set; }

    /// <summary>The most selections this block may have waiting to be downloaded; unset means no cap.</summary>
    public int? MaxActiveDownloads { get; set; }

    public List<GrabEntry> Grab { get; set; } = [];

    /// <summary>`audiobookshelf_series`: whether Audiobookshelf's series are followed, and in which mode new follows get.</summary>
    public FollowSyncMode AudiobookshelfSeries { get; set; } = FollowSyncMode.Off;

    /// <summary>`audiobookshelf_libraries`: the Audiobookshelf libraries whose series are read, by name; empty means every book library.</summary>
    public List<string> AudiobookshelfLibraries { get; set; } = [];

    /// <summary>`hardcover_authors`: whether the authors followed on Hardcover are followed, and in which mode new follows get.</summary>
    public FollowSyncMode HardcoverAuthors { get; set; } = FollowSyncMode.Off;

    /// <summary>`hardcover_series`: the same for the series followed on Hardcover.</summary>
    public FollowSyncMode HardcoverSeries { get; set; } = FollowSyncMode.Off;

    /// <summary>`[[follow.hardcover_name]]`: Hardcover names followed under another name on MAM, or not at all.</summary>
    public List<HardcoverNameEntry> HardcoverName { get; set; } = [];

    /// <summary>Whether either Hardcover setting is on, so the Follow job reads the follows from Hardcover.</summary>
    public bool FollowsFromHardcover => HardcoverAuthors != FollowSyncMode.Off || HardcoverSeries != FollowSyncMode.Off;

    public const int DefaultSearchesPerRun = 10;

    public const int DefaultSearchAgainAfterHours = 24;

    /// <summary>The longest wait between two searches of one series or author: 30 days.</summary>
    public const int MaxSearchAgainAfterHours = 720;
}

/// <summary>
/// `[follow] audiobookshelf_series`, `hardcover_authors` and `hardcover_series`: what the Follow job does with the series
/// in Audiobookshelf, or the authors and series followed on Hardcover.
/// </summary>
public enum FollowSyncMode
{
    /// <summary>They are not read.</summary>
    Off,

    /// <summary>Each one not followed yet is followed: what is found is listed on the Following page.</summary>
    Follow,

    /// <summary>Each one not followed yet is followed on Auto: what is found is selected.</summary>
    Auto,
}

/// <summary>
/// One `[[follow.hardcover_name]]` block: an author or series followed on Hardcover (exactly one of
/// <see cref="Author"/> and <see cref="Series"/>, as Hardcover names it) and the name to follow on MAM instead;
/// an empty <see cref="Mam"/> leaves it out.
/// </summary>
public sealed class HardcoverNameEntry
{
    public string? Author { get; set; }

    public string? Series { get; set; }

    public string? Mam { get; set; }
}
