# Plan: make names, actions and filters consistent across the pages

## Problem

A review of the pages (2026-12-30) found the same thing named, offered or filtered differently from page to page. Column
sorting, pagers, the bulk bar, the confirm dialogs and dropdowns that apply at once are already shared, and stay as they
are. The review read the markup and the code behind it; each step below is therefore also checked in a browser.

The work is three pull requests, in this order. Each stands on its own.

| PR | What | Size |
|---|---|---|
| 1 | Labels, and confirmation of **Remove record** | Small to medium |
| 2 | Missing actions and links | Medium |
| 3 | Filters | Medium |

No setting, stored value or address parameter changes in any of them. Only shown text does: `ComicBook` and `UseWedge`
stay as they are in config.toml, the database, exports and addresses, so bookmarks and configurations keep working.

## PR 1: labels and confirmation

### 1.1 One name per media type

`MediaTypeLabels.Of` becomes the only place that names a media type, with these names:

| Value | Label now, by page | New label everywhere |
|---|---|---|
| `ComicBook` | ComicBook; Comic Book / Graphic Novel; Comic book | Comic book |
| `PeriodicalEbook` | PeriodicalEbook; Periodical Ebook; Periodical (ebook) | Periodical (ebook) |
| `PeriodicalAudiobook` | PeriodicalAudiobook; Periodical Audiobook; Periodical (audiobook) | Periodical (audiobook) |

The short names fit the tables' narrow columns. The others (Audiobook, Ebook, Manga, Musicology, Radio) don't change.

