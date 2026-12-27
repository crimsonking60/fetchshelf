using Fetchshelf.Core.Jobs;
using Fetchshelf.Data.AutoDownloader;
using Fetchshelf.Data.Organizer;

namespace Fetchshelf.Web.Jobs;

/// <summary>
/// Turns each runner's summary into the job's outcome: one line for the Jobs page and its counts by name. A run where
/// some items failed is thrown as a <see cref="JobCompletedWithErrorsException"/> carrying the same line, so the
/// registry records it as finished with errors.
/// </summary>
public static class JobOutcomes
{
    /// <summary>
    /// What the Link job linked, and the backlog it left: torrents beyond the run's MAM lookups, and those MAM didn't
    /// know, which wait a day. A run with only a backlog isn't "Nothing new to link". With `covers_from_mam`, the covers
    /// written and those left for later runs.
    /// </summary>
    /// <summary>
    /// "; 12 covers written (8 from the books' files, 3 from Open Library, 1 from Audnexus)", or with one place only "; 12
    /// covers written from Open Library".
    /// </summary>
    private static string CoversWritten(CoverRunSummary covers)
    {
        var written = Count(covers.Written, "cover", "covers");
        var parts = new List<(int Count, string From)>();
        if (covers.FromFiles > 0)
        {
            parts.Add((covers.FromFiles, "from the books' files"));
        }

        parts.AddRange(covers.FetchedFrom.Where(source => source.Value > 0).OrderByDescending(source => source.Value).ThenBy(source => source.Key, StringComparer.Ordinal)
            .Select(source => (source.Value, $"from {source.Key}")));
        if (covers.Fetched - covers.FetchedFrom.Values.Sum() is var unnamed and > 0)
        {
            parts.Add((unnamed, "fetched"));
        }

        return parts switch
        {
            [] => "; no covers written",
            [(_, "fetched")] => $"; {written} fetched",
            [var only] => $"; {written} written {only.From}",
            _ => $"; {written} written ({string.Join(", ", parts.Select(part => $"{part.Count} {part.From}"))})",
        };
    }

    public static JobOutcome Link(LinkRunSummary summary, CoverRunSummary? covers = null, BookLookupRunSummary? lookups = null)
    {
        var backlog = summary.WaitingForLookup > 0 || summary.WaitingForMam > 0;
        var line = summary.Linked > 0 || summary.Failed > 0 ? Count(summary.Linked, "torrent", "torrents") + " linked"
            : backlog ? "Nothing linked"
            : "Nothing new to link";
        if (summary.WaitingForLookup > 0)
        {
            line += $"; {summary.WaitingForLookup} more to look up on MAM in the next runs";
        }

        if (summary.WaitingForMam > 0)
        {
            line += $"; {Count(summary.WaitingForMam, "torrent", "torrents")} MAM didn't know, looked up again once a day";
        }

        if (covers is { Written: > 0 } or { Waiting: > 0 })
        {
            line += CoversWritten(covers);
            line += covers.Waiting > 0 ? $", up to {covers.Waiting} more in the next runs" : "";
        }

        if (lookups is { LookedUp: > 0 } or { Waiting: > 0 })
        {
            line += $"; {Count(lookups.LookedUp, "book", "books")} looked up, {lookups.Found} found"
                + (lookups.Waiting > 0 ? $", {lookups.Waiting} more in the next runs" : "");
        }

        var counts = new Dictionary<string, long>
        {
            ["linked"] = summary.Linked,
            ["failed"] = summary.Failed,
            ["waiting_for_lookup"] = summary.WaitingForLookup,
            ["waiting_for_mam"] = summary.WaitingForMam,
        };
        if (covers is not null)
        {
            counts["covers_written"] = covers.Written;
            counts["covers_from_files"] = covers.FromFiles;
            counts["covers_fetched"] = covers.Fetched;
            counts["covers_waiting"] = covers.Waiting;
        }

        if (lookups is not null)
        {
            counts["lookups_found"] = lookups.Found;
            counts["lookups_not_found"] = lookups.NotFound;
            counts["lookups_waiting"] = lookups.Waiting;
        }

        return Finish(
            line,
            summary.Failed,
            "could not be linked; see the Errors page",
            counts);
    }

