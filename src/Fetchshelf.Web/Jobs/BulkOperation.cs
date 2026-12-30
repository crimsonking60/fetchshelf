using Fetchshelf.Data.Organizer;

namespace Fetchshelf.Web.Jobs;

/// <summary>
/// What a bulk action does to each item selected: the torrents of the Torrents page, or, for
/// <see cref="DeleteFindings"/> and <see cref="RelinkFindings"/>, the findings of the Library check page. A torrent's
/// own page queues <see cref="RefreshAndRelink"/>, and a follow's page and the To look at page the four finds' actions.
/// </summary>
public enum BulkAction
{
    Relink,
    Unlink,
    Refresh,
    Clean,
    SetCategory,

    /// <summary>
    /// The Torrents page's <b>Split collections</b>: each collection's own choice set to one of <see cref="SplitChoices"/>
    /// (carried as <see cref="BulkOperation.Category"/>), then relinked.
    /// </summary>
    SetSplitChoice,

    /// <summary>The Library check's Delete selected: unknown folders and files deleted, missing books' records forgotten.</summary>
    DeleteFindings,

    /// <summary>The Library check's Relink selected, for books whose folder or files are gone.</summary>
    RelinkFindings,

    /// <summary><b>Refresh and relink</b> on a torrent's own page.</summary>
    RefreshAndRelink,

    /// <summary>The ticked finds of a follow's page or the To look at page, selected as each one's <b>Download</b> does.</summary>
    DownloadFinds,

    /// <summary>The same, as each one's <b>Wedge download</b> does.</summary>
    WedgeDownloadFinds,

    /// <summary>The ticked finds dismissed.</summary>
    DismissFinds,

    /// <summary>The ticked dismissed finds put back to be looked at.</summary>
    UndoDismissFinds,

    /// <summary>
    /// The ticked books' formats of a list's page, selected as each one's <b>Download</b> does. An item id is
    /// <see cref="ListItemsBulkRunner.ItemId"/>: the format and the book's id at the list's source.
    /// </summary>
    DownloadListItems,

    /// <summary>The same, as each one's <b>Wedge download</b> does.</summary>
    WedgeDownloadListItems,

    /// <summary>The ticked formats dismissed.</summary>
    DismissListItems,

    /// <summary>The ticked dismissed formats put back.</summary>
    UndoDismissListItems,
}

/// <summary>The page that queued a bulk operation, which shows its progress and how it went.</summary>
public enum BulkOperationPage
{
    Torrents,
    LibraryCheck,

    /// <summary>A torrent's own page, for the torrent the operation is about.</summary>
    Torrent,

    /// <summary>A follow's page or the To look at page, for the finds ticked there (<see cref="BulkOperation.Origin"/>).</summary>
    Finds,

    /// <summary>A list's page, for the books' formats ticked there (the list's id as <see cref="BulkOperation.Origin"/>).</summary>
    ListItems,
}

/// <summary>Where a bulk operation is: waiting behind another, running, or ended one of three ways.</summary>
public enum BulkOperationState
{
    Waiting,
    Running,
    Finished,
    Cancelled,
    Interrupted,
}

/// <summary>
/// One bulk action on the torrents selected on the Torrents page, or the findings selected on the Library check page, run
/// in the background by <see cref="BulkOperationWorker"/>, one operation at a time. Kept in memory only: a restart forgets
/// it, and each item's own result is recorded where it always is (events, the Errors page, the Library check's findings).
/// </summary>
public sealed class BulkOperation
{
    private readonly Lock _lock = new();
    private int _handled;
    private string? _current;
    private PlacementProgress? _placed;
    private bool _handling;

    public BulkOperation(int id, BulkAction action, IReadOnlyList<string> itemIds, string? category, DateTimeOffset createdAt, string? origin = null)
    {
        Id = id;
        Action = action;
        ItemIds = itemIds;
        Category = category;
        CreatedAt = createdAt;
        Origin = origin;
    }

    public int Id { get; }

    public BulkAction Action { get; }

    public IReadOnlyList<string> ItemIds { get; }

    /// <summary>
    /// The category <see cref="BulkAction.SetCategory"/> sets, or the choice <see cref="BulkAction.SetSplitChoice"/> sets
    /// (one of <see cref="SplitChoices"/>); null for the other actions.
    /// </summary>
    public string? Category { get; }

    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// For the finds' actions, the page that queued it, which alone shows it: the follow's id for a follow's page, null for
    /// the To look at page. Null for the other actions.
    /// </summary>
    public string? Origin { get; }

    public BulkOperationState State { get; private set; } = BulkOperationState.Waiting;

    /// <summary>What it did, once it has ended: the summary the page shows.</summary>
    public string? Summary { get; private set; }

    /// <summary>Each torrent that was refused or failed, with why: "Title: why".</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>Whether some torrent was refused or failed, so the summary is shown as a problem.</summary>
    public bool HadProblems => Problems.Count > 0;

