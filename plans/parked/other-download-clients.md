# Download clients other than qBittorrent: Transmission, Deluge, rTorrent — implementation plan

## Context

qBittorrent is the only download client. `QBittorrentClient` is used directly by twelve source files: the Download
job adds torrents and checks every client for one it already has; the Link job lists finished torrents, their files,
category, tags, save path and comment (where the MAM id is); the Clean job and Unlink apply `on_cleaned` /
`on_unlinked` (category and tags); `ClientStatusChecker` reads states; the Search page's presence cache lists
everything; `RetroactiveTagApplier` sets categories and tags. The operations used are:

| Operation | qBittorrent |
|---|---|
| list torrents (hash, name, save path, category, tags, progress, state, comment) | `ListTorrentsAsync`, `GetTorrentAsync`, `HashExistsAsync` |
| list a torrent's files | `ListFilesAsync` |
| add a torrent file (category, tags, stopped, save path once `plans/download-client-and-save-path.md` is done) | `AddTorrentAsync` |
| set the category; add and remove tags | `SetCategoryAsync`, `EnsureCategoryExistsAsync`, `AddTagsAsync`, `RemoveTagsAsync` |
| start, stop, delete with data | `StartAsync`, `StopAsync`, `DeleteWithDataAsync` |

Libraries pick up torrents by **category** or save path. Not every client has categories:

| Client | Category | Tags | Comment (MAM id) | API |
|---|---|---|---|---|
| Transmission | none; *labels* (a list) | labels | `comment` field | JSON-RPC 2.0 over HTTP (Transmission 4.1.0 and later), `X-Transmission-Session-Id` handshake |
| Deluge | one *label* (Label plugin) | none | `comment` | JSON-RPC through deluge-web (`/json`), session cookie |
| rTorrent | `d.custom1` (what ruTorrent shows as label) | none built in | not exposed by default | XML-RPC, usually behind a web server path |

## Approach

One client at a time, Transmission first: of the three it is the only one that can express both a category and tags
(with labels). Deluge and rTorrent follow the same steps as separate pull requests, each
only if asked for.

### 1. The seam

- `IDownloadClient` in a new `Fetchshelf.Clients.Downloads` project (no I/O itself), with the operations above in
  client-neutral terms: `DownloadTorrent` (hash, name, save path, category, tags, progress, state as
  `DownloadState` — downloading, seeding, stopped, error, checking — and comment), `DownloadFile`.
- `Capabilities`: `HasCategories`, `HasTags`, `HasComment`. The configuration check uses them (below).
- `QBittorrentClient` implements it; its own types map to the neutral ones. Every user of `QBittorrentClient` moves to
  `IDownloadClient`, and `QBittorrentConnection` becomes `DownloadClientConnection` with a `Kind`. This is a large,
  mechanical refactor and is its own commit with no behaviour change; the tests pass with only names changed.
- `[[qbittorrent]]` stays exactly as it is in the configuration.

### 2. Transmission

- `Fetchshelf.Clients.Transmission`: `TransmissionClient : IDownloadClient` over its JSON-RPC 2.0 API with snake_case
  names (`torrent_get`, `torrent_add` with `metainfo` as base64 and `labels`, `torrent_set` with `labels`,
  `torrent_start`/`_stop`/`_remove`), handling the 409 session-id handshake (update `X-Transmission-Session-Id` and
  resend) and Basic authentication. Errors come back as JSON-RPC error objects, not the old `result` string.
- Category and tags as labels: the category is a label of its own and every tag another label; Fetchshelf tells its
  category label apart by matching it against the configured categories (`[[library]]`, `[[tag]]`, the blocks), so
  a label that is a configured category is the category. Two configured categories on one torrent is reported as an
  error for that torrent by the Link job. `on_cleaned`'s category replaces the category label and keeps the others.
- **Needs Transmission 4.1.0 or later** (`rpc_version_semver` 6.0.0, checked 2026-11-30 against the RPC spec on
  Transmission's `main`). The version table there gives:
  - 3.00 (`rpc-version` 16): `labels` on `torrent-get` and `torrent-set` only, so a torrent would be added without
    its category and labelled by a second call, a gap in which the Link job could see it unlabelled;
  - 4.0.0 (17): `labels` on `torrent-add`;
  - 4.1.0 (18, semver 6.0.0): JSON-RPC 2.0 and snake_case for every name. The old protocol, with its mix of
    kebab-case and camelCase, still works in Transmission 4 but is deprecated and "will be removed in the future".

  Speaking only JSON-RPC 2.0 keeps one protocol with no announced end; 4.0.x is left out rather than speaking both.
  The version is read from the `X-Transmission-Rpc-Version` header, which 6.0.0 and later send on every answer
  including the 409 handshake, and otherwise from `session_get`'s `rpc_version_semver`. A major version other than
  6, or none (older than 4.1.0), is refused with the version found and the minimum. `rpc_version` (deprecated) is
  not used.
- `comment` (the MAM id) has been in `torrent_get` since the first listed version, so it sets no minimum.
- Configuration:

  ```toml
  [[transmission]]
  name = "transmission"
  url = "http://transmission:9091/transmission/rpc"
  username = "admin"
  password = "…"
  [transmission.path_mapping]
  "/downloads" = "/data/torrents"
  ```

  with `on_cleaned`, `on_unlinked`, `on_invalid_torrent` as in `[[qbittorrent]]`. Names share one namespace with
  `[[qbittorrent]]` names, for `client = …` in the blocks.

### 3. Deluge (later)

`DelugeClient` over deluge-web's JSON-RPC (`auth.login`, `web.update_ui`, `core.add_torrent_file`,
`label.set_torrent`). Category = the Deluge label; tags are not supported: a block or `[[tag]]` rule that sets tags
for a Deluge client is refused at load (`Capabilities.HasTags`). Needs the Label plugin enabled; checked at startup.

### 4. rTorrent (later)

`RTorrentClient` over XML-RPC (`d.multicall2`, `load.raw_start_verbose`, `d.custom1.set`). Category = `custom1`; no
tags; the MAM id isn't in a field rTorrent exposes, so torrents are looked up on MAM by info hash, as the Link job
already does for torrents without a comment.

## Tests

- Per client: request building and answer parsing from recorded examples (session handshake, login, errors), with a
  fake HTTP handler like the qBittorrent client tests.
- Transmission's version check: 6.x accepted from the header or `session_get`; 5.x, 7.x and a missing version refused
  with the version found.
- `DownloadClientCapabilitiesTests` and config tests: tags on a client without tags; a category label clash.
- The Link, Download, Clean and Unlink tests run once with the qBittorrent fake and once with a Transmission fake
  where they test client behaviour (a test helper picks the client).

## Documentation

- `docs/configuration.md`: `[[transmission]]`, with Transmission 4.1.0 as the minimum (and later `[[deluge]]`, `[[rtorrent]]`), what each client can and
  can't do (the capability table above), how labels stand in for categories.
- `docs/user-guide.md`: the supported clients.
- `README.md` and `docs/maintainer-guide.md`: the test setup for each client.

## Release notes (Transmission step)

- Added: Transmission 4.1.0 and later as a download client, with `[[transmission]]` blocks. Labels stand in for
  qBittorrent's categories and tags.
- Upgrading: nothing to do; `[[qbittorrent]]` blocks work as before.

## Out of scope

- Moving torrents between clients.
- Clients without a remote API (Tixati, BiglyBT without its plugin).
- Transmission before 4.1.0 and its old RPC protocol.
