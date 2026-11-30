# Recommended order of the open plans

Rewritten 2026-11-29, for the eight plans in `plans/` (not `plans/done/` or `plans/parked/`):

| Plan | What | Size |
|---|---|---|
| `bulk-split-choice.md` | A bulk *Split collections* action and a *Split choice* filter on the Torrents page | Small |
| `larger-mam-search-pages.md` | Up to 1000 results per MAM search request, so long lists take fewer requests | Small to medium |
| `watch-lists.md` | `mode = "watch"` on the list blocks: finds listed for review instead of downloaded | Medium |
| `books-list-view.md` | A table layout on the Books page beside the gallery, with sortable columns | Small to medium |
| `external-metadata.md` | Year, series, description, genres, pages and ISBN from Hardcover and Open Library, in six phases | Medium, then small |
| `shelves.md` | Shelves chosen by hand and magic shelves filled from rules, in four phases | Medium, large, then small |
| `grimmory-integration.md` | Using Grimmory on a Fetchshelf library: documentation first, a rescan and metadata push only if needed | Small, then optional |
| `other-download-clients.md` | Download clients behind an interface, then Transmission | Large |

The order follows four rules:

1. **Fix what exists before adding to it.** Small improvements to current features come first.
2. **Spare MAM.** A change that lowers the number of requests Fetchshelf makes comes before features that add searches.
3. **Lay the shared ground first.** Where two plans touch the same page or setting, the one that sets up how it works
   goes first, so the other builds on the result instead of reworking it.
4. **The largest refactor last,** as it touches the most code and nobody has asked for it yet.

Each step is one plan (or one phase of a plan), one feature branch and one pull request, as usual. Suggested release
points are marked.

## Step 0: checks that need no code (any time, the sooner the better)

Four plans start with a check whose answer decides how they are built:

| Check | Plan | Decides |
|---|---|---|
| ~~One MAM search with `perpage: 1000` and descriptions on, its time and size recorded~~ Done 2026-11-30 | `larger-mam-search-pages.md` | 1000 results per request |
| ~~A scratch Grimmory on a demo library: one book per folder, `cover.jpg` used, mixed formats in one folder, a Relink that moves a book, Fetchshelf's own files not shown as books~~ Done 2026-11-30 | `grimmory-integration.md` | What the documentation says (a read-only mount; moves lose progress); step 3 still open |
| ~~The Transmission RPC version that has `labels`~~ Done 2026-11-30 | `other-download-clients.md` | Transmission 4.1.0, JSON-RPC 2.0 only |
| ~~Hardcover's schema for the book, edition, series and genre fields~~ Done 2026-11-30 | `external-metadata.md` | The lookup's query: one per book |

## Phase 1: what is there

1. **`bulk-split-choice.md`**: collections split or kept whole one by one can be put back to what their library says,
   and found with a filter, without opening each.
2. **`larger-mam-search-pages.md`**: bookmark lists, `freeleech` and `mine` autograbs and full follow reads in a tenth
   of the requests. `max_pages` keeps its meaning. Its open questions (Follow's incremental read, a *Per page* choice on
   the Search page) are decided when it is taken up.

**Release point.**

## Phase 2: lists to look through

3. **`watch-lists.md`**: an award list or someone else's list read and matched as now, its finds waiting on the Lists
   pages for **Download** or **Dismiss**. It comes after the larger pages, as a watched bookmarks list reads the same
   pages.

**Release point.**

## Phase 3: the Books page

The Books page grows in three directions that share its views, its sort and its book rows. The order sets up the sort
first, then the data to sort by, then the collections built from both.

4. **`books-list-view.md`**: the table layout, the layout cookie, and `Sort` and `Dir` on every book view. This sets
   the sort mechanism the next two plans use.
5. **`external-metadata.md` phase 1**: the lookup and its record, sorting by first published year (in the table as a
   *Published* column, in the gallery through the same `Sort`), the torrent page's *Looked up* section.
6. **`shelves.md` phase 1**: shelves chosen by hand, the Shelves view (in both layouts), the dialog's checkboxes,
   **Put these on a shelf…**, OPDS. Its sorts include *First published* from step 5.

**Release point.**

