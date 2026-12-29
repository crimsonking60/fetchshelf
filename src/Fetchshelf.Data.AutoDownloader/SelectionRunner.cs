using Fetchshelf.Clients.Mam;
using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Core.Metadata;
using Fetchshelf.Core.Organizer;
using Fetchshelf.Data.Entities;
using Fetchshelf.Data.Organizer;
using Microsoft.EntityFrameworkCore;

namespace Fetchshelf.Data.AutoDownloader;

/// <summary>
/// Runs selection against one candidate. One call processes one search result;
/// the caller (<see cref="AutograbberRunner"/>) loops over results and stops once the run's budget
/// of <see cref="SelectionOutcome.Selected"/> outcomes is reached.
/// </summary>
/// <remarks>
/// With <c>dryRun</c>, every check runs and the same outcome is returned, but nothing is written. Torrents a dry run
/// would have selected are remembered for the rest of this instance's life (one job run), so a later copy of the same
/// book in that run is reported as a duplicate, as it would be in a real run.
/// </remarks>
public sealed class SelectionRunner(
    FetchshelfDbContext dbContext,
    EventStore eventStore,
    IReadOnlyList<TagRule> tagRules,
    FormatPreferenceLists preferenceLists,
    SelectionLibraries? libraries = null)
{
    private readonly List<DryRunSelection> _dryRunSelections = [];
    private readonly List<string> _details = [];
    private int _skippedListed;
    private int _notListed;

    /// <summary>The most lines <see cref="Details"/> lists, and of those the most for torrents turned down.</summary>
    public const int MaxDetails = 100;

    public const int MaxSkippedDetails = 50;

    /// <summary>
    /// One line per torrent this run selected, or would have in a dry run, and per torrent it turned down for a reason
    /// worth seeing, such as "Selected: The Way of Kings by Brandon Sanderson (m4b, 1.2 GiB) - MAM 123456". The job's run
    /// keeps them, so its history says what each run did.
    /// </summary>
    public IReadOnlyList<string> Details =>
        _notListed == 0 ? _details : [.. _details, $"And {_notListed} more not listed."];

    /// <summary>
    /// Whether <see cref="Details"/> also lists the torrents turned down because they are already in the library, already
    /// selected, or in `ignore_torrents`. An autograb sets it, so its run accounts for every search result; Follow and the
    /// lists leave it off, as most of what they find again is already owned.
    /// </summary>
    public bool ListsEveryCandidate { get; set; }

    /// <summary>
    /// Adds a line for a search result turned down before it reached <see cref="ProcessCandidateAsync"/>, such as one
    /// that fails the block's filter: "Skipped, does not pass the filter (language Other): Title - MAM 1".
    /// </summary>
    /// <param name="metadata">The torrent's details; null when they could not be read, and the line gives MAM's title.</param>
    public void AddSkippedDetail(string reason, MamTorrentRecord record, TorrentMetadata? metadata) =>
        AddLine($"Skipped, {reason}", skipped: true, record, metadata);

    /// <param name="placement">
    /// The block's own `category`, `client` and `save_path`; each unset one comes from the first matching `[[tag]]` rule
    /// that sets it.
    /// </param>
    /// <param name="formatList">
    /// The format preference list to rank the candidate with, instead of the global one for its media type: the Upgrade
    /// job passes the list of the copy it upgrades, which the Link job will choose the better copy's format from.
    /// </param>
    /// <param name="byHand">
    /// Whether someone picked it (the Search page, a list's or Following's Download): it goes in at the top of the queue,
    /// a job's selection at the bottom.
    /// </param>
    public async Task<SelectionOutcome> ProcessCandidateAsync(
        MamTorrentRecord record,
        TorrentMetadata metadata,
        IReadOnlyList<long> ignoreTorrents,
        ConfiguredCost configuredCost,
        DownloadPlacement placement,
        string? grabberName,
        bool dryRun = false,
        IReadOnlyList<string>? formatList = null,
        bool byHand = false,
        CancellationToken cancellationToken = default)
    {
        var outcome = await DecideAsync(record, metadata, ignoreTorrents, configuredCost, placement, grabberName, dryRun, formatList, byHand, cancellationToken);
        AddDetail(outcome, record, metadata, dryRun);
        return outcome;
    }

    /// <summary>Adds the line <see cref="Details"/> lists for a candidate, when its outcome is worth seeing.</summary>
    private void AddDetail(SelectionOutcome outcome, MamTorrentRecord record, TorrentMetadata metadata, bool dryRun)
    {
        var (what, skipped) = outcome switch
        {
            SelectionOutcome.Selected => (dryRun ? "Would select" : "Selected", false),
            SelectionOutcome.SelectedAsUpgrade => (dryRun ? "Would select as a better copy" : "Selected as a better copy", false),
            SelectionOutcome.MetadataOnlyCreated => (dryRun ? "Would record as owned" : "Recorded as owned", false),
            SelectionOutcome.NoPreferredFormat => ("Skipped, no preferred format", true),
            SelectionOutcome.DuplicateOfLibrary => ("Skipped, the library has it as good or better", true),
            SelectionOutcome.DuplicateOfSelected => ("Skipped, already selected as good or better", true),
            SelectionOutcome.CostNotFree => ("Skipped, not free", true),
            SelectionOutcome.RefreshedLibrary when ListsEveryCandidate => ("Skipped, already in the library", true),
            SelectionOutcome.RefreshedSelected when ListsEveryCandidate => ("Skipped, already selected", true),
            SelectionOutcome.Ignored when ListsEveryCandidate => ("Skipped, in ignore_torrents", true),
            SelectionOutcome.MetadataOnlyStop when ListsEveryCandidate => ("Skipped, the cost is metadata_only", true),
            _ => ((string?)null, false),
        };
        if (what is not null)
        {
            AddLine(what, skipped, record, metadata);
        }
    }

    private void AddLine(string what, bool skipped, MamTorrentRecord record, TorrentMetadata? metadata)
    {
        if (_details.Count >= MaxDetails || (skipped && _skippedListed >= MaxSkippedDetails))
        {
            _notListed++;
            return;
        }

        _skippedListed += skipped ? 1 : 0;
        if (metadata is null)
        {
            _details.Add($"{what}: {record.Title} - MAM {record.MamId}");
            return;
        }

        var authors = metadata.Authors.Count == 0 ? "" : $" by {string.Join(", ", metadata.Authors)}";
        var types = metadata.FileTypes.Count == 0 ? "" : $"{string.Join(", ", metadata.FileTypes)}, ";
        _details.Add($"{what}: {metadata.Title}{authors} ({types}{DownloadBudget.FormatBytes(metadata.TotalSizeBytes)}) - MAM {record.MamId}");
    }

    /// <summary>
    /// The format list a candidate is selected by: that of the library it will be linked into, with the category, save
    /// path and tags the block and the tag rules give it, or the global one for its media type when no library takes it.
    /// </summary>
    public IReadOnlyList<string> FormatListFor(MamTorrentRecord record, TorrentMetadata metadata, DownloadPlacement placement) =>
        FormatListFor(Resolve(record, metadata, placement), metadata);

    private IReadOnlyList<string> FormatListFor((DownloadPlacement Placement, IReadOnlySet<string> Tags) resolved, TorrentMetadata metadata) =>
        preferenceLists.ForLibrary(metadata.MediaType, (libraries ?? SelectionLibraries.None).FormatsFor(resolved.Placement, resolved.Tags, metadata));

    private (DownloadPlacement Placement, IReadOnlySet<string> Tags) Resolve(MamTorrentRecord record, TorrentMetadata metadata, DownloadPlacement placement) =>
        TagRuleResolver.Resolve(
            new TorrentFilterCandidate
            {
                Metadata = metadata,
                UploaderName = record.UploaderName,
                Seeders = record.Seeders,
                Leechers = record.Leechers,
                TimesCompleted = record.TimesCompleted,
            },
            placement,
            tagRules);

    private async Task<SelectionOutcome> DecideAsync(
        MamTorrentRecord record,
        TorrentMetadata metadata,
        IReadOnlyList<long> ignoreTorrents,
        ConfiguredCost configuredCost,
        DownloadPlacement placement,
        string? grabberName,
        bool dryRun,
        IReadOnlyList<string>? formatList,
        bool byHand,
        CancellationToken cancellationToken)
    {
        if (ignoreTorrents.Contains(record.MamId))
        {
            return SelectionOutcome.Ignored;
        }

        var existingSelected = await dbContext.SelectedTorrents
            .FirstOrDefaultAsync(s => s.MamId == record.MamId && s.RemovedAt == null, cancellationToken);
        if (dryRun && (existingSelected is not null || _dryRunSelections.Any(d => d.MamId == record.MamId)))
        {
            return SelectionOutcome.RefreshedSelected;
        }

        if (existingSelected is not null)
        {
            RefreshSelectedMetadata(existingSelected, metadata);
            await dbContext.SaveChangesAsync(cancellationToken);
            return SelectionOutcome.RefreshedSelected;
        }

        var existingTorrent = await dbContext.Torrents.FirstOrDefaultAsync(t => t.MamId == record.MamId, cancellationToken);
        if (existingTorrent is not null)
        {
            if (!dryRun)
            {
                await RefreshLibraryMetadataAsync(existingTorrent, metadata, cancellationToken);
            }

            return SelectionOutcome.RefreshedLibrary;
        }

        if (configuredCost == ConfiguredCost.MetadataOnlyAdd)
        {
            if (!dryRun)
            {
                CreateMetadataOnlyEntry(record.MamId, metadata);
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return SelectionOutcome.MetadataOnlyCreated;
        }

        if (configuredCost is ConfiguredCost.MetadataOnly)
        {
            return SelectionOutcome.MetadataOnlyStop;
        }

        // The block's and the tag rules' category, save path and tags decide the library, whose format list this is.
        var (resolved, tags) = Resolve(record, metadata, placement);
        var preferenceList = formatList ?? FormatListFor((resolved, tags), metadata);
        var candidateRank = FormatRanker.Rank(preferenceList, metadata.FileTypes);
        if (candidateRank == FormatRanker.NotPresent)
        {
            return SelectionOutcome.NoPreferredFormat;
        }

        var normalizedTitle = TitleNormalizer.Normalize(metadata.Title);

        var duplicateAgainstSelected = await CheckDuplicateAgainstSelectedAsync(
            record.MamId, metadata, normalizedTitle, preferenceList, candidateRank, dryRun, cancellationToken);
        if (duplicateAgainstSelected)
        {
            if (!dryRun)
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return SelectionOutcome.DuplicateOfSelected;
        }

        var (duplicateAgainstLibrary, betterThanLibrary) = await CheckDuplicateAgainstLibraryAsync(
            record.MamId, metadata, normalizedTitle, preferenceList, candidateRank, dryRun, cancellationToken);
        if (duplicateAgainstLibrary)
        {
            if (!dryRun)
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return SelectionOutcome.DuplicateOfLibrary;
        }

        var cost = CostPolicy.Derive(record.IsVip, record.IsPersonalFreeleech, record.IsFree, configuredCost);
        if (cost is null)
        {
            return SelectionOutcome.CostNotFree;
        }

        var selected = betterThanLibrary ? SelectionOutcome.SelectedAsUpgrade : SelectionOutcome.Selected;
        if (dryRun)
        {
            _dryRunSelections.Add(new DryRunSelection(record.MamId, metadata, normalizedTitle));
            return selected;
        }

        var position = await SelectionQueue.NewPositionAsync(dbContext, atTop: byHand, cancellationToken);
        CreateSelected(record, metadata, cost.Value, resolved, tags, grabberName, position, byHand);
        await dbContext.SaveChangesAsync(CancellationToken.None); // a selection being written is written, even if the run is cancelled
        return selected;
    }

    /// <summary>
    /// Whether the library now has the queued book as good as or better than this torrent, by the same rule the
    /// selection used (the format list of the library it would be linked into, or the copy's own). A book can reach the
    /// library by another route while its torrent waits. When it has, the torrent is recorded on the Duplicates page,
    /// as at selection; the caller takes it off the queue. Nothing is asked of MAM.
    /// </summary>
    public async Task<bool> LibraryHasAsync(SelectedTorrentEntity selection, CancellationToken cancellationToken = default)
    {
        var metadata = TorrentMetadataSerializer.Deserialize(selection.MetadataJson);
        var tags = selection.TagsJson is null
            ? new HashSet<string>()
            : (System.Text.Json.JsonSerializer.Deserialize<List<string>>(selection.TagsJson) ?? []).ToHashSet(StringComparer.Ordinal);
        var placement = new DownloadPlacement(selection.Category, selection.ClientName, selection.SavePath);
        var preferenceList = FormatListFor((placement, tags), metadata);
        var rank = FormatRanker.Rank(preferenceList, metadata.FileTypes);
        if (rank == FormatRanker.NotPresent)
        {
            return false;
        }

        var (duplicate, _) = await CheckDuplicateAgainstLibraryAsync(
            selection.MamId, metadata, TitleNormalizer.Normalize(metadata.Title), preferenceList, rank, dryRun: false, cancellationToken);
        return duplicate;
    }

    private sealed record DryRunSelection(long MamId, TorrentMetadata Metadata, string NormalizedTitle);

    private static void RefreshSelectedMetadata(SelectedTorrentEntity existing, TorrentMetadata metadata)
    {
        existing.MetadataJson = TorrentMetadataSerializer.Serialize(metadata);
        existing.NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title);
    }

    /// <summary>
    /// Stores MAM's current details for a torrent already in the library, recording changed fields as an Updated event.
    /// Details edited by hand are kept, as the Link job and Refresh keep them (<see cref="HandEdits"/>).
    /// </summary>
    private async Task RefreshLibraryMetadataAsync(TorrentEntity existing, TorrentMetadata fresh, CancellationToken cancellationToken)
    {
        var current = TorrentMetadataSerializer.Deserialize(existing.MetadataJson);
        var metadata = HandEdits.KeepOver(current, fresh);
        var changes = MetadataDiff.Between(current, metadata);
        if (changes.Count == 0)
        {
            return;
        }

        existing.MetadataJson = TorrentMetadataSerializer.Serialize(metadata);
        existing.Title = metadata.Title;
        existing.NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title);

        await eventStore.AppendAsync(new EventEntity
        {
            OccurredAt = DateTimeOffset.UtcNow,
            TorrentId = existing.Id,
            MamId = existing.MamId,
            Kind = EventKind.Updated,
            FieldChangesJson = System.Text.Json.JsonSerializer.Serialize(changes),
        }, cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private void CreateMetadataOnlyEntry(long mamId, TorrentMetadata metadata)
    {
        dbContext.Torrents.Add(new TorrentEntity
        {
            Id = MetadataOnlyTorrentId.For(mamId),
            MamId = mamId,
            NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
            Title = metadata.Title,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            CreatedAt = DateTimeOffset.UtcNow,
        });
    }

    /// <summary>
    /// Whether an equal or better copy is selected already. Selections not yet linked have no format chosen, so they are
    /// ranked by what MAM lists, with the candidate's list: the same book has the same media type, so the same list.
    /// </summary>
    private async Task<bool> CheckDuplicateAgainstSelectedAsync(
        long candidateMamId, TorrentMetadata candidateMeta, string normalizedTitle, IReadOnlyList<string> candidateList, int candidateRank,
        bool dryRun, CancellationToken cancellationToken)
    {
        if (normalizedTitle.Length == 0)
        {
            return false; // a blank title is the same book as nothing
        }

        var sameTitle = await dbContext.SelectedTorrents
            .Where(s => s.RemovedAt == null && s.NormalizedTitleKey == normalizedTitle)
            .ToListAsync(cancellationToken);

        foreach (var other in sameTitle)
        {
            var otherMeta = TorrentMetadataSerializer.Deserialize(other.MetadataJson);
            if (!SameBookComparer.AreSameBook(candidateMeta, otherMeta))
            {
                continue;
            }

            var otherRank = FormatRanker.Rank(candidateList, otherMeta.FileTypes);
            if (otherRank <= candidateRank)
            {
                if (!dryRun)
                {
                    RecordDuplicate(candidateMamId, candidateMeta, duplicateOfTorrentId: other.MamId.ToString());
                }

                return true;
            }

            if (!dryRun)
            {
                other.RemovedAt = DateTimeOffset.UtcNow;
                RecordDuplicate(other.MamId, otherMeta, duplicateOfTorrentId: candidateMamId.ToString());
            }
        }

        if (dryRun)
        {
            foreach (var other in _dryRunSelections.Where(d => d.NormalizedTitle == normalizedTitle).ToList())
            {
                if (!SameBookComparer.AreSameBook(candidateMeta, other.Metadata))
                {
                    continue;
                }

                if (FormatRanker.Rank(candidateList, other.Metadata.FileTypes) <= candidateRank)
                {
                    return true;
                }

                _dryRunSelections.Remove(other);
            }
        }

        return false;
    }

    /// <returns>
    /// Whether the library has an equal or better copy, so the candidate is a duplicate; and whether it has only worse
    /// ones, so the candidate is an upgrade.
    /// </returns>
    private async Task<(bool Duplicate, bool BetterThanLibrary)> CheckDuplicateAgainstLibraryAsync(
        long candidateMamId, TorrentMetadata candidateMeta, string normalizedTitle, IReadOnlyList<string> candidateList, int candidateRank,
        bool dryRun, CancellationToken cancellationToken)
    {
        if (normalizedTitle.Length == 0)
        {
            return (false, false); // a blank title is the same book as nothing
        }

        var betterThanLibrary = false;

        var sameTitle = await dbContext.Torrents
            .Where(t => t.NormalizedTitleKey == normalizedTitle)
            .ToListAsync(cancellationToken);

        foreach (var other in sameTitle)
        {
            var otherMeta = TorrentMetadataSerializer.Deserialize(other.MetadataJson);
            if (!SameBookComparer.AreSameBook(candidateMeta, otherMeta))
            {
                continue;
            }

            // A copy the Link job chose a format for is ranked by that format, as the Clean job and the Upgrade job rank
            // it: its MAM listing may name more file types than it has. The candidate is then ranked with the same list,
            // the one the copy's format was chosen from, which may be its library's own. Others by what MAM lists.
            var (otherRank, rankAgainstOther) = LibraryCopyRank.PreferenceList(other, preferenceLists) is { } otherList
                ? (LibraryCopyRank.Of(other, preferenceLists), FormatRanker.Rank(otherList, candidateMeta.FileTypes))
                : (FormatRanker.Rank(candidateList, otherMeta.FileTypes), candidateRank);
            if (otherRank <= rankAgainstOther)
            {
                if (!dryRun)
                {
                    RecordDuplicate(candidateMamId, candidateMeta, duplicateOfTorrentId: other.Id);
                }

                return (true, false);
            }

            // Candidate is better; proceed without touching the library entry - the cleaner
            // (library-organizer) retires it later.
            // An upgrade only of a copy in the library, which the Clean job retires once the better one is linked: not
            // of a metadata-only record, a copy unlinked by hand or one still waiting to be linked.
            betterThanLibrary |= other.LibraryPath is not null && other.ReplacedWithTorrentId is null && other.UnlinkedAt is null;
        }

        return (false, betterThanLibrary);
    }

    private void RecordDuplicate(long mamId, TorrentMetadata metadata, string duplicateOfTorrentId) =>
        dbContext.DuplicateTorrents.Add(new DuplicateTorrentEntity
        {
            MamId = mamId,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            DuplicateOfTorrentId = duplicateOfTorrentId,
            CreatedAt = DateTimeOffset.UtcNow,
        });

    private void CreateSelected(
        MamTorrentRecord record,
        TorrentMetadata metadata,
        SelectedTorrentCost cost,
        DownloadPlacement placement,
        IReadOnlySet<string> tags,
        string? grabberName,
        double position,
        bool byHand)
    {
        dbContext.SelectedTorrents.Add(new SelectedTorrentEntity
        {
            MamId = record.MamId,
            DownloadLink = record.DownloadHash ?? string.Empty,
            CostDecision = cost.ToString(),
            Category = placement.Category,
            ClientName = placement.Client,
            SavePath = placement.SavePath,
            TagsJson = System.Text.Json.JsonSerializer.Serialize(tags),
            GrabberName = grabberName,
            MetadataJson = TorrentMetadataSerializer.Serialize(metadata),
            NormalizedTitleKey = TitleNormalizer.Normalize(metadata.Title),
            CreatedAt = DateTimeOffset.UtcNow,
            Position = position,
            ByHand = byHand,
        });
    }
}
