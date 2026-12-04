# The series a split collection's books get

## Why

When a collection is split, its books get the series the split reads: MAM's series for a range such as `1-15`, the
name in the files for a series numbered in its file names, the torrent's title for a reading order, the magazine's
name for a run. Two collections of one series in different editions then give their books the same series and
numbers. For example, a complete run of a comic's volumes and its deluxe edition both become *Lantern* #1, #2, …,
although Deluxe Book 1 is not Volume 1. The two sets share one series folder (in a `layout = "series"` library), mix on
the Series page, in Audiobookshelf and OPDS, and same-numbered books of the two can be taken for copies of one book.

Correcting this by hand today means **Edit** on every book of one of the collections. Two changes are planned:

- **By hand:** a collection can be given the series name its books are split to, on its page.
- **By default:** when the collection's title names an edition (*Deluxe Edition*, *Omnibus*, *Absolute Edition*, …, as
  `EditionExtractor` already finds), the edition goes into the series name: *Lantern (Deluxe Edition)*.

## Constraints

- Databases of released versions keep working: the new column is nullable, and a collection without it behaves as
  now, apart from the edition default (see Upgrading).
- Books whose details were edited by hand keep them, as they do now when their collection is relinked.
- No MAM request is added: the edition comes from the stored title, the name from the page.

## How it behaves

### The main series

The setting renames the split's **main series**: the one the split gives its books, by strategy (`SplitStrategy`):

| Strategy | Main series |
|---|---|
| MAM's series range | MAM's series |
| Series numbered in the file names | The series read from the names (or the torrent's title, when it names it) |
| Reading order | The series named after the torrent |
| Magazine run | The magazine's series |
| Bundle of unrelated books | None: the field has no effect, and the default does not apply |

Other series the split finds among the files (an *Annual* beside the issues, the books' own series inside a reading
order) are left as they are. So are the numbers, titles and everything else of each book. A book the split leaves
without a series stays without one.

### By hand: "Series for its books"

- On a collection's page (a torrent that **Split into its books** is offered for), below that checkbox: a text field
  **Series for its books**, empty by default. Its hint shows the name the split gives now, so it is clear what is
  replaced.
- Saved with **Refresh and relink**, as the split choice is (`OnPostRefreshAndRelinkAsync`), and kept per torrent in a
  new nullable column `TorrentEntity.SplitSeriesName`. Empty clears it.
- Kept by the Link job, **Refresh**, **Refresh and relink** and bulk **Relink**, as the split choice is.
- A name set by hand wins over the edition default. Setting it to the plain series name (*Lantern*) is how the default
  is turned off for one collection.
- Only used while the torrent is split; a collection linked as one book keeps its own series.

### By default: the edition in the series name

- When the collection's metadata has an `Edition` (taken out of its title), the main series becomes
  `<series> (<edition label>)`: *Lantern (Deluxe Edition)*, *Lantern (2nd Edition)*.
- Not when the series name already holds the label (ignoring case), so nothing is doubled.
- Magazine runs are left out: an edition there is rarer than a misread one, and a run's series is often shared with the
  magazine's other torrents on purpose.
- The books keep their edition as now. The folder and file names leave `{edition}` out when the book's series name
  already ends with `(<label>)`, so a file isn't named *Lantern (Deluxe Edition) #1 - Book 01, Deluxe Edition*.

### Where it is applied

In `CollectionSplitter.Analyze`, through a new optional parameter for the name chosen by hand: the splitter knows
which series is the main one in each strategy, and the edition default is a rule of the split. `LinkRunner.SplitCollection`
passes the stored name. The split's log line names the series used, and says when it came from the torrent's page or
from its edition.

## Steps

1. **Data:** a migration adding the nullable `SplitSeriesName` column to `Torrents`. No data upgrade.
2. **Core:** `CollectionSplitter.Analyze` and `Split` take the name chosen by hand; the edition default; the namers
   (`FolderNameComputer`, `SeriesLayoutNamer`) skip an edition the series already names.
3. **Link job:** `LinkRunner` passes `SplitSeriesName` wherever it splits (the link, **Refresh and relink**, bulk
   **Relink**), and logs where the name came from. The Library check's *Collection not split* counts books only, so it
   doesn't need the name.
4. **Torrent page:** the field, its hint, saving it with **Refresh and relink**, and the line under the split choice
   when a name is set (*Books split to the series "…", chosen for this torrent*).
5. **Tests:**
   - Splitter: each strategy with a name by hand; the edition default for each strategy; no default for magazine
     runs and bundles; no doubled label; other series and books without a series unchanged; a name by hand over the
     edition default.
   - Namers: the edition left out when the series names it, kept otherwise.
   - Link job: the name kept across a relink; a hand-edited book keeps its series.
   - Page: the field shown only where **Split into its books** is, saved and cleared.
6. **Docs:** the user guide's *Collections* section (a new item under "When they are wrong", and the edition default
   under "Each book's details"); the torrent page's description; the README's Untested list.

## Upgrading

Collections already split keep their books' series until they are relinked. A collection whose title names an edition
gets the edition in its books' series at its next relink (from its page, **Relink selected**, or the Link job relinking
it), which moves its books to the new series folder. The release notes say how to find them (the **Torrents** page,
*Linked as split collection*) and how to keep the old name (**Series for its books**).

## Not in this plan

- A bulk setting on the **Torrents** page: this is for the odd collection.
- Renaming series other than the main one, or a series per book (that is the book's **Edit**).
- The same for single torrents: their series is already set on **Edit**.
- Following, list matching and the Upgrade job by a renamed series: a series follow of *Lantern* does not count
  *Lantern (Deluxe Edition)* books, which is the intent.
