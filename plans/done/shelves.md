# Shelves — implementation plan

Not an issue yet: written 2026-11-29.

**Phase 1 done** (#269, 2026-12-01). Beyond what is planned below: the Shelves view is always shown, so the first
shelf is found; and the Books page's name lists run down one column until each would hold 20 names. Left out: a book's
details offering its other format alongside, and the media type and genre filters in the Shelves view's counts.

**Phase 2 done** (#273, 2026-12-01). Beyond what is planned below: the narrator and series fields also have `contains`
and `is_not_empty`, and Genre and Main category are offered only with `genres = true`. A new magic shelf starts with one
empty rule; the editor refuses to save a rule with a value missing.

**Phase 3 done** (#274, 2026-12-01): `published`, `series_gaps`, `list` and `came_from` (as *Grabbed by*, with every
follow as one choice and *Not grabbed by Fetchshelf*).

**Phase 4 done** (#278, 2026-12-01). Beyond what is planned below: a shelf is switched on with *In Audiobookshelf* on
its page, plain or magic; it is one collection per Audiobookshelf library holding its books (a collection holds one
library's); a collection with no books left is deleted and made again later, as Audiobookshelf keeps none empty; and the
collections Fetchshelf made are tracked apart from the shelf, so a deleted shelf's are deleted at the next run.

## Context

The Books page groups the library by author, series, list and library, but there is no way to keep a collection of
books chosen by hand ("Read next", "Holiday", "For the kids"), nor a saved selection that keeps itself up to date ("Fantasy
audiobooks added this year", "Unfinished series in Norwegian"). Grimmory has both, as **shelves** and **magic shelves**,
and this plan takes its model where it fits Fetchshelf.

## How Grimmory does it

- **Shelves** (`shelf` table, `book_shelf_mapping` join table): a name, an icon, a sort (field and direction), a public
  flag, an owner. Books are put on and taken off shelves in bulk (`POST /books/shelves` with books, shelves to assign
  and shelves to unassign), from a book's menu or a selection of books.
- **Magic shelves** (`magic_shelf` table): a name, an icon, a public flag and `filter_json`, a rule tree. A group has a
  `join` (`and`/`or`) and `rules`, each either a rule or a nested group. A rule is a `field`, an `operator` and a `value`
  (or `valueStart`/`valueEnd`). Around 50 fields, from title, authors, series, language and file type to ratings,
  reading progress and series status. Operators by kind: text (`equals`, `contains`, `starts_with`, …), number and
  date (`greater_than`, `in_between`, …), relative dates (`within_last`, `older_than`, `this_period`), collections
  (`includes_any`, `includes_all`, `excludes_all`), presence (`is_empty`, `is_not_empty`).
- Nothing is stored per book for a magic shelf: the rule tree is turned into a database query each time the shelf is
  opened (`BookRuleEvaluatorService` builds a JPA `Specification`), so the shelf is always current.
- A magic shelf can test membership of a plain shelf (`shelf` field). Both kinds appear in the OPDS catalog, each as its
  own navigation feed.
- The editor is a rule builder in the browser: groups with an and/or switch, rows of field, operator and value whose
  inputs change with the field's type, and nested groups.

## What Fetchshelf takes, and what it leaves

Taken: the two kinds, the rule tree's shape (groups with `and`/`or`, nested; rules of field, operator, value), the operator
kinds, evaluation on demand so a magic shelf is never stale, a magic shelf testing a plain shelf, and both in OPDS.

Left: owners, public flags and permissions (Fetchshelf has one user), icons, and the fields Fetchshelf has no data for
(ratings, reading progress, read status, moods, age ratings, page counts until there is a source for them). Grimmory's
rules become SQL; in Fetchshelf they don't need to: the whole library is already in memory as the `BookCatalog`
(cached for a minute by `BookCatalogCache`), so rules are evaluated against it in plain C#, in Core, without I/O, and
can be unit-tested as such.

## Complexity

| Phase | What | Complexity |
|---|---|---|
| 1 | Shelves: tables, creating and deleting them, putting books on and taking them off from the Books page, a **Shelves** view, OPDS | **Medium** |
| 2 | Magic shelves: the rule model and its evaluation, the rule editor, a preview while editing, Books page and OPDS | **Large**: the editor is most of it |
| 3 | More rule fields from other data: list membership, how a book came (autograb, list, follow, Search page), series gaps, first published year | **Small to medium**, field by field |
| 4 | Optional: a shelf mirrored as an Audiobookshelf collection | **Medium** |

Phase 1 first, as one PR; phase 2 builds on its tables and pages; phase 3's fields each as they are wanted.

## The data

Shelves are the user's own content, like follows and edited metadata, so they live in the database, not in
`config.toml`. Two tables, one EF migration:

- `Shelves`: `Id`, `Name` (unique, both kinds together), `Kind` (`Manual`, `Magic`), `RulesJson` (magic only), `Sort`,
  `Position` (the order shelves are listed in), `CreatedAt`, `UpdatedAt`.
- `ShelfItems`: `ShelfId` (cascade delete), `TorrentId` (the book's record: a torrent, or a split collection's book;
  cascade delete, so **Remove record** takes the book off its shelves), `AddedAt`. Primary key (`ShelfId`, `TorrentId`).

A book is one format of one copy, as on the Books page: an audiobook and its ebook are two books and are put on a shelf
apart. The book's dialog offers the other format alongside when the library has it.

What happens to a book on a shelf:

| Event | Effect |
|---|---|
| Replaced by a better copy | The shelf shows the better copy: `ReplacedWithTorrentId` is followed when shelves are read, as `ListShelfReader` does (at most 10 steps). Nothing is rewritten. |
| Unlinked | Out of the catalog, so not shown; the item stays, and the book is back on its shelves if linked again. |
| Remove record | Taken off every shelf (cascade). |
| Split collection relinked | Its books keep their record ids (`LinkRunner` reuses them), so they stay on their shelves. Undoing a split deletes the books' records, and with them their shelf items. |

### Read per request, not cached

Shelves change with every click, while the catalog is cached for a minute and re-reading it is the expensive part. So
shelves are kept out of `BookCatalog`: each request reads `Shelves` and `ShelfItems` (small tables) and resolves them
against the cached catalog, and magic shelves are evaluated against it. A book put on a shelf then shows there at once;
the catalog cache needs no invalidation. `ShelfReader` (Data/Catalog) does the reading; `ShelfResolver` (Core/Catalog)
the resolving, given the catalog, the items and the replacement chains.

## Phase 1: shelves

### Books page

- A **Shelves** view after Lists, shown when a shelf exists, as the Lists view is: each shelf with its book count, in
  `Position` order, filtered while typing like Authors and Series. The media type, genre and fiction filters apply.
- A shelf opens its books in the shelf's sort, with **Rename**, **Sort**, **Delete** (asks first; the books themselves
  are untouched) and, on each book, **Take off this shelf**.
- **New shelf** on the Shelves view: a name.
- Sorts: *Added to the shelf* (newest first, the default), *Title*, *Author*, *Series order*, *Recently added to the
  library*; *First published* once `plans/external-metadata.md` phase 1 is in.
- **Putting a book on a shelf**: the book's dialog and page get a *Shelves* row, one checkbox per shelf (htmx, saved
  on change), and a **New shelf…** that creates one and puts the book on it.
- **Putting many at once**: every book view (an author, a series, a list, a search, with its filters) gets **Put these
  on a shelf…**, which puts every book the view shows, all pages, on the chosen shelf. This is how a whole series goes
  on a shelf. Taking many off is left out of phase 1; deleting the shelf or taking books off one by one covers it.

### OPDS

The start feed (whole catalog and each library's) gets **Shelves** when a shelf has an ebook there: `/shelves`
(navigation) and `/shelves/books?id=` (acquisition), in the shelf's sort, as `/lists` is. Magic shelves join them in
phase 2.

### Other parts

- The Backup job copies the database, so shelves are backed up with no change.
- User guide: *Shelves* under *Browsing your books*, and the OPDS passage. README's Untested list.

### Tests

- `ShelfResolver`: books in the shelf's sort, a replaced copy shown as its better one, an unlinked one left out, the
  filters narrowing a shelf.
- Data: cascade on **Remove record**; a split collection's books kept through a relink.
- Books page: the Shelves view and its counts, a shelf's books, the checkboxes in the dialog, **Put these on a
  shelf…** taking every page of a series, rename, sort and delete.
- OPDS: the start feed's *Shelves*, a shelf of only audiobooks left out.

## Phase 2: magic shelves

### The rules

Stored as `RulesJson`, in Grimmory's shape with a version, so a later change can be read alongside the old:

```json
{
  "version": 1,
  "join": "and",
  "rules": [
    { "field": "media_type", "operator": "equals", "value": "Audiobook" },
    { "field": "genre", "operator": "includes_any", "value": ["Fantasy", "Science Fiction"] },
    { "join": "or", "rules": [
      { "field": "added", "operator": "within_last", "value": 6, "unit": "months" },
      { "field": "shelf", "operator": "includes_any", "value": [3] }
    ] }
  ]
}
```

`ShelfRule` (Core/Catalog) models it; `ShelfRuleEvaluator` (Core/Catalog) tests a `CatalogBook` against it, given the
current time and the plain shelves' items. An empty group matches every book; a rule naming something that no longer
exists (a library renamed, a shelf deleted) matches nothing, and the editor and the shelf say which rule that is.

The fields, from what `CatalogBook` has:

| Field | Kind | Operators |
|---|---|---|
| `title`, `description` | text | `contains`, `does_not_contain`, `equals`, `starts_with` |
| `author`, `narrator` | names | `includes_any`, `excludes_all`, `contains` (part of a name), `is_empty` |
| `series` | names | `includes_any`, `excludes_all`, `is_empty`, `is_not_empty` |
| `series_number` | number | `equals`, `less_than`, `greater_than`, `in_between` |
| `media_type` | one of | `equals`, `not_equals` |
| `language` | one of | `includes_any`, `excludes_all` |
| `genre` | MAM's genres | `includes_any`, `includes_all`, `excludes_all` (with `genres = true`; without it there are none to test) |
| `fiction` | one of | `equals` |
| `library` | `[[library]]` names | `includes_any`, `excludes_all` |
| `format` | file extensions (`m4b`, `epub`, …) | `includes_any`, `excludes_all` |
| `size` | number (MB) | `less_than`, `greater_than`, `in_between` |
| `added` | date | `within_last`, `older_than`, `in_between` |
| `shelf` | plain shelves | `includes_any`, `excludes_all` |

`shelf` names plain shelves only, as in Grimmory: a magic shelf testing another magic shelf could loop.

### The editor (`Pages/Shelves/Edit`)

Server-rendered, as the rest of Fetchshelf: the rule tree is a form, and each change (add a rule, add a group, remove
one, change a field, which changes the operators and the value's input) posts the form through htmx and gets the
editor back re-rendered, without saving. The value's input follows the field: a text box, a number, a date, a pick
from the known values (languages, genres, libraries, formats, shelves), or a list of names with suggestions from the
catalog's authors, narrators and series.

- **Preview** beside it, on every change: how many books match and the first few, so a rule can be tried before it is
  saved.
- Nested groups to any depth, as in Grimmory; the editor indents them.
- **Save** stores the rules; **New magic shelf** on the Shelves view opens the editor empty. A magic shelf's page has
  **Edit rules** in place of the take-off buttons, and no checkbox in a book's dialog (its books aren't put there).

### Books page and OPDS

Magic shelves are listed with the plain ones in the Shelves view, marked as magic, and open the same way, with their
own sort (no *Added to the shelf*). OPDS lists them with the others.

### Tests

- `ShelfRuleEvaluator`: each field and operator, `and`/`or`, nested groups, an empty group, a rule naming something gone,
  relative dates against a fixed clock, `shelf` against plain shelves.
- `ShelfRule`: reading and writing the JSON, an unknown field or operator refused with what it was.
- The editor: adding and removing rules and groups, a field change resetting its operator and value, the preview's
  count, saving.
- Books page and OPDS: a magic shelf's books, kept current as books are added.

## Phase 3: more fields

Each a small addition to `ShelfRuleEvaluator` once its data is read with the catalog or the shelves:

- `list`: on a configured list, from `BookCatalog.Lists`.
- `came_from`: how the book came, from the grabbed event's grabber name: an autograb by name, a list, a follow, the
  Upgrade job, the Search page.
- `series_gaps`: the book's series has gaps in the library, as the Series page finds them.
- `published`: the first published year, after `plans/external-metadata.md` phase 1.

## Phase 4: Audiobookshelf collections (optional)

Audiobookshelf has collections. A shelf could be mirrored as one, kept in step by the Audiobookshelf job: created,
renamed and filled from the shelf's audiobooks that Audiobookshelf has, by the item ids Fetchshelf already matches.
Only if wanted: it writes to Audiobookshelf, and a collection edited there would be overwritten.

## Left out

- Owners, public shelves and permissions; icons.
- Ordering a shelf by hand (dragging books into place): the sorts cover it for now.
- Ratings, reading progress and read status as rule fields: Fetchshelf has no such data.
- Shelves in `config.toml`: they are content edited from the pages, not settings.
- Exporting and importing rules.