7. **`shelves.md` phase 2**: magic shelves, the rule editor and its preview.
8. **`external-metadata.md` phase 2**: series suggestions on the Edit page and a Torrents filter.
9. **`external-metadata.md` phases 3 to 6**, each small, in any order: the year, pages and genres in the metadata files
   and OPDS; `description = "lookup"`; a missing ISBN filled in; the year set by hand.
10. **`shelves.md` phase 3**: more rule fields, each when wanted; `published` needs step 5.

**Release point.**

11. **`shelves.md` phase 4** (optional): a shelf mirrored as an Audiobookshelf collection. Only if wanted, as it writes
    to Audiobookshelf.

## Phase 4: other applications

12. **`grimmory-integration.md` step 1**: the user guide section on using Grimmory on a Fetchshelf library, written
    from step 0's check. Steps 2 (`[grimmory]`, a rescan after Link) and 3 (matching and metadata) only if the check
    shows they are needed; step 3 would push what `external-metadata.md` phase 3 writes into the metadata files.
13. **`other-download-clients.md`**: every qBittorrent user moved behind `IDownloadClient`, then Transmission; Deluge
    and rTorrent only when asked for.

**Release point.**

## Parked

Parked plans are left out of the order until they are taken up again.

- **`parked/email-notifications.md`**, parked 2026-11-17.
- **`parked/freeleech-awareness.md`**, parked 2026-11-18: MAM's API has no way to tell when a freeleech window is on.
- **`parked/5-Windows-version.md`** (#5), parked 2026-11-19: not built until someone who wants a Windows version, and
  can test it, turns up.

## Dependencies

| Plan | Needs first | Better after |
|---|---|---|
| `external-metadata.md` phase 1 | | `books-list-view.md` (the shared `Sort` and the *Published* column) |
| `external-metadata.md` phases 2 to 6 | Its phase 1 (the lookup record) | |
| `shelves.md` phase 1 | | `books-list-view.md` (both layouts and the sort for a shelf's books), `external-metadata.md` phase 1 (*First published*) |
| `shelves.md` phase 2 | Its phase 1 (the tables; `shelf` rules test plain shelves) | |
| `shelves.md` phase 3, `published` | `external-metadata.md` phase 1 | |
| `watch-lists.md` | | `larger-mam-search-pages.md` (a bookmarks list's pages) |
| `grimmory-integration.md` steps 2 and 3 | Its step 1 | `external-metadata.md` phase 3 (for step 3's metadata) |
| `other-download-clients.md` | | `bulk-split-choice.md` (one more bulk action on qBittorrent) |

## Plans that touch the same code

Done in the order above, each builds on the one before; done in parallel, they conflict here:

- **The Books page (`Pages/Books/Index`), its `RouteValues`, `Sort` and book rows:** `books-list-view.md`,
  `external-metadata.md` phase 1, `shelves.md` phases 1 and 2. The Series view's own `Sort=size` stays as it is.
- **`BookCatalog`, `CatalogBook` and `BookCatalogCache`:** `external-metadata.md` phase 1 (`PublishedYear`),
  `shelves.md` (shelves resolved against the cached catalog, outside it).
- **The OPDS start feed (`OpdsEndpoints`):** `shelves.md` phases 1 and 2, `external-metadata.md` phase 3
  (`<dc:issued>`).
- **The Link job (`LinkRunner`):** `external-metadata.md` (the lookup after covers, the metadata files rewritten),
  `grimmory-integration.md` step 2 (a rescan after a run), `other-download-clients.md` (every client call).
- **The torrent page and its Edit page:** `external-metadata.md` phases 1, 2 and 6, `bulk-split-choice.md` (the split
  choice's wording).
- **The MAM search pagers (`AutograbberRunner`, `MamBookmarksSource`, `FollowRunner`):** `larger-mam-search-pages.md`,
  then `watch-lists.md` (the bookmarks list in watch mode).
- **`ListImporter` and the Lists pages:** `watch-lists.md`, and `shelves.md` phase 3's `list` field, which reads list
  membership.
- **Every user of a torrent id as a qBittorrent hash:** `other-download-clients.md`. A book of a split collection has
  the id `<hash>-<n>`, and each such place asks qBittorrent with `CollectionBookId.HashOf`; the refactor keeps that
  mapping behind its interface.
