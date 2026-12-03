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
  - On a list with `mode = "auto"`, its next run selects it through the list's grab blocks in turn: the first block
    whose `cost` accepts it takes it (its category and placement). None accepting it makes it *Wanted* (costs more
    than the grab blocks allow), with the download buttons. The grab blocks' filters (languages, formats, size and the
    like) are not applied: choosing the torrent by hand overrides them. Open question in review: whether the filters
    should apply too, with a message when they turn it down.
  - On a followed list it waits for a download by hand, as any *Found*.

A new nullable column per side, `AudioMatchedByHandAt` and `EbookMatchedByHandAt`, records the hand match. While it is
set:

- runs never search MAM for that side, nor replace its torrent with a better one (a *Found* side is replaced today);
- the page shows *matched by hand* beside the torrent, with **Clear match**, which clears the column, the MAM id and
  the status, and has the next run search for the side again (`LastSearchedAt` cleared, as **Schedule search** does);
- the match survives the list being read again (the row is keyed by list and the book's id at its service), and goes
  with the row when the book leaves the list.

A hand match on a side that is *Dismissed* first undoes the dismissal. One on a side already *Selected* or *Existing*
is not offered.

### Entering a MAM id

Each book still missing a format gets **Match by hand** on the list's page. It opens a small form (an htmx dialog, as
other page actions use) with one field: a MAM id, or a MAM torrent link, from which the id is taken
(`/t/<id>`). On submit the torrent is looked up and shown for confirmation: title, authors, narrators, series,
format, file types, size and cost, the same lines the search result page shows (`_HitDetailsPartial` or a part of it),
with **This is the one** and **Cancel**. Only **This is the one** saves the match.

When the title or the authors are far from the book's (below the thresholds the runs use), the confirmation says so,
as a note, not a refusal.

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
3. **`ListImporter`:** skip the search for a side matched by hand; on an auto list, select a *Found* side matched by
   hand through the grab blocks' costs (the path `foundToSelect` already takes for a list switched from followed,
   without the filters' check); never replace a hand match with a search result. `ListSearchSchedule` is unchanged.
4. **Lists page:** **Match by hand** and the dialog, the *matched by hand* label and **Clear match**, and the handlers
   (`OnPostMatchAsync`, `OnPostClearMatchAsync`, `OnGetMatchPreviewAsync`).
5. **Search page and search result page:** the book in the query string, the banner and **This is the one**.
6. **Tests:**
   - `ListService`: a match of each format; a format the list doesn't take for the book; a torrent in the library;
     a dismissed side; clearing.
   - `ListImporter`: a side matched by hand isn't searched and isn't replaced; on an auto list it is selected by the
     first grab block whose cost accepts it, or becomes *Wanted*; the other side is searched as usual.
   - Pages: the buttons show only where they apply; the Search page without a book is unchanged.
7. **Docs:** the Lists page in the user guide (matching by hand, from an id and from a search), a line in the list
   steps of `configuration.md`, and the README's Untested list.

## Not in this plan

- Learning from hand matches (for example a title alias kept for later lists).
- Matching a book to a torrent that isn't on MAM, or to a book in the library by hand.
- Bulk matching of several books at once.
