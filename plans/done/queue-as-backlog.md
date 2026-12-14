# The queue as the backlog: select everything, order and pause the queue, say why it waits, let Download decide when — implementation plan

## Context

Two kinds of job decide when a torrent downloads, and they disagree.

**The selecting jobs guess.** Autograb, the list jobs and Upgrade each limit a run to
`SelectionBudget.Compute` = unsat limit − unsat in use − `unsat_buffer` (and a block's `max_active_downloads`). The
torrents already waiting on the Queue page are not counted, though they will take those slots first: Download starts the
queue oldest first (`SelectionQueue.PendingAsync`).

**Download knows.** It checks each torrent when it starts it: the unsatisfied slots and the block's own
`unsat_buffer`/`wedge_buffer` (`SafetyBuffers`, by grabber name), the ratio budget, the wedge supply, whether a
torrent picked as freeleech or VIP still is (`DownloadRunner`, the `IsFreeNow` check), stale links, and torrents MAM
no longer has.

What goes wrong:

- **Lists queue behind what is already there.** With every slot taken, two books are picked by hand on the Search page
  and queued. Two slots free up; a list run sees two free slots and selects two books; Download starts the two oldest,
  the books picked by hand. The list's two wait, and the next list run adds two more behind them. The queue never
  shrinks, and the list is always one round behind.
- **Several jobs claim the same slots.** Every autograb and list run before the next Download sees the same free slots;
  three blocks can each select two for two slots.
- **A list book is settled early.** Selected counts as resolved, so a book waiting in the queue is not matched again,
  though nothing of it is downloaded yet.

Auto follows already work the other way: a Follow run selects everything it finds, capped only by `[follow]`
`max_active_downloads` (`FollowRunner`), and the queue holds the rest.

## Goal

The queue becomes the backlog, a thing to look at and arrange, not something the selecting jobs try to keep short:

1. **Every selecting job selects everything it matches**, capped only by its block's `max_active_downloads`. The
   unsat budget goes from selection; it stays where it is decided correctly, in Download.
2. **The queue has an order that can be changed**: move to the top or bottom, and up or down. Download starts the
   queue in that order.
3. **Entries can be paused and resumed**, one at a time or ticked in bulk. A paused entry keeps its place and is
   skipped by Download until it is resumed.
4. **Every waiting entry says why it waits**: what would hold it back at the next Download run, from the last account
   read, and what the last run found that only MAM could say.
5. **A torrent taken off the queue gives its book back**: a list book is matched again, as today.
6. **Download checks the library at start**, as a book can reach it by another route while its torrent waits.

## Design

### 1. The queue's order (phase 1)

- `SelectedTorrentEntity` gets `Position` (`double`, not null). A migration fills it from `CreatedAt` order for the
  waiting rows (1, 2, 3, …). `double` lets a move put a row between two others without renumbering the rest; a
  renumbering pass runs when two neighbours get too close (a gap under 1e-9).
- New selections go to the bottom (`max + 1`), except **selections by hand** (the Search page, a list's or Following's
  **Download**, `JobNames.ManualSearchGrabber` and the list/follow pages' download actions): they go to the **top**
  (`min − 1`), as they are what someone is waiting for (decision 1).
- `SelectionQueue.PendingAsync` orders by `Position`, then `CreatedAt`. That is the only place Download reads the order.
- The Queue page:
  - its default order becomes the queue's order (today: oldest first, which is the same until something is moved);
    the sortable columns stay, and **Queue order** is the default sort;
  - each waiting row gets **Top**, **Up**, **Down** and **Bottom** buttons (htmx, the row saved in place as
    **Update** is since #307); a downloading row has none;
  - the bulk bar gets **Move to top** and **Move to bottom** for the ticked rows, keeping their order among themselves;
  - a filter by what picked it (*List: Nightfall*, *Follow: …*, an autograb, the Search page), as a long list can fill
    the queue; with it, the page pages at 100 rows.
- The Queue page's summary and the Account page's "how many of those waiting the numbers would let Download start" use
  the queue's order.

Phase 1 is useful alone: the example above is solved by moving the list's selections up, or the hand-picked ones
going in at the top.

### 2. Pausing and resuming (phase 1)

- `SelectedTorrentEntity` gets `PausedAt` (`DateTimeOffset?`, in phase 1's migration); null means not paused.
- `SelectionQueue.PendingAsync` leaves paused entries out, so Download never starts one and they use none of a run's
  budget. They keep their `Position`: a resumed entry is back where it was, unless it was moved while paused (moving
  a paused entry is allowed).
- A paused entry **still counts as waiting** for its block's `max_active_downloads` (`ActiveForGrabberAsync`), and its
  list book stays *Selected*: pausing holds a download back, it doesn't hand the slot to more selections of the same
  block. **Remove** is the way to give a book back.
- Only an entry that hasn't started can be paused. One that has started is in qBittorrent, and pausing it there is
  qBittorrent's business.
- The Queue page:
  - each waiting row gets **Pause** or **Resume** beside the move buttons; a paused row is dimmed and says *Paused
    since 14 Dec 10:32*;
  - the bulk bar gets **Pause** and **Resume** for the ticked rows. With the filter by what picked it (phase 1), a
    whole list or autograb can be paused in two clicks: filter, tick all, **Pause**. Ticking all ticks the filtered
    rows on every page, not only the 100 shown, and the button says how many (*Pause 240*);
  - a **State** filter: *Waiting*, *Paused*, *Downloading* (any by default);
  - the numbers above the table count paused entries apart (*12 paused*), and leave them out of the sizes and costs
    waiting.
- The Account page's *Startable* and the Download run's summary leave paused entries out; the summary says how many
  were skipped as paused (*240 paused, not started*).
- Selecting a torrent that is already queued and paused (the Search page, a list's or Following's **Download**) says
  so (*Already in the queue, paused*) and links the row, rather than adding it twice or resuming it unasked.
- Pausing and resuming write no events: they are queue housekeeping, like moving rows.

### 3. Why a waiting entry waits (phase 2)

Download already knows, per entry, why it held one back (`DownloadOutcome.NoUnsatSlot`, `OverRatioBudget`,
`WedgeUnavailable`, `NoLongerFree`, a failure), but only writes it to the log; the Queue page says nothing. Two
sources together give each row its reason:

**The forecast: what the next run would do.** `DownloadQueueForecast` (Core.AutoDownloader) already goes through the
queue with Download's own checks against the last account read, for the Account page's *Startable*. It gets an
`Explain` beside `CountStartable` (which becomes a count over it), returning one `QueueForecastEntry` per entry, in
queue order:

| Reason | Shown as |
|---|---|
| `Starts` | *Starts at the next Download run* |
| `NoUnsatSlot` | *Waits for an unsatisfied-snatch slot: 38 of 40 in use, `unsat_buffer` 10 (List: Nightfall's)* |
| `OverRatioBudget` | *Waits for ratio: 1.2 GiB of budget left, needs 3.4 GiB (`min_ratio` 1.5)* |
| `NoWedge` | *Waits for a freeleech wedge: 2 left, `wedge_buffer` 2* |
| `Paused` | *Paused* |

- The numbers are those the entry meets after the entries above it have used their share, as Download would meet
  them; the first entry held back and the 40th can give different numbers.
- An entry held back only because those above it take the budget says so: *Waits behind 3 entries above it that use
  the last slots*. Moving it up is then the remedy, and the row's **Top** button is right there.
- The buffer named is the entry's own block's (`SafetyBuffers.UnsatBufferFor(grabber)`), as a block's buffers can
  differ from the top-level ones.
- Without an account read since start-up, or with MAM calls paused, the column says *No account read yet* or *MAM
  calls are paused until 15:10* (the Account page's `PauseNotice`), not a guess.
- The forecast is worked out on each Queue page load from stored numbers: nothing is asked of MAM.

**The last run: what only MAM or qBittorrent could say.** `SelectedTorrentEntity` gets `LastOutcome` (string, a
`DownloadOutcome` name or `Failed`), `LastOutcomeDetail` (the failure's message, or null) and `LastOutcomeAt`, in
phase 2's migration. Download sets them for every entry it looks at and doesn't start; a started entry clears them.
The forecast can't see three of them, so they are shown under the forecast's line when they are newer than the
entry's last move or resume:

- *Last run (14:32): no longer free on MAM*: a freeleech or VIP pick that isn't free any more. It waits until it is
  free again, or is removed or its cost changed with **Update**.
- *Last run (14:32): failed: qBittorrent didn't answer*: with a link to the Errors page.
- *Last run (14:32): not reached: the run stopped at Ada Quill's Lantern: MAM refused the account*: the entries after a
  MAM refusal, which `RunAsync` leaves with `break`.

**Where it shows.** The Queue page gets a **Why it waits** column for waiting and paused rows (a downloading row
shows *Downloading* and its progress as now), with the forecast's line and the last run's line below it in smaller
type. On a phone the column folds under the title, as the other columns do. The selection's details dialog (title
link) shows both lines in full. The column is sortable by reason, so everything waiting for ratio sorts together.

**On a list's page**, phase 3's *Queued (number 12 of 40)* gets the reason as a tooltip and in the book's details:
*Queued (number 12 of 40): waits for an unsatisfied-snatch slot*.

### 4. Selecting without the unsat budget (phase 3)

- `AutograbberRunner`, `ListImporter` and `UpgradeRunner` stop calling `SelectionBudget.Compute` for the unsat part.
  The run's cap is the block's `max_active_downloads` minus its waiting selections
  (`SelectionQueue.ActiveForGrabberAsync`), and with no `max_active_downloads` the run selects everything it matches,
  as Follow does.
- `SelectionBudget` keeps only the `max_active_downloads` part; `Explain` says which cap stopped a run.
- `unsat_buffer` (global and per block) keeps its meaning at Download: a torrent waits while starting it would leave
  fewer free slots than its block's buffer. The configuration guide says so where it now says the buffer limits a run.
- A run's summary no longer says "this run's limit is 0 selections (unsatisfied-snatch slots …)". When it selected
  nothing because of `max_active_downloads`, it says so; the Download job's summary is where a full account shows
  ("38 stay queued: no unsatisfied-snatch slot is free").

**Autograbs.** An autograb watching new uploads with a broad filter (every freeleech audiobook, say) would queue
everything that matches. Two ways were weighed (decision 2):

- **a.** Autograbs move too, and an autograb without `max_active_downloads` gets a default cap of 20 waiting
  selections, written in the guide and shown by `--check-config`.
- **b.** Autograbs keep the unsat budget at selection; lists, Follow and Upgrade move.

**a** was chosen: one rule for every block, and a cap that is visible in config.

### 5. A list book in the queue (phase 3)

- A list book whose torrent waits in the queue keeps its status *Selected*, but the list's page says *Queued
  (number 12 of 40)*, or *Queued, paused*, and links the row on the Queue page, instead of *Selected*.
- **Remove** on the Queue page already makes the list's next run search the book again (`ListImporter`: a *Selected*
  side whose selection was removed is lost and reset). Nothing to change; a test pins it.
- A waiting list torrent can be swapped for a better match: matching by hand (#308, #309) is allowed on a side that is
  *Selected* while its selection hasn't started. The old selection is removed from the queue and the new one takes its
  place in the order. Today `ListItemSideStatus.CanMatchByHand` leaves *Selected* out, so a hand match on such a side is refused.

### 6. Download checks the library at start (phase 4)

- Before fetching the torrent file, `DownloadRunner` asks `SelectionRunner`'s library check (the same one that gives
  `SelectionOutcome.DuplicateOfLibrary` at selection) whether the book is now in the library in that format. If so,
  the selection is removed with the reason "already in the library", an event is written, and a list book gets
  *Existing*, as at selection.
- Same for a torrent recorded since it was selected (the same MAM id in `Torrents`).
- Paused entries are checked too, at the start of each run, as the check asks nothing of MAM: a paused torrent whose
  book reached the library leaves the queue rather than waiting to be resumed for nothing.

### 7. Settings and docs

- No new setting, except the autograb default cap (a constant, documented, not configurable unless asked).
- `docs/configuration.md`: `unsat_buffer` and `max_active_downloads` rows say where each applies (Download;
  selection).
- `docs/user-guide.md`: the Queue page's row and a short "How the queue works" section: everything matched is queued,
  Download starts it in the queue's order when the account allows, selections by hand go to the top, how to move,
  pause and resume rows, and what each *Why it waits* reason means and what to do about it.
- `README.md` Untested list: the queue's order and moving rows, pausing and resuming, the *Why it waits* column, and
  selecting without the unsat budget.

## Tests

- `SelectionQueue.PendingAsync` follows `Position`; ties by `CreatedAt`.
- The migration numbers waiting rows in `CreatedAt` order.
- Moving: top, bottom, up, down, and bulk moves keep the ticked rows' order; a started row can't be moved; renumbering
  when gaps get too small keeps the order.
- A selection by hand goes to the top; a job's selection to the bottom.
- Pausing: `PendingAsync` leaves paused entries out and Download doesn't start them; a resumed entry is back in its
  place; a started entry can't be paused; bulk pause and resume over the filtered rows, across pages; paused entries
  still count for `max_active_downloads`; selecting a paused torrent again says so and adds nothing.
- `DownloadQueueForecast.Explain`: each reason, with the numbers the entry meets after those above it; *waits behind*
  when only the entries above take the budget; paused entries skipped without using budget; `CountStartable` agrees
  with it.
- Download writes `LastOutcome` for each entry it holds back, clears it for one it starts, and marks the entries after
  a MAM refusal as not reached.
- The Queue page shows the forecast's and the last run's lines, hides a last-run line older than the entry's last move
  or resume, and says *No account read yet* without a read.
- An autograb, a list and Upgrade select everything they match with no `max_active_downloads`, and stop at it with one;
  with every unsat slot taken, a list still selects (the example above), and Download starts nothing.
- Download keeps a torrent queued while starting it would break its block's `unsat_buffer` (existing tests, checked).
- A list's page shows *Queued (number n of m)*.
- A hand match on a *Selected* side whose selection hasn't started replaces it in the queue, in its place.
- Download removes a selection whose book reached the library, and the list book becomes *Existing*.

## Upgrading

- Database migrations add the queue's order and the pause to the selections (phase 1), and the last Download
  outcome (phase 2); the waiting ones keep their current order, and none is paused.
- The *Why it waits* column fills in at once from the last account read; its *Last run* lines appear after the first
  Download run with the new version.
- Autograb, list and Upgrade runs no longer stop at the free unsatisfied-snatch slots: they queue everything that
  matches, up to the block's `max_active_downloads` (20 for an autograb that sets none). A long list can put
  many torrents on the Queue page at once; they download as the account allows, in the queue's order. Set
  `max_active_downloads` on a block to keep its share of the queue small.

## Order of work

Four PRs:

1. **Phase 1:** the queue's order, moving rows, selections by hand at the top, pausing and resuming (one and in bulk),
   the Queue page's filters and paging.
2. **Phase 2:** why a waiting entry waits: the forecast per entry, the last run's outcome, the Queue page's column.
3. **Phase 3:** selecting without the unsat budget, the autograb cap, a list's *Queued* status, swapping a waiting
   match.
4. **Phase 4:** the library check at Download.

Phase 2 comes before phase 3 on purpose: once the selecting jobs queue everything, the queue gets long, and the
reasons are what make a long queue readable.

## Decisions

1. **Selections by hand go to the top:** yes, for the Search page and the list and Following pages' download
   actions.
2. **Autograbs move too (a):** yes, with a default cap of 20 waiting selections for an autograb without
   `max_active_downloads`.
3. **A long queue at Download:** no change needed; runs are seen to scale well with 250+ waiting selections.
4. **A paused entry counts for `max_active_downloads`:** yes, so pausing doesn't let the same block queue more; Remove
   gives a book back.
5. **The reason is a forecast plus the last run**, not only the last run's stored outcome: a stored outcome goes stale
   as soon as rows are moved, paused or the account changes, while the forecast follows them on every page load.
