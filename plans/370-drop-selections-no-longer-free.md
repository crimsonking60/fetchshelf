# Plan: drop automatic selections that are no longer free (#370)

## Problem

Since #336 an autograb fills its queue up to `max_active_downloads`, whatever the unsatisfied-snatch slots say. A
selection picked for a free cost (VIP, personal or global freeleech) can wait for days, and its freeleech can end
meanwhile. The Download job then leaves it queued "until it is free again" (`DownloadRunner.cs`, `NoLongerFree`).
Every waiting selection counts towards the block's cap (`SelectionQueue.ActiveForGrabberAsync`), so once the cap is
filled with such selections:

- every run of the block ends early with "this run's limit is 0 selections", and torrents free now are not selected;
- the early return skips `mark_removed`, which works on the search results a run reads;
- each time the Download job gets to one of them it fetches the `.torrent` file from MAM before asking whether it is
  still free: a wasted MAM request per selection per run.

Lists, Follow and Upgrade have the same cap and stall the same way.

## Decisions

- A selection a job made automatically for a free cost is **taken out of the queue** when the Download job finds it no
  longer free. This is the default; there is no setting.
- No grace period: a removed selection doesn't block selecting the torrent again (`SelectionRunner` only looks at
  selections not removed), so the block picks it again if it turns free while its search still finds it.
- Selections made **by hand** keep waiting as today: someone chose them on purpose, and **Update** on the Queue page
  changes their cost.
- `mark_removed` runs even when the block's queue is full.
- For free costs, freeness is checked before the `.torrent` file is fetched.
- Not done: leaving dead selections out of the cap (the issue's alternative). They would pile up in the queue and still
  be asked about on MAM each run.

## Design

### Telling selections made by hand apart

The grabber name can't do it: a download on the Following page is stored under the same `Follow: …` name as the Follow
job's, and one on the Lists page under the list's job name. `SelectionRunner` already gets `byHand` (it decides the
queue position), but doesn't store it.

- `SelectedTorrentEntity.ByHand` (bool, default false), set from `byHand` when the selection is created.
- Migration `AddSelectedTorrentByHand`. Existing rows: those with `GrabberName = 'Manual search'` (the Search page's,
  `JobNames.ManualSearchGrabber`) are set to true in the migration. Older selections made by hand on the Following or
  Lists pages can't be told apart and count as automatic; the release notes say so.

### Download job

In `DownloadRunner`'s start step, for costs `Vip`, `PersonalFreeleech` and `GlobalFreeleech`:

1. Fetch the current record (`FetchCurrentRecordAsync`, the search API) **before** `FetchTorrentFileAsync`. Not free:
   `NoLongerFree`, no `.torrent` request, no `TorrentNotAdded` call (nothing was fetched). A record the search doesn't
   find is left to the file fetch, which tells *no longer on MAM* apart; if the file comes anyway, it is taken as not
   free, as before. (The wedge check's record can't be reused: free costs and wedge costs never meet.)
   As the freeness check now comes before the check whether qBittorrent already has the torrent, a torrent that is no
   longer free and that qBittorrent has is no longer recorded by this run; the Link job's own checks are unaffected.
2. The rest of the start step is unchanged.

Then in the outcome handling:

- `NoLongerFree` and `ByHand`: stays queued, as today (waits, Queue page reason unchanged).
- `NoLongerFree` and not `ByHand`: a new outcome `RemovedNoLongerFree`: `RemovedAt` set, `LastOutcome` recorded, logged at information as
  "{Torrent} removed from the queue: it is no longer free on MAM; {grabber} can select it again if it turns free".
  Not an error: nothing on the Errors page.
- `DownloadRunSummary` gets `RemovedNoLongerFree` (count removed); `JobOutcomes.Download` adds "{n} removed as no longer
  free" to the result line when above 0.

`DownloadQueueForecast` (Queue page) is unchanged: it can't know freeness.

### Autograb

In `AutograbberRunner.RunAsync`, when the budget is 0 and the cost is not metadata-only:

- Without `mark_removed`, or for a bookmarks search: return early as today.
- With `mark_removed`: read the search results as a normal run does (same pages, same MAM requests), selecting nothing,
  then run `MarkRemovedAsync`. The summary says "this run's limit is 0 selections (…); results read for mark_removed".

## Changes

1. `SelectedTorrentEntity.ByHand`, migration (with the backfill), `SelectionRunner` sets it.
2. `DownloadRunner`: freeness checked before the file for free costs; the drop for automatic selections; summary count.
3. `JobOutcomes.Download`: the count in the result line.
4. `AutograbberRunner`: `mark_removed` with a full queue.
5. Docs:
   - `docs/user-guide.md` "Why a torrent waits": a selection a job made that is no longer free is removed, and selected
     again if it turns free; one made by hand waits as before. `QueueWaitText`'s `NoLongerFree` text says the same for
     the by-hand case (only by-hand selections still show it).
   - `docs/configuration.md` `mark_removed`: runs also when the block's queue is full.
6. `RELEASES.md` (next release): the behaviour change, and under Upgrading that selections made by hand on the
   Following or Lists pages before the upgrade count as automatic.

## Tests

- `DownloadRunnerTests`:
  - an automatic free selection that is no longer free is removed, counted, and no `.torrent` file is fetched;
  - one made by hand stays queued with `NoLongerFree`;
  - a still-free selection starts as before (record fetched once, then the file);
  - wedge costs: the record fetched for the wedge decision is reused, not fetched twice;
  - non-free costs (ratio) fetch no record.
- `SelectionRunnerTests`: `ByHand` stored for by-hand selections, false for a job's; a removed selection of the same
  MAM id doesn't stop a new one.
- `AutograbberRunnerTests`: full queue with `mark_removed` reads results, selects nothing, marks removals; without it
  returns early with no MAM request.
- Migration test (if the data tests cover migrations): the backfill sets `ByHand` for `Manual search` rows only.
- `JobOutcomesTests`, `QueueWaitTextTests` as the texts change.
