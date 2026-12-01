# A list view on the Books page — implementation plan

Not an issue yet: written 2026-11-29, updated 2026-12-01 for the Books page's views, Sort and filters (#256, #257,
#259).

## Context

The Books page shows books as a gallery: a grid of cards, each a cover with the title, authors, series and formats. That
suits browsing by cover, but not scanning many books at once or comparing them by language, library, size or when they
were added. This plan adds a second layout, a **list**: a table with one book per row, sortable columns and the same
paging. Two icons beside the filter box switch between them, and the choice is remembered in a cookie.

## Complexity

**Small to medium**, one PR. The page's views, filters, filter box and paging stay as they are; the list is another
rendering of the same page of books. The **Sort** dropdown and `CatalogSort` from #256 already sort a view's books
before paging, so the column headings add sorts to them rather than a sorting of their own.

## Where it applies

To every view that shows books (`ShowsBooks`): *All books*, and an author's, a narrator's, a series', a list's and a
library's books. The views that list names (Authors, Narrators, Series, Lists, Libraries) have no gallery and are
unchanged, and the switch isn't shown on them.

## The switch

- Two icon buttons at the right end of the filter box's line (`#books-filter-line`), not in the views row along the top,
  which names what is shown rather than how: a grid of four squares for the gallery, lines for the list. Inline SVG like
  the theme toggle's in `_Layout.cshtml`, no icon library. Each is a link with `aria-label` (*Gallery*, *List*) and
  `aria-current` on the one in use, and a `title` for the tooltip.
- A link carries `Layout=gallery` or `Layout=list`, keeping the view, the filters, the filter box's text and the sort
  (`RouteValues`), and starting from page 1. It leaves out `PageSize`, so each layout opens at its own remembered page
  size (below) rather than storing the other's.
- **Remembered:** `BooksLayoutCookie` (beside `PageSizeCookie`, same rules): a `Layout` in the address wins and is
  stored in `fs-books-layout` (path `/`, a year, `SameSite=Lax`, essential); without one, the cookie decides; without
  that, the gallery. An unknown value is ignored. `Layout` isn't added to the page's other links, so the cookie alone
  carries it from then on and an address shared from the list opens as the receiver's own choice.
- The filter box's htmx request (`hx-select="#books-results"`) and the dropdowns' form submits read the same cookie,
  so the layout holds while filtering. The table goes inside `#books-results`, as the grid does.

## The table

One row per book, in `#books-table`, marked `phone-cards phone-labels` so a phone shows each row as a card with the
column names, as other tables do (`phone-labels.js`).

| Column | Shows | Sortable |
|---|---|---|
| (cover) | A small cover, 40px high, or the title's initial as the gallery does; lazy-loaded | no |
| Title | The title, opening the book's dialog as a card does (`hx-get` of `/Books/Detail` `Partial`); `.phone-title` | yes |
| Authors | Every author, each linked to that author's books | yes, by the first |
| Series | "Name #2", linked to the series' books; on a series' own page, the number in that series | yes, by name, then number |
| Narrators | For audiobooks; only when the Narrators view is offered (`HasNarrators`) | no |
| Type | Audiobook, Ebook, … as `MediaTypeLabels.Of` names them | yes |
| Formats | The format badges, as on a card | no |
| Language | The book's language | yes |
| Genres | With `genres = true` only; the first three, the rest on hover | no |
| Library | The `[[library]]` name; only when the Libraries view is offered (`HasLibraries`), and not on a library's own books | yes |
| Size | The book's files together, as `DownloadBudget.FormatBytes` writes sizes | yes |
| Added | When the book was linked, `<local-time>` with the date only | yes |

`BookCardViewModel` gets what the new columns need (narrators, media type, language, genres, library name, size, added),
or a `BookRowViewModel` beside it, built the same way from `CatalogBook`.

## Sorting

The **Sort** dropdown (`SortOptions`: the view's own order, *Recent*, *Title*) and the column headings set the same
`Sort`, so the two never disagree:

- `CatalogSort` gets the column sorts beside `recent` and `title`: `author` (by the first), `series` (by name, then
  number), `type`, `language`, `library`, `size` and `added`. `added` is `recent` under the heading's name; the heading
  uses `recent`, so only one value means newest first.
- A `Dir` (`asc` or `desc`) joins `Sort`, read through `SortState` for the headings (`SortHeaderTagHelper`, with
  `sort-first-descending` on Size and Added). No `Dir` is the sort's natural direction: A-Z for text, largest and newest
  first for size and added. A second click on a heading reverses it; the page number is reset.
- **The dropdown**: choosing in it clears `Dir`. When `Sort` is a column sort it doesn't list, it shows that sort as an
  extra, selected choice ("Library", "Size", …, with "reversed" when `Dir` is against the natural direction), so the
  dropdown always says what the books are sorted by. *Title* and *Recent* reversed from a heading show the same way.
- **No sort keeps the view's own order**: every book newest first, an author's, a narrator's and a series' books in
  series order, a list in the list's order, a library's newest first. No heading is then marked, except Added for
  the views whose own order is newest first.
- Sorting happens on the view's whole result, after the filters and before paging, as it does now, so page 2
  continues page 1's order. Ties keep the view's own order (the sorts are stable).
- The gallery has no headings, but a column sort chosen in the list stays in the address and in the switch's link, so
  switching layout doesn't reorder the books; the dropdown shows it there too.
- The **Series** view's own `Sort=size` is for its groups and is untouched: it never has the table.
- `plans/external-metadata.md` phase 1 plans *Published* sorts for the **Sort** dropdown. They become `CatalogSort`
  values like the others, and a *Published* column joins the table then.

## Paging

The same pager (`_Pager`) and page-size choice. Rows are smaller than cards, so the list has its own remembered page
size: `PageSizeCookie` under `books-list`, beside the gallery's `books` (default `Paging.DefaultPageSize`), defaulting
to 100. The form's hidden `PageSize` is the current layout's, so it never changes the other layout's. A page size chosen
in one layout doesn't change the other.

## Other parts

- `site.css`: the switch's two buttons (the current one marked as the views' current link is), and the table's small
  cover column. The table otherwise takes the site's table style.
- User guide, *Browsing your books*: the two layouts, the switch, the cookie, sorting by column and how it shows in
  **Sort**. README's Untested list.

## Tests

`BooksPageTests`:

- The gallery by default; `Layout=list` shows the table and sets the cookie; the cookie alone shows the table on a later
  visit; `Layout=gallery` switches back and overwrites it; an unknown value leaves the cookie and the gallery as they
  were.
- The switch shown on book views and not on the Authors, Narrators, Series, Lists and Libraries views, linking to the
  same view with its filters, filter text and sort, without `PageSize`.
- The table's columns: *Genres* only with `genres = true`, *Narrators* and *Library* only when their views are offered;
  the title opening the dialog; authors and series linked.
- Each sortable column in both directions; the dropdown showing a column sort and clearing `Dir`; ties keeping the
  view's order; no sort keeping each view's own order; page 2 continuing page 1's order; the pager and the filters
  keeping the sort; the Series view's `Sort=size` unchanged.
- `CatalogSort` (Core tests): each new sort, both directions, stable on ties.
- The two page sizes remembered apart.
- The filters' htmx request answering with the table when the cookie says list.

A screenshot of the list, at desktop and phone width, before the PR.

## Left out

- Choosing which columns to show.
- Sorting by more than one column.
- A list layout for the group views, which are already lists.
- Remembering the layout per view: one choice for the whole page.