    /// <summary>Hidden by <b>Dismiss</b>; an ended operation shows until then.</summary>
    public bool Dismissed { get; private set; }

    /// <summary>Cancelled by <b>Cancel</b>: the operation stops after the torrent it is on.</summary>
    public CancellationTokenSource Cancellation { get; } = new();

    /// <summary>
    /// Whether <b>Cancel</b> is offered: while it waits, or while torrents are left after the one being handled. An
    /// operation of one torrent being handled is handled completely, so there is nothing left to cancel.
    /// </summary>
    public bool CanCancel
    {
        get
        {
            lock (_lock)
            {
                return State == BulkOperationState.Waiting || (State == BulkOperationState.Running && (ItemIds.Count > 1 || !_handling));
            }
        }
    }

    public bool HasEnded => State is BulkOperationState.Finished or BulkOperationState.Cancelled or BulkOperationState.Interrupted;

    /// <summary>For the torrent being relinked: how many of its books, or of its files, are placed, of how many.</summary>
    public PlacementProgress? Placed
    {
        get
        {
            lock (_lock)
            {
                return _placed;
            }
        }
    }

    /// <summary>How many torrents have been handled so far, and the title of the one being handled now.</summary>
    public (int Handled, string? Current) Progress
    {
        get
        {
            lock (_lock)
            {
                return (_handled, _current);
            }
        }
    }

    /// <summary>Marks it running, unless it was cancelled while it waited. False then: it is not to run.</summary>
    public bool TryStart()
    {
        lock (_lock)
        {
            if (State != BulkOperationState.Waiting)
            {
                return false;
            }

            State = BulkOperationState.Running;
            return true;
        }
    }

    /// <summary>Ends it as cancelled if it is still waiting. False when it has started or ended already.</summary>
    public bool TryCancelWhileWaiting()
    {
        lock (_lock)
        {
            if (State != BulkOperationState.Waiting)
            {
                return false;
            }

            (State, Summary) = (BulkOperationState.Cancelled, $"{Describe()}: cancelled before it started.");
            return true;
        }
    }

    public void Report(int handled, string? current)
    {
        lock (_lock)
        {
            (_handled, _current, _placed, _handling) = (handled, current, null, false);
        }
    }

    /// <summary>The torrent <see cref="Report"/> named is being handled now, past the wait for the write gate.</summary>
    public void Handling()
    {
        lock (_lock)
        {
            _handling = true;
        }
    }

    /// <summary>How many books or files of the torrent being handled are placed, of how many; cleared by the next <see cref="Report"/>.</summary>
    public void ReportPlaced(PlacementProgress placed)
    {
        lock (_lock)
        {
            _placed = placed;
        }
    }

    /// <summary>
    /// What the progress bar shows, as a value of a maximum: the torrents handled, or, for an operation of one torrent, its
    /// books or files placed once they are being placed.
    /// </summary>
    public (int Value, int Max) ProgressBar()
    {
        lock (_lock)
        {
            return ItemIds.Count == 1 && _placed is { } placed ? (placed.Placed, placed.Total) : (_handled, ItemIds.Count);
        }
    }

    public void End(BulkOperationState state, string summary, IReadOnlyList<string>? problems = null)
    {
        lock (_lock)
        {
            (Summary, Problems, _current, _placed, State) = (summary, problems ?? [], null, null, state);
        }
    }

    public void Dismiss() => Dismissed = true;

    /// <summary>The action as a noun, with what it is about: "Relink of 23 torrents".</summary>
    public string Describe() => Action switch
    {
        BulkAction.SetCategory => $"Setting the category to {Category} for {Count(ItemIds.Count)}",
        BulkAction.SetSplitChoice => $"{Verbs.For(Action, Category).Doing} {Count(ItemIds.Count)}",
        BulkAction.DeleteFindings or BulkAction.RelinkFindings => $"{Verbs.For(Action, Category).Doing} {Count(ItemIds.Count)}",
        BulkAction.RefreshAndRelink => $"Refresh and relink of {Count(ItemIds.Count)}",
        BulkAction.DownloadFinds => $"Selecting {Count(ItemIds.Count)}",
        BulkAction.WedgeDownloadFinds => $"Selecting {Count(ItemIds.Count)}, spending wedges",
        BulkAction.DismissFinds => $"Dismissing {Count(ItemIds.Count)}",
        BulkAction.UndoDismissFinds => $"Undoing the dismissal of {Count(ItemIds.Count)}",
        BulkAction.DownloadListItems => $"Selecting {Count(ItemIds.Count)}",
        BulkAction.WedgeDownloadListItems => $"Selecting {Count(ItemIds.Count)}, spending wedges",
        BulkAction.DismissListItems => $"Dismissing {Count(ItemIds.Count)}",
        BulkAction.UndoDismissListItems => $"Undoing the dismissal of {Count(ItemIds.Count)}",
        _ => $"{Action} of {Count(ItemIds.Count)}",
    };

