# Follow the authors and series followed on Hardcover — plan

## Context

Hardcover lets a user follow authors and series. Its GraphQL API has them in the `follows` table: one row per thing
followed, with `followable_type` (`"Author"`, `"Series"`, also `"Book"`, `"List"`, …), `followable_id`, and the
`author` and `series` objects (`id`, `name`). A read-only check with a `[hardcover]` token found both kinds on an
account.

Fetchshelf already follows series from another source: `[follow] audiobookshelf_series = "follow" | "auto"`
(`AudiobookshelfSeriesSync`, called at the start of each Follow run). New series are followed in the configured mode,
marked `FollowSource.Audiobookshelf` (*from Audiobookshelf* on the Following page); a follow that exists keeps its
mode, one that leaves Audiobookshelf stays followed, and one stopped by hand is remembered in `StoppedSeries` so it
isn't followed again. Hardcover follows work the same way.

A follow matches MAM by name: the Follow job searches MAM for `DisplayName`, and a result counts only when one of its
series (`SeriesNameKey`) or authors (`PersonNameKey`) has the follow's `NameKey`. `PersonNameKey` already ignores case,
accents, spaces and punctuation ("J.R.R. Quill" = "J. R. R. Quill"), and `WithoutMiddleInitials` drops middle
initials. What it can't bridge is a name written differently: a pen name, a series called "The Lantern Cycle" on
Hardcover and "Lantern" on MAM, a transliteration. For those, the config maps a Hardcover name to the MAM name.

## Settings

In `[follow]`:

| Setting | Default | Meaning |
|---|---|---|
| `hardcover_authors` | `"off"` | `"follow"` or `"auto"`: follow every author followed on Hardcover, in that mode. Needs `[hardcover]`. |
| `hardcover_series` | `"off"` | The same for series followed on Hardcover. |
| `hardcover_name` | `[]` | Repeatable `[[follow.hardcover_name]]` blocks: a Hardcover name and the name to follow on MAM instead. |

A `[[follow.hardcover_name]]` block names exactly one of `author` or `series` (the name as Hardcover has it), plus
`mam`:

```toml
[follow]
hardcover_authors = "follow"
hardcover_series = "auto"

[[follow.hardcover_name]]
author = "A. Quill"          # as on Hardcover
mam = "Ada Quill"            # as on MAM

[[follow.hardcover_name]]
series = "The Lantern Cycle"
mam = "Lantern"

[[follow.hardcover_name]]
author = "Dusk Collective"
mam = ""                     # not followed from Hardcover at all
```

- Names are compared by `PersonNameKey` (authors) and `SeriesNameKey` (series), so case and punctuation don't matter.
- `mam = ""` leaves that Hardcover author or series out.
- `ConfigLoader` checks: exactly one of `author`/`series`, neither empty; no two blocks for the same kind and key;
  `hardcover_authors`/`hardcover_series` other than `"off"` need `[hardcover]`; `hardcover_name` blocks while both
  are `"off"` are a mistake, as `audiobookshelf_libraries` without `audiobookshelf_series` is.
- The enum `AudiobookshelfSeriesMode` (`Off`/`Follow`/`Auto`) becomes `FollowSyncMode`, shared by the three settings.
  Its TOML values don't change.

## Steps

### 1. Hardcover client: read the followed authors and series

`HardcoverClient.FollowedAsync(CancellationToken)` → `IReadOnlyList<HardcoverFollow>`, with
`record HardcoverFollow(HardcoverFollowKind Kind, long Id, string Name)`:

```graphql
query Followed($userId: Int!, $limit: Int!, $offset: Int!) {
  follows(where: {user_id: {_eq: $userId}, followable_type: {_in: ["Author", "Series"]}},
          order_by: {id: asc}, limit: $limit, offset: $offset) {
    followable_type
    author { id name }
    series { id name }
  }
}
```

The user id comes from the existing `me` query, and the rows are read `PageSize` at a time through `QueryAsync`, which
keeps the rate-limit and retry handling. Rows whose `author`/`series` is null (deleted on Hardcover) are skipped. The
class comment's list of what the client reads gets "the authors and series the user follows".

### 2. Remembering where a follow came from

- `FollowSource.Hardcover = 2`.
- `FollowEntity.HardcoverId` (`long?`): the Hardcover author or series id, set only on follows the sync added. It lets a
  later run find its own follow again after `hardcover_name` changes the name it should have.
- `StoppedSeries` becomes `StoppedFollows` with a `Kind` column (existing rows: series), key `(Kind, NameKey)`, so an
  author stopped by hand isn't followed again either. `FollowService.StopAsync` and `SetAsync` handle both kinds;
  `AudiobookshelfSeriesSync` reads the series rows only.
- One migration for the three, then `dotnet format` on the generated files.

### 3. `HardcoverFollowSync`

