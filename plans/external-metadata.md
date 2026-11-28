# Metadata from Hardcover and Open Library — implementation plan

Not an issue yet: written 2026-11-28. Replaces the narrower *first published year* plan written the same day.

## Context

A book's metadata is MAM's: what the uploader entered. Fetchshelf keeps two dates (`UploadTime` on MAM, `CreatedAt` when
recorded), neither of them when the book was written, so the Books page can't sort by publication. MAM's series are
often missing, in the title, or wrong, which leaves books out of reading order, out of the Series page's gaps and out
of following. MAM's description is the uploader's HTML, often with release notes or narrator credits mixed in. Its
genres are broad categories.

Hardcover and Open Library have this data for most books. One lookup per book can fetch all of it, store it apart
from MAM's metadata, and let each use take what it needs: sorting first, then series suggestions, descriptions and the
metadata files. Nothing in this plan calls MAM.

## Complexity

| Phase | What | Complexity |
|---|---|---|
| 1 | The lookup and its stored record; sort by first published year on the Books page, and the book page showing what was found | **Medium**: a table and migration, two sources, a per-run budget in the Link job, a setting, the page's sort, tests. About the size of the cover sources (#187, #189). |
| 2 | Series suggestions: shown on the torrent page and offered on its Edit page; books without a series listed for review | **Medium**: the matching of a suggestion to MAM's series, the Edit page, a review list, relinking. |
| 3 | The year, pages and genres in `metadata.json`, `metadata.opf` and OPDS; the files rewritten when a lookup finds something | **Small** |
| 4 | Description: a setting to prefer the looked-up one, wherever a description is used | **Small** |
| 5 | A missing ISBN filled in from the lookup, for covers and list matching | **Small** |
| 6 | The year set or corrected by hand on the Edit page | **Small** |

Phase 1 first, as one PR; the others build on its record and can follow in any order, each its own PR.

## What is fetched

| Field | Use | From |
|---|---|---|
| First published year | Sorting; metadata files; OPDS | Hardcover's book (the work); else Open Library's work |
| Series and number | Suggestions for books with none or a doubtful one (phase 2) | Hardcover only: Open Library's series are free text, rarely set |
| Description | Preferred over MAM's when set to (phase 4) | Hardcover only |
| Genres | Shown; metadata files | Hardcover's genre tags, the most used few, only from its genre list; Open Library's subjects are too noisy |
| Page count | Shown; `metadata.opf` | The matched edition: Hardcover, else Open Library |
| ISBN | Filling a missing one (phase 5) | The matched edition: Hardcover, else Open Library |
| The source's own id | Looking the same book up again; a link to it | Hardcover book id, Open Library work key |

Ratings are left out: opinion data, and not needed for any of the uses.

## The sources

**Hardcover first**, with the `[hardcover]` token: the only one with structured series and positions, and the cleanest
year and description. **Open Library second**, without a key, only for the year, pages and ISBN when Hardcover has no
match or there is no token: the broadest coverage, but its series, descriptions and subjects are too uneven to use.

1. **Hardcover:** the edition with the book's ISBN or ASIN, then its book; else a search by title and author, matched as
   `HardcoverCoverSource` matches its covers. One query reads the book's `release_year`, `description`, series with
   positions, genre tags and the edition's pages and ISBNs. Spaced a second apart, as the cover source is. Its API is
   officially beta: the field names are checked against its schema before writing the query, and a changed answer
   fails that source for the run rather than storing nonsense.
2. **Open Library:** `/isbn/{isbn}.json` names the edition and its work, whose `first_publish_date` gives the year;
   else `/search.json` by title and author, the first result whose title and author match, with `first_publish_year`
   and its edition's pages and ISBN. On `openlibrary.org`, spaced as `OpenLibrarySpacing` (3 seconds), with
   Fetchshelf's generic user agent.
3. Audnexus is left out: its dates are the audiobook edition's, decades late for an older book.

Only the ISBN, ASIN, title and first author are sent, as for covers. A title search counts only when the title matches as
`ListLibraryMatcher` judges it and an author matches. How the book was matched (`by ISBN`, `by ASIN`, `by title`) is
stored, and title matches are what phase 2 treats with most care.

Looked up: linked ebooks, audiobooks, comics and manga, including each book of a split collection by its own title and
author. Not looked up: a torrent that is itself a collection (`CollectionBookCount`, an omnibus `1-3` entry), as the
answer would be one of its books'; periodicals, musicology and radio.

## Phase 1: the lookup, the record, sorting by year

### Storage

A new table, `BookLookups`, one row per torrent (`TorrentId`, cascade delete), apart from `MetadataJson`, which is MAM's
and is rewritten by **Refresh**:

- `Source` (`Hardcover`, `Open Library`), `MatchedBy` (`isbn`, `asin`, `title`), `ExternalId`;
- `PublishedYear`, `Pages`, `Isbn`, `Description`, `SeriesJson` (name, position, as Hardcover gives them),
  `GenresJson`;