- Delete `BookCardViewModel.MediaTypeLabel`; `_BookDetailPartial.cshtml` uses `MediaTypeLabels.Of`.
- Add `MediaTypeLabels.OfName(string)` for pages that hold the stored name; an unknown name is shown unchanged.
- Use the labels where the raw name is shown today:
  - `Torrents/_TorrentListPartial.cshtml` (Format column), `Torrents/Index.cshtml` (Media type filter) and its chip in
    `Torrents/Index.cshtml.cs`. The option's `value` stays the raw name; the options are sorted by label.
  - `Torrents/Detail.cshtml`, `Search/_HitDetailsPartial.cshtml`, `Queue/_SelectionDetailsPartial.cshtml` and
    `Lists/_MatchPreviewPartial.cshtml`.
  - `Lists/Edit.cshtml` (the grab block's tick boxes, in place of its regular expression).
  - `Statistics/StatisticsView.cs`, in place of `Spaced` for media types.
- The Config page keeps the raw names, as it shows what config.toml says.

### 1.2 Language names

`LanguageNameResolver.DisplayName` ("Brazilian Portuguese") replaces the raw name on the Torrents list, its Language
filter and chip, the torrent page, the Search and Queue details, the Edit metadata dropdown and Statistics. Books,
Following and the list editor use it already.

### 1.3 Cost names on the Queue

New `CostLabels.Of(string)` in `Pages/`, taken from `Events.IndexModel.CostLabel`, which is then removed:

| Stored | Shown |
|---|---|
| `Vip` | VIP |
| `PersonalFreeleech` | Personal freeleech |
| `GlobalFreeleech` | Global freeleech |
| `UseWedge` | Wedge |
| `TryWedge` | Wedge if one is left |
| `Ratio` | Ratio |

Used by the Queue's Cost column, the row's cost dropdown, the Cost filter, the selection's details and the cost in the
details of an Events row (`EventLabels.Details`). Posted and stored values stay as they are. The **By cost** table above
the queue keeps grouping the free kinds as *Free*.

### 1.4 Download or Select

With `download_after_selection = false`, Search says **Select** and **Wedge select**, while Following, To look at and the
Lists pages say **Download** for the same action. They get Search's wording, on the rows and in the bulk bars, from one
helper: `DownloadLabels.Plain(settings)` and `DownloadLabels.Wedge(settings)`. The progress text (`BulkOperation.Describe`)
says "Selection of 5 books" in that case. With the default setting nothing changes.

### 1.5 Remove record always asks

| Place | Now | New |
|---|---|---|
| Torrent page | **Remove record**, removes at once | **Remove record**, asks first; its note ends with "Asks first." |
| Library check | **Remove record**, removes at once | **Remove records**, asks first |
| Torrents, bulk | **Remove selected**, asks first | **Remove records**, asks first |

The torrent page asks: "Remove this torrent's record from Fetchshelf? Files are left as they are. Use Unlink instead to
keep the record." For a collection: "… and the records of its N books?". The Library check asks: "Remove the records of
{n} from Fetchshelf?". The confirm button says **Remove** in all three. This uses the existing `data-confirm` attributes.

**Remove selected** stays on Queue, Errors and Duplicates, where the row itself is what goes.

### 1.6 Other names

| Place | Now | New |
|---|---|---|
| Queue: filter and summary table | Picked by | Grabbed by |
| Queue: filter's empty choice | Picked by anyone | Grabbed by any job |
| Queue: selection details | Selected by | Grabbed by |
| Torrent page: Unlink's confirm button | Remove | Unlink |
| Torrent page: Unlink button | plain | red (`class="danger"`), as in the bulk bar |
| Follow's page: a find already in the library | Already owned | In the library |
| Search results: narrators | Narrated by | Narrators: |
| Series: **Auto** button | Auto | Change to Auto, when the series is followed already |
| Series: **Stop** button | Stop | Stop following, or Stop ignoring for an ignored series |
| Unsatisfied page: heading and title | Unsatisfied burndown | Unsats burndown |
| MAM API page: heading and title | MAM API | MAM API stats |
| Finds: header tick box (`aria-label`) | Tick all | Select all |
| Finds and lists: row tick box (`aria-label`) | Tick … | Select … |
| Torrents: Status filter | Unlinked by you | Unlinked by hand |

- "Grabbed by" is chosen because Events and Statistics use it, and it is what the stored field is called.
- The headings follow the menu, not the other way round, as the menu labels are documented defaults in `configuration.md`.
- *In the library* loses a nuance: the library may hold the book as another copy. The status keeps that as a `title`:
  "The library has this book, by this torrent or another copy".

### Tests and documentation

- New: `MediaTypeLabelsTests` and `CostLabelsTests`, each with a case for every enum value and an unknown one, so a value
  added later can't reach a page unnamed.
- New: the torrent page's and the Library check's **Remove record** carry `data-confirm`; Following and Lists say
  **Select** with `download_after_selection = false`.
- Updated for new text: `QueuePageTests` (the cost options' labels; their values stay), `BooksPageTests` (Comic book),
  `FollowPagesTests` (Already owned), `IndexPageTests` (Narrated by), `EventsPageTests`.
- `docs/user-guide.md`: the Queue, Following, Series, Torrents and Library check sections. The Queue section names the
  costs as shown, with the config.toml names beside them once.

## PR 2: missing actions and links

### 2.1 Download from the details

The details of a MAM torrent (`Search/_HitDetailsPartial.cshtml`, in the dialog and on its own page) get a button row
under the title, following the same rules as a result's row:

| State | Shown |
|---|---|
| In qBittorrent, unknown to Fetchshelf or only selected | **Import** |
| In qBittorrent and known | nothing; the *In Fetchshelf* line links to the torrent |
| None of its formats is wanted | *Can't download*, with the reason |
| Otherwise | **Download** and **Wedge download** |

How it works:

- The buttons in `_SearchResultRowPartial.cshtml` move to a new `_ResultActionsPartial.cshtml`, used by the row and by
  the details, so the rules exist once. `Search/DetailModel` builds a `SearchResultViewModel` from the record it has
  read already; opening the details makes no extra call to MAM.
- **Opened from Search:** the buttons post to the Search page's `Download` handler as the row's do, with the page's
  chosen category and qBittorrent. The dialog closes on the answer, so the message and the updated row are seen.
- **Opened from a follow's page or To look at:** the link passes `findId`, and the buttons post to
  `/Following/Index?handler=Download` with it. The `[follow]` category and the find's own status are then handled as by
  the row's button. **Dismiss** is offered too.
- **On the details' own page:** a plain post. It returns to the search with the message, or to the follow's page.
- The Queue's details dialog gets no buttons: its torrent is selected already.

### 2.2 Links between a book and its torrent

- **Torrent page:** an **Open in Books** link beside *Open on MAM* and *Open in Audiobookshelf*, when the book catalog has
  the id (`BookCatalogCache.Find`). Not on a collection linked as its books, whose table of books gets the link per row.
- **Book details:** *Torrent details* stays, and **Open on MAM** is added. `CatalogBook` gets
  the MAM id for it (`BookCatalogReader` fills it); there is no link for a book without one.

### 2.3 Names that lead somewhere

- **Book details:** genres link to `/Books?Genre=…` when `genres = true`, as they do on the torrent page to Torrents.
  `CatalogBook.GenreCategories` has the ids the links need; without `genres = true` the genres stay text.
- **Books gallery:** the authors and the series on a card become links to that author's or series' books, as in the list.
  *… more* still opens the book.
- **Queue details:** authors, narrators and series link to a MAM search for more, as in the Search details.

### 2.4 Editing and duplicates

- **Edit metadata:** a **Cancel** link beside **Save**, and "Back to the torrent" at the top, as the list and shelf
  editors have.
- **Shelf editor:** **Save** becomes the primary button, as in the other editors.
- **Duplicates:** a title opens the details dialog, with its link going to the details page for a new tab. *Open on MAM*
  is in the details. **Download** there answers with why it is refused while the other copy is as good. A "download anyway"
  is left out: it would go around the duplicate check and is a feature of its own.

### 2.5 "All matching" also for Remove on the Queue

**All N matching the filters** applies to moves and pauses, but **Remove selected** takes only the ticked rows.

- `OnPostRemoveSelectedAsync` takes `allMatching` and uses `TargetsAsync`, as `OnPostBulkAsync` does.
- `confirm.js` learns `data-confirm-all`: the text used when the form's `allMatching` box is ticked. The dialog then says
  "Remove all 152 torrents matching the filters from the download queue?", never the count of ticked rows.
- The box stays in the bulk bar, which shows once a row is ticked; the header's tick box is one click.

### Tests and documentation

- Details: which buttons show in each state in the table above; a download from Search, from a find (the find becomes
  Selected) and without htmx; the row's buttons unchanged after the move to the partial.
- Torrent page: **Open in Books** for a linked book, none for an unlinked one or a split collection.
- Queue: removal with `allMatching` takes rows on other pages and leaves those outside the filter; without it, only the
  ticked ones.
- `docs/user-guide.md`: the pages above, and "the arrows, pauses and removal" where *All matching* is described.
- In a browser: the dialog closing after a download, and the confirmation with *All matching* ticked.

## PR 3: filters

### Rules for every list

1. An empty choice of a filter on a property reads **Any …** ("Any language"). A **Show** dropdown, which picks a subset,
   keeps its "All …" ("All series", "All books").
2. **Clear filters** is shown beside the filters while one is in use, and in the empty message. It keeps the search text,
   the sort and the page size.
3. The empty message says "No … match the filters." while a filter or search is in use.
4. A list with a search box has the box first, then **Search**, then the filters.

### Changes by page

| Page | Change |
|---|---|
| Books | "All media types", "All languages" and "All genres" become "Any …". **Clear filters** in the filter row while Fiction, Media type, Language, Read or Genre is in use; it keeps the view, author, series, list or shelf shown. The empty message gets the same link, and keeps **Show every book** as the way out of the view. The Fiction filter's `aria-label` becomes "Fiction", as on Torrents. |
| Torrents | The empty message's **Clear filters** keeps the search text, as the one in the panel does. With only a search in use it reads **Clear the search**. |
| Series | **Clear filters** while Show isn't the default. Order: box, **Search**, Show. |
| Lists (a list's books) | **Clear filters** while Show or *Include books no longer on the list* is in use. |
| Events | "All types" becomes "Any type". **Clear filters** also in the empty message. |
| Errors | "All jobs" becomes "Any job". With a job chosen and nothing found, "No errors match the filters." with **Clear filters**, not "No errors." |
| Library check | "All libraries" becomes "Any library", also in the text that refers to it. |
| Queue | A search box for title and author, combined with the filters and with *All matching*. **Clear filters** also in the empty message. |
| Duplicates | A search box for title and author, sorting by Title and Skipped (newest first, as now), and the shared pager. |

The clear link and its rule become one partial, `Shared/_ClearFilters.cshtml` (page, route values without the filters,
whether any is in use), used by all of the above.

### Left as they are

- **Chips for the filters in use** stay on Torrents only: its panel folds, so they say what is hidden. On the other pages
  the dropdowns are always visible and show it themselves.
- **Books filters while typing**, as its catalog is in memory; Torrents, Series, Following, Queue and Duplicates keep the
  button.
- **Search** keeps its own pager and 100 results a page, as MAM does the paging, and its filters below the results, as
  they only hide rows.
- **Bulk Refresh** skips torrents edited by hand, while a torrent's own page asks: one question can't cover many edits.
- **Default page sizes** differ (25; 50 for job runs; 100 for the Queue), and each list remembers its own.

### Tests and documentation

- For each page in the table: the empty choice's text, **Clear filters** shown only while a filter is in use, and what its
  link keeps.
- Queue and Duplicates: the search by title and by author; the Queue's search with *All matching*; Duplicates' sorting,
  paging and removal on a later page.
- Updated: `GenreFilterPageTests` and `BooksPageTests` ("All …" to "Any …").
- `docs/user-guide.md`: the same sections, and the `/` shortcut's list of pages with a search box, here and in the
  footer: Search, Torrents, Books, Series, Following, Queue and Duplicates.

## Release notes

Under changes: the new labels, **Remove record** asking first, and *All matching* covering **Remove selected**. Under
Upgrading: nothing to do; names in config.toml and saved addresses are unchanged.
