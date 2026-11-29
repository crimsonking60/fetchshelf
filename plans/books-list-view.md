# A list view on the Books page — implementation plan

Not an issue yet: written 2026-11-29.

## Context

The Books page shows books as a gallery: a grid of cards, each a cover with the title, authors, series and formats. That
suits browsing by cover, but not scanning many books at once or comparing them by language, library, size or when they
were added. This plan adds a second layout, a **list**: a table with one book per row, sortable columns and the same
paging. Two icons at the top switch between them, and the choice is remembered in a cookie.

## Complexity

**Small to medium**, one PR. The page's views, filters, search and paging stay as they are; the list is another
rendering of the same page of books, plus column sorting on the books the view already chose.

## Where it applies

To every view that shows books: *Recently added*, an author's books, a series' books, a list's books, a library's books,
and the *Titles* of a search. Views that list groups (Authors, Series, Lists, Libraries, and a search's matched authors
and series) have no gallery and are unchanged, and the switch isn't shown on them.

## The switch

- Two icon buttons at the right end of the views row (`nav.book-views`): a grid of four squares for the gallery, lines
  for the list. Inline SVG like the theme toggle's in `_Layout.cshtml`, no icon library. Each is a link with
  `aria-label` (*Gallery*, *List*) and `aria-current` on the one in use, and a `title` for the tooltip.
- A link carries `Layout=gallery` or `Layout=list`, keeping the view, filters, search and sort, and starting from page
  1 (the two layouts page differently, below).
- **Remembered:** `BooksLayoutCookie` (beside `PageSizeCookie`, same rules): a `Layout` in the address wins and is stored
  in `fs-books-layout` (path `/`, a year, `SameSite=Lax`, essential); without one, the cookie decides; without that,
  the gallery. An unknown value is ignored. `Layout` isn't added to the page's other links, so the cookie alone carries
  it from then on and an address shared from the list opens as the receiver's own choice.
- The htmx requests the page makes (the filters, the search while typing) read the same cookie, so the layout holds
  while filtering.

## The table

One row per book, in `#books-table`, marked `phone-cards phone-labels` so a phone shows each row as a card with the
column names, as other tables do (`phone-labels.js`).

| Column | Shows | Sortable |
|---|---|---|
| (cover) | A small cover, 40px high, or the title's initial as the gallery does; lazy-loaded | no |
| Title | The title, opening the book's dialog as a card does (`hx-get` of `/Books/Detail` `Partial`); `.phone-title` | yes |
| Authors | Every author, each linked to that author's books | yes, by the first |
| Series | "Name #2", linked to the series' books; on a series' own page, the number in that series | yes, by name, then number |
| Narrators | For audiobooks | no |
| Type | Audiobook, Ebook, … as `MediaTypeLabel` names them | yes |
| Formats | The format badges, as on a card | no |
| Language | The book's language | yes |
| Genres | With `genres = true` only; the first three, the rest on hover | no |
| Library | The `[[library]]` name | yes |
| Size | The book's files together, as `DownloadBudget.FormatBytes` writes sizes | yes |
| Added | When the book was linked, `<local-time>` with the date only | yes |

`BookCardViewModel` gets what the new columns need (narrators, media type, language, genres, library name, size, added),
or a `BookRowViewModel` beside it, built the same way from `CatalogBook`.

## Sorting

- The column headings use the existing `SortHeaderTagHelper` and `SortState`: `Sort` and `Dir` in the address, a first
  click in the column's natural direction (A-Z for text, largest and newest first for size and added), a second
  reversing it, the page number reset.
- **No sort chosen keeps the view's own order:** Recently added newest first, an author's and a series' books in series
  order, a list in the list's order, a search best match first. No heading is then marked.
- Sorting happens on the view's whole result, after the filters and before paging, so page 2 continues page 1's order.
  Ties keep the view's own order.
- The **Series** view already uses `Sort=size` for its groups. It lists groups, not books, so it never has the table;
  `RouteValues` keeps `Sort` and `Dir` on book views as well as there, and the Series view's own `Sort` stays as it is.
- The gallery has no headings, so it keeps the view's order. A sort chosen in the list stays in the address when
  switching to the gallery and is applied there too, so switching doesn't reorder the books.
  `plans/external-metadata.md` phase 1 plans a **Sort** choice for the gallery (by first published year among others);
  it should set the same `Sort` and `Dir`, so the two layouts share one order. A *Published* column joins the table then.

## Paging

The same pager (`_Pager`) and page-size choice. Rows are smaller than cards, so the list has its own remembered page
size: `PageSizeCookie` under `books-list`, beside the gallery's `books`, defaulting to 100. A page size chosen in one
layout doesn't change the other.

## Other parts

- `site.css`: the switch's two buttons (the current one marked as the views' current link is), and the table's small
  cover column. The table otherwise takes the site's table style.
- User guide, *Browsing your books*: the two layouts, the switch, the cookie, sorting by column. README's Untested list.

## Tests

`BooksPageTests`:

- The gallery by default; `Layout=list` shows the table and sets the cookie; the cookie alone shows the table on a later
  visit; `Layout=gallery` switches back and overwrites it; an unknown value leaves the cookie and the gallery as they
  were.
- The switch shown on book views and not on group views, linking to the same view with its filters and search.
- The table's columns, *Genres* only with `genres = true`; the title opening the dialog; authors and series linked.
- Each sortable column in both directions; ties keeping the view's order; no sort keeping each view's own order; page
  2 continuing page 1's order; the pager and the filters keeping the sort.
- The two page sizes remembered apart.
- The filters' htmx request answering with the table when the cookie says list.

A screenshot of the list, at desktop and phone width, before the PR.

## Left out

- Choosing which columns to show.
- Sorting by more than one column.
- A list layout for the group views, which are already lists.
- Remembering the layout per view: one choice for the whole page.
