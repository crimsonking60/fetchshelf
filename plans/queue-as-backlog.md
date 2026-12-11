# The queue as the backlog: select everything, order the queue, let Download decide when — implementation plan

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
3. **A torrent taken off the queue gives its book back**: a list book is matched again, as today.
4. **Download checks the library at start**, as a book can reach it by another route while its torrent waits.

## Design

### 1. The queue's order (phase 1)

- `SelectedTorrentEntity` gets `Position` (`double`, not null). A migration fills it from `CreatedAt` order for the
  waiting rows (1, 2, 3, …). `double` lets a move put a row between two others without renumbering the rest; a
  renumbering pass runs when two neighbours get too close (a gap under 1e-9).
- New selections go to the bottom (`max + 1`), except **selections by hand** (the Search page, a list's or Following's
  **Download**, `JobNames.ManualSearchGrabber` and the list/follow pages' download actions): they go to the **top**
  (`min − 1`), as they are what someone is waiting for. Open question 1.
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

### 2. Selecting without the unsat budget (phase 2)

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
everything that matches. Two ways (open question 2):

- **a.** Autograbs move too, and an autograb without `max_active_downloads` gets a default cap of 20 waiting
  selections, written in the guide and shown by `--check-config`.
- **b.** Autograbs keep the unsat budget at selection; lists, Follow and Upgrade move.

The plan assumes **a**: one rule for every block, and a cap that is visible in config.

### 3. A list book in the queue (phase 2)

- A list book whose torrent waits in the queue keeps its status *Selected*, but the list's page says *Queued
  (number 12 of 40)* and links the row on the Queue page, instead of *Selected*.
- **Remove** on the Queue page already makes the list's next run search the book again (`ListImporter`: a *Selected*
  side whose selection was removed is lost and reset). Nothing to change; a test pins it.
- A waiting list torrent can be swapped for a better match: matching by hand (#308, #309) is allowed on a side that is
  *Selected* while its selection hasn't started. The old selection is removed from the queue and the new one takes its
  place in the order. Today `ListItemSideStatus.CanMatchByHand` leaves *Selected* out, so a hand match on such a side is refused.

### 4. Download checks the library at start (phase 3)

- Before fetching the torrent file, `DownloadRunner` asks `SelectionRunner`'s library check (the same one that gives
  `SelectionOutcome.DuplicateOfLibrary` at selection) whether the book is now in the library in that format. If so,
  the selection is removed with the reason "already in the library", an event is written, and a list book gets
  *Existing*, as at selection.
- Same for a torrent recorded since it was selected (the same MAM id in `Torrents`).

### 5. Settings and docs

- No new setting, except the autograb default cap with **a** (a constant, documented, not configurable unless asked).
- `docs/configuration.md`: `unsat_buffer` and `max_active_downloads` rows say where each applies (Download;
  selection).
- `docs/user-guide.md`: the Queue page's row and a short "How the queue works" section: everything matched is queued,
  Download starts it in the queue's order when the account allows, selections by hand go to the top, and how to move
  rows.
- `README.md` Untested list: the queue's order and moving rows, and selecting without the unsat budget.

## Tests

- `SelectionQueue.PendingAsync` follows `Position`; ties by `CreatedAt`.
- The migration numbers waiting rows in `CreatedAt` order.
- Moving: top, bottom, up, down, and bulk moves keep the ticked rows' order; a started row can't be moved; renumbering
  when gaps get too small keeps the order.
- A selection by hand goes to the top; a job's selection to the bottom.
- An autograb, a list and Upgrade select everything they match with no `max_active_downloads`, and stop at it with one;
  with every unsat slot taken, a list still selects (the example above), and Download starts nothing.
- Download keeps a torrent queued while starting it would break its block's `unsat_buffer` (existing tests, checked).
- A list's page shows *Queued (number n of m)*.
- A hand match on a *Selected* side whose selection hasn't started replaces it in the queue, in its place.
- Download removes a selection whose book reached the library, and the list book becomes *Existing*.

## Upgrading

- A database migration adds the queue's order to the selections; the waiting ones keep their current order.
- Autograb, list and Upgrade runs no longer stop at the free unsatisfied-snatch slots: they queue everything that
  matches, up to the block's `max_active_downloads` (with **a**: 20 for an autograb that sets none). A long list can put
  many torrents on the Queue page at once; they download as the account allows, in the queue's order. Set
  `max_active_downloads` on a block to keep its share of the queue small.

## Order of work

Three PRs:

1. **Phase 1:** the queue's order, moving rows, selections by hand at the top, the Queue page's filter and paging.
2. **Phase 2:** selecting without the unsat budget, the autograb cap, a list's *Queued* status, swapping a waiting
   match.
3. **Phase 3:** the library check at Download.

## Open questions

1. **Selections by hand at the top?** Proposed: yes, for the Search page and the list and Following pages' download
   actions. The alternative is the bottom, as now, and moving them by hand.
2. **Autograbs: a or b?** Proposed: a, with a default cap of 20.
3. **A long queue at Download.** `DownloadRunBudget` tracks the account's limits through one run; it caps nothing by
   count. To check before phase 2: whether a run goes through every waiting row when the account is full, and what
   that costs with hundreds waiting (rows read, and MAM calls, which should be only for torrents it starts).