    /// <summary>What the Library check found, by kind; the findings themselves are on the Library check page.</summary>
    public static JobOutcome LibraryCheck(LibraryCheckSummary summary)
    {
        var parts = new[]
        {
            summary.UnknownFolders > 0 ? Count(summary.UnknownFolders, "unknown folder", "unknown folders") : null,
            summary.UnknownFiles > 0 ? Count(summary.UnknownFiles, "unknown file", "unknown files") : null,
            summary.FoldersMissing > 0 ? Count(summary.FoldersMissing, "book", "books") + " with its folder missing" : null,
            summary.FilesMissing > 0 ? Count(summary.FilesMissing, "book", "books") + " with files missing" : null,
            summary.CollectionsNotSplit > 0 ? Count(summary.CollectionsNotSplit, "collection", "collections") + " not split" : null,
        }.OfType<string>().ToList();
        var ignored = summary.Ignored > 0 ? $" ({summary.Ignored} ignored)" : string.Empty;
        return new JobOutcome(
            (parts.Count == 0 ? "The library matches the records" : string.Join(", ", parts) + "; see the Library check page") + ignored,
            new Dictionary<string, long>
            {
                ["unknown_folders"] = summary.UnknownFolders,
                ["unknown_files"] = summary.UnknownFiles,
                ["folders_missing"] = summary.FoldersMissing,
                ["files_missing"] = summary.FilesMissing,
                ["collections_not_split"] = summary.CollectionsNotSplit,
                ["ignored"] = summary.Ignored,
            });
    }

    /// <summary>What the Hardcover read job marked: "3 books marked as read; 41 read on Hardcover, 12 of them not in the library".</summary>
    public static JobOutcome HardcoverRead(Data.Catalog.HardcoverReadRunSummary summary) => new(
        $"{Count(summary.Marked, "book", "books")} marked as read; {summary.ReadOnHardcover} read on Hardcover, "
            + $"{summary.NotInLibrary} of them not in the library",
        new Dictionary<string, long>
        {
            ["marked"] = summary.Marked,
            ["read_on_hardcover"] = summary.ReadOnHardcover,
            ["not_in_library"] = summary.NotInLibrary,
        });

    /// <param name="prunedCovers">Cached covers removed by the weekly prune; null when it didn't run.</param>
    public static JobOutcome Clean(CleanRunSummary summary, int? prunedCovers = null)
    {
        var line = summary.Retired == 0 && summary.Failed == 0
            ? "No superseded copies to retire"
            : Count(summary.Retired, "superseded copy", "superseded copies") + " retired";
        if (prunedCovers > 0)
        {
            line += $"; {Count(prunedCovers.Value, "cached cover", "cached covers")} of books no longer in the library removed";
        }

        var counts = new Dictionary<string, long> { ["retired"] = summary.Retired, ["failed"] = summary.Failed };
        if (prunedCovers is { } pruned)
        {
            counts["covers_pruned"] = pruned;
        }

        return Finish(line, summary.Failed, "could not be retired; see the Errors page", counts);
    }

    public static JobOutcome Audiobookshelf(AbsMatchSummary summary, AbsCollectionSummary? collections = null)
    {
        collections ??= AbsCollectionSummary.None;
        var line = summary is { Matched: 0, NotFoundYet: 0, Failed: 0 }
            ? "No linked books waiting to be matched"
            : Count(summary.Matched, "book", "books") + " matched"
                + (summary.NotFoundYet > 0 ? $", {summary.NotFoundYet} not in Audiobookshelf yet" : "");
        if (summary.LeftOut > 0)
        {
            line += $"; {Count(summary.LeftOut, "book", "books")} let go, as media_type leaves out their media type";
        }

        if (collections.Any)
        {
            var done = new (int Count, string Text)[]
            {
                (collections.Created, "made"), (collections.Updated, "updated"), (collections.Deleted, "deleted"), (collections.Failed, "failed, see the log"),
            };
            if (done.Any(d => d.Count > 0))
            {
                line += "; shelf collections: " + string.Join(", ", done.Where(d => d.Count > 0).Select(d => $"{d.Count} {d.Text}"));
            }

            var fromAbs = new (int Count, string Text)[] { (collections.PutOn, "put on"), (collections.TakenOff, "taken off") };
            if (fromAbs.Any(d => d.Count > 0))
            {
                line += "; changed in Audiobookshelf: " + string.Join(", ", fromAbs.Where(d => d.Count > 0).Select(d => $"{Count(d.Count, "book", "books")} {d.Text}"))
                    + " shelves";
            }
        }

        return Finish(
            line,
            summary.Failed,
            "could not be matched; see the Errors page",
            new()
            {
                ["matched"] = summary.Matched,
                ["not_found_yet"] = summary.NotFoundYet,
                ["failed"] = summary.Failed,
                ["left_out"] = summary.LeftOut,
                ["collections_created"] = collections.Created,
                ["collections_updated"] = collections.Updated,
                ["collections_deleted"] = collections.Deleted,
                ["collections_failed"] = collections.Failed,
            });
    }