In `Fetchshelf.Data.AutoDownloader`, beside `AudiobookshelfSeriesSync`, registered only when either setting is on, and
called by `FollowRunner` right after the Audiobookshelf sync, with the same handling of failures: Hardcover failing
(`HardcoverException`, `HttpRequestException`, timeouts) is a warning, and the run searches the follows it has. In a dry
run it writes nothing and logs what it would have followed.

For each Hardcover follow of a kind whose setting is on:

1. **The MAM name.** A `hardcover_name` block for its kind and key gives the name; `mam = ""` skips it. Otherwise
   the Hardcover name is used, written the way the library writes it when the library has a person
   (`TorrentPeople`) or series (`TorrentSeries`) with the same key, or for authors, with the same
   `WithoutMiddleInitials` key. The library's spelling is MAM's, so the search text matches what MAM has.
2. **Already followed under that key** (in any mode, from any source): left as it is. A stopped one
   (`StoppedFollows`) is left out.
3. **A follow from this Hardcover id under another key**: the name was mapped, or the mapping changed. The follow is
   renamed (`NameKey`, `DisplayName`), its finds still to look at (`New`, `Wanted`) are removed, and `LastSearchedAt`
   and `FullySearchedAt` are cleared, so it is searched in full soon. When a follow with the new key exists already,
   the Hardcover one goes instead, and the other keeps its mode.
4. **Otherwise** a new follow: the configured mode (`"auto"` → `FollowMode.Download`, `"follow"` → `Watch`),
   `Source = Hardcover`, `HardcoverId` set.

A Hardcover author or series that is no longer followed there stays followed in Fetchshelf, as with Audiobookshelf.
The run's summary on the Jobs page counts the follows added (as it does now for Audiobookshelf), and a
`hardcover_name` block that matches no Hardcover follow is logged as a warning, once per run.

### 4. Showing a name that finds nothing

When automatic matching fails, the follow's searches find nothing, and that should be visible:

- `FollowEntity.NothingOnMamAt` (`DateTimeOffset?`, in the step 2 migration): set by a full search (one that reads
  every page) where no result's series or author was the followed one, and cleared by a search that finds one.
- The Following page shows, for such a follow from Hardcover: *nothing on MAM under this name*, with the Hardcover
  name and a pointer to `[[follow.hardcover_name]]` in the configuration docs. Manual and Audiobookshelf follows get
  the same note without the pointer. Seeing it helps there too.
- The Following page's source filter (if any) and the follow's *from …* label cover *from Hardcover*.

### 5. Config page, docs and examples

- **Config page:** the `[follow]` row shows `hardcover_authors`, `hardcover_series`, and the name blocks as
  "Hardcover name → MAM name" (or "→ not followed").
- **`docs/configuration.md`:** the three settings in the `[follow]` table, a *Follows from Hardcover* subsection
  next to *Series from Audiobookshelf*: what is read, the modes, what happens to a follow that leaves Hardcover, names
  and `hardcover_name`, and what is sent (the token, and the user id from `me`).
- **`docs/user-guide.md`:** the Following page's *from Hardcover* label and the *nothing on MAM* note.
- **`docs/config-examples/5-everything.toml`:** both settings and one `hardcover_name` block (`ExampleConfigTests`).
- **README:** an Untested entry. **RELEASES.md** (next release's Upgrading): nothing to do; the settings are off
  until set.

## Tests

- **Client** (`HardcoverClientTests`, with a fake handler): the query's variables, paging, null authors/series
  skipped, kinds read.
- **Config** (`ConfigLoaderTests`): the settings parse; `hardcover_name` with both or neither of `author`/`series`,
  duplicates, settings without `[hardcover]`, and name blocks with both settings off are refused.
- **Sync** (`HardcoverFollowSyncTests`, SQLite in memory, a fake source behind an interface like `IListBookSource`):
  - a new author and series followed in the configured mode, with source and id;
  - the library's spelling used when its key matches; the middle-initial match;
  - a `hardcover_name` mapping followed under the MAM name; `mam = ""` skipped;
  - an existing follow kept, with its mode; a stopped author or series not followed again;
  - a mapping added later renames the follow, clears its searches and drops its waiting finds, and merges into a
    follow that has the new key;
  - one setting off leaves that kind out; a dry run writes nothing.
- **Runner** (`FollowRunnerTests`): Hardcover failing doesn't stop the run; `NothingOnMamAt` set by a full search with
  no match and cleared by a match.
- **Pages** (`FollowPagesTests`, `ConfigPageTests`): the label, the note, and the Config rows.
- **Upgrade** (`DataUpgradeTests` or a migration test): `StoppedSeries` rows come through as stopped series.

## Verification

- Dev with `hardcover_authors = "follow"` and `hardcover_series = "follow"`: the next Follow run adds the
  account's followed authors and series, labelled *from Hardcover*; a second run adds nothing.
- A `hardcover_name` block for one of them: the next run renames the follow, and its next search finds the MAM name's
  books.
- Stopping a Hardcover follow by hand: it isn't followed again on the next run.
- The Config page shows the settings and the name blocks.
- `dotnet build`, `dotnet test`, `dotnet format --verify-no-changes`.
