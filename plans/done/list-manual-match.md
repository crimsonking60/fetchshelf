# Matching a list book to a MAM torrent by hand

## Why

A list's runs find a book on MAM by its ISBNs and ASINs, or else by title and author closely enough
(`ListLibraryMatcher`, `ListCandidateRanker`). Some books are on MAM but never match: the title is written very
differently ("Tide Songs" listed as "The Collected Tide Songs of the Northern Coast, Volume One"), the author is
"Anonymous" on one side and a translator on the other, or the upload has no ISBN. Such a book stays *not found*, and
is searched again each day or week without result.

The Lists page should let a book be matched by hand: by entering a MAM id, or by searching MAM from the book and
choosing a result. The match then counts as the book, as if a run had found it.

## Constraints

- Only `/tor/js/loadSearchJSONbasic.php` and `/tor/download.php` are used, as now: a MAM id is looked up with a search
  by id (`MamSearchQuery.Id`), as the search result page and `ListService.DownloadAsync` already do. Page actions take
  the MAM gate through `MamPageGate` or `MamAccessGate.TryAcquireAsync` with `PageWait`, naming the Lists page.
- A match by hand skips the title and author check, nothing else. Downloads still go through `SelectionRunner` and the
  Download job: duplicates, ratio, unsatisfied slots, `unsat_buffer` and wedges.
- Every list kind uses `ListItemEntity`, so this works for `[[hardcover_list]]`, `[[file_list]]` and
  `[[bookmarks_list]]` alike, though bookmarks already carry their MAM id and rarely need it.
- Databases of released versions keep working: new columns are nullable, and a row without a hand match behaves as
  today.

## How it behaves

### Per format

A match is for one format: an audiobook torrent matches the book's audiobook side, an ebook torrent its ebook side
(`FilterMainTypeMapper.FromMediaType`). A torrent of a format the list doesn't take for the book (`AllowAudio`,
`AllowEbook`) is refused with a message. The other side is untouched and keeps being searched, unless `prefer_format`
makes it not wanted, as for a match a run finds.

### What a hand match sets

On saving a match, the torrent is looked up on MAM by id, mapped (`MamTorrentMapper`) and checked against the library:

- **In the library already** (by MAM id, or as the library check matches it today): the side becomes *Existing*.
- **Otherwise:** the side becomes *Found* with the MAM id, as a followed list's match. The list's page then offers
  **Download** and **Wedge download** for it, as now.
  - On every list, `mode = "auto"` included, it waits for a download by hand, as a followed list's *Found* does: runs
    never select a side matched by hand. A book matched by hand already has someone looking at it, so one more click
    costs little, and a run can't grab a torrent that the grab blocks' filters or costs would have turned down.

A new nullable column per side, `AudioMatchedByHandAt` and `EbookMatchedByHandAt`, records the hand match. While it is
set:

- runs never search MAM for that side, nor replace its torrent with a better one (a *Found* side is replaced today);
- the page shows *matched by hand* beside the torrent, with **Clear match**, which clears the column, the MAM id and
  the status, and has the next run search for the side again (`LastSearchedAt` cleared, as **Schedule search** does);
- the match survives the list being read again (the row is keyed by list and the book's id at its service), and goes
  with the row when the book leaves the list.

A hand match is offered on a side that is *Not found*, *Found*, *Wanted* or *Dismissed*, so that a torrent a run matched
wrongly can be put right before anything is downloaded. On a *Found* or *Wanted* side it replaces the torrent; on a
*Dismissed* side it first undoes the dismissal. It is not offered on a side that is *Selected*, *Existing* or *Not
wanted*.

### Entering a MAM id

Each side a hand match is offered on (see above) gets **Match by hand** on the list's page. It opens a small form (an htmx dialog, as
other page actions use) with one field: a MAM id, or a MAM torrent link, from which the id is taken
(`/t/<id>`). On submit the torrent is looked up and shown for confirmation: title, authors, narrators, series,
format, file types, size and cost, the same lines the search result page shows (`_HitDetailsPartial` or a part of it),
with **This is the one** and **Cancel**. Only **This is the one** saves the match.

When the title or the authors are far from the book's (below the thresholds the runs use), the confirmation says so,
as a note, not a refusal: books whose title or authors are written differently are what matching by hand is for.

### Searching MAM from the book

The same dialog has **Search MAM**, which opens the Search page with the query a run would use
(`ListMamQueryBuilder.Build`), editable as any search, and with the book carried along in the query string (list id,
book id; the format is taken from each result). While the search page has a book along:

- a banner above the results names the book and its list, with a link back;
- each result row of a format the book still misses gets **This is the one**, which posts to the Lists page handler
  and returns to the list's page with a message;
- the search result page (`Search/Detail`) gets the same button.

No other part of the Search page changes, and without the book in the query string it behaves as today.

## Steps

1. **Data:** a migration adding `AudioMatchedByHandAt` and `EbookMatchedByHandAt` to `ListItems`. No data upgrade.
2. **`ListService.MatchByHandAsync(listId, externalId, mamId)`** and **`ClearMatchAsync(listId, externalId, side)`**:
   look up, map, check the format and the library, and set the side as above; results as a small record with the
   problem text, as `DownloadAsync` returns. The MAM lookup for the confirmation is a separate
   `PreviewMatchAsync`, so nothing is saved before **This is the one**.
3. **`ListImporter`:** skip the search for a side matched by hand, never replace a hand match with a search result,
   and never select it on an auto list (`foundToSelect` leaves it out). `ListSearchSchedule` is unchanged.
4. **Lists page:** **Match by hand** and the dialog, the *matched by hand* label and **Clear match**, and the handlers
   (`OnPostMatchAsync`, `OnPostClearMatchAsync`, `OnGetMatchPreviewAsync`).
5. **Search page and search result page:** the book in the query string, the banner and **This is the one**.
6. **Tests:**
   - `ListService`: a match of each format; a format the list doesn't take for the book; a torrent in the library;
     a dismissed side; clearing.
   - `ListImporter`: a side matched by hand isn't searched, isn't replaced and, on an auto list, isn't selected; the
     other side is searched and selected as usual.
   - Pages: **Match by hand** shows on *Not found*, *Found*, *Wanted* and *Dismissed* sides only; the Search page without a book is unchanged.
7. **Docs:** the Lists page in the user guide (matching by hand, from an id and from a search), a line in the list
   steps of `configuration.md`, and the README's Untested list.

## Pull requests

Two, in order:

1. **Matching from a MAM id:** steps 1–4, with their tests and docs. A book can then be matched from a MAM id or a
   torrent link, found by searching MAM separately.
2. **Matching from a search:** step 5, with its tests and docs. Without it the Search page is unchanged.

## Not in this plan

- Learning from hand matches (for example a title alias kept for later lists).
- Matching a book to a torrent that isn't on MAM, or to a book in the library by hand.
- Bulk matching of several books at once.