    public static JobOutcome Autograb(AutograbRunSummary summary)
    {
        var counts = new Dictionary<string, long> { ["results"] = summary.ResultCount, ["selected"] = summary.Selected };
        if (summary.ResultCount == 0 && summary.Note is { } nothingSearched)
        {
            return new JobOutcome($"Nothing to do: {nothingSearched}", counts);
        }

        var line = $"{Count(summary.ResultCount, "search result", "search results")}, {summary.Selected} "
            + (summary.DryRun ? "would have been selected" : "selected")
            + (summary.Note is { } note ? $"; {note}" : "");

        if (summary.CheckedForRemoval > 0)
        {
            line += $"; {summary.CheckedForRemoval} checked for removal from MAM, {summary.MarkedRemoved} "
                + (summary.DryRun ? "would have been marked removed" : "marked removed");
            counts["checked_for_removal"] = summary.CheckedForRemoval;
            counts["marked_removed"] = summary.MarkedRemoved;
        }

        return new JobOutcome(DryRun(summary.DryRun, line), counts);
    }

    public static JobOutcome List(ListRunSummary summary)
    {
        var counts = new Dictionary<string, long>
        {
            ["books"] = summary.Books,
            ["searched"] = summary.Searched,
            ["selected"] = summary.Selected,
            ["failed"] = summary.Failed,
        };
        if (summary.Followed)
        {
            counts["found"] = summary.Found;
        }

        // A followed list finds; the others select.
        var (taken, verb) = summary.Followed ? (summary.Found, "found") : (summary.Selected, "selected");
        var unreadable = string.Empty;
        if (summary.UnreadableLines > 0)
        {
            // Lines of a list file: the log names them.
            unreadable = $"; {Count(summary.UnreadableLines, "line", "lines")} of the file could not be read, see the log";
            counts["unreadable_lines"] = summary.UnreadableLines;
        }

        return Finish(
            DryRun(
                summary.DryRun,
                summary is { Searched: 0, Selected: 0, Note: { } nothingSearched }
                    ? $"{Count(summary.Books, summary.Bookmarks ? "bookmark" : "book", summary.Bookmarks ? "bookmarks" : "books")}, nothing "
                        + $"{(summary.Bookmarks ? "looked at" : "searched")}: {nothingSearched}" + unreadable
                    : (summary.Bookmarks
                        ? $"{Count(summary.Books, "bookmark", "bookmarks")}, {summary.Searched} looked at, {taken} "
                        : $"{Count(summary.Books, "book", "books")}, {summary.Searched} searched on MAM, {taken} ")
                        + (summary.DryRun ? $"would have been {verb}" : verb)
                        + (summary.Note is { } note ? $"; {note}" : string.Empty) + unreadable),
            summary.Failed,
            summary.Bookmarks ? "could not be handled; see the Errors page" : "could not be searched for; see the Errors page",
            counts);
    }

    public static JobOutcome Follow(FollowRunSummary summary) => Finish(
        DryRun(
            summary.DryRun,
            (summary is { Searched: 0, Note: { } note }
                ? $"Nothing searched: {note}"
                : $"{summary.Searched} series and authors searched, {summary.Selected} "
                    + (summary.DryRun ? "would have been selected" : "selected")
                    + $", {summary.NewFinds} new to look at")
                + (summary.AddedFromAudiobookshelf == 0
                    ? string.Empty
                    : $"; {summary.AddedFromAudiobookshelf} series {(summary.DryRun ? "would have been added" : "added")} from Audiobookshelf")
                + (summary.AddedFromHardcover == 0
                    ? string.Empty
                    : $"; {summary.AddedFromHardcover} {(summary.AddedFromHardcover == 1 ? "author or series" : "authors and series")} {(summary.DryRun ? "would have been added" : "added")} from Hardcover")),
        summary.Failed,
        "could not be searched for; see the Errors page",
        new()
        {
            ["searched"] = summary.Searched,
            ["selected"] = summary.Selected,
            ["new"] = summary.NewFinds,
            ["failed"] = summary.Failed,
            ["added_from_audiobookshelf"] = summary.AddedFromAudiobookshelf,
            ["added_from_hardcover"] = summary.AddedFromHardcover,
        });

    public static JobOutcome Upgrade(UpgradeRunSummary summary) => Finish(
        DryRun(
            summary.DryRun,
            summary is { Searched: 0, Note: { } note }
                ? $"Nothing searched: {note}"
                : $"{Count(summary.Searched, "book", "books")} searched"
                    + (summary.Searched > 0 ? $" ({summary.TitlesText})" : "")
                    + $", {Count(summary.Selected, "better copy", "better copies")} "
                    + (summary.DryRun ? "would have been selected" : "selected")),
        summary.Failed,
        "could not be searched for; see the Errors page",
        new() { ["searched"] = summary.Searched, ["selected"] = summary.Selected, ["failed"] = summary.Failed });