- `CheckedAt`: when looked up, found or not. A row with no `Source` is a book not found.

A torrent with no row is looked up. **Refresh** and **Refresh and relink** delete the row, so the book is looked up again
with its new metadata. A book not found is looked up again after 90 days; one found, after a year, as sources improve.

### The lookup (`BookLookupWriter`, Data/Organizer, beside `CoverWriter`)

- An `IBookLookupSource` per service, like `ICoverSource`: `CanFind(query)` and `FindAsync(query)`, with the same
  refused and deferred exceptions, so a service that refuses or asks to slow down is left alone for the rest of the run.
- When Hardcover finds the book but has no year, Open Library is asked for the year alone.
- Run by the Link job after covers, for linked books without a current row, newest first, at most `metadata_lookups` per
  run. Writes no library files in phase 1, so it doesn't take `LibraryWriteGate`.
- Each run's lookups are counted in the Link job's summary, as covers are.

### Setting

Top-level `metadata_lookups` (`0` to `100`, default `0`): how many books each Link run looks up. `0` looks up none, so
nothing is sent anywhere until it is set. `5-everything.toml` gets it; `ConfigValueValidator` checks the range.

### Books page

- A **Sort** choice on the book views: *Recently added*, *Published, oldest first*, *Published, newest first*, *Title
  A-Z*. Each view keeps its own order as the default: Recently added newest first, an author's and a series' books in
  series order, a list in the list's order, a search best match first. Books without a year come last, newest added
  first among them.
- `CatalogBook` gets `PublishedYear`; `BookCatalogReader` joins `BookLookups`.
- The book's dialog and page show *First published 1983*.

### Torrent page

A *Looked up* section: the source with a link to the book there, how it was matched, and what was found (year, series,
pages, genres, ISBN), with **Look up again**, which deletes the row.

### Tests

- Each source against a fake server: by ISBN (the work's year, not the edition's), by ASIN, by title and author, no
  match, a title that matches with an author that doesn't, an answer missing the expected fields, refused and deferred
  answers; Open Library asked for the year alone when Hardcover has none.
- `BookLookupWriter`: the budget, newest first, collections and periodicals left out, a split collection's books each
  by their own title, not-found books after 90 days, found ones after a year, Refresh deleting the row.
- `BookCatalog` and the Books page: the sorts, books without a year last, each view's default.
- Config: the range, the example file.

## Phase 2: series suggestions

The most valuable field, and the one that can do harm: a book's series decides its folder, so a looked-up series is
never applied on its own.

- A suggestion is a series from the lookup that MAM's metadata lacks, or whose number differs. A series name differing
  only in spelling (`Discworld` vs `Discworld (Rincewind)`) counts as the same when its key matches, or when Hardcover's
  is MAM's with a sub-series in brackets.
- The torrent page shows it; the **Edit** page offers *Use Hardcover's series: Discworld #4*, which fills in the series
  field as typed by hand. Saving and relinking then works as for any edit.
- A **Series suggestions** filter on the Torrents page lists the linked books with one, so a collection's books, say,
  can be reviewed together. Bulk applying is left out of this phase: each suggestion is looked at.
- Title matches are marked as such, as they are the likeliest to be another book.

## Phase 3: in the metadata files and OPDS

- `metadata.json`: `publishedYear` (Audiobookshelf's field, a string such as `"1983"`); the looked-up genres added to
  MAM's when `genres = true`.
- `metadata.opf`: `<dc:date>`, and the pages as `calibre:` metadata where Calibre has a field for them.
- OPDS entries: `<dc:issued>`.
- When a lookup stores something these use, the book's metadata files are rewritten, under `LibraryWriteGate` like the
  Link job's other writes, and Audiobookshelf's item gets it through the existing metadata push.

## Phase 4: description

A top-level `description` setting, `"mam"` (default, as now) or `"lookup"`: with `"lookup"`, the looked-up description
is used where there is one, in `metadata.json`, `metadata.opf`, the Audiobookshelf push, OPDS and the book's dialog;
MAM's where there is none. The torrent page shows both.

## Phase 5: a missing ISBN

A book whose MAM metadata has no ISBN gets the matched edition's, only when it was matched by ASIN or by title and the
edition is of the book's format. Stored in the lookup row, not in MAM's metadata, and used by covers and by list
matching (`ListLibraryMatcher`'s identifier check), which both read it from there.

## Phase 6: the year by hand

The **Edit** page gets *First published*. A year entered there is stored with source `Edited` and kept through
**Refresh** and later lookups; emptying the field lets the lookup find one again.

## Left out

- Ratings, publishers, a full publication date (a year is enough to sort by, and sources often have only the year).
- Open Library for series, descriptions or genres.
- Audiobookshelf's own metadata as a source: only for books in Audiobookshelf, and what its own match found.
- Applying series suggestions in bulk, and sorting the Series and Torrents pages by year.