    /// <summary>The page that shows it: the Library check for its findings, a torrent's page for its Refresh and relink, else the Torrents page.</summary>
    public BulkOperationPage Page => Action switch
    {
        BulkAction.DeleteFindings or BulkAction.RelinkFindings => BulkOperationPage.LibraryCheck,
        BulkAction.RefreshAndRelink => BulkOperationPage.Torrent,
        BulkAction.DownloadFinds or BulkAction.WedgeDownloadFinds or BulkAction.DismissFinds or BulkAction.UndoDismissFinds => BulkOperationPage.Finds,
        BulkAction.DownloadListItems or BulkAction.WedgeDownloadListItems or BulkAction.DismissListItems or BulkAction.UndoDismissListItems => BulkOperationPage.ListItems,
        _ => BulkOperationPage.Torrents,
    };

    /// <summary>A number of the items it acts on: "1 torrent", "23 findings", "4 books".</summary>
    public string Count(int count)
    {
        var (one, many) = Action switch
        {
            BulkAction.DeleteFindings => ("finding", "findings"),
            BulkAction.RelinkFindings or BulkAction.DownloadFinds or BulkAction.WedgeDownloadFinds or BulkAction.DismissFinds or BulkAction.UndoDismissFinds
                or BulkAction.DownloadListItems or BulkAction.WedgeDownloadListItems or BulkAction.DismissListItems or BulkAction.UndoDismissListItems => ("book", "books"),
            _ => ("torrent", "torrents"),
        };
        return count == 1 ? $"1 {one}" : $"{count} {many}";
    }

    public string Status()
    {
        var (handled, current) = Progress;
        var placed = Placed;
        return State switch
        {
            BulkOperationState.Waiting => $"{Describe()}: waits for the bulk action before it.",
            BulkOperationState.Running => $"{Verbs.For(Action, Category).Doing} {Math.Min(handled + 1, ItemIds.Count)} of {ItemIds.Count}"
                + (current is null ? "" : $": {current}")
                + (placed is { Total: > 1 } p ? $" ({(p.Unit == PlacementUnit.Book ? "book" : "file")} {p.Placed} of {p.Total})" : ""),
            _ => Summary ?? string.Empty,
        };
    }

    /// <summary>What each action says while it runs and when it is done, and when one torrent fails.</summary>
    public sealed record Verbs(string Doing, string Done, string Failing)
    {
        public static Verbs For(BulkAction action, string? category) => action switch
        {
            BulkAction.Relink => new("Relinking", "Relinked", "Relinking"),
            BulkAction.Unlink => new("Unlinking", "Unlinked", "Unlinking"),
            BulkAction.Refresh => new("Refreshing", "Refreshed", "Refreshing"),
            BulkAction.Clean => new("Cleaning", "Cleaned", "Cleaning"),
            BulkAction.DeleteFindings => new("Deleting", "Deleted", "Deleting"),
            BulkAction.RelinkFindings => new("Relinking", "Relinked", "Relinking"),
            BulkAction.RefreshAndRelink => new("Refreshing and relinking", "Refreshed and relinked", "Refresh and relink"),
            BulkAction.DownloadFinds or BulkAction.WedgeDownloadFinds or BulkAction.DownloadListItems or BulkAction.WedgeDownloadListItems => new("Selecting", "Selected", "Selecting"),
            BulkAction.DismissFinds or BulkAction.DismissListItems => new("Dismissing", "Dismissed", "Dismissing"),
            BulkAction.UndoDismissFinds or BulkAction.UndoDismissListItems => new("Putting back", "Put back", "Putting back"),
            BulkAction.SetSplitChoice => SplitChoices.Verbs(category),
            _ => new($"Setting the category to {category} for", $"Set the category to {category} for", "Setting the category"),
        };
    }
}

/// <summary>The choices of the Torrents page's <b>Split collections</b>, as posted and carried by the operation.</summary>
public static class SplitChoices
{
    /// <summary>The torrent's own choice cleared: its library's `split_collections` decides.</summary>
    public const string AsLibrary = "library";

    public const string Split = "split";

    public const string NoSplit = "noSplit";

    /// <summary>The dropdown's choices, by value and label.</summary>
    public static IReadOnlyList<(string Value, string Label)> Options { get; } =
        [(AsLibrary, "As the library does"), (Split, "Split"), (NoSplit, "Don't split")];

    public static bool IsKnown(string? choice) => choice is AsLibrary or Split or NoSplit;

    /// <summary>Whether to split: null to follow the library.</summary>
    public static bool? Splits(string? choice) => choice switch
    {
        Split => true,
        NoSplit => false,
        _ => null,
    };

    public static string Label(string? choice) => Options.FirstOrDefault(o => o.Value == choice).Label ?? choice ?? string.Empty;

    /// <summary>"Set “Don't split” for 3 torrents."</summary>
    public static BulkOperation.Verbs Verbs(string? choice) =>
        new($"Setting “{Label(choice)}” for", $"Set “{Label(choice)}” for", "Setting the split choice");
}