    public static JobOutcome Bonus(BonusRunSummary summary)
    {
        var line = DryRun(summary.DryRun, summary.Bought.Count == 0
            ? $"Nothing bought: {summary.Failure ?? summary.StopReason}"
            : $"{(summary.DryRun ? "Would buy" : "Bought")} {string.Join(", ", summary.Bought)}");
        var counts = new Dictionary<string, long> { ["bought"] = summary.DryRun ? 0 : summary.Bought.Count };
        return summary.Failure switch
        {
            null => new JobOutcome(line, counts),
            not null when summary.Bought.Count == 0 => throw new JobCompletedWithErrorsException(line, counts),
            { } failure => throw new JobCompletedWithErrorsException($"{line}; then {failure}", counts),
        };
    }

    public static JobOutcome Seeding(SeedingRunSummary summary)
    {
        var line = $"{Count(summary.Checked, "torrent", "torrents")} checked: {summary.LookUnsatisfied} {(summary.LookUnsatisfied == 1 ? "looks" : "look")} unsatisfied"
            + (summary.NotSeeding > 0 ? $" ({summary.NotSeeding} not seeding)" : "")
            + (summary.PastThePeriod > 0 ? $", {summary.PastThePeriod} past the period" : "")
            + (summary.NewlySatisfied > 0 ? $", {summary.NewlySatisfied} newly satisfied" : "")
            + (summary.OnCleanedApplied > 0 ? $", on_cleaned applied to {summary.OnCleanedApplied}" : "");
        return new JobOutcome(line, new Dictionary<string, long>
        {
            ["checked"] = summary.Checked,
            ["unsatisfied"] = summary.LookUnsatisfied,
            ["not_seeding"] = summary.NotSeeding,
            ["past_the_period"] = summary.PastThePeriod,
            ["newly_satisfied"] = summary.NewlySatisfied,
            ["on_cleaned_applied"] = summary.OnCleanedApplied,
        });
    }

    public static JobOutcome Backup(Data.DatabaseBackupRunSummary summary) => new(
        $"Backed up {Core.AutoDownloader.DownloadBudget.FormatBytes(summary.Backup.SizeBytes)} to {Path.GetFileName(summary.Backup.Path)}; "
            + $"{summary.Kept} kept",
        new Dictionary<string, long> { ["bytes"] = summary.Backup.SizeBytes, ["kept"] = summary.Kept });

    /// <summary>
    /// The Download run's line. Torrents that couldn't be downloaded are on the Errors page; a run MAM stopped says what
    /// MAM answered, which concerns the account rather than the torrent, so it has no row there.
    /// </summary>
    public static JobOutcome Download(DownloadRunSummary summary)
    {
        var line = (summary.Queued == 0
            ? "No selected torrents waiting to be downloaded"
            : $"{summary.Started} of {Count(summary.Queued, "queued torrent", "queued torrents")} added to qBittorrent"
                + (summary.LeftQueued > 0 ? $"; {summary.LeftQueued} stay queued: {summary.LimitedBy}" : "")
                + (summary.RemovedNoLongerFree > 0 ? $"; {summary.RemovedNoLongerFree} removed from the queue as no longer free" : ""))
            + (summary.Paused > 0 ? $"; {summary.Paused} paused, not started" : "")
            + (summary.AlreadyInLibrary > 0 ? $"; {Count(summary.AlreadyInLibrary, "already in the library", "already in the library")}, taken off the queue" : "");
        var counts = new Dictionary<string, long>
        {
            ["queued"] = summary.Queued,
            ["paused"] = summary.Paused,
            ["already_in_library"] = summary.AlreadyInLibrary,
            ["started"] = summary.Started,
            ["failed"] = summary.Failed,
            ["left_queued"] = summary.LeftQueued,
            ["removed_no_longer_free"] = summary.RemovedNoLongerFree,
        };
        var failed = summary.Failed - (summary.StoppedByMam ? 1 : 0);
        if (summary.StoppedByMam)
        {
            var stopped = $"{line}; stopped when MAM refused a request ({summary.StopReason}); the rest stay queued for the next run";
            throw new JobCompletedWithErrorsException(failed > 0 ? $"{stopped}; {failed} could not be downloaded; see the Errors page" : stopped, counts);
        }

        return Finish(line, failed, "could not be downloaded; see the Errors page", counts);
    }

    /// <summary>The outcome, or with failures the same line and counts thrown as a run that finished with errors.</summary>
    private static JobOutcome Finish(string line, int failed, string failedText, Dictionary<string, long> counts)
    {
        if (failed > 0)
        {
            throw new JobCompletedWithErrorsException($"{line}; {failed} {failedText}", counts);
        }

        return new JobOutcome(line, counts);
    }

    private static string DryRun(bool dryRun, string line) => dryRun ? $"Dry run: {line}" : line;

    private static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";
}
