# Plan: scan the Audiobookshelf library after library changes (#373)

## Problem

Audiobookshelf finds new books by watching its library folders, or by a scheduled or manual scan. On a NAS share
(SMB/NFS) the folder watcher sees nothing, so a book Fetchshelf links stays invisible in Audiobookshelf until the next
scan. Meanwhile the Audiobookshelf job logs "not in Audiobookshelf yet" for it, and its metadata waits too.

The issue asks Fetchshelf to start a library scan once it has linked books. Several links should be coalesced into one
scan, after a short wait.

## What Audiobookshelf offers

Read from Audiobookshelf's source (`server/routers/ApiRouter.js`, `server/controllers/LibraryController.js`):

- `POST /api/libraries/{id}/scan` needs an admin (or root) token, and access to the library. It answers 200 at once
  and scans in the background, so errors in the scan aren't reported back. `?force=1` forces a full rescan; it is not
  used here.
- `POST /api/watcher/update` (`libraryId`, `path`, `type` = `add`/`unlink`/`rename`) feeds a single path to the folder
  watcher, also admin-only. It isn't in Audiobookshelf's API documentation, and what the watcher does with the path
  wasn't read. It is **not** used: the library scan is documented and enough. It can be revisited if whole-library
  scans prove slow on large libraries.

Checked when taken up (`server/scanner/LibraryScanner.js`): a scan request for a library already being scanned is
ignored, with `Already scanning <id>` in Audiobookshelf's log; it is neither queued nor run alongside. The controller
answers 200 either way, so Fetchshelf can't tell. The wait below keeps such overlaps rare, and the docs say so.

## Design

### Setting

`[audiobookshelf] scan_library` (bool, default `false`). Off by default, because the scan needs an **admin** token and
the token in use today may not be one; turning it on is a choice to give Fetchshelf that token.

No setting for the wait: a fixed 30 seconds (the issue's own figure). A Link run places its torrents in well under that
between links, so one run's links share one scan. This can become a setting later if asked for.

### Where the changes come from: the event log

Every change to library files is already written to the event log with its folder in `LibraryPath`:

| Event | Written by |
|---|---|
| `Linked` | LinkRunner: a new link, and a relink (refresh and relink, bulk relink) to its new folder |
| `Cleaned` | Cleaner: a superseded copy retired |
| `Unlinked` | Cleaner: unlink by hand, bulk unlink/delete |
| `DeletedFromLibrary` | Library check: an unknown folder or file deleted |

So `EventStore.AppendAsync` is the one place to hook, as it is for notifications: after the event is saved, an event of
one of these kinds with a `LibraryPath` is passed to a new optional constructor parameter, an `IAbsScanQueue` (null when
the setting is off, as `notifications` is null without `[[notify]]`). Nothing else in the runners changes.

Known gap: a relink that moves a book to another library's folder is recorded only with the new folder, so only the new
library is scanned. The old Audiobookshelf item is deleted through the API already, so nothing is left behind.

### The queue and the sender

- **`AbsScanQueue`** (Data, singleton, implements `IAbsScanQueue`): `Add(string fetchshelfPath)` stores the path and
  the time of the latest addition. It is thread-safe and never blocks or throws.
- **`AbsScanSender`** (Web, hosted service, registered only when `scan_library = true`): wakes when something is added.
  It waits until 30 seconds have passed with no new addition, then takes every queued path and:
  1. Lists the Audiobookshelf libraries (`AbsClient.ListLibrariesAsync`, as `AbsMatcher` does).
  2. Translates each path through `[audiobookshelf] path_mapping` (`FetchshelfToAbsMapping` + `PathMapper.Translate`),
     and finds the libraries with a folder containing it (`PathPrefix.IsSameOrUnder`, as `AbsMatcher` does). The
     matching logic moves into a small shared helper rather than being copied.
  3. Sends one `ScanLibraryAsync` per library found. Paths in no Audiobookshelf library are skipped, logged at debug:
     a library Audiobookshelf doesn't show (ebooks kept out of it, say) is normal.
  4. Logs one information line per scan, naming the library and how many changes it covers.
- Failures are warnings only and never reach the runners: an unreachable Audiobookshelf, or a 403 ("the
  Audiobookshelf token must belong to an admin user for `scan_library`"). The paths of a failed attempt are dropped,
  not retried: the next change asks again, and Audiobookshelf's own schedule still runs.
- `[audiobookshelf] media_type` is not consulted: it says which books are kept in step through the API, and a scan of
  a library Audiobookshelf already shows is harmless.

### `AbsClient`

`ScanLibraryAsync(string libraryId, CancellationToken)`: `POST /api/libraries/{id}/scan`, `EnsureSuccessStatusCode`.

### Not done

- The Audiobookshelf job is not started after a scan. The scan runs in the background with no way to see it end, and
  the job's own interval (default 10 minutes) picks the books up.
- No scan button on any page; Audiobookshelf has its own.
- Not a job of its own on the Jobs page: it isn't scheduled, and runs only when something changed.

## Changes

1. `AudiobookshelfSettings.ScanLibrary`, the `scan_library` key (no environment override, like the section's other keys).
2. `AbsClient.ScanLibraryAsync`.
3. A shared helper for "which Audiobookshelf libraries hold this Fetchshelf path", used by `AbsMatcher` and the sender.
4. `IAbsScanQueue` + `AbsScanQueue` (Data); `EventStore` takes it as an optional parameter and adds the four kinds.
5. `AbsScanSender` hosted service (Web), registered in `ClientServices` with the queue when the setting is on.
6. Config page row; `ConfigSummary` mentions the scan under Audiobookshelf.
7. `docs/config-examples/5-everything.toml`: `scan_library = true`.
8. Docs:
   - `docs/configuration.md`: the `[audiobookshelf]` row, with the admin-token requirement and the 30-second wait.
   - `docs/user-guide.md`: in the Audiobookshelf section, why this helps when the library is on a network share.
9. README Untested list: "Audiobookshelf library scan (`scan_library`)."

## Tests

- `EventStoreTests`: each of the four kinds with a path is queued; other kinds and events without a path aren't;
  nothing happens with no queue.
- `AbsScanQueue`: paths are collected and taken once; additions while the sender works go to the next round.
- Sender, with a `FakeTimeProvider` and a fake Audiobookshelf handler:
  - Several additions within 30 seconds give one scan per library.
  - A new addition restarts the wait.
  - A path in no library sends nothing.
  - `path_mapping` is applied.
  - A 403 or an unreachable server logs a warning, and the sender keeps going for later additions.
- `AbsClientTests`: the request's method and URL.
- Config: default off, the key accepted, `ExampleConfigTests` (the everything example uses it).
- `ContainerResolutionTests`: the sender and queue resolve with the setting on; no queue with it off.
