# Read status from Hardcover — plan

## Context

With `read_status = true`, a book's details have **I have read this**, and the marks are kept in the database
(`ReadBooks`, through `ReadStatusStore`). They are set only by hand: nothing reads them from Hardcover, although
Fetchshelf already reads Hardcover's reading statuses for `[[hardcover_list]]` (`HardcoverClient.GetBooksWithStatusAsync`).

The aim is a one-way import: the books on the Hardcover user's **Read** status are marked as read in Fetchshelf,
controlled by one top-level setting. Nothing is written to Hardcover; the token keeps its read-only permissions.

## The setting

| Setting | Default | Description |
|---|---|---|
| `read_status_from_hardcover` | `false` | Marks the books on the Hardcover *Read* status as read, by a **Hardcover read** job run every `hardcover_read_interval` minutes. Needs `read_status = true` and [`[hardcover]`](#hardcover). Only marks books as read, never unmarks them; a mark taken off by hand stays off. |
| `hardcover_read_interval` | `60` | Minutes between **Hardcover read** runs, 0 to 43200. `0` runs it only from **Run now** on the Jobs page. Its own setting, not `search_interval`: the job asks nothing of MAM, and a book read is no hurry. |

- Both top level, beside `read_status`, in `FetchshelfSettings` (`ReadStatusFromHardcover`, `HardcoverReadInterval`),
  with `FETCHSHELF_CONF_read_status_from_hardcover` and `FETCHSHELF_CONF_hardcover_read_interval` entries in
  `ConfigLoader`'s `EnvironmentOverrides`.
- `hardcover_read_interval` is range-checked with `ConfigValueValidator.CheckInterval` (0..43200), as the other
  intervals are. Set while `read_status_from_hardcover` is off, it is accepted and does nothing.
- Refused at startup when set without `read_status = true` ("…needs read_status = true, or the marks can't be seen")
  or without a `[hardcover]` token.
- Shown on the Config page (`ConfigSummary`, `Pages/Config/Index.cshtml`), used in `docs/config-examples/5-everything.toml`
  (`ExampleConfigTests` requires every setting there).

## The job

A new job, **Hardcover read**, registered in `Hosting/FetchshelfJobs.cs` only when the setting is on, with an
`IntervalJobScheduler` in `Hosting/JobServices.cs` at `hardcover_read_interval`, and **Run now** on
the Jobs page. `Hardcover read` joins the reserved job names that a block's `name` may not take
(docs/configuration.md, the shared `name` row, and the check in the config validation).

The runner, `HardcoverReadRunner` in `Fetchshelf.Data/Catalog/`, registered with `AddScoped`:

1. Reads the token's user (`GetMeAsync`) and every book on its *Read* status (`GetBooksWithStatusAsync(userId,
   HardcoverReadingStatus.Read)`, which pages by itself).
2. Matches each Hardcover book to the Books page's books, see [Matching](#matching). The catalog is read with
   `BookCatalogReader` (Data), as `BookCatalogCache` (Web) does; the cache itself is out of reach from the Data
   project, and a run every hour or so can afford its own read.
3. Marks the books matched that no earlier run has marked for that Hardcover book (see
   [Remembering what was marked](#remembering-what-was-marked)), through `ReadStatusStore.SetAsync(ids, true)`.
4. Its result on the Jobs page: "3 books marked as read; 41 read on Hardcover, 12 of them not in the library". No
   notification apart from the usual one for a failed run.

It takes no MAM gate (no MAM call) and no `LibraryWriteGate` (no library files).

## Matching

Each Fetchshelf book is one format of one copy, so one Hardcover book can match an audiobook and an ebook; both are
marked, as reading a book on Hardcover doesn't say in which format. A book is found by any of these (all of them are
tried, so an audiobook the lookup never matched is still found by title beside the ebook it did):

1. **The book lookup.** `BookLookups` rows with `Source = Hardcover` and `ExternalId` = the Hardcover book id: the
   lookup (`metadata_lookups`) already matched these books to that Hardcover book.
2. **ISBN or ASIN.** A book whose ISBN (MAM's, or the lookup's `Isbn`) or ASIN is among the Hardcover book's
   `Identifiers`, compared as `BookIdentifiers` keys (so an ISBN-10 matches its ISBN-13).
3. **Title and authors.** `ListLibraryMatcher.FindMatch` against the catalog's books with the same normalized title,
   as `ListShelfReader` does for list books. As the titles must normalize alike, "Mistborn: Secret History" can't
   match "Mistborn", so `IsAnotherBookOfTheSeries` isn't needed.

A book a lookup matched to *another* Hardcover book is that book, and is found only by its own id, not by ISBN or title.

The matching itself goes in a Core type (`HardcoverReadMatcher`), fed plain records, so it is unit-tested without a
database, as the testing conventions ask. It lives in `Fetchshelf.Core.AutoDownloader`, beside `ListLibraryMatcher`,
which it uses (Core can't reference Core.AutoDownloader). A book replaced by a better copy needs nothing
extra: `ReadStatusStore` already counts the copy that replaced a read book as read.

## Remembering what was marked

A new table, `HardcoverReadMarks` (`HardcoverBookId`, `TorrentId`, `MarkedAt`; key on both ids; deleted with the
record, like `ReadBooks`), with an EF migration. A run marks a book only for a pair not yet in the table, and then
adds the pair. So:

- A mark taken off by hand stays off: the pair is there, and the book isn't marked again.
- A copy downloaded later (a new record) is a new pair, and is marked on the next run.
- Taking a book off the *Read* status on Hardcover unmarks nothing (one-way, additive). The pairs stay, so putting it
  back doesn't mark it a second time either.

Turning the setting off stops the job; the marks and the pairs stay.

## Documentation

- `docs/configuration.md`: the row above in the top-level table, and `read_status`'s row pointing to it.
- `docs/user-guide.md`, under "Marking books as read": a *Read on Hardcover* paragraph (what is matched, both formats,
  additive, a mark taken off stays off, the job and its interval). The sentence that marks "aren't sent anywhere: not
  to Audiobookshelf, Hardcover or the OPDS catalog" stays true and stays. The Jobs table gets **Hardcover read**.
- The Hardcover section of the user guide (token permissions): *Read* needs `read:library`, which the token already
  has for statuses.
- README's **Untested** list: "Read status from Hardcover (`read_status_from_hardcover`)" until it has been tried
  against a real Hardcover account.
- RELEASES.md at release time, as usual.

## Tests

- **Core:** `HardcoverReadMatcherTests`: by lookup id, by ISBN with and without hyphens, by ASIN, by title and author in
  both formats, a lookup match winning over a title match, another book of the series not matched, no match.
- **Data:** `HardcoverReadRunnerTests` with a fake Hardcover handler (as the list tests have) and a SQLite database:
  books marked, a mark taken off by hand not set again, a new copy marked on the next run, a book left off the *Read*
  status not unmarked, the run's result text.
- **Config:** `read_status_from_hardcover` without `read_status`, and without `[hardcover]`, refused;
  `hardcover_read_interval` bounds and its default; the environment
  override; `ExampleConfigTests`.
- **Web:** the job registered only with the setting on, and scheduled at `hardcover_read_interval`, not `search_interval`
  (`IntervalSchedulerRegistrationTests`); `ContainerResolutionTests`.

## Open questions

- **ReadAt.** Hardcover's `user_books` may carry the date a book was read (`last_read_date` or the like); if the query
  can read it cheaply, `ReadAt` could take it instead of the run's time. To be checked against Hardcover's schema when
  the plan is taken up; nothing shows `ReadAt` today, so it can wait.
- **Other statuses.** Only *Read* counts. *Did Not Finish* could be argued either way and is left out.

## Steps

One feature branch and one pull request:

1. The two settings, validation, environment overrides, Config page, example config.
2. `HardcoverReadMarks` entity and migration.
3. `HardcoverReadMatcher` (Core.AutoDownloader) and its tests.
4. `HardcoverReadRunner`, the job's registration and interval, and their tests.
5. Documentation and the README's Untested entry.
