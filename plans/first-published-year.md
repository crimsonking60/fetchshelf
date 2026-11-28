# First published year — implementation plan

Not an issue yet: written 2026-11-28.

## Context

Fetchshelf keeps two dates for a book: `UploadTime`, when the torrent was uploaded to MAM, and `CreatedAt`, when
Fetchshelf first recorded it (the Books page's *Recently added*). Neither says when the book was written, so the Books
page can't sort an author's books, a list or a search by publication, and `metadata.json`, `metadata.opf` and the OPDS
entries have no date. MAM's search data has no publication date, so it has to come from elsewhere. Nothing in this plan
calls MAM.

The first use is **sorting on the Books page**; the metadata files, OPDS and the book's own page follow from the same
stored value.

## Complexity

| Phase | What | Complexity |
|---|---|---|
| 1 | Look the year up and store it; sort and show it on the Books page | **Medium**: a migration, two lookup sources, a per-run budget in the Link job, a setting, the page's sort, tests. About the size of the cover sources (#187, #189). |
| 2 | Write it into `metadata.json`, `metadata.opf` and the OPDS entries | **Small**: three builders and a rewrite of the metadata files when a year is found. |
| 3 | Set or correct it by hand on the torrent's Edit page | **Small**. |

Phase 1 is one PR; 2 and 3 can each be their own, in either order, once 1 is merged.

## Where the year comes from

The book's *first* publication, not the edition's: an ISBN or ASIN names one edition (a 2015 paperback of a 1983
novel), so a source is asked for the work the edition belongs to.

1. **Hardcover**, with the `[hardcover]` token: the edition with the book's ISBN or ASIN, then its book's
   `release_year`; else a search by title and author, matched as `HardcoverCoverSource` matches its covers, and the book's
   `release_year`. Hardcover's book is the work, so its year is the first publication. The field names
   (`books.release_year`, `books.release_date`, what `search` results carry) are checked against Hardcover's schema
   before writing the query.
2. **Open Library**, without a key: `/isbn/{isbn}.json` names the edition's work, whose `first_publish_date` is the
   year; else `/search.json` by title and author, the first result whose title and author match, with its
   `first_publish_year`. Requests spaced as the cover client spaces them (`OpenLibrarySpacing`, 3 seconds), on
   `openlibrary.org` rather than the covers host.
3. Audnexus is left out: its release date is the audiobook edition's, which for an older book is decades late.

Only the ISBN, ASIN, title and first author are sent, as for covers. A book whose title is a collection's
(`CollectionBookCount` set, an omnibus `1-3` series entry) is looked up by none: its year would be one of its books'.
A split collection's books are each looked up by their own title and author. Periodicals, musicology and radio are
left out.

Wrong matches are the main risk: a title search can find another book of the same name. A year is only taken from a
title search when the title matches as `ListLibraryMatcher` judges it and an author matches; the source and how it was
found are stored with it, so the book's page can say "1983, from Open Library by title" and a later Edit (phase 3) can
correct it.

## Phase 1: stored, sorted and shown

### Storage

`TorrentEntity` gets, through one migration:

- `PublishedYear` (`int?`): the year; null when not found or not looked up.
- `PublishedYearSource` (`string?`): `"Hardcover"`, `"Open Library"`, later `"Edited"`, with `" by ISBN"` / `" by title"`.
- `PublishedYearCheckedAt` (`DateTimeOffset?`): when it was last looked up; null to look it up.

It isn't part of `MetadataJson`, which is MAM's data and is rewritten by **Refresh**. **Refresh** and **Refresh and
relink** clear `PublishedYearCheckedAt` so the book is looked up again; an edited year (phase 3) is kept.

### The lookup (`PublishedYearWriter`, Data/Organizer, beside `CoverWriter`)

- An `IPublishedYearSource` per service, like `ICoverSource`: `CanFind(query)` and `FindAsync(query)`, with the same
  refused/deferred exceptions, so one service refusing ends its lookups for the run and the next run tries again.
- Run by the Link job after covers, for linked books with `PublishedYearCheckedAt` null, newest first, at most
  `published_years` per run. A book found or not found is marked checked; a book not found is looked up again after 90
  days, as a source may have it by then.
- Takes no `LibraryWriteGate` in phase 1, as it writes no files.

### Setting

Top-level `published_years` (`0` to `100`, default `0`): how many books each Link run looks up. `0` looks up none, so
nothing is sent anywhere until it is set. `5-everything.toml` gets it; `ConfigValueValidator` checks the range.

### Books page

- A **Sort** choice on the book views: *Recently added* (the default for that view), *Published, oldest first*,
  *Published, newest first* and *Title A-Z*. The Authors view's books keep series order by default, the Series view
  series order, a list the list's order, a search best match first; each can be sorted the other ways too. Books
  without a year come last, newest added first among them.
- The book's dialog and page show *First published 1983*, with its source in the details.
- `CatalogBook` gets `PublishedYear`; `BookCatalogReader` reads it.

### Tests

- Each source against a fake server: by ISBN (the edition's work, not the edition), by title and author, no match, a
  title that matches but an author that doesn't, refused and deferred answers.
- `PublishedYearWriter`: the budget, newest first, collections and periodicals left out, a not-found book looked up
  again after 90 days, Refresh clearing the check but not an edited year.
- `BookCatalog` and the Books page: the sorts, books without a year last, the default per view.
- Config: the range, the example file.

## Phase 2: metadata files and OPDS

- `metadata.json`: `publishedYear` (Audiobookshelf's own field, a string such as `"1983"`).
- `metadata.opf`: `<dc:date>1983</dc:date>`.
- OPDS entries: `<dc:issued>1983</dc:issued>`.
- When a book's year is found or changes, its metadata files are rewritten, under `LibraryWriteGate` as the Link job's
  other writes, and Audiobookshelf's item gets it through the existing metadata push.

## Phase 3: by hand

The torrent's **Edit** page gets a *First published* field. A year entered there is stored with source `"Edited"` and
never replaced by a lookup or cleared by Refresh; emptying the field lets the lookup find one again.

## Left out

- A full publication date. A year is enough to sort by, and sources often have only the year.
- Audiobookshelf's own *published year* as a source: it is only for books in Audiobookshelf, and is what its own match
  found.
- Sorting the Series and Torrents pages by year.
