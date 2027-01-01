# Configuration reference

Fetchshelf is configured with a single TOML file, `config.toml`. This page lists every setting, what it
does and how the settings relate to each other. For working configs to start from, see
[`docs/config-examples/`](config-examples/README.md): five numbered examples, from a bare-bones `1-minimal.toml`
to `5-everything.toml`, which uses every option.

<!-- github-only:start -->
> [!NOTE]
> Development happens on `main`, so this page may describe changes that are not released yet. For the version you
> run, use the documentation linked under [Latest release](../README.md#latest-release) in the README.
<!-- github-only:end -->

## Contents

- [How the file is loaded](#how-the-file-is-loaded)
- [How the pieces fit together](#how-the-pieces-fit-together)
- [Top-level settings](#top-level-settings)
- [`[search]`](#search)
- [`[audiobookshelf]`](#audiobookshelf)
- [`[hardcover]`](#hardcover)
- [`[opds]`](#opds)
- [`[[qbittorrent]]`](#qbittorrent)
- [The shared torrent filter](#the-shared-torrent-filter)
- [`[[autograb]]`](#autograb)
- [Cost](#cost)
- [`[[hardcover_list]]`](#hardcover_list)
- [`[[file_list]]`](#file_list)
- [`[[bookmarks_list]]`](#bookmarks_list)
- [`[follow]`](#follow)
- [`[upgrade]`](#upgrade)
- [`[bonus]`](#bonus)
- [`[seeding]`](#seeding)
- [`[backup]`](#backup)
- [`[[tag]]`](#tag)
- [`[[library]]`](#library)
- [`[[notify]]`](#notify)
- [Reference data](#reference-data)
- [Complete example](#complete-example)

## How the file is loaded

- **Location.** The path comes from the `FETCHSHELF_CONFIG_FILE` environment variable. If it is not set,
  Fetchshelf uses `config.toml` in the working directory. The Docker image sets it to `/config/config.toml`.
  The file must have a `.toml` extension. The database is set up separately; see
  [Database setup](database-setup.md).
- **Missing file.** If the file does not exist, Fetchshelf creates one containing only an empty `mam_id`
  so the web UI still starts.
- **No `mam_id`.** With an empty `mam_id`, and no `mam_id_file`, the web UI runs but no background job runs.
- **Unknown keys are errors.** A misspelled or unsupported key stops the file from loading, and the error
  names the problem. This applies to every section.
- **Validation.** Required keys, mutually exclusive keys, costs, autograb `type`s, `sort_by` values,
  `search_in` fields, the top-level `languages`, block and library names, and every number are checked at startup. Numbers must be in
  the range the tables below give: for example `min_ratio` above 0, intervals from 0 to 43200 minutes, buffers
  0 or more, and a `min_` bound no larger than its `max_`. Values from environment overrides are checked the
  same way, and one that can't be read at all, such as `FETCHSHELF_CONF_search_interval=ten`, is named in the
  error. A config that fails validation is rejected as a whole, and Fetchshelf doesn't start; the error names
  the setting and, inside a section, which one (`the [[autograb]] 'Bookmarks'`, or `the 2nd [[autograb]]
  section` for one without a `name`).
- **Filter values are checked at startup too.** The names and values in every
  [shared torrent filter](#the-shared-torrent-filter) (media types, categories, languages, flags, sizes and
  dates) are checked for every `[[autograb]]`, `[[hardcover_list.grab]]`, `[[file_list.grab]]`, `[[bookmarks_list.grab]]`, `[[follow.grab]]` and `[[upgrade.grab]]`
  block and `[[tag]]` rule, including the top-level `languages` each block inherits. So is `[search] wedge_over`.
- **Checking a file before restarting.** See [Checking a configuration](#checking-a-configuration).
- **TOML layout.** Top-level settings must appear before the first `[section]` or `[[section]]` header,
  because anything after a header belongs to that section. Repeatable sections (`[[autograb]]`,
  `[[tag]]`, `[[library]]`, ...) may be interleaved with other sections, and their order is kept.
- **Environment overrides.** Every simple top-level setting can be overridden with an environment variable
  named `FETCHSHELF_CONF_<setting>` with the setting name exactly as written in the file, in lower case,
  for example `FETCHSHELF_CONF_mam_id`. Overrides apply on top of the file. List values are given
  comma-separated: `FETCHSHELF_CONF_ebook_types="epub,pdf"`. Sections (`[[autograb]]`,
  `[[qbittorrent]]`, ...) cannot be overridden this way, with two exceptions: the Hardcover token, as
  `FETCHSHELF_CONF_hardcover_token` or `FETCHSHELF_CONF_hardcover_token_file` (see [`[hardcover]`](#hardcover)), and
  the `[opds]` settings, as `FETCHSHELF_CONF_opds_libraries`, `FETCHSHELF_CONF_opds_username`,
  `FETCHSHELF_CONF_opds_password` and `FETCHSHELF_CONF_opds_password_file` (see [`[opds]`](#opds)).
  For any other setting, sections included, see
  [Values from the environment and from files](#values-from-the-environment-and-from-files).
- **Read-only view.** The Config page in the web UI shows the active configuration with secrets hidden.
  Changes to the file take effect after a restart.
- **Logging** is not part of the file, except [`log_mam_calls`](#top-level-settings): `FETCHSHELF_LOG` sets the
  level and `FETCHSHELF_LOG_DIR` enables a rolling log file in addition to console output.

### Values from the environment and from files

Any text value in the file, in any section, can take part or all of its value from an environment variable or a
file, to keep secrets out of `config.toml`:

- `${NAME}` is the value of the environment variable `NAME` (letters, digits and `_`, not starting with a digit).
- `${file:/full/path}` is the contents of the file, without the whitespace around it, so the newline at the end of
  a secret file doesn't count. The path must be a full path.
- `$${` writes a literal `${`.

```toml
[[qbittorrent]]
url = "http://qui:7476/proxy/${QUI_KEY}"
username = "admin"
password = "${file:/run/secrets/qbittorrent_password}"

[audiobookshelf]
url = "http://audiobookshelf"
token = "${ABS_TOKEN}"
```

With Docker Compose, the variables go under the service's `environment:` (or in an `env_file`), and a file from
Compose's `secrets:` is mounted at `/run/secrets/<name>`.

- **Errors.** A variable that isn't set, a file that can't be read, or a `${` written wrong stops startup. The error
  names the setting by its place in the file, such as `qbittorrent[0].password`, and the variable or the file, never
  the value. A variable set to an empty value gives an empty value, which the setting's own checks then see.
- **Checks.** The values are put in before anything else reads the file, so every check above applies to them, and
  environment overrides (`FETCHSHELF_CONF_...`) still apply on top.
- **Shown values.** The Config page and `--check-config` show the values put in, with secrets hidden as always.
- **Not in lists set on the Lists page.** Their values are used as typed.
- The `_file` settings (`mam_id_file`, the Hardcover `token_file`, the `[opds]` `password_file`, the `[[notify]]`
  `url_file`) work as before.

### Value types used below

| Type | Meaning |
|---|---|
| minutes | A whole number of minutes. `0` means "never on a schedule, run only when started from the UI". |
| size | A number plus a unit: `B`, `KiB`, `MiB`, `GiB`, `TiB` (powers of 1024). `KB`, `MB`, `GB`, `TB` mean the same. Decimals are allowed, for example `"1.2 GiB"`. Written as a string. |
| date | `"YYYY-MM-DD"`, as a string. |
| list | A TOML array of strings, for example `["epub", "pdf"]`. |

### Checking a configuration

`--check-config` loads the configuration the way startup does, environment overrides included, and either
prints what it understood or the reason Fetchshelf would not start. It contacts no service, leaves the database
alone, and is safe to run while Fetchshelf is running. To check an edited `config.toml` before restarting:

```sh
docker exec fetchshelf dotnet /app/Fetchshelf.Web.dll --check-config
```

To check a configuration against a new image before switching to it:

```sh
docker run --rm --entrypoint dotnet -v /path/to/config:/config:ro ghcr.io/crimsonking60/fetchshelf:<version> /app/Fetchshelf.Web.dll --check-config
```

This skips the image's start script, which would otherwise change the owner of the files in `/config`, and
mounts the folder read-only. Pass the same `FETCHSHELF_CONF_...` variables (`-e` or `--env-file`) if the
running container uses any, and mount whatever `mam_id_file` points to if it is outside `/config`.

The summary lists the libraries and every job under the name and schedule the **Jobs** page shows, and for each
[`[[file_list]]`](#file_list) whether its file is there and how many books it holds. With the database at hand
(`FETCHSHELF_DATA_FILE`), which it only reads, it also lists the lists set on the **Lists** page, and why any of them
isn't run with this configuration, such as a `client` the file no longer has, and, without `lists_in_ui = true`, that
changing them needs it. Such a list doesn't stop Fetchshelf starting. Secrets appear only as set or not set. The exit code is `0` when the configuration is good and `1` when it isn't, or when
there is no configuration file (which `--check-config` doesn't create).

## How the pieces fit together

Fetchshelf has two halves that can be used independently.

**Auto-downloader** — finds torrents on MAM and adds them to qBittorrent:

```
[[autograb]]        search MAM on a schedule        ───▶ selection ─▶ download ─▶ qBittorrent
                                                            ▲
[[hardcover_list]]  books you want, from Hardcover ─────────┤
[[file_list]]       books you want, from a file ────────────┤
[[bookmarks_list]]  your MAM bookmarks ─────────────────────┤
[follow]            followed series and authors ────────────┤
[upgrade]           better copies of books you have ────────┘
```

- Every source decides **which** torrents qualify using the [shared torrent filter](#the-shared-torrent-filter)
  and **how** to pay for them using [`cost`](#cost).
- `ebook_types` / `audio_types` / ... decide which torrents have a usable file format at all, and which
  of two copies of the same book is better.
- `[[tag]]` rules (or a block's own `category`) decide which qBittorrent category
  and tags a new download gets. In the same way, `client` and `save_path` decide which `[[qbittorrent]]` gets it
  and which folder it is saved in; without them it goes to the first `[[qbittorrent]]`, into the folder its
  category or qBittorrent's default gives.
- `min_ratio`, `unsat_buffer` and `wedge_buffer` cap how much the downloader may spend. A block's own
  `unsat_buffer` / `wedge_buffer` (on a named `[[autograb]]`, any list, `[follow]` or `[upgrade]`)
  override the global ones. The downloader reads them when it starts each
  torrent, so a changed value also applies to torrents already waiting on the **Queue** page.

**Library organizer** — turns finished downloads into a tidy folder tree:

```
qBittorrent (finished torrent) ─▶ [[library]] match ─▶ Author/Series/Title folder + metadata.json
          │                         by category or            ▲
          │                         download_dir              │ path_mapping translates the
          └─ category/tags set by [[tag]] rules ─────────────┘ client's paths to Fetchshelf's
```

- A `[[library]]` picks up torrents by their **qBittorrent category** (which a `[[tag]]` rule, or a
  block's own `category`, sets) or by their **save path** (`download_dir`).
- `[[qbittorrent]]` `path_mapping` tells Fetchshelf where the client's files are from its own point of
  view, which matters in Docker.
- Every library, whatever its media types, gets the same folder tree and a `metadata.json` next to each
  book's files, readable by any app or script. A library can also get a `metadata.opf`, Calibre's format.
- `[audiobookshelf]` is optional; without it Audiobookshelf can still pick the books up from the
  metadata files.
- When a better format of a book is linked, the old copy is retired, and `on_cleaned` on the
  `[[qbittorrent]]` entry says what to do to it in the client.

With two qBittorrents, such as one for audiobooks on a large disk and one for ebooks, each gets a `name`, and the
blocks (or `[[tag]]` rules) say which one a download goes to. A `save_path` puts the downloads in a folder of their
own without a category path set up in qBittorrent; a library then accepts them by that folder (`download_dir`,
after `path_mapping`) or by their category:

```toml
[[qbittorrent]]
name = "audio"
url = "http://qbittorrent-audio:8080"
username = "admin"
password = "replace-with-your-qbittorrent-admin-password"

[[qbittorrent]]
name = "ebooks"
url = "http://qbittorrent-ebooks:8080"
username = "admin"
password = "replace-with-your-qbittorrent-admin-password"

[[tag]]                                     # audiobooks to the large disk
categories = { audio = true, ebook = false }
client = "audio"
save_path = "/big-disk/audiobooks"

[[tag]]
categories = { audio = false, ebook = true }
client = "ebooks"
category = "ebooks"

[[library]]
name = "Audiobooks"
download_dir = "/big-disk/audiobooks"       # as Fetchshelf sees it, after path_mapping
library_dir = "/library/audiobooks"

[[library]]
name = "Ebooks"
category = "ebooks"
library_dir = "/library/ebooks"
```

## Top-level settings

These go at the top of the file, before any section.

| Setting | Default | Description |
|---|---|---|
| `mam_id` | (required, or `mam_id_file`) | MAM session id: the cookie value created under your MAM security preferences. Empty means the UI runs but no jobs do. Treat it as a secret. |
| `mam_id_file` | unset | Full path of a file that holds the MAM session id, instead of writing it in `mam_id`. See [below](#reading-mam_id-from-a-file). |
| `web_host` | `"0.0.0.0"` | Address the web UI listens on. |
| `web_port` | `3157` | Port the web UI listens on, 1 to 65535. |
| `web_url` | unset | The address Fetchshelf's web UI answers at, such as `"https://fetchshelf.example.net"`: the address [`[[notify]]`](#notify) messages link to. It must be a full `http://` or `https://` address. Without it, messages carry no links. |
| `allowed_hosts` | `[]` | The host names Fetchshelf answers to, without a scheme, port or path, such as `["fetchshelf.lan", "books.example.org"]`. `*.example.org` allows its subdomains. Empty answers to any name. When set, `localhost`, `127.0.0.1`, `[::1]` and the address the container's health check uses are allowed too, and a request for any other name gets HTTP 400. See [Security and privacy](user-guide.md#security-and-privacy). |
| `password_hash` | unset | The hash of the password the web pages ask for, as `--hash-password` prints it. Unset, the pages ask for no password. See [Logging in to the web pages](#logging-in-to-the-web-pages). Can come from the environment or a file: see [Values from the environment and from files](#values-from-the-environment-and-from-files). |
| `min_ratio` | `2` | Fetchshelf never starts a download that would take your account below this ratio. Must be above 0. |
| `unsat_buffer` | `10` | Number of unsatisfied-snatch slots always left free. Can be overridden per block: a named `[[autograb]]`, any list (`[[hardcover_list]]`, `[[file_list]]`, `[[bookmarks_list]]`), `[follow]` or `[upgrade]`, and for the Search page's downloads in `[search]`. A torrent Fetchshelf has just fetched counts as a slot in use at once, before MAM counts it (for up to 10 minutes), so jobs running right after it don't take the same slot. The buffer decides when the Download job starts a torrent, not what is selected: an autograb, list, Follow or Upgrade queues what it matches (up to its `max_active_downloads`), and the Download job starts it, in the queue's order, once a slot is free beyond the buffer of the block that picked it. |
| `wedge_buffer` | `0` | Fetchshelf never uses a freeleech wedge that would leave fewer than this many, including for **Wedge download** on the Search page. Can be overridden per block and in `[search]`, as `unsat_buffer`. |
| `min_seeders` | `1` | The [`min_seeders`](#the-shared-torrent-filter) of every `[[autograb]]` block and every `grab` block (`[[hardcover_list.grab]]`, `[[file_list.grab]]`, `[[bookmarks_list.grab]]`, `[[follow.grab]]`, `[[upgrade.grab]]`, and the `free` block `[upgrade]` uses when it has none) that doesn't set its own, so a torrent nobody seeds is not downloaded. `0` means no minimum. A block whose own `max_seeders` is below it gets no minimum. **`[[tag]]` rules don't use it.** |
| `add_torrents_stopped` | `false` | Add torrents to qBittorrent in the stopped state. |
| `download_after_selection` | `true` | Start the Download job as soon as an autograb, a list, Follow, Upgrade, the Search page or the Following page selects a torrent. With `false`, selections wait on the **Queue** page for the next scheduled Download run, every `download_interval` minutes, which leaves time to look them over first. |
| `exclude_narrator_in_library_dir` | `false` | Leave the `{Narrator}` part out of library folder names. See [folder naming](#folder-naming). |
| `database_wal` | `false` | Use SQLite's write-ahead log, so pages stay responsive while a job writes. Only for a database on a local disk: on a network share it corrupts the database. Read at startup; turning it off again switches the database back. See [Database setup](database-setup.md). |
| `link_method` | `"hardlink_or_copy"` | How files are placed in every `[[library]]` that does not set its own `method`. Same values as [`method`](#library). |
| `metadata_json` | `true` | Whether every `[[library]]` that does not set its own `metadata_json` writes a `metadata.json`. See [`[[library]]`](#library). |
| `metadata_opf` | `false` | Whether every `[[library]]` that does not set its own `metadata_opf` writes a `metadata.opf`. See [`[[library]]`](#library). |
| `metrics` | `false` | Serve Prometheus metrics at `/metrics`. See [Prometheus metrics](#prometheus-metrics). |
| `split_collections` | `false` | Whether every `[[library]]` that does not set its own [`split_collections`](#library) splits a collection into one library book each. See [Collections](user-guide.md#collections). |
| `genres` | `false` | Use MAM's genres and its fiction/nonfiction: libraries can take books by genre ([`allow_genres`, `deny_genres`, `fiction`](#libraries-by-genre)), the Torrents, Books and Search pages filter by them, a torrent's **Edit** page sets them, and `metadata.json`, `metadata.opf`, Audiobookshelf and OPDS get MAM's genre names with *Fiction* or *Nonfiction*. Off, Fetchshelf behaves as it did without them, and those library settings stop startup. |
| `read_status` | `false` | A book's details on the **Books** page have **I have read this**, and the page filters by it. The marks are kept in the database. With `read_status_from_hardcover`, they can also come from Hardcover. See [Marking books as read](user-guide.md#marking-books-as-read). |
| `read_status_from_hardcover` | `false` | Marks the books on your Hardcover *Read* status as read, by the **Hardcover read** job. Needs `read_status = true` and [`[hardcover]`](#hardcover). It only marks books, never unmarks them, and a mark taken off by hand stays off; nothing is written to Hardcover. See [Read on Hardcover](user-guide.md#read-on-hardcover). |
| `hardcover_read_interval` | `60` | Minutes between **Hardcover read** runs, 0 to 43200. `0` runs it only from the **Jobs** page. Only used with `read_status_from_hardcover = true`. |
| `lists_in_ui` | `false` | **Experimental.** Lists ([`[[hardcover_list]]`](#hardcover_list), [`[[file_list]]`](#file_list), [`[[bookmarks_list]]`](#bookmarks_list)) can be added, changed, copied from this file and removed on the **Lists** page, as well as set here. Off, lists already set on the page keep running, but can't be changed or removed there. See [Lists set on the page](user-guide.md#lists-set-on-the-page). |
| `menu` | the default menu | The top bar's sections and pages, in order, with pages left out of it in a last section, **Others**. See [The menu](#the-menu). |
| `home_page` | the menu's first page | The page `/` and the Fetchshelf name at the top left lead to, by its key, such as `"search"`. See [The home page](#the-home-page). |
| `covers` | `0` | Write a cover into every linked book's folder that has no image, from the book's own files (each Link run spends at most about 20 seconds reading them) or, at most this many per run, fetched: from Hardcover (with the `[hardcover]` token) by ISBN, ASIN, or title and author, then from Open Library by ISBN, then, for audiobooks, from Audnexus by ASIN; `0` to `100`. Only those details are sent. `0` writes none. Series libraries are left out. Never from MAM, whose image server refuses Fetchshelf. Its old name, `covers_from_mam`, still works, with a warning to rename it; both set is an error. See [Covers](user-guide.md#covers). |
| `metadata_lookups` | `0` | How many linked books each Link run looks up, newest first, at Hardcover (with the `[hardcover]` token) by ISBN or ASIN, else by title and author, then at Open Library, for the year each was first published (shown on the Books page and sorted by), its series, pages, genres and ISBN; `0` to `100`. Only the ISBN, ASIN, title and first author are sent; a comic book is looked up by its ISBN only, as the sources list collected volumes, not single issues. `0` looks up none, so nothing is sent anywhere. A book not found is looked up again after 90 days, one found after a year, and one refreshed from MAM on its next run. What is found is kept apart from MAM's metadata. The year goes into `metadata.json` (`publishedYear`), `metadata.opf` (`dc:date`), Audiobookshelf and OPDS (`dc:issued`), and with `genres = true` the genres follow MAM's there; when a lookup changes these, the book's metadata files are written again and its Audiobookshelf item updated. An ebook found by title, or an audiobook found by ASIN, without an ISBN on MAM gets the ISBN found, for covers and list matching. See [First published years](user-guide.md#first-published-years). |
| `description` | `"mam"` | Whose description a book gets in `metadata.json`, `metadata.opf`, Audiobookshelf, OPDS and the Books page: `"mam"`, MAM's (the uploader's); `"lookup"`, the one `metadata_lookups` found at Hardcover, else MAM's. A description written on a torrent's **Edit** page is used either way. A torrent's page shows both. A change reaches the metadata files at a book's next relink or lookup. |
| `search_interval` | `30` | Minutes between runs of each autograb block, and of the Download job unless `download_interval` is set. Each `[[autograb]]`, list, `[follow]` and `[upgrade]` can set its own `search_interval`, which overrides this one for that block. `0` means the jobs only run from the **Jobs** page; at most 43200 (30 days). After a restart, a job's first run follows its last run, or comes within a few minutes of start for a job that is due. |
| `download_interval` | `search_interval` | Minutes between scheduled runs of the Download job, which starts the selections still waiting on the **Queue** page, such as those held back by the unsatisfied-snatch, ratio or wedge budgets. Selections start it at once anyway, with `download_after_selection`. A run with nothing waiting contacts neither MAM nor qBittorrent. `0` means it runs only from the **Jobs** page and after selections; at most 43200, and the first run after a restart, as for `search_interval`. |
| `link_interval` | `10` | Minutes between scans for finished torrents to link into libraries. `0` to 43200, and the first run after a restart, as for `search_interval`. |
| `ignore_torrents` | `[]` | MAM torrent ids that must never be selected, as strings of digits, such as `["123456"]`. |
| `extra_categories` | `[]` | qBittorrent categories the web UI offers alongside the ones your `[[library]]` blocks use, such as `["seed-only"]`, for torrents that belong in no library. They appear, marked *no library*, in **Set category** and **Set category and tags** on the **Torrents** pages and in **Download into** on the Search page. A torrent in one is never linked, unless a library picks it up by its save path. |
| `languages` | `[]` | The [`languages`](#the-shared-torrent-filter) of every `[[autograb]]`, `[[hardcover_list.grab]]`, `[[file_list.grab]]`, `[[bookmarks_list.grab]]` and `[[follow.grab]]` block that doesn't set its own, and the language the Search page starts with. Empty means any language. **`[[tag]]` rules don't use it.** Same names as in the filter; see [languages](#languages). |
| `audio_types` | `["m4b", "m4a", "mp4", "mp3", "ogg"]` | File extensions wanted for Audiobooks and Periodical Audiobooks, best first. |
| `ebook_types` | `["epub", "cbz", "pdf", "mobi", "azw3", "azw", "cbr"]` | Same for Ebooks and Periodical Ebooks, and for Manga and Comic Books while `comic_types` is unset. |
| `comic_types` | unset | Same for Manga and Comic Books, such as `["cbz", "cbr", "pdf", "epub"]`. Unset means they use `ebook_types`, as one list for novels, such as `["epub", "pdf"]`, would turn down every comic in `cbz`. |
| `music_types` | `["flac", "mp3", "pdf"]` | Same for Musicology. |
| `radio_types` | `["mp3"]` | Same for Radio. |
| `page_explanations` | `true` | Show a short explanation under each page title in the web UI. |
| `job_explanations` | `true` | Show a short description of each job on the Jobs page. |
| `dry_job_buttons` | `true` | Show **Dry run** next to **Run now** on the Jobs page for autograbs, lists, Follow and Upgrade. `false` hides the buttons; `dry_run` in a block still works. |
| `log_mam_calls` | `false` | Write every call to MAM to the log: its method, URL, what it posts and the HTTP status of the answer. The **Config** page turns it on and off without a restart. See [Logging the calls to MAM](user-guide.md#logging-the-calls-to-mam). |

Notes:

- **Format lists do three jobs.** A torrent is only downloaded if it contains at least one listed
  extension, only its best listed formats are linked into a library (see [`[[library]]`](#library)), and
  the list order ranks competing copies of the same book: the copy whose first listed extension comes
  earliest wins, and between two linked copies that rank the same, the larger one is kept. With
  `ebook_types = ["epub", "pdf"]`, an epub replaces a pdf of the same book. A `[[library]]` can override
  `audio_types`, `ebook_types` and `comic_types`. A torrent being selected is then checked against the lists of the
  library it will be linked into, worked out from the category, save path and tags it gets and from its genres, as the
  Link job does; the top-level lists apply when no library takes it.
- **Intervals** are per job: each `[[autograb]]` block runs on its own timer. A job
  with interval `0` is still listed on the Jobs page and can be started with **Run now**.
- **Buffers** are subtracted from your limits before anything is downloaded. If your unsat limit is 200,
  you have 150 unsatisfied snatches and `unsat_buffer` is 10, a run may add at most 40 torrents.
- **Ratio budget.** Free torrents cost no ratio. Others may only be downloaded while the remaining
  budget, `uploaded / min_ratio − downloaded − bytes already downloading`, covers their size. That is the
  most that can be downloaded while the ratio stays at `min_ratio`. The Download job logs the budget at the
  start of every run that has something to download.

### Reading `mam_id` from a file

`mam_id_file` keeps the session id out of `config.toml`, for example in a Docker secret:

```toml
mam_id_file = "/run/secrets/mam_id"
```

- **One or the other.** Setting both `mam_id` and `mam_id_file` is an error. An empty `mam_id = ""`, as in
  the file Fetchshelf creates on first start, does not count as set.
- **Full path.** The value must be a full path. Fetchshelf reads the file at startup, so a changed session
  id takes effect after a restart.
- **Contents.** The file holds only the session id. Spaces and line breaks around it are ignored, so a
  trailing newline is fine. An empty file is the same as an empty `mam_id`: the web UI runs but no job
  does.
- **Errors.** A file that does not exist or cannot be read stops Fetchshelf from starting, and the error
  names the path.
- **Environment.** Like `mam_id`, it can be set with `FETCHSHELF_CONF_mam_id_file`. The check for both
  being set happens after environment overrides, wherever each value comes from.
- **Config page.** The Config page shows the path; the session id itself stays hidden.

### Logging in to the web pages

With `password_hash` set, every page asks for a password first. There is one password and no user names. To make
the setting, run `--hash-password` and type the password twice (at least 8 characters; nothing is shown while
typing):

```sh
docker exec -it fetchshelf dotnet /app/Fetchshelf.Web.dll --hash-password
```

It prints the complete setting, with a comment saying what to do with it:

```toml
# The password for Fetchshelf's web pages. Put this line at the top level of config.toml (above the first [section])
# and restart Fetchshelf. To stop asking for a password, remove it.
password_hash = "AQAAAAIAAYagAAAAE..."
```

Copy those lines into `config.toml` above the first `[section]`, and restart Fetchshelf. Piped in
(`echo "$PASSWORD" | docker exec -i fetchshelf dotnet /app/Fetchshelf.Web.dll --hash-password`), it reads one line
instead, and prints the same lines with nothing else, for scripts.

- **The hash, not the password.** `password_hash` holds a salted PBKDF2 hash, not the password itself; a value that
  isn't one stops Fetchshelf from starting, with a message saying so. The same password gives a different hash each
  time, and any of them works. `FETCHSHELF_CONF_password_hash` sets it too.
- **Staying logged in.** The login lasts until the browser closes, or, with **Keep me logged in on this device**,
  30 days from the last visit. **Log out** at the end of the menu bar ends it.
- **A new password** logs every browser out. To get back in without the password, put a new hash in, or remove
  `password_hash`, and restart.
- **Wrong passwords.** Each one is logged with the address it came from, never what was typed. After 5 from one
  address within 15 minutes, that address is turned away until the first of them is 15 minutes old. Behind a reverse
  proxy every request comes from the proxy's address, so the limit is shared.
- **What doesn't ask for the login:** `/health`, for Docker's health check; `/metrics`, as Prometheus can't log
  in; and the [OPDS catalog](#opds), as e-readers can only log in with its own `username` and `password`. Fetchshelf
  warns at startup when `password_hash` is set and either of the last two is open.
- **Over plain HTTP** the password crosses the network as typed, as on any login page. Reach Fetchshelf over HTTPS,
  through a reverse proxy, when it is used from outside your home network.

### Prometheus metrics

With `metrics = true`, `/metrics` answers in Prometheus's text format. It asks for no login, even with
[`password_hash`](#logging-in-to-the-web-pages), and `allowed_hosts` applies to it. A scrape reads only what Fetchshelf has stored or last read: it never calls MAM or
qBittorrent. A value not known yet, such as the account's numbers before the first read since Fetchshelf started, is
left out rather than reported as 0.

| Metric | Type | What it is |
|---|---|---|
| `fetchshelf_mam_ratio`, `fetchshelf_mam_uploaded_bytes`, `fetchshelf_mam_downloaded_bytes` | gauge | The account's ratio, upload and download, as last read from MAM. |
| `fetchshelf_mam_wedges`, `fetchshelf_mam_bonus_points` | gauge | Its freeleech wedges and bonus points. |
| `fetchshelf_mam_unsatisfied`, `fetchshelf_mam_unsatisfied_limit` | gauge | Its unsatisfied snatches, and how many it may have. |
| `fetchshelf_ratio_budget_bytes` | gauge | What may still be downloaded on ratio without going below `min_ratio`, as the **Account** page works it out. |
| `fetchshelf_mam_paused` | gauge | 1 while calls to MAM are paused after MAM refused one, else 0. |
| `fetchshelf_selected_waiting` | gauge | Selections waiting to be downloaded. |
| `fetchshelf_torrents{media_type, library}` | gauge | Torrents in the libraries. |
| `fetchshelf_grabbed_total{cost}` | counter | Torrents grabbed, by cost: `freeleech`, `vip`, `personal_freeleech`, `wedge` or `ratio`. |
| `fetchshelf_linked_total` | counter | Torrents linked into a library. |
| `fetchshelf_job_last_run_timestamp_seconds{job, result}` | gauge | When each job's last run ended (or started, while it runs), and how it ended. |
| `fetchshelf_job_failing{job}` | gauge | 1 while a job's runs keep failing, as the **Jobs** page marks it, else 0. |

A Prometheus scrape job:

```yaml
scrape_configs:
  - job_name: fetchshelf
    scrape_interval: 1m
    static_configs:
      - targets: ["fetchshelf:3157"]
```

### The menu

`menu` sets what the top bar holds and in what order: sections, each with its pages on a second bar under the top bar
while one of them is open, and pages on the top bar by themselves. Left out, the menu is the default below.

```toml
menu = [
  { section = "Library", pages = ["books", "following", "series", "lists", "library_check"] },
  "search",
  { section = "Manage", pages = ["torrents", "queue", "jobs", "errors", "duplicates", "config"] },
  { section = "Insight", pages = ["account", "events", "statistics", "unsatisfied", "mam_api"] },
]
```

Each item of `menu` is one of:

- **a page's key**, such as `"search"`: the page on the top bar by itself, under its label;
- **`{ page = "...", label = "..." }`**: the same, under another label;
- **`{ section = "...", pages = [...] }`**: a section, under its name. Each of its `pages` is a key or
  `{ page, label }`. A section can't hold another one.

Like every top-level setting, `menu` goes above the first `[section]` of the file. An inline table (`{ ... }`) must be
written on one line; the list around it may take several, as above.

Pages are named by keys that stay the same when a label changes:

| Key | Page | Label |
|---|---|---|
| `books` | Books, and the shelves' pages | Books |
| `following` | Following; only with [`[follow]`](#follow) | Following |
| `series` | Series | Series |
| `lists` | Lists; only with a list, or with `mam_id` set, so one can be added | Lists |
| `library_check` | Library check | Library check |
| `search` | Search, and a search result's page | Search MAM |
| `torrents` | Torrents | Torrents |
| `queue` | Queue | Queue |
| `jobs` | Jobs | Jobs |
| `errors` | Errors | Errors |
| `duplicates` | Duplicates | Duplicates |
| `config` | Config | Config |
| `account` | Account; only with `mam_id` set | Account |
| `events` | Events | Events |
| `statistics` | Statistics | Statistics |
| `unsatisfied` | Unsats burndown; only with [`[seeding]`](#seeding) | Unsats burndown |
| `mam_api` | MAM API stats; only with `mam_id` set | MAM API stats |

- **Every page stays reachable.** Pages that `menu` leaves out go to a last section, **Others**, in the order of the
  table above. When `menu` names every page, there is no Others.
- **Pages only shown with some settings** are left out when those settings aren't there, and so is a section with none of
  its pages left; naming them is no mistake, so one `menu` serves files with and without `[follow]` or `[seeding]`.
- **A section with one page shown** has no second bar, as Search MAM has by default.
- **Counts** on a page, such as the errors on Errors, are shown on its section's link too, wherever the page is.
- **Mistakes stop Fetchshelf starting**, and `--check-config` reports them: a key it doesn't know (the message lists
  those it does), a page named twice, a section without a name or without pages, two sections of the same name, a
  section called *Others*, a section inside a section, and a table with keys other than these.

`--check-config` prints the menu it will use, a line per section, with Others.

The menu before the two-level bar of 2026-12, with its labels of then, is written as below. Its pages and sections
are on the same two-level bar as today's; the old bar's dropdowns are not brought back. As its first page is Search,
that is the home page too, as it was then.

```toml
menu = [
  { page = "search", label = "Search" },
  "torrents", "queue", "jobs", "errors",
  { section = "Library", pages = ["books", "series", "following", "lists", "duplicates", "library_check"] },
  { section = "Insight", pages = ["events", "statistics", { page = "unsatisfied", label = "Unsatisfied burndown" }, { page = "mam_api", label = "MAM API" }] },
  "account",
  "config",
]
```

### The home page

`home_page` names the page that `/` leads to, and with it the Fetchshelf name at the top left and the page after
logging in, by a key from [the menu's table](#the-menu), such as `home_page = "search"`.

- Left out, it is the first page of the menu as shown, left to right: Books with the default menu.
- It can be any page, including one in Others.
- A key Fetchshelf doesn't know stops it starting. A page these settings don't show, such as `following` without
  `[follow]`, is a warning at start-up and in `--check-config`; `/` then leads to the menu's first page.
- `/` with a search in it (`/?Q=...`), an old link to a search from when the Search page was the home page, still
  leads to the Search page.

## `[search]`

Optional. Settings for the web UI's manual Search page.

| Setting | Default | Description |
|---|---|---|
| `wedge_over` | unset | A [size](#value-types-used-below). Search results larger than this get the "download with wedge" button highlighted. |
| `unsat_buffer` | global | Overrides the global [`unsat_buffer`](#top-level-settings) for downloads from the Search page, such as `0` to let them use every slot while the jobs keep their buffer. |
| `wedge_buffer` | global | Overrides the global [`wedge_buffer`](#top-level-settings) for downloads from the Search page, including **Wedge download**, such as `0` to let them use every wedge while the jobs keep their buffer. |
| `covers` | `false` | Show a cover in a search result's details, from the same sources as the top-level `covers` (Hardcover with its token, Open Library, Audnexus), by the result's ISBN, ASIN, title and author; remembered for an hour. Never from MAM, whose image server refuses Fetchshelf. See [Covers](user-guide.md#covers). |

## `[audiobookshelf]`

Optional. Leave the section out to turn the integration off.

| Setting | Default | Description |
|---|---|---|
| `url` | (required) | Base URL of your Audiobookshelf server, as Fetchshelf reaches it, such as `http://192.168.1.10:13378` or a Docker service name like `http://audiobookshelf`. Also used for the links to Audiobookshelf on the torrent and book pages, unless `browser_url` is set. |
| `browser_url` | unset | The address you open Audiobookshelf at in a browser, such as `http://192.168.1.10:13378`, for the links to it on the torrent and book pages. Set it when `url` is an address only Fetchshelf can reach, such as a Docker service name. Unset, the links use `url`. |
| `token` | (required) | API token for Audiobookshelf. Treat it as a secret, and see [Values from the environment and from files](#values-from-the-environment-and-from-files) to keep it out of the file. |
| `interval` | `10` | Minutes between runs of the **Audiobookshelf** job, which matches linked books to Audiobookshelf items and keeps the shelves marked *Show in Audiobookshelf* as collections there. `0` to 43200, as for `search_interval`. |
| `scan_library` | `false` | `true` asks Audiobookshelf to scan a library after Fetchshelf changes its files: links, relinks, cleans, unlinks and Library check deletions. For a library on a network share (SMB, NFS), where Audiobookshelf's folder watcher sees no changes. Fetchshelf waits until no file has changed for 30 seconds, then asks once for each Audiobookshelf library that holds a changed folder. Audiobookshelf allows this only to an **admin** user's token; with another token, the log says it was refused and nothing else happens. See [below](#scanning-the-library). |
| `media_type` | `[]` | The [media types](#media-types) kept in step with Audiobookshelf, such as `["Audiobook"]` to leave ebooks out; empty for every type. Books of another type are not matched, so their metadata is not pushed, their items are not deleted, and they are not put in shelf collections. A book of such a type matched before is let go on the next run: its Audiobookshelf item stays as it is. |
| `path_mapping` | `{}` | Table mapping a path prefix as Audiobookshelf sees it to the same location as Fetchshelf sees it, in the same order as qBittorrent's [`path_mapping`](#qbittorrent). |

```toml
[audiobookshelf]
url = "http://192.168.1.10:13378"
token = "replace-with-your-audiobookshelf-api-token"
media_type = ["Audiobook"]                 # leave ebooks out

[audiobookshelf.path_mapping]
"/media" = "/mnt/Data/media/abs"   # Audiobookshelf's path = Fetchshelf's path
```

What it does:

- The **matcher** looks for linked torrents that have no Audiobookshelf id yet, finds the Audiobookshelf
  library whose folders contain the book's library path, and stores the matching item's id. Audiobookshelf
  must therefore see the library at the same path as Fetchshelf, or `path_mapping` must say where
  Audiobookshelf sees it. A mapping lets Audiobookshelf mount only the library, without the downloads
  Fetchshelf needs for hardlinking. Fetchshelf translates a book's path by the longest Fetchshelf path that
  contains it, replacing just that part.
- **Validation.** Two Audiobookshelf paths can't map to the same Fetchshelf path. In 2026.11.5 the table was
  read the other way round, Fetchshelf's path = Audiobookshelf's path; a table that looks written in that
  order (its Fetchshelf side has nothing to do with any `library_dir`, while its Audiobookshelf side does)
  stops Fetchshelf from starting, with a message saying to swap the two sides.
- After linking, and after a metadata refresh, updated metadata is pushed to matched items.
- When a lesser format is retired into another folder than the better copy's, and when a book is unlinked,
  its Audiobookshelf item is deleted.
- The torrent and book pages link to the matched Audiobookshelf item, at `browser_url` (or `url`).
- A Books page shelf marked **Show in Audiobookshelf** is kept as a collection in each Audiobookshelf library holding its
  matched books, by the same job; the API key's user needs permission to update and delete. See
  [Shelves in Audiobookshelf](user-guide.md#shelves-in-audiobookshelf).

### Scanning the library

Audiobookshelf notices new books by watching its library folders, or by a scheduled or manual scan. The watcher sees
nothing on a network share, so a linked book stays out of Audiobookshelf until the next scan, and the matcher logs it
as *not in Audiobookshelf yet* meanwhile. With `scan_library = true`:

- Every change Fetchshelf makes to a library folder is noted, and once 30 seconds pass with no new one, Fetchshelf
  asks for one scan of each Audiobookshelf library holding a changed folder (found as the matcher finds a book's
  library, through `path_mapping`). A Link run's books share one scan.
- Folders in no Audiobookshelf library (an ebook library kept out of it, say) are skipped.
- Audiobookshelf scans in the background and doesn't say when it is done; the **Audiobookshelf** job matches the
  new books on its next run.
- A request that comes while Audiobookshelf is already scanning that library is ignored by Audiobookshelf (its log
  says *Already scanning*), and Fetchshelf can't tell. A book linked during a long scan may then wait for the next
  change's scan, or for Audiobookshelf's own schedule.
- Audiobookshelf unreachable, or refusing the token as not an admin's, is a warning in the log. The changes are not
  asked about again; the next change asks for a scan anew, and Audiobookshelf's own schedule still runs.

## `[hardcover]`

Optional. The token for [Hardcover](https://hardcover.app)'s API, which the
[`[[hardcover_list]]`](#hardcover_list) entries need. With it, [`covers`](#top-level-settings) and `[search] covers`
also look for covers on Hardcover, `[follow]` can follow the authors and series followed there
([follows from Hardcover](#follows-from-hardcover)), and [`read_status_from_hardcover`](#top-level-settings) can mark
the books read there as read. Leave the section out if you don't use Hardcover.

| Setting | Default | Description |
|---|---|---|
| `token` | (required, or `token_file`) | A personal access token from Hardcover: **Settings → Hardcover API → New API Key**. It may start with `Bearer `. Treat it as a secret. |
| `token_file` | unset | Full path of a file that holds the token, instead of writing it in `token`. Works like [`mam_id_file`](#reading-mam_id-from-a-file). |

```toml
[hardcover]
token_file = "/run/secrets/hardcover_token"
```

- **Permissions.** When you create the token, Hardcover asks which permissions it gets. Fetchshelf only
  reads, and needs `read:me` (to know which user you are), `read:library` (your reading statuses) and, for
  `list`, `read:lists`. Without one of them the job fails with a message naming the missing permission.
- **Expiry.** Hardcover tokens expire on the date you chose. After that the jobs fail with "Hardcover
  rejected the token"; create a new token and restart Fetchshelf.
- **Environment.** `FETCHSHELF_CONF_hardcover_token` and `FETCHSHELF_CONF_hardcover_token_file` set the two
  settings, and create the section if the file has none.
- **Beta.** Hardcover's API is still in beta, and Hardcover may change it or reset tokens without notice.

## `[opds]`

Optional. Serves your ebook libraries as an [OPDS](https://opds.io) catalog at `http://<fetchshelf>/opds`,
for e-readers and reading apps such as KOReader, Moon+ Reader or Thorium. Leave the section out to serve
nothing; an empty `[opds]` serves the ebooks in every library. Audiobooks are never served. See
[Reading on an e-reader](user-guide.md#reading-on-an-e-reader-opds) in the user guide.

| Setting | Default | Description |
|---|---|---|
| `libraries` | `[]` | The `name`s of the `[[library]]` entries whose ebooks to serve. Empty serves the ebooks in every library; a library with only audiobooks has nothing to serve and doesn't appear in the catalog. |
| `username` | unset | With `password`, the login readers must give. Unset serves the catalog without one. Can't contain `:`. |
| `password` | unset | The login's password. A secret: the Config page hides it. |
| `password_file` | unset | A file holding the password, read like [`mam_id_file`](#reading-mam_id-from-a-file): a full path, its trailing newline ignored. Setting both `password` and `password_file` is an error. |

```toml
[opds]
libraries = ["Ebooks", "Comics"]
```

- **What is served.** Every linked book whose MAM media type is Ebook, Manga, Comic Book or Periodical Ebook,
  in a served library, with the ebook format Fetchshelf linked for it. Audiobooks, including an audiobook's
  companion PDF, are not served.
- **Validation.** Every name in `libraries` must be the `name` of a `[[library]]`; an unknown name stops
  Fetchshelf from starting. Libraries without a `name` can only be served by leaving `libraries` empty.
- **Login.** With `username` and a password, every `/opds` address asks for them with HTTP Basic, which OPDS
  readers support; a wrong or missing login gets HTTP 401. Only the catalog asks: the **Books** page's covers and
  downloads are behind the pages' own login, [`password_hash`](#logging-in-to-the-web-pages), like the page. Setting `username` without a password, or a password without `username`, stops Fetchshelf
  from starting. A wrong login is logged with the address it came from, never with what was sent. HTTP Basic sends
  the password readably, so outside your home network, reach the catalog over HTTPS through a reverse proxy.
- **The Books page** offers each linked book's files for download with or without an `[opds]` section, in every
  library, whatever `libraries` says. See [Browsing your books](user-guide.md#browsing-your-books).
- **Environment.** `FETCHSHELF_CONF_opds_libraries` (comma-separated) sets `libraries`, and
  `FETCHSHELF_CONF_opds_username`, `FETCHSHELF_CONF_opds_password` and `FETCHSHELF_CONF_opds_password_file` the
  login. Each creates the section if the file has none.

## `[[qbittorrent]]`

Repeatable. Each entry is one qBittorrent Web UI. New downloads go to the **first** entry, unless the block that
selected them, or a `[[tag]]` rule, names another with `client`. Linking runs against every entry, and before a
download is added every entry is checked for it.

| Setting | Default | Description |
|---|---|---|
| `name` | unset | What a block's or `[[tag]]` rule's `client` refers to this entry by. Needed only then. Must be unique among the entries (ignoring case) and must not start or end with a space. |
| `url` | (required) | Web UI URL, for example `http://localhost:8080`. It may include a path, such as qBittorrent behind a reverse proxy at `https://example.com/qbittorrent` or a [qui](https://getqui.com/) client proxy URL, `http://qui:7476/proxy/<key>`; the key can come from the environment or a file (see [Values from the environment and from files](#values-from-the-environment-and-from-files)). |
| `username` | unset | Web UI user. Leave it out when qBittorrent asks this client for no login (localhost or a whitelisted subnet), or when a proxy such as qui logs in for it. |
| `password` | unset | Web UI password. Set both `username` and `password`, or neither. Treat it as a secret, and see [Values from the environment and from files](#values-from-the-environment-and-from-files) to keep it out of the file. |
| `path_mapping` | `{}` | Table mapping a path prefix as qBittorrent sees it to the same location as Fetchshelf sees it. Prefixes match whole folder names (`/downloads` doesn't match `/downloads2`), the longest matching prefix wins, and a trailing slash on either side makes no difference. |
| `on_cleaned` | unset | What to do in qBittorrent to a torrent whose files were retired in favour of a better format. A table with an optional `category` and a `tags` list; at least one of the two must be set. |
| `on_unlinked` | unset | What to do in qBittorrent to a torrent you **Unlink** from the library. The same table shape. |
| `on_invalid_torrent` | unset | What to do in qBittorrent to a torrent the Link job finds on MAM but can't read, because MAM's details hold a value Fetchshelf doesn't know, such as a new media type. The same table shape. See below. |

```toml
[[qbittorrent]]
url = "http://qbittorrent:8080"
username = "admin"
password = "replace-with-your-qbittorrent-admin-password"

[qbittorrent.path_mapping]
"/downloads" = "/data/torrents"      # qBittorrent's path = Fetchshelf's path

[qbittorrent.on_cleaned]
category = "superseded"
tags = ["superseded"]

[qbittorrent.on_unlinked]
category = "unlinked"
```

- **Through qui.** With qui's client proxy, `url` is the proxy URL qui shows when the key is made, and `username`
  and `password` are left out, as qui keeps the session with qBittorrent. `path_mapping` still maps the paths
  qBittorrent reports.
- **`path_mapping`** is needed when Fetchshelf and qBittorrent see the same folders under different
  paths, which is typical in Docker. The longest matching prefix wins, and it replaces just that prefix.
  Without a mapping, the paths qBittorrent reports are used as they are.
- **`on_invalid_torrent`** applies when the Link job looks a torrent up on MAM and finds it, but its details
  hold a media type, category, language or other value Fetchshelf doesn't know. The torrent can't be linked,
  and the Link error says what was applied. A **category** that no `[[library]]` uses is the useful choice:
  the torrent then no longer matches a library, so it isn't looked up again on every run. With only tags it
  is looked up, and fails, on every run as before. A torrent MAM doesn't have at all is not covered; it is
  usually from another tracker.
- **Categories** named in `on_cleaned`, `on_unlinked`, `on_invalid_torrent`, `[[tag]]` and a block's own
  `category` are created in qBittorrent automatically if they do not exist.
- **A download queued for a `client` that is no longer configured** (the config changed after it was selected) goes
  to the first entry, with a warning in the log.
- Hardlinks only work when the download folder and the library folder are on the same filesystem and, in
  Docker, reach Fetchshelf through the same mount: two separate mounts count as different filesystems even
  on one disk. See [`method`](#library).

## The shared torrent filter

`[[autograb]]`, `[[tag]]` and every `grab` block (`[[hardcover_list.grab]]`, `[[file_list.grab]]`,
`[[bookmarks_list.grab]]`, `[[follow.grab]]` and `[[upgrade.grab]]`) share one set of optional filter fields; a
`grab` block adds only its [`cost`](#cost). A torrent matches only if it satisfies **every** field that is set. A
field that is not set imposes no restriction (except `categories`, which always has defaults). In a `grab` block,
`name` is accepted but not used, and `[[upgrade.grab]]` ignores the top-level `languages`, as a book is searched for
in its own language.

| Field | Description |
|---|---|
| `name` | A label for the block, shown in logs, events and the UI. Needed for `max_active_downloads`, `unsat_buffer` and `wedge_buffer` on an autograb. An `[[autograb]]` or a list (`[[hardcover_list]]`, `[[file_list]]`, `[[bookmarks_list]]`) runs as a job of this name, so the name must be unique among them (ignoring case), must not be `Link`, `Clean`, `Download`, `Audiobookshelf`, `Follow`, `Upgrade`, `Bonus`, `Backup`, `Seeding`, `Library check`, `Hardcover read` or `Manual search`, must not look like `autograb[1]`, `hardcover_list[1]`, `file_list[1]` or `bookmarks_list`, and must not start or end with a space. A block without a name is called `autograb[0]`, `hardcover_list[0]`, `file_list[0]` or `bookmarks_list` on the Jobs page. |
| `media_type` | List of media types. The torrent must be one of them. See [media types](#media-types). |
| `categories` | Per main type: `true` (all categories), `false` (none, so that type is excluded) or a list of category names. Keys: `audio`, `ebook`, `musicology`, `radio`. Defaults: `audio` and `ebook` are `true`, `musicology` and `radio` are `false`. See [categories](#categories). |
| `languages` | List of language names. The torrent's language must be in the list; a torrent whose language is unknown fails. An `[[autograb]]` block, or a `grab` block of a list or of `[follow]`, that leaves it out uses the top-level `languages`; `languages = []` means any language, whatever the top-level setting. **A `[[tag]]` rule never uses the top-level `languages`**: without its own, it matches every language. See [languages](#languages). |
| `flags` | Table of flag name to `true` (flag required) or `false` (flag forbidden). Flags you do not mention are ignored. See [flags](#flags). |
| `min_size`, `max_size` | [Sizes](#value-types-used-below), inclusive. |
| `exclude_uploader` | List of uploader names to reject. |
| `uploaded_after`, `uploaded_before` | [Dates](#value-types-used-below). Inclusive of the whole day. |
| `min_seeders`, `max_seeders` | Inclusive numeric bounds, 0 or more. An `[[autograb]]` or `grab` block that leaves `min_seeders` out uses the top-level [`min_seeders`](#top-level-settings), 1 by default; `min_seeders = 0` takes torrents without seeders. **A `[[tag]]` rule never uses the top-level `min_seeders`.** |
| `min_leechers`, `max_leechers` | Inclusive numeric bounds, 0 or more. |
| `min_snatched`, `max_snatched` | Inclusive bounds on the number of times the torrent was completed. |
| `max_authors` | Maximum number of authors the torrent may list, inclusive, at least 1. Use it to skip anthologies. |

```toml
media_type = ["Ebook"]
categories = { ebook = ["Fantasy", "Science Fiction"] }
languages = ["English"]
flags = { explicit = false, abridged = false }
max_size = "50 MiB"
max_authors = 3
```

How the filter is applied:

- Where possible the filter is translated into MAM search parameters so MAM narrows the results, and the
  **full filter is then applied again locally** to every result. The local check is what counts.
- Because `categories` defaults to "audio and ebook, nothing else", a block without `categories` never
  matches Musicology or Radio. To include them, set `categories = { musicology = true }` or the
  `radio` equivalent.
- Several `flags` may be set at once, so one block can both require and forbid flags.
- A `[[tag]]` rule can also be applied to torrents you already have, from the Config page. In that case
  fields that need live data (uploader, seeders, leechers, snatched counts) are looked up from MAM
  for each torrent.

## `[[autograb]]`

Repeatable. An autograb is a scheduled MAM search. Each run searches, filters the results, selects what
qualifies within your budget, and hands the selection to the downloader.

Takes all [shared filter](#the-shared-torrent-filter) fields, plus:

| Setting | Default | Description |
|---|---|---|
| `type` | (required) | What to search. See below. |
| `description` | unset | A line of text shown under the block's job on the **Jobs** page and under its name on the **Config** page, such as what the block is for. |
| `cost` | `"free"` | How to pay for matching torrents. See [cost](#cost). |
| `query` | unset | Free-text search. Supports MAM's search syntax. |
| `search_in` | `[]` | Which fields the query matches against: `author`, `description`, `filenames`, `file_types`, `narrator`, `series`, `tags`, `title`. Empty means MAM's default fields. |
| `sort_by` | newest first | `newest_first` (same as unset), `oldest_first`, `random`, `low_seeders`, `low_snatches`, `high_seeders`, `high_snatches`, `largest_first` or `title`. Newest first is by upload date also with a `query`; for a `bookmarks` block it is MAM's own order, newest bookmark first. |
| `max_pages` | 50 for `bookmarks`, `freeleech`, `mine`; 1 otherwise | The most results to read per run, in hundreds, at least 1: `max_pages = 50` reads up to 5,000. Fetchshelf asks MAM for up to 1,000 at a time, so that is 5 requests. Reading stops early when MAM has no more. |
| `search_interval` | global `search_interval` | Minutes between runs, `0` to 43200. `0` means UI-triggered only. |
| `unsat_buffer` | global | Overrides the global buffer for what this block selects, which the Download job starts only with more slots free than this. Requires `name`. |
| `wedge_buffer` | global | Overrides the global buffer for this block. Requires `name`. |
| `max_active_downloads` | `20` | Cap on torrents selected by this block that are still waiting to be downloaded, at least 1. A run selects what it matches up to it, whether or not an unsatisfied-snatch slot is free: the queue holds the rest for the Download job. The autograbs without a `name` share one cap of 20; setting it needs `name`. |
| `dry_run` | `false` | Search and run every selection check, but select, write and download nothing. What each torrent would get is logged. It is listed under the run in the job's history too. **Dry run** on the Jobs page does one such run without this setting. |
| `mark_removed` | `false` | For torrents Fetchshelf already stores: if the results show a gap where a stored torrent should be, ask MAM directly, and mark the torrent as removed from MAM if it is gone. See [`mark_removed`](#mark_removed). Not for `type = "bookmarks"`. |
| `category` | unset | qBittorrent category forced on everything this block downloads. Overrides `[[tag]]` rules. |
| `client` | unset | The `name` of the [`[[qbittorrent]]`](#qbittorrent) that receives everything this block downloads. Unset: the first matching `[[tag]]` rule's, else the first `[[qbittorrent]]`. |
| `save_path` | unset | The folder qBittorrent saves everything this block downloads in, as qBittorrent sees it; an absolute path. Unset: the first matching `[[tag]]` rule's, else qBittorrent decides, from the category or its default. A library must accept the folder (`download_dir`) or the category for the download to be linked. |

### `type`

| Value | Searches |
|---|---|
| `"bookmarks"` | Your MAM bookmarks. A [`[[bookmarks_list]]`](#bookmarks_list) is the other way to download them. |
| `"freeleech"` | The global freeleech list. |
| `"new"` (alias `"torrents"`) | **All torrents** on MAM. The name refers to the default newest-first ordering, not to a separate set of torrents. |
| `"mine"` | Your own uploads. |
| `{ uploader = 12345 }` | One uploader's torrents, by MAM user id. |

`type` is required and has no default. `type` chooses the pool of torrents; `sort_by` chooses their order
within it.

### Relationships

- **Paging.** `max_pages` × 100 is the most results one run will read. For `new` with newest-first
  ordering and one page, a run only sees the 100 newest matches, which is enough for a block that runs
  every few minutes but will not backfill old books. Raise `max_pages` or use
  `uploaded_after` to control the window.
- **Budget.** A run selects torrents until the block has `max_active_downloads` waiting to be downloaded, 20
  unless set. With that many already waiting, nothing is selected (unless `cost` is `metadata_only` or
  `metadata_only_add`). The free unsatisfied-snatch slots, `unsat_buffer`, the ratio and the wedges don't
  limit what is selected: the Download job weighs them when it starts each torrent.
- **Duplicates.** A candidate that is the same book as something already selected or already in the
  library is skipped unless its format ranks better; a better format is selected and the older copy is
  retired by the cleaner later.
- **Several blocks.** Blocks run on their own timers, and only one MAM-talking job runs at a time.
  A book that one block has already selected is not selected again by another.
- **Never on a schedule.** `search_interval = 0` makes a block run only when you press **Run now**.

```toml
[[autograb]]
name = "New Terry Pratchett ebooks"
type = "new"
cost = "all"
query = '"Terry Pratchett"'
search_in = ["author"]
media_type = ["Ebook"]
languages = ["English"]
max_authors = 3
max_size = "30 MiB"
```

### `mark_removed`

MAM removes torrents now and then: replaced by a better upload, merged, or taken down. With
`mark_removed = true`, a block's run notices this for books Fetchshelf already stores:

- After reading its result pages, the run takes the lowest and highest MAM id among all results, before
  any filtering of Fetchshelf's own. A stored torrent whose MAM id lies in that range but which the results
  didn't include is a gap.
- Most gaps are not removals: MAM's search narrows by category, language and the query, so stored books that
  simply don't match the search fall inside the range of every page. Each gap is therefore looked up on MAM
  by its id, at most **20 per run**, and a torrent MAM still had is left alone for **7 days** before it is
  looked up again. Those looked up longest ago, or never, go first.
- A torrent MAM no longer has is marked as removed from MAM: it shows under *Problems* on the Torrents page,
  its page says so, and a *Removed from MAM* event is logged. Nothing is changed in qBittorrent or in the
  library: it keeps seeding and stays linked, and what to do with it is up to you.
- With `dry_run`, the lookups still happen, but nothing is marked; what would be is logged.
- A run whose queue is full (`max_active_downloads` reached) selects nothing, but still reads its result pages
  for `mark_removed`, at the same cost in requests as any other run.

A `bookmarks` block can't use it: a bookmark list skips everything not bookmarked, so every stored torrent
in its range would look like a gap. Setting `mark_removed` on one stops startup with an error.

## Cost

`cost` appears on `[[autograb]]` and the `grab` blocks of every list (`[[hardcover_list]]`, `[[file_list]]`,
`[[bookmarks_list]]`), `[follow]` and `[upgrade]`. The
`grab` blocks take every value except the two `metadata_only` ones.

| Value | Meaning |
|---|---|
| `free` (default) | Only torrents that are free: VIP, personal freeleech or global freeleech. Others are not selected. |
| `wedge` | Use a freeleech wedge on torrents that are not already free. While wedges are at or below `wedge_buffer`, the torrent stays queued on the **Queue** page. It never downloads on ratio, so the ratio budget doesn't hold it back. |
| `try_wedge` | Use a wedge if one is available above `wedge_buffer`, otherwise download without one and pay with ratio. As it may pay with ratio, it waits while the ratio budget is too small for it. |
| `ratio` (alias `all`) | Pay with ratio. Free torrents are still free. |
| `metadata_only` | Record the torrent's metadata for books you already have, without downloading. |
| `metadata_only_add` | Like `metadata_only`, but also creates a metadata-only entry if the torrent is not in the library yet. Duplicate checks then treat that book as already in the library, so only a better format of it is downloaded. |

- A torrent that is VIP, personal freeleech or globally freeleech is **always** treated as free, whatever
  `cost` says, so wedges are never wasted.
- For `wedge` and `try_wedge` the wedge is applied at download time, not when the torrent is selected.
  Just before spending a wedge, Fetchshelf asks MAM whether the torrent has become free since it was
  selected, and if so downloads it without one. A `wedge` torrent waiting at or below `wedge_buffer` is not
  looked up, so it keeps waiting. A torrent started with a wedge costs no
  ratio, so it isn't counted against the ratio budget while it downloads.
- `metadata_only` and `metadata_only_add` never download anything, so ratio and unsat budgets do not apply
  to them.

## `[[snatchlist]]` (removed)

`[[snatchlist]]` read MAM's snatch lists to refresh stored torrents and record the ones you own. It has been
removed, to conform to MAM's rules for automation: the snatch lists aren't among the parts of MAM its API
documentation authorizes automating. A config that still has a `[[snatchlist]]` section stops startup with a
message saying so; remove the sections. The torrents they recorded are kept. To record your own uploads as owned,
an `[[autograb]]` with `type = "mine"` and `cost = "metadata_only_add"` does it through the search.

## `[[hardcover_list]]`

Repeatable. Follows the books with one reading status on [Hardcover](https://hardcover.app), such as *Want to
Read*, or the books on a Hardcover list, one of your own or another user's public one, and searches MAM for each of
them. Needs
[`[hardcover]`](#hardcover). Each status or list can have only one `[[hardcover_list]]`: Fetchshelf keeps one
list per status or Hardcover list, so two blocks reading the same one are refused at startup.

A Hardcover list can also be set on the **Lists** page instead, with [`lists_in_ui = true`](#top-level-settings)
(experimental), with the same settings and without a restart; see
[Lists set on the page](user-guide.md#lists-set-on-the-page). Such a list is kept in the database, checked by the
same rules as the blocks here, and needs a `name`. So can a [`[[file_list]]`](#file_list) and the
[`[[bookmarks_list]]`](#bookmarks_list).

| Setting | Default | Description |
|---|---|---|
| `name` | unset | Shown in logs, on the Jobs page and on the **Lists** page. Unnamed entries are called `hardcover_list[0]`, `hardcover_list[1]`, ... on the Jobs page. The same rules as for an autograb's [`name`](#the-shared-torrent-filter) apply. Renaming the list keeps its job history and its queued selections, from the next start. |
| `status` | — | A reading status: `want_to_read`, `currently_reading`, `read`, `paused` or `did_not_finish`. Set either `status` or `list`. |
| `list` | — | A Hardcover list, in any of three forms. One of your own lists by its slug, the last part of its address, such as `books-to-fetch` in `hardcover.app/@you/lists/books-to-fetch`. Another user's public list as `@someone/books-to-fetch`, also written `@someone/lists/books-to-fetch`. Or the list's address as the browser shows it, such as `https://hardcover.app/@someone/lists/books-to-fetch`. An address of your own list counts as another user's, so stay with one form for a list once it has been read: the Lists page keeps a list by the slug, or by the user's name and the slug, and a list given another way is a new one. Two blocks reading the same list in different forms are refused. An empty `list` counts as not set. |
| `mode` | `"auto"` | `"auto"`: what is found is selected for download, as far as the `grab` blocks and the budgets allow. `"follow"`: what is found is only listed on the list's page, as *Found on MAM*, with **Download**, **Wedge download** and **Dismiss**; nothing is selected by itself, so neither the account's unsatisfied slots nor `max_active_downloads` limit the run. Use it for a list kept by someone else, such as an award's winners, to look through rather than download in full. A list switched from `"follow"` to `"auto"` selects its found books on its next run; dismissed ones stay dismissed. |
| `prefer_format` | unset | `audio` or `ebook`. When both an audiobook and an ebook of a book are found, only this format is downloaded. Once this format is selected or in the library, or found by a list with `mode = "follow"`, the book is no longer searched for (as with **Stop searching** on the Lists page), and the other format isn't wanted, even when it turns up later; if this format's selection is removed or its copy leaves the library, the book is searched for again and the other format is wanted again. Unset means both. |
| `category` | unset | qBittorrent category forced on everything this list downloads. Overrides `[[tag]]` rules. Use it to send different lists to different libraries. |
| `client` | unset | The `name` of the [`[[qbittorrent]]`](#qbittorrent) that receives everything this list downloads. Unset: the first matching `[[tag]]` rule's, else the first `[[qbittorrent]]`. |
| `save_path` | unset | The folder qBittorrent saves everything this list downloads in, as qBittorrent sees it; an absolute path. Unset: the first matching `[[tag]]` rule's, else qBittorrent decides, from the category or its default. A library must accept the folder (`download_dir`) or the category for the download to be linked. |
| `search_interval` | global `search_interval` | Minutes between runs. |
| `unsat_buffer` | global | Overrides the global buffer for what this list selects, which the Download job starts only with more slots free than this. |
| `wedge_buffer` | global | Overrides the global buffer for what this list selects. |
| `max_active_downloads` | unset | Cap on torrents this list selected that are still waiting to be downloaded, at least 1. Unset, a run selects every book it matches, whether or not an unsatisfied-snatch slot is free; they wait on the **Queue** page until the Download job can start them. |
| `dry_run` | `false` | Read the list and search MAM, but record and select nothing. What would be selected is logged. It is listed under the run in the job's history too. **Dry run** on the Jobs page does one such run without this setting. |
| `grab` | (at least one) | Repeatable `[[hardcover_list.grab]]` blocks, tried in order: a [`cost`](#cost) plus the [shared filter](#the-shared-torrent-filter). Each format goes to the first block that finds a torrent its `cost` accepts: a `free` block only takes free torrents and leaves the rest to the next blocks. `metadata_only` costs are not allowed. |

```toml
[[hardcover_list]]
name = "Want to Read"
status = "want_to_read"
prefer_format = "audio"

[[hardcover_list.grab]]            # free copies of either format first
cost = "free"
languages = ["English"]

[[hardcover_list.grab]]            # then well-seeded audiobooks worth a wedge
cost = "wedge"
languages = ["English"]
categories = { ebook = false }
min_seeders = 5
```

What each run does:

1. **Reads the list** from Hardcover: title, authors (not narrators or illustrators), series and cover of each
   book, and the ISBNs and ASINs of its 20 most read editions and its default audiobook, ebook and print editions.
   A book that has left the list is no longer searched for; one that comes back is searched again.
2. **Checks the library.** A book Fetchshelf already has, as an audiobook or an ebook, counts as found in that
   format, including books recorded as metadata only.
3. **Searches MAM** by title and author for each format still missing, with each `grab` block in turn. A
   result whose ISBN or ASIN is one of the book's is the book, however its title is written, as for a translation
   or a subtitle; ISBN-10 and ISBN-13 count as the same. Otherwise the closest result must match the title and an
   author well enough. A subtitle on one side only is left out: a list title with a colon also matches a result titled
   with the part before it, and a list title without one also matches a result whose title has a subtitle; the library
   is checked the same way. A result matched without its subtitle is turned down when its series number differs from
   the book's, as for a novella of the same name. When the first 100 results hold nothing like the book, as for a title of very common words,
   the next 100 are read once. Either way, the block's `cost` must accept the result: a
   `free` block takes only a VIP, freeleech or personal-freeleech torrent and leaves any other to the next
   block. The torrent then goes through the same selection rules as an autograb's: duplicates, preferred file
   types, the unsatisfied-snatch budget and the [buffers](#top-level-settings). A book that only blocks with too
   low a cost found shows as *costs more than the list's grab blocks allow* on the **Lists** page.
4. **Waits a day** before searching again for a book that is still missing a format, so a long list doesn't
   mean a MAM search for every book on every run. Once MAM has had nothing for a book for a week, it waits a week
   instead: a book that matches but costs too much, or that was left out for the other format, counts as found.
   New books are searched for on the next run, and **Schedule search** on the **Lists** page has the next run search
   one book whenever it was last searched.
5. **Looks again for what went away.** A format whose selection was taken out of the **Queue** before it
   was downloaded (a stale link, MAM no longer having the torrent, or removed by hand) is searched for again, as is
   one whose copy is no longer in the library (its record removed). A format the selection's duplicate check marked
   as selected or in the library, because another copy of the book was, stays as it is.

- A format the grab blocks never look for (for example `categories = { ebook = false }` in every block) is
  not searched for at all.
- The **Lists** page shows every book and what was found for each format, and lets you mark a book done so
  it is no longer searched for.
- A book MAM has but runs never match, such as one whose title is written very differently, can be **matched by
  hand** on the **Lists** page from a MAM id or torrent link, or with **This is the one** on a search of MAM from the
  book. That format is then not searched for, and its torrent is neither replaced nor selected by a run, `mode = "auto"` included: it waits for **Download** on the list's page,
  which goes through the usual selection rules. See
  [Matching a book by hand](user-guide.md#matching-a-book-by-hand).
- Selected torrents go to the **Queue** page and are downloaded by the Download job, as autograbs' are.

## `[[file_list]]`

Repeatable. Reads wanted books from a CSV or text file, such as a Goodreads or StoryGraph export or a list
typed by hand, and searches MAM for each of them like a [`[[hardcover_list]]`](#hardcover_list). Needs no
account or API. It can also be set on the **Lists** page, with [`lists_in_ui = true`](#top-level-settings) (experimental); see
[Lists set on the page](user-guide.md#lists-set-on-the-page).

| Setting | Default | Description |
|---|---|---|
| `name` | unset | Shown in logs, on the Jobs page and on the **Lists** page. Unnamed entries are called `file_list[0]`, `file_list[1]`, ... on the Jobs page. The same rules as for an autograb's [`name`](#the-shared-torrent-filter) apply. |
| `path` | — | The list file. A relative path is relative to the folder `config.toml` is in, so under Docker a file next to it in `/config` is `path = "wanted.csv"`. |
| `shelf` | unset | For an export that holds every shelf: keep only the rows on this shelf, compared ignoring case. Read from the `Exclusive Shelf` column of a Goodreads export, the `Read Status` column of a StoryGraph one, or a `Shelf` column. A file without such a column is read whole, with a warning in the log. |
| `mode` | `"auto"` | As for [`[[hardcover_list]]`](#hardcover_list). |
| `prefer_format` | unset | As for [`[[hardcover_list]]`](#hardcover_list). |
| `category` | unset | As for [`[[hardcover_list]]`](#hardcover_list). |
| `client` | unset | As for [`[[hardcover_list]]`](#hardcover_list). |
| `save_path` | unset | As for [`[[hardcover_list]]`](#hardcover_list). |
| `search_interval` | global `search_interval` | Minutes between runs. |
| `unsat_buffer` | global | Overrides the global buffer for what this list selects, which the Download job starts only with more slots free than this. |
| `wedge_buffer` | global | Overrides the global buffer for what this list selects. |
| `max_active_downloads` | unset | Cap on torrents this list selected that are still waiting to be downloaded, at least 1. Unset, a run selects every book it matches, whether or not an unsatisfied-snatch slot is free; they wait on the **Queue** page until the Download job can start them. |
| `dry_run` | `false` | As for [`[[hardcover_list]]`](#hardcover_list). |
| `grab` | (at least one) | Repeatable `[[file_list.grab]]` blocks, as for [`[[hardcover_list]]`](#hardcover_list). |

```toml
[[file_list]]
name = "Goodreads to-read"
path = "goodreads_library_export.csv"
shelf = "to-read"
prefer_format = "audio"

[[file_list.grab]]
cost = "free"
languages = ["English"]
```

The file is read on every run, so changes to it are picked up without a restart. A file that isn't there
when Fetchshelf starts is no error, as it may be put there later; until it is, the list's job fails with
*List file not found*. `--check-config` says whether each list file is there and how many books it holds.

What the file may hold, told apart by its content:

- **A CSV file** whose first line names its columns, one of them `Title`, separated by commas or semicolons.
  Columns are found by name, ignoring case, and the others are ignored:
  - `Title` (required). A series written in the title as Goodreads writes it, `Dune (Dune, #1)`, is taken off
    the title.
  - `Author` plus `Additional Authors` (Goodreads), or `Authors` (StoryGraph, separated by commas). Several
    authors in one `Author` cell are separated by `;` or `&`.
  - `Series` and `Series Number` (or `Number`), when the file has them.
  - `ISBN`, `ISBN13` or `ISBN/UID`: a MAM upload carrying the book's ISBN is the book, as for a Hardcover list.
  - `Exclusive Shelf`, `Read Status` or `Shelf`: for `shelf`.
- **A text file** with one book per line: `Title by Author`, `Title - Author`, or just the title. Blank lines
  and lines starting with `#` are skipped. See
  [`wanted-books.txt`](config-examples/wanted-books.txt).

A book keeps its place on the **Lists** page however the file changes: it is known by its ISBN, else by its
title and first author, so the file can be exported again or reordered. A book in the file twice is one book. A
row that can't be read, with no title or a quote that is never closed, is left out: the run's result counts
such lines and the log names them. A book taken out of the file is no longer searched for.

Everything after reading the file is as for a [`[[hardcover_list]]`](#hardcover_list): the library is checked,
MAM is searched with each `grab` block in turn, and a book still missing a format is searched for again a day
later, then once a week when MAM has had nothing for it for a week. Renaming the file keeps the list's books and what
was found for them, and so does renaming the list while it keeps its file: its books move to the new name at the next
start (a list renamed before this version, which hadn't recorded its file yet, starts a new one).

## `[[bookmarks_list]]`

At most one. Shows the torrents bookmarked on MAM on the **Lists** page, with what happened to each, and
downloads them through its `grab` blocks. A bookmark names a torrent rather than a book, so nothing is searched
for: each run reads the bookmarks, newest first, and puts each torrent through the `grab` blocks and the usual
selection rules. It can also be set on the **Lists** page, with [`lists_in_ui = true`](#top-level-settings) (experimental), while
config.toml has none; see
[Lists set on the page](user-guide.md#lists-set-on-the-page).

| Setting | Default | Description |
|---|---|---|
| `name` | unset | Shown in logs, on the Jobs page and on the **Lists** page. Unnamed, the list and its job are called `bookmarks_list`. The same rules as for an autograb's [`name`](#the-shared-torrent-filter) apply. |
| `mode` | `"auto"` | As for [`[[hardcover_list]]`](#hardcover_list): `"follow"` lists each bookmark a `grab` block takes, to download by hand. |
| `category` | unset | As for [`[[hardcover_list]]`](#hardcover_list). |
| `client` | unset | As for [`[[hardcover_list]]`](#hardcover_list). |
| `save_path` | unset | As for [`[[hardcover_list]]`](#hardcover_list). |
| `search_interval` | global `search_interval` | Minutes between runs. |
| `unsat_buffer` | global | Overrides the global buffer for what this list selects, which the Download job starts only with more slots free than this. |
| `wedge_buffer` | global | Overrides the global buffer for what this list selects. |
| `max_active_downloads` | unset | Cap on torrents this list selected that are still waiting to be downloaded, at least 1. Unset, a run selects every book it matches, whether or not an unsatisfied-snatch slot is free; they wait on the **Queue** page until the Download job can start them. |
| `dry_run` | `false` | As for [`[[hardcover_list]]`](#hardcover_list). |
| `grab` | (at least one) | Repeatable `[[bookmarks_list.grab]]` blocks, tried in order: a [`cost`](#cost) plus the [shared filter](#the-shared-torrent-filter). A bookmark goes to the first block whose filter takes it and whose `cost` accepts it. `metadata_only` costs are not allowed. |

`prefer_format` is refused: a bookmark is one torrent, so of one format already. An audiobook bookmark is
looked at as an audiobook only, an ebook bookmark as an ebook only; a bookmark that is neither is left out.

```toml
[[bookmarks_list]]
name = "MAM bookmarks"
search_interval = 60

[[bookmarks_list.grab]]            # free bookmarks first
cost = "free"

[[bookmarks_list.grab]]            # then small ones, paid with ratio
cost = "ratio"
max_size = "30 MiB"
```

What each run does:

1. **Reads the bookmarks** from MAM, through its search, 100 to a page. A torrent that is no longer bookmarked
   leaves the list; bookmarked again, it comes back.
2. **Checks the library**, as a Hardcover list does: a book Fetchshelf already has in the torrent's format counts
   as in the library.
3. **Tries the `grab` blocks** in order. The torrent goes to the first block whose filter takes it and whose
   `cost` accepts it, then through the same selection rules as an autograb's. A bookmark a filter takes but no
   cost accepts shows as *costs more than the list's grab blocks allow*; one no filter takes shows as *none of the
   list's grab blocks' filters takes it*.
4. **Looks at every bookmark not yet selected or in the library again on the next run.** That costs no extra
   search, so a bookmark that turns freeleech is taken on the next run.

A `[[bookmarks_list]]` and an `[[autograb]]` with `type = "bookmarks"` can't both be configured: both would
select the same torrents. Choose the list to see each bookmark's state on the **Lists** page, or the autograb for
what only it has: `sort_by`, `max_pages`, a `query`, and one job per cost level.

## `[follow]`

Optional. Lets series and authors be followed: the Follow job searches MAM for them and lists the books the
library is missing on the **Following** page, or, for those set to *Auto*, selects them for download. Which
series and authors are followed, and which of them are on *Auto*, is chosen in the web UI (the **Series** page,
a torrent's page, the Torrents page's author and series filters, the **Following** page), not here.
Without this section there is no Follow job and no follow buttons; the **Series** page still shows what is
missing.

| Setting | Default | Description |
|---|---|---|
| `search_interval` | global `search_interval` | Minutes between runs of the Follow job, `0` to 43200. `0` means it runs only from the Jobs page. |
| `searches_per_run` | `10` | Series and authors one run searches at most, at least 1. Each search makes as many requests as it needs (see below). |
| `search_again_after` | `24` | Hours before the same series or author is searched again, `1` to `720`. |
| `prefer_format` | unset | `audio` or `ebook`. When a book is found in both formats, only this one is taken, unless only the other one has a copy a `grab` block's `cost` accepts. Unset means both. |
| `category` | unset | qBittorrent category forced on everything the Follow job downloads, and on downloads from the **Following** page. Overrides `[[tag]]` rules. |
| `client` | unset | The `name` of the [`[[qbittorrent]]`](#qbittorrent) that receives everything the Follow job downloads, and downloads from the **Following** page. Unset: the first matching `[[tag]]` rule's, else the first `[[qbittorrent]]`. |
| `save_path` | unset | The folder qBittorrent saves the Follow job's downloads in, and those from the **Following** page, as qBittorrent sees it; an absolute path. Unset: the first matching `[[tag]]` rule's, else qBittorrent decides, from the category or its default. A library must accept the folder (`download_dir`) or the category for the download to be linked. |
| `unsat_buffer` | global | Overrides the global buffer for what the Follow job and the **Following** page selects. |
| `wedge_buffer` | global | Overrides the global buffer for what the Follow job and the **Following** page selects. |
| `max_active_downloads` | unset | Cap on torrents of every followed series and author together that are still waiting to be downloaded, at least 1. The free unsatisfied-snatch slots don't limit what the Follow job selects, so this is what keeps the **Queue** page from filling with Follow's selections while none can download. |
| `dry_run` | `false` | Search MAM, but record and select nothing. What would be selected is logged. It is listed under the run in the job's history too. **Dry run** on the Jobs page does one such run without this setting. |
| `grab` | (at least one) | Repeatable `[[follow.grab]]` blocks, tried in order: a [`cost`](#cost) plus the [shared filter](#the-shared-torrent-filter), as in [`[[hardcover_list]]`](#hardcover_list). A book goes to the first block whose filter and `cost` accept it. `metadata_only` costs are not allowed. Blocks without `languages` get the top-level `languages`. A series or author can have [languages of its own](#languages-of-one-series-or-author), chosen on its page. |
| `audiobookshelf_series` | `"off"` | `"follow"` or `"auto"`: follow every series in Audiobookshelf, in that mode, so series from before Fetchshelf are completed too. Needs [`[audiobookshelf]`](#audiobookshelf). See [series from Audiobookshelf](#series-from-audiobookshelf). |
| `audiobookshelf_libraries` | `[]` | The Audiobookshelf libraries whose series are followed, by name, ignoring case. Empty means every book library. Needs `audiobookshelf_series`. |
| `hardcover_authors` | `"off"` | `"follow"` or `"auto"`: follow every author followed on Hardcover, in that mode. Needs [`[hardcover]`](#hardcover). See [follows from Hardcover](#follows-from-hardcover). |
| `hardcover_series` | `"off"` | The same for the series followed on Hardcover. |
| `hardcover_name` | `[]` | Repeatable `[[follow.hardcover_name]]` blocks: an author or series followed on Hardcover, and the name to follow on MAM instead. See [follows from Hardcover](#follows-from-hardcover). |

```toml
[follow]
searches_per_run = 10
search_again_after = 24
prefer_format = "audio"
category = "audiobooks"

[[follow.grab]]
cost = "free"
categories = { ebook = false }
```

What each run does:

1. **Picks the follows that are due**: those not searched within `search_again_after` hours, up to
   `searches_per_run`. Those on Auto with finds to look at go first, as their search downloads them (finds that
   aren't free don't count); then the longest-waiting. Ignored series are never searched.
2. **Searches MAM** for each, in the series (or author) field, newest first, in the main categories the `grab` blocks allow
   and their languages, or its [own](#languages-of-one-series-or-author). The first search of a series or author reads every result, up to 10,000
   torrents, 1,000 to a request, and so does one every 30 days after that, and the next one after the follow is put
   on Auto, so it selects what it found to look at before, or has its languages changed. The searches in between read 100 to a
   request and stop at the one that reaches torrents uploaded before the previous search (less a day, for uploads
   MAM shows late), since that search saw the rest: a long-running author then costs one or two requests a day,
   not all of them. MAM matches words, so a result only counts when its series (or author) is the followed one,
   compared the way the library compares names.
3. **Leaves out what the library has**: the same torrent, the same book (as selection judges a duplicate), a
   series entry already owned in that format and language, and anything already on the **Queue** page.
4. **Decides each book, language and format on its own**, a series in entry order and an author's books newest first:
   the first `grab` block whose filter and `cost` accept a torrent takes the one in the best format. A series or author on *Auto* has
   it selected, through the usual rules, whether or not an unsatisfied-snatch slot is free: the Download job
   checks the slots, `unsat_buffer`, ratio and wedges when it downloads, so what it can't start yet waits on the
   **Queue** page. A followed one has it listed on the **Following** page. A match no block's `cost` accepts is listed as *not free*.

With the defaults, a run searches at most 10 series or authors, and each series or author on the **Following**
page is searched once a day. A search that fails is recorded on the **Errors** page and waits its turn like one that worked, so it
doesn't take a search from the others on every run. A run that reaches `max_active_downloads` stops selecting; the follow it was on is searched first
on the next run.

### Follows from Hardcover

With `hardcover_authors` or `hardcover_series`, each run of the Follow job first reads the authors and series followed
on Hardcover by the user of the `[hardcover]` token, before it picks the follows that are due. Only the token and the
user's id (from Hardcover's own `me`) are sent.

- **Each one not followed in any mode is followed**: `"follow"` lists what is found on the **Following** page,
  `"auto"` selects it. The follow says *from Hardcover*. One already followed, on *Auto* or ignored, keeps its mode,
  and one no longer followed on Hardcover stays followed. One you stop following isn't followed again from Hardcover;
  follow it again from a page to take it back.
- **It is followed under the name MAM has.** Names are compared ignoring case, accents, spaces and punctuation
  (`J.R.R. Quill` is `J. R. R. Quill`). When the library has the same author or series, its spelling is used, which
  is MAM's; for an author, also one with the middle initials left out (`Tide Q. Nightfall` is `Tide Nightfall`).
  Otherwise Hardcover's name is searched for.
- **When the names differ more** (a pen name, a series called otherwise, a transliteration), a
  `[[follow.hardcover_name]]` block maps it: exactly one of `author` or `series`, as Hardcover names it, and `mam`,
  the name to follow on MAM. `mam = ""` leaves that author or series out. A follow added before the block is moved to
  the new name on the next run: its finds still to look at go, and its next search reads every page. When a follow of
  the new name exists already, that one stays, in its mode.
- **A name that finds nothing** shows: once a search that reads every page finds nothing on MAM under a follow's
  name, the **Following** page says *nothing on MAM under this name* beside it, and its page says what to do. A
  block naming an author or series not followed on Hardcover is logged as a warning on each run.
- If Hardcover can't be reached, the run says so in the log and searches the follows it has. A dry run reads
  Hardcover and says how many it would follow, but follows none.

```toml
[hardcover]
token = "..."

[follow]
hardcover_authors = "follow"
hardcover_series = "auto"

[[follow.grab]]
cost = "free"

[[follow.hardcover_name]]
author = "A. Quill"      # as Hardcover has it
mam = "Ada Quill"        # as MAM has it

[[follow.hardcover_name]]
series = "Dusk Collective"
mam = ""                 # not followed from Hardcover
```

### Series from Audiobookshelf

With `audiobookshelf_series`, each run of the Follow job first reads the series of Audiobookshelf's book libraries
(podcast libraries are left out), before it picks the follows that are due:

- **Each series not followed in any mode is followed**: `"follow"` lists what is found on the **Following** page,
  `"auto"` selects it. The follow says *from Audiobookshelf* on the **Following** page. A series already followed,
  on *Auto* or ignored keeps its mode, and one that leaves Audiobookshelf stays followed: the follow is yours from
  then on, to change or stop like any other. A series you stop following isn't followed again from Audiobookshelf;
  follow it again from the **Series** page to take it back.
- **The books Audiobookshelf has count as owned**, in the format it has them (an audiobook, an ebook, or both; an
  item with neither counts as both), so the Follow job doesn't search for or download what is already there. The
  **Series** page lists Audiobookshelf's series too, with the entries it has. Books Fetchshelf linked itself, and
  matched to their Audiobookshelf item, are counted once.
- **A name with a number in it**, as Audiobookshelf sometimes keeps from a folder name (`Earthseed #1, 2`), is
  followed under the name before the ` #`.
- **The searches spread over many runs.** A library of a thousand series adds a thousand follows on the first
  run, but each run still searches only `searches_per_run` of them, the ones never searched first. Raise
  `searches_per_run` or lower `search_interval` to get through them sooner; each search is one or more MAM requests.
- If Audiobookshelf can't be reached, the run says so in the log and searches the follows it has.
- A name in `audiobookshelf_libraries` that is no book library in Audiobookshelf is logged with the names there are.
- A dry run reads Audiobookshelf and says how many series it would follow, but follows none.

```toml
[follow]
audiobookshelf_series = "follow"
audiobookshelf_libraries = ["Audiobooks"]

[[follow.grab]]
cost = "free"
```

Authors are not followed from Audiobookshelf: an author follow searches every upload by that author, which for a
whole library would be too many searches.

A book in two languages is two books: each language's edition is found, owned and decided on its own, and each `grab`
block's `languages` says which editions it takes. With these blocks, every English book of a followed series that the
library lacks in English is found, and every Hungarian one it lacks in Hungarian too, taken when it is free and listed as
*not free* otherwise:

```toml
languages = ["English"]

[[follow.grab]]          # Hungarian editions, when they are free
cost = "free"
languages = ["Hungarian"]

[[follow.grab]]          # English editions, paid with ratio (the block inherits the top-level languages)
cost = "ratio"
```

`prefer_format` keeps one format per language. Owning the English *Discworld 1-40* collection doesn't make the
Hungarian editions owned. The **Series** page still counts missing books in any language.

### Languages of one series or author

The `grab` blocks apply to everything followed. To look for one series or author in other languages, leave the top-level
`languages` as it is and choose **Languages** on that series' or author's own page, opened from the **Following** page.
The choice is kept in the database, not in `config.toml`:

- **Default**: the languages of the `grab` blocks, which every follow starts with.
- **Any language**.
- **Only these**: the languages ticked. They replace the default, so for both English and Hungarian, both are ticked.

A follow's own languages replace those of *every* `grab` block for that follow, also of a block that sets `languages`
itself. The blocks' other filters and their `cost` still apply.

## `[upgrade]`

Optional. The Upgrade job searches MAM for better formats of books in the library: a book whose linked copy is in
a format that isn't the first in its format list (`audio_types`, `ebook_types`, `music_types`, `radio_types`, or
its library's own `audio_types`/`ebook_types`), such as an mp3 audiobook with `audio_types = ["m4b", "mp3"]`. A better copy goes through the usual selection
rules, and the Clean job retires the old one once the new one is linked. Without this section there is no
Upgrade job; better copies other searches happen to find are still taken.

| Setting | Default | Description |
|---|---|---|
| `search_interval` | global `search_interval` | Minutes between runs of the Upgrade job, `0` to 43200. `0` means it runs only from the Jobs page. |
| `searches_per_run` | `20` | MAM searches one run makes at most: one per book. At least 1. |
| `search_again_after` | `30` | Days before the same book is searched again, `1` to `365`, whether a better copy was found or not. |
| `libraries` | `[]` | Only books in these [`[[library]]`](#library) names. Empty means every library. Each must be the `name` of a `[[library]]`, written as there; an unknown name stops startup. |
| `client` | unset | The `name` of the [`[[qbittorrent]]`](#qbittorrent) that receives the better copies. Unset: the first matching `[[tag]]` rule's, else the first `[[qbittorrent]]`. |
| `save_path` | unset | The folder qBittorrent saves the better copies in, as qBittorrent sees it; an absolute path. Unset: the first matching `[[tag]]` rule's, else qBittorrent decides, from the category or its default. A library must accept the folder (`download_dir`) or the category for the download to be linked. |
| `unsat_buffer` | global | Overrides the global buffer for what the Upgrade job selects, which the Download job starts only with more slots free than this. |
| `wedge_buffer` | global | Overrides the global buffer for what the Upgrade job selects. |
| `max_active_downloads` | unset | Cap on torrents the Upgrade job selected that are still waiting to be downloaded, at least 1. Unset, a run selects every better copy it finds, whether or not an unsatisfied-snatch slot is free. |
| `dry_run` | `false` | Search MAM, but select nothing. What would be selected is logged. It is listed under the run in the job's history too. **Dry run** on the Jobs page does one such run without this setting. |
| `grab` | one `free` block | Repeatable `[[upgrade.grab]]` blocks, tried in order: a [`cost`](#cost) plus the [shared filter](#the-shared-torrent-filter). Without any, one block with `cost = "free"` and no filter is used, so upgrades only take free copies. `metadata_only` costs are not allowed. The top-level `languages` doesn't apply: a book is searched in its own language. |

What each run does: it picks the books that could be better (not the books of a [split collection](user-guide.md#collections)), never-searched first and then the longest ago,
searches MAM for each by its title and authors (as a Hardcover list searches) in its language and media type, and
keeps the results that are the same book (as for duplicates) in a better format. The best of them that a `grab`
block accepts is selected; when selection turns it down, the next is tried. A torrent already known to Fetchshelf,
queued, or in `ignore_torrents` is left out. It is selected with the old copy's qBittorrent category when that is a
library's. A run stops selecting at the unsatisfied-snatch budget.

```toml
[upgrade]
libraries = ["Audiobooks"]

[[upgrade.grab]]
cost = "free"

[[upgrade.grab]]            # pay a wedge for a better copy of an audiobook
cost = "wedge"
categories = { ebook = false }
```

## `[bonus]`

Optional. The Bonus job spends the account's bonus points: a wedge when one is due, then a VIP top-up, then upload
credit, as long as the points above `keep_points` pay for it. Points stop at MAM's cap of 99,999, and those earned
above it are lost, so spending them in time costs nothing. Upload credit raises the ratio, and with it the
[ratio budget](user-guide.md#protecting-your-account); wedges are what the `wedge` [costs](#cost) spend. Without this
section no points are ever spent.

> [!WARNING]
> The Bonus job spends points without asking. Set `dry_run = true` first and check the log, or the Account page's
> **Bonus points** section, to see what it would buy.

| Setting | Default | Description |
|---|---|---|
| `bonus_interval` | `120` | Minutes between runs of the Bonus job: `0` (only from the Jobs page) or `60` to 43200 (30 days). Set only here: the top-level `search_interval` is for jobs that search MAM and doesn't apply. |
| `keep_points` | `0` | Upload credit and VIP are only bought with points above this. A wedge may use them: `keep_points = 55000` keeps a wedge's worth of points, plus 5,000, from upload credit. |
| `upload_amounts` | `[100, 50]` | How many GB of upload credit one purchase buys, tried largest first, each as often as the points above `keep_points` allow. Only 50 and 100: MAM sells 1, 5, 20, 50 and 100 GB, but its rules for automated purchases allow only 50 and 100. Startup stops with an error naming any other. `[]` buys no upload credit. |
| `wedge_every` | `0` | Hours between wedge purchases, up to 8760. `0` buys no wedges. A wedge costs 50,000 points. |
| `vip` | `false` | Top VIP up to the most MAM allows, once a run, when the points above `keep_points` are at least 15,000. |
| `max_purchases_per_run` | `10` | Purchases one run makes at most, `1` to `100`. |
| `dry_run` | `false` | Decide what to buy and log it, but buy nothing. |

What each run does: it reads the account's points, then buys one thing at a time. A wedge comes first, when
`wedge_every` hours (less ten minutes) have passed since the last wedge bought with points. Upload credit costs 500
points per GB. Each purchase goes by the points MAM says are left after the last one, and purchases are at least
ten seconds apart, since MAM refuses purchases that come too fast; such a refusal ends the run's purchases until the
next run. Every purchase is on the **Events** page, and can be [notified](#notification-events) as `bonus_spent`.

```toml
[bonus]
keep_points = 55000          # keep a wedge's worth of points, plus 5,000
upload_amounts = [100, 50]
wedge_every = 24             # one wedge a day
```

## `[seeding]`

Optional. Runs the Seeding job, which estimates from qBittorrent's seeding time which of Fetchshelf's torrents still
need seeding before MAM counts them as satisfied. It reads qBittorrent only, never MAM: MAM's snatch lists, which say
it per torrent, aren't among the parts of MAM that may be automated. See
[Seeding torrents until MAM counts them as satisfied](user-guide.md#seeding-torrents-until-mam-counts-them-as-satisfied).

| Setting | Default | Description |
|---|---|---|
| `seed_hours` | `72` | Hours of seeding MAM requires before a snatch is satisfied, `1` to `8760`. Check MAM's rules. |
| `within_days` | `30` | Days after the snatch in which `seed_hours` must be reached, `1` to `365`. |
| `interval` | `60` | Minutes between runs of the **Seeding** job, `0` to 43200. `0`: only from the Jobs page. |
| `tag_unsatisfied` | unset | A qBittorrent tag put on Fetchshelf's torrents that aren't satisfied, and taken off once they are. One tag, without a comma. |
| `warn_before_removal` | `true` | Ask before **Unlink** and **Remove from qBittorrent with data** on a torrent that isn't satisfied, and hold the Clean job's `on_cleaned` back for it until it is. |

- **How it estimates.** A torrent is satisfied once qBittorrent's `seeding_time` reaches `seed_hours`, and stays
  so. Until then it is unsatisfied, seeding or not, while within `within_days` of when qBittorrent added it, and
  past the period after that. A torrent still downloading isn't estimated, nor one never seen in qBittorrent.
- **Only an estimate.** Snatches made outside Fetchshelf or in another client, and seeding time MAM counts
  differently, make it differ from MAM's counts, which the **Account** page shows next to it.
- **`on_cleaned` held back.** With `warn_before_removal`, a superseded copy that isn't satisfied is retired as usual,
  its files leaving the library, but `on_cleaned` waits; the Seeding job applies it once the copy is satisfied.

```toml
[seeding]
tag_unsatisfied = "unsatisfied"
```

## `[backup]`

Optional. Backs up the database while Fetchshelf runs, with SQLite's online backup, which takes a consistent copy
even while jobs write, with or without [`database_wal`](database-setup.md#database_wal). Also backs up before a new
version changes the database. Without this section Fetchshelf takes no backups. See
[Backups and moving to a new machine](user-guide.md#backups-and-moving-to-a-new-machine) for restoring one.

| Setting | Default | Description |
|---|---|---|
| `folder` | (required) | Where backups go. A relative path is relative to the database's folder, so `folder = "backups"` is `/database/backups` in Docker. It can't be the database's own folder. A folder on another disk is safer: a backup on the same disk is lost with it. |
| `interval` | `1440` | Minutes between runs of the **Backup** job, `0` to 43200 (30 days). `0`: backups only before upgrades and from the Jobs page. |
| `keep` | `7` | How many of the Backup job's backups are kept, `1` to `365`. After each one, the oldest beyond that are deleted. |
| `before_upgrade` | `true` | Back up at startup when the new version is about to change the database. These are kept apart from `keep`: the last 3. |

- **Names.** Each backup is one file, `data-<UTC date and time>-<version>-<reason>.db`. The version is the one to
  run on the backup: the version that last started on the database. `data-20261205-031500-2026.12.1-scheduled.db`
  is from the Backup job, and `data-20261210-031500-2026.12.1-before-2026.12.2.db` was taken before upgrading from
  2026.12.1 to 2026.12.2. A backup of a database no release after 2026.11.11 has started on has no version in
  its name, as in `data-20261111-031500-scheduled.db`. A backup holds everything and needs no `-wal` or `-shm` file
  next to it. Fetchshelf only ever deletes files named like this, so the folder can hold other files too.
- **Checked before it counts.** A backup is written under a temporary name, checked with SQLite's integrity check,
  and only then given its name. One that fails is deleted, and the Backup job's run fails, which
  [`job_failing`](#notification-events) reports like any other job.
- **Before an upgrade.** At startup, before the database is changed, Fetchshelf backs it up when a new version has
  changes to make to it. A new database, or one the version already knows, isn't backed up. If that backup fails,
  Fetchshelf doesn't start, and the log says why: upgrading without the promised copy would be worse. To start
  anyway, set `before_upgrade = false`.
- **Checked at startup.** A missing `folder`, the database's own folder, and `interval` or `keep` out of range stop
  Fetchshelf from starting, and [`--check-config`](#checking-a-configuration) reports them.
- **Not backed up:** `config.toml`, the libraries and the downloads.

```toml
[backup]
folder = "/backups/fetchshelf"   # another disk, mounted into the container
keep = 14
```

## `[[tag]]`

Repeatable. A tag rule is the [shared filter](#the-shared-torrent-filter) plus what to do in qBittorrent
with matching downloads.

| Setting | Default | Description |
|---|---|---|
| `category` | unset | qBittorrent category to assign. |
| `tags` | `[]` | qBittorrent tags to add. |
| `client` | unset | The `name` of the [`[[qbittorrent]]`](#qbittorrent) to add the download to. |
| `save_path` | unset | The folder qBittorrent saves the download in, as qBittorrent sees it; an absolute path. |

For each new download:

- The **category** comes from the **first** matching rule that sets one.
- The **tags** are the **union** of the tags from **all** matching rules.
- A block's own `category` (an autograb's, a list's, `[follow]`'s) overrides the rules' category.
- **`client`** and **`save_path`** work as the category does: the block's own, else the first matching rule that
  sets one, else the first `[[qbittorrent]]` and qBittorrent's own choice of folder. Each is decided on its own, so
  one rule can give the client and a later one the save path.
- **The top-level `languages` does not apply to tag rules.** A rule matches by language only if it sets
  `languages` itself; without it, the rule matches downloads in every language. Tag rules sort out what has
  already been selected, so an inherited language would leave a book that an autograb with `languages = []`
  selected in another language without its category, and without a library. The top-level `min_seeders` doesn't
  apply either, for the same reason.

The rules are worked out when a torrent is selected, and the result is applied when it is added to qBittorrent. A
changed rule therefore doesn't reach torrents already waiting on the **Queue** page. Each rule can also be applied to torrents
you already have, from the Config page; that sets the category and tags only, and doesn't move a torrent to
another qBittorrent or folder.

Rules are what connect downloads to libraries: a `[[library]]` with `category = "ebooks"` picks up
torrents that a `[[tag]]` rule labelled `ebooks`.

```toml
[[tag]]
categories = { audio = false, ebook = true }
category = "ebooks"
tags = ["fetchshelf"]
```

## `[[library]]`

Repeatable. A library maps finished torrents to an output folder. For each finished torrent the **first**
library, in file order, that accepts it is used.

| Setting | Default | Description |
|---|---|---|
| `library_dir` | (required) | Root folder the books are linked into. |
| `category` | | Accept torrents with this qBittorrent category. |
| `download_dir` | | Accept torrents whose save path is under this folder, matched by whole folder names: `/data/audio` does not take torrents saved in `/data/audiobooks`. The save path is compared as Fetchshelf sees it, after [`path_mapping`](#qbittorrent). |
| `name` | unset | Label for the library, used by [`[opds] libraries`](#opds) and the page filters. Two libraries can't have the same name (ignoring case). Renaming a library, or moving its folder under another library's, gives its books the new name from the next start, on the Statistics and Torrents pages too; the events keep the name they were written with. |
| `method` | global `link_method` | How files are placed. See below. |
| `allow_tags` | `[]` | If not empty, the torrent must have at least one of these tags. |
| `deny_tags` | `[]` | A torrent with any of these tags is rejected. |
| `allow_genres` | `[]` | If not empty, the book must have at least one of these [genres](#genres). Needs `genres = true`. See [libraries by genre](#libraries-by-genre). |
| `deny_genres` | `[]` | A book with any of these genres is not taken. Needs `genres = true`. |
| `fiction` | unset | `"fiction"` or `"nonfiction"`: the book's main category on MAM must be this one. Unset takes both, and books MAM gave neither. Needs `genres = true`. |
| `audio_types` | global | Overrides the global format list for this library: for linking into it, and for selecting a torrent that will be linked into it, so one with no format in the list isn't downloaded. |
| `ebook_types` | global | Overrides the global format list for this library: for linking into it, and for selecting a torrent that will be linked into it, so one with no format in the list isn't downloaded. |
| `comic_types` | global | Overrides the global `comic_types` for comics and manga in this library, for linking and selecting as `ebook_types` does. |
| `metadata_json` | global `metadata_json` | Write a `metadata.json`, Audiobookshelf's format, next to each book's files. |
| `metadata_opf` | global `metadata_opf` | Write a `metadata.opf`, Calibre's format, next to each book's files. Audiobookshelf reads it too. |
| `split_collections` | global `split_collections` | Link a collection of ebooks or comics as one book each, as if each had come from its own torrent. A torrent's own page can override it for that torrent. See [Collections](user-guide.md#collections). |
| `folder_names` | `"posix"` | Which characters folder names may hold. `"posix"` keeps names as they are, removing only `/`. `"portable"` makes them safe on Windows, SMB shares, exFAT and NTFS. See [folder naming](#folder-naming). |
| `folder_template` | unset | The folder layout under `library_dir`. Unset keeps the default layout. See [folder template](#folder-template). |
| `layout` | `"book"` | `"book"`: one folder per book, as `folder_template` says. `"series"`: one folder per series holding every book of the series, one file each, for comic servers such as Komga. See [series layout](#series-layout). |
| `oneshots_dir` | `"_oneshots"` | Series layout only: the folder under `library_dir` that books without a series go into. A single folder name, without `/` or `\`. Komga's One-Shots directory setting must name the same folder. |
| `series_json` | `true` | Series layout only: write a Mylar `series.json` into each series folder. |
| `language_in_folder` | `"on_clash"` | When a book's folder name ends with its language, such as `Gamma (Greek)`. `"on_clash"`: only when its plain folder already holds the same title in another language, so two editions don't share a folder. `"other"`: every book not in the first of the top-level `languages`, which needs `languages` set. See [languages in folder names](#languages-in-folder-names). |

`oneshots_dir` or `series_json` on a library with the book layout stops startup.

- **Exactly one of `category` or `download_dir`** must be set. Setting both or neither is an error.
- **Tags.** A torrent with any `deny_tags` tag is rejected. If `allow_tags` is not empty, the torrent
  must also have at least one of them.
- **Genres.** With `genres = true`, a library can also ask for genres and a main category; see
  [libraries by genre](#libraries-by-genre).
- **`method`:**

| Value | Behaviour |
|---|---|
| `hardlink` | Hard link; fails if source and library are on different filesystems. |
| `hardlink_or_copy` (default) | Hard link, falling back to a copy when a hard link isn't possible there. |
| `hardlink_or_symlink` | Hard link, falling back to a symbolic link when a hard link isn't possible there. |
| `copy` | Copy the files. |
| `symlink` | Symbolic link. |
| `no_link` | Record metadata only; no files are placed. |

- **When the fallback is taken.** `hardlink_or_copy` and `hardlink_or_symlink` fall back only when a hard link
  can't be made there: the download is on another disk or filesystem (`EXDEV`), the filesystem has no hard links
  (`EPERM`, `EOPNOTSUPP`, `ENOSYS`), or the file has as many links as it may (`EMLINK`). Any other failure, such as a
  full disk (`ENOSPC`), a permission problem (`EACCES`), a read-only library (`EROFS`) or a missing download
  (`ENOENT`), would make the copy or the link fail too, so it is reported as itself: the Link error names it.
- From each torrent, only the files of its best audio format and its best ebook format are linked. The
  audio side uses `music_types` for Musicology, `radio_types` for Radio and `audio_types` for everything
  else; the ebook side uses `comic_types` for Comic Books and Manga when it is set, and `ebook_types` for everything
  else. A library's own `audio_types` replaces the audio-side list for every media type, Musicology and Radio
  included. For comics and manga the ebook side is the library's own `comic_types`, else the global one, else the
  library's own `ebook_types`, else the global one; for other ebooks it is the library's own `ebook_types`, else the
  global one.
- Files in subfolders named like `CD 1`, `Disc 2` or `Disk 3` go to a `Disc N` folder. Files of the same type
  outside those subfolders (bonus tracks, say) go to a `Disc N` folder of their own after the last one, as
  Audiobookshelf orders the tracks by disc only when every track has one. Other folder
  structure is flattened. Files that would then share a name keep their subfolders in front of the name:
  `Part 1/01.mp3` becomes `Part 1 - 01.mp3`. Anything still clashing gets ` (2)`, ` (3)` before the extension.
- A `metadata.json` is written next to the files, for every media type, unless the library sets
  `metadata_json = false`. It is plain JSON in the format Audiobookshelf reads; see
  [`metadata.json`](user-guide.md#metadatajson) in the user guide for its fields.
- With `metadata_opf = true`, a `metadata.opf` is written as well: the OPF file Calibre keeps next to its
  books and imports from. See [`metadata.opf`](user-guide.md#metadataopf) in the user guide.
- Changing either setting affects books linked from then on. To apply it to books already in the library,
  relink them: tick them on the **Torrents** page and use **Relink selected**.
- A torrent without any author cannot be linked and is reported on the Errors page, except into a series library.

### Libraries by genre

With `genres = true`, `allow_genres`, `deny_genres` and `fiction` split the books arriving in one qBittorrent category
or download folder between libraries. MAM gives each torrent two separate classifications: a main category, fiction
or nonfiction, and genres, such as *Historical*. A *Historical* book can be either, so a library can ask for both:

```toml
genres = true

[[library]]
name = "History"
category = "ebooks"
library_dir = "/books/history"
fiction = "nonfiction"
allow_genres = ["Historical", "Politics/Sociology"]

[[library]]
name = "Historical fiction"
category = "ebooks"
library_dir = "/books/historical-fiction"
fiction = "fiction"
allow_genres = ["Historical"]
deny_genres = ["Romance"]

[[library]]
name = "Ebooks"
category = "ebooks"
library_dir = "/books/ebooks"
```

- **Every condition of a library must hold:** its `category` or `download_dir`, its tags, its genres and its
  `fiction`. Libraries are tried in the order of the file, and the first that takes the book gets it. A nonfiction
  *Historical* book goes to History, a fiction one to Historical fiction, and a fiction *Historical* *Romance* to
  Ebooks.
- **A library without genre conditions after the genre libraries takes the rest.** Without one, a book none of them
  takes isn't linked: the Errors page says *No library takes its genres* and names the book's main category and
  genres, and the Torrents page shows it with the *No library* problem. It is linked by the next Link run after the
  configuration changes so that a library takes it.
- **A book without genres** (metadata entered by hand, or MAM gave none) matches no `allow_genres` and is never refused
  by `deny_genres`; **a book without a main category** matches no `fiction`.
- **Names** are MAM's, as on its search form (see [genres](#genres)), compared ignoring case, spaces and punctuation:
  `"Politics/Sociology"`, `"politics / sociology"` and `"politicssociology"` are the same genre. An unknown name, a genre
  in both lists of one library, or a `fiction` other than `"fiction"` or `"nonfiction"` stops startup, saying which.
- **Only the library choice changes.** The qBittorrent category is chosen as before, and a torrent whose category,
  folder and tags give it no library still costs no request to MAM.
- **Books already linked** are compared with the libraries on every Link run, like a changed category: a book whose
  genres now pick another library shows as *Different library* on the Torrents page, and **Relink** moves it. See
  [When the folder no longer matches](user-guide.md#when-the-folder-no-longer-matches).

### Folder naming

Under `library_dir`, each book gets its own folder. By default:

- With series: `Author/Series/Series #<entries> - Title`.
- Without series: `Author/Title`.
- A series without a number gets its own folder, but no `Series # - ` before the title.
- The author is the first author.
- An edition adds `, <Edition>` to the last part.
- Narrators add ` {<first narrator>}` to the last part, unless `exclude_narrator_in_library_dir` is `true`.
  With that set, if the narrator-less folder already exists on disk for another book, the narrator form is used to
  avoid a collision.

Examples:

```
Brandon Sanderson/Stormlight Archive/Stormlight Archive #1 - The Way of Kings {Michael Kramer}
Andy Weir/Project Hail Mary {Ray Porter}
Terry Pratchett/Discworld/Discworld #1 - The Colour of Magic
```

**Characters.** With `folder_names = "posix"`, the default, only `/` and NUL are removed, which is all Linux and macOS
refuse. Names can then hold `:`, `?`, `"` and other characters Windows refuses, which show up mangled, or fail to be
written, on an SMB share, an exFAT or NTFS disk, or when synced to Windows or Android. `folder_names = "portable"`
avoids that:

- A colon becomes ` -`: `Dune: Part One` is `Dune - Part One`.
- `<`, `>`, `"`, `\`, `|`, `?`, `*` and control characters are removed.
- Trailing dots and spaces are removed.
- Names Windows reserves (`CON`, `PRN`, `AUX`, `NUL`, `COM1` to `COM9`, `LPT1` to `LPT9`, also with an extension) get
  a `_`: `CON_`.

Under both, a name left with no characters at all is `_`, so the book doesn't move up a level.

**Length.** Each folder name is at most 255 bytes, the most file systems allow. A longer one would fail to link. For
the last part, the title is shortened and ends in `…`; the series number, the edition and the narrator stay, as they
tell two copies apart. Other parts, and a last part too long even with the title gone, are cut at the end. The files
inside the folder keep the torrent's own names.

### Folder template

`folder_template` sets the layout itself. `/` separates the folders, and these tokens are filled in from the book's
metadata:

| Token | Value |
|---|---|
| `{author}` | The first author. |
| `{authors}` | All authors, joined with `, `. |
| `{series}` | The series name: the first series with a number, otherwise the first series. |
| `{series_number}` | The book's number in that series, as in the default layout: `1`, `1, 2`, `1-3`. |
| `{title}` | The title. Required, so two books by the same author don't share a folder. |
| `{edition}` | The edition, such as `2nd Edition`. |
| `{narrator}` | The first narrator. Empty when `exclude_narrator_in_library_dir` leaves it out. |
| `{language}` | The language, such as `English`. |
| `{year}` | The year the torrent was uploaded to MAM, the only date the metadata has. |

- A folder whose tokens are all empty is left out, the way a book without a series has no series folder.
- Text in square brackets is an optional group, written only when every token in it has a value: `[, {edition}]`
  adds `, 2nd Edition` for a book with an edition and nothing for one without. Groups can't be nested and can't hold
  a `/`.
- `{{`, `}}`, `[[` and `]]` are a literal brace or bracket.
- Folder names from a template are cleaned and shortened the same way.

The default layout written as a template:

```toml
folder_template = "{author}/{series}/[{series} #{series_number} - ]{title}[, {edition}][ {{{narrator}}}]"
```

A comics library ordered by series, still one folder per book (for Komga, use the [series layout](#series-layout)):

```toml
[[library]]
library_dir = "/data/comics"
category = "comics"
folder_names = "portable"
folder_template = "{series}/[{series_number} - ]{title} ({year})"
```

A template that can't be used stops startup with the reason: an unknown token, a `{` or `[` without its closing
`}` or `]`, an empty folder (`a//b`), a leading `/`, or no `{title}`.

### Languages in folder names

A book in two languages is two books, and two editions with the same title, such as *Gamma* in English and in Greek,
would get the same folder. `language_in_folder` keeps them apart by ending a folder name with the language:

- **`"on_clash"`**, the default: when the plain folder already holds a linked book in another language, the new one
  goes into `Gamma (Greek)`. The edition linked first keeps the plain folder, and no folder that is already right
  changes. A library with one language only never sees the mark.
- **`"other"`**: every book not in the first of the top-level `languages` gets the mark, whichever edition came first:
  with `languages = ["English", "Hungarian"]`, a Hungarian book goes into `Discworld #1 - A mágia színe (Hungarian)`.
  Switching to it flags the library's other-language books as *Different folder* until they are relinked.

Two editions that an earlier version linked into one folder are both flagged *Different folder*; relinking one of them
gives it a folder of its own. In a [series library](#series-layout), where every book of a series shares the series
folder, `"other"` marks the file name instead (`Saga #001 - Saga, Volume 1 (Hungarian).cbz`); two editions with the same
file name otherwise tell apart as `name (2).cbz`.

### Series layout

Comic servers read a library the other way round from Audiobookshelf. Komga makes a series of every folder that
holds files, at any depth, and a book of each file in it, so the book layout's one folder per book shows every
volume as a series of its own. `layout = "series"` links a library in the shape Komga reads:

```
comics/Saga/Saga #001 - Saga, Volume 1.cbz
comics/Saga/Saga #002 - Saga, Volume 2.cbz
comics/Saga/Saga #003 - Saga, Volume 3.cbz
comics/Saga/series.json
comics/_oneshots/Some Standalone Graphic Novel.cbz
```

```toml
[[library]]
name = "Comics"
category = "comics"
library_dir = "/data/comics"
layout = "series"
folder_names = "portable"
```

- **Folders.** One per series, named after it: the first series with a number, otherwise the first series. A book
  without a series goes into `oneshots_dir`. The author is left out: MAM lists writers and artists together, and
  writers change within a long series.
- **Files.** A torrent with one file of the chosen format is renamed `<Series> #<number> - <Title>[, <Edition>]`, or
  `<Series> - <Title>` without a number, keeping its extension; in the one-shots folder, `<Title>[, <Edition>]`.
  Numbers are padded to three digits so the names sort in series order: `1` is `001`, `1.5` is `001.5`, `1-6` is
  `001-006`, `2p1` is `002p1`. A torrent with several files, such as a pack, keeps its own file names in the series
  folder, as their numbering can't be told apart.
- **A single magazine issue** whose MAM series has no number takes one from its file name, or else the torrent's
  title, read as a [magazine run's](user-guide.md#collections) issues are: `Nightfall Stories v05n04 (1981-04).cbr`
  becomes `Nightfall Stories #005.04 - …` or `#1981.04 - …`. It is numbered the way most numbered files in the series
  folder already are, so it sorts among them; in a folder without any, by issue number, else year and month, else
  volume and number. A name that gives only what the folder doesn't use keeps what it gives: `Nightfall Stories -
  December 2016` in a folder numbered by volume is `#2016.12`, as its volume isn't guessed. It still sorts after the
  volumes, since a year is larger than any volume number; the series number can be set by hand on the torrent's
  **Edit** page (`Nightfall Stories #40.12`) and is then kept. The number is kept with the book's details, so the Books and Series pages and OPDS show it too,
  and a **Refresh** keeps it while MAM's series has none. A torrent of one issue isn't a collection, so **Split into its
  books** doesn't apply to it.
- **Another book's file at the name**, such as a second copy of a volume, makes this one `<name> (2).<ext>`.
- **Formats.** Only the ebook side is linked: comics, manga and other ebooks. A torrent with only audio files is a
  Link error: *This library's series layout links only ebook formats*.
- **No author needed.** A torrent without an author is linked.
- **`series.json`.** With `series_json`, the default, each series folder gets a Mylar `series.json` with the series'
  name as MAM has it, so a `:` that `folder_names = "portable"` took out of the folder name is back in Komga's title.
  Fetchshelf doesn't know the rest (publisher, status, issue count), so it writes those empty, and `Continuing` as the
  status; set `series_json = false`, or turn off Komga's *Import Mylar series.json* option, to keep what Komga reads
  from the books instead. The last book leaving a folder takes `series.json` with it.
- **No per-book files.** `metadata_json` and `metadata_opf` can't be turned on: a series folder holds many books. The
  top-level ones don't apply to a series library.
- **No `folder_template`.** The series layout names its folders and files itself.
- **Not for Audiobookshelf.** Audiobookshelf takes a folder for one item, so the Audiobookshelf job leaves a series
  library's books alone.
- Names are cleaned and shortened as the book layout's are; a file name leaves room for its extension.
- No `ComicInfo.xml` is written into the archives: with hardlinks, changing the archive changes the file being
  seeded.

### When folder names change

When metadata or config changes so a linked book's expected folder differs from where it is, the UI flags
it as a mismatch (*No library*, *Different library* or *Different folder*). **Refresh and relink** on the
torrent's page, or **Relink selected** on the Torrents page, links the book again from its download into
the library and folder it now belongs in. Changing `folder_names`, `folder_template` or
`exclude_narrator_in_library_dir` flags the books whose folder it changes as *Different folder* until they are
relinked. In a series library, a book's file name counts too: a corrected title or number flags it, and relinking
renames the file, leaving the series' other books alone. Switching a library's `layout` flags every book in it;
**Relink selected** moves them, and the book layout's folders go with their last file.

## `[[notify]]`

Optional and repeatable. Sends a message to a phone or a chat when something needs attention, such as MAM
refusing `mam_id` or a job that keeps failing, and, if asked, when a book is grabbed or linked. Each block is
one place to send to. Without any `[[notify]]` block, nothing is sent. See
[Getting notified](user-guide.md#getting-notified) in the user guide.

| Setting | Default | Description |
|---|---|---|
| `name` | `notify[i]` | A label for the log and the Config page. Must be unique among the blocks, ignoring case. |
| `url` | (required, or `url_file`) | Where the message is POSTed. Treated as a secret, since topics and webhook URLs often are one: shown only as set on the Config page and in `--check-config`, and left out of every log line and error message. Must be an `http` or `https` address. |
| `url_file` | unset | Full path of a file that holds the URL, instead of writing it in `url`. Works like [`mam_id_file`](#reading-mam_id-from-a-file). |
| `format` | `"json"` | The shape of the message: `json`, `ntfy`, `gotify`, `discord` or `apprise`. See [formats](#notification-formats). |
| `token` | unset | Sent as `Authorization: Bearer …`, for ntfy access tokens and an Apprise API server that asks for one. Gotify's application token goes in its URL (`?token=`), as Gotify documents. Treat it as a secret, and see [Values from the environment and from files](#values-from-the-environment-and-from-files) to keep it out of the file. |
| `events` | (required) | Which [events](#notification-events) to send: a list of event names, or `["all"]`. Must not be empty. |

At startup, and in [`--check-config`](#checking-a-configuration), each block is checked: an unknown event or
format, a `url` that is not an `http` or `https` address, both or neither of `url` and `url_file`, an empty
`events` list and a duplicate `name` all stop Fetchshelf from starting, with a message that names the block
but never repeats the URL.

A top-level `web_url`, such as `"https://fetchshelf.example.net"`, is the address messages link to: a grabbed
book links to its page, a failing job to its history. Without it, messages carry no links, since the address
a browser uses to reach Fetchshelf isn't known to the server. `FETCHSHELF_CONF_web_url` sets it too.

### Notification events

| Event | Sent when | Text, for example |
|---|---|---|
| `mam_refused` | MAM answers HTTP 403 (`mam_id` refused) or 406 (account blocked). Once per pause, not once per job. | "MAM refused mam_id (HTTP 403). MAM jobs are paused until 14:32 UTC. Replace mam_id and restart Fetchshelf." |
| `rate_limited` | MAM answers HTTP 429. At most once an hour. | "MAM asked Fetchshelf to slow down (HTTP 429); MAM calls are paused for a minute." |
| `job_failing` | A job's run fails after a run that didn't fail. | "Job Link failed: the connection to qBittorrent failed." |
| `job_recovered` | A job's run succeeds, or finishes with errors, after failed ones. | "Job Link works again, after 6 failed runs since 08:30 UTC." |
| `job_errors` | A run finishes with errors after a run that finished without them. Runs that were cancelled, or that Fetchshelf stopped during, don't count. | "Link: 3 torrents linked; 2 could not be linked; see the Errors page" |
| `grabbed` | A torrent is sent to qBittorrent. | "Grabbed The Way of Kings by Brandon Sanderson (A) (Autograb Freeleech, freeleech)." (A) is an audiobook, (E) an ebook. |
| `linked` | A torrent is linked into a library. | "Linked The Way of Kings by Brandon Sanderson into Audiobooks." |
| `removed_from_mam` | [`mark_removed`](#mark_removed) finds that MAM no longer has a stored torrent. | "MAM no longer has The Way of Kings by Brandon Sanderson." |
| `hit_and_run` | MAM counts more hit-and-runs ("Not Seeding - H&R - Not Yet Satisfied") than the last count seen. | "MAM counts 1 hit-and-run (Not Seeding - H&R - Not Yet Satisfied). Seed it again to avoid a penalty." |
| `budget_spent` | The Download job leaves selections queued because the ratio budget or the unsatisfied-snatch slots are spent, after a run that left none. | "3 selections wait: the ratio budget left is 0 B, less than the 1.2 GiB the first of them needs (min_ratio 2)." |
| `bonus_spent` | The [Bonus job](#bonus) buys something with bonus points. One message per purchase. | "Bought 50 GB of upload credit with bonus points. 74,999 points are left, of 99,999." |
| `unsatisfied_not_seeding` | The [Seeding job](#seeding) finds that a torrent stopped seeding before it was satisfied. Merged like `grabbed` when several stop at once. | "The Way of Kings isn't seeding. Not seeding, and seeded 41 of 72 hours: seed it 31 more by 2026-12-12 to avoid a hit-and-run." |

- **Only changes are sent,** not states. A job that fails every 10 minutes for a day sends `job_failing`
  once and `job_recovered` once; selections that keep waiting for budget send `budget_spent` once. How many
  the last Download run left waiting is kept in the database, so neither a restart nor a run that failed, or
  that MAM stopped, in between sends it again.
- **One MAM refusal is one message.** When MAM refuses `mam_id`, every job that talks to MAM fails. A block
  that wants `mam_refused` gets that message and not a `job_failing` for each job it stopped; a block that
  doesn't want it still gets the `job_failing` messages. The same goes for a 429 and `rate_limited`.
- **Grabs and links are merged.** Those within 30 seconds of each other are sent as one message, "Grabbed 4
  torrents: A, B, C and 1 more.", so a Hardcover list run that selects 20 books sends one message, not 20. A book
  grabbed in both formats is named once, with both: "Grabbed 2 torrents: Shout by Laurie Halse Anderson (AE)." A
  burst that never pauses is sent after 5 minutes at the latest. Such a message links to the **Events** page,
  and in the `json` format its `fields.items` hold each torrent's own fields.
- **`hit_and_run`** compares each account read with the last count seen, which is kept in the database, so
  a hit-and-run that appears while Fetchshelf is down is still sent after the restart. A higher count is
  sent and stored; a lower one is only stored, so a later rise is noticed; the same count does nothing. With
  no stored count, it counts as 0: a hit-and-run that already exists is sent once, when a block first asks
  for the event. The count is only compared and stored while some block wants the event.
- **Delivery.** Messages are sent in the background, so a slow or unreachable service never holds a job up.
  Each block has a queue of its own, sent in order: a service that is down holds up only its own messages,
  never another block's. A failure, an HTTP 5xx or an HTTP 429 is tried once more after 10 seconds; then the
  message is dropped and logged as a warning. A refused token or a wrong address (HTTP 4xx) is not tried
  again. Delivery failures are not themselves notified. Requests time out after 10 seconds.
- **Not stored.** Messages waiting when Fetchshelf stops, the one being sent included, get 5 seconds to be
  sent; what is left then is lost, and the log says how many. The Events page and each job's history hold
  the same facts.
- **At most 200 messages wait** for each block. When more do, the oldest is dropped, with a line in the log.
- **Config page.** It lists each block with **Send a test message**, which sends "Fetchshelf test message
  from *host*" to that block straight away and shows the HTTP status or the error.

### Notification formats

| Format | What is sent |
|---|---|
| `json` | `{"event": "grabbed", "title": "…", "message": "…", "url": "…", "time": "…", "fields": {…}}`, with `fields` holding the event's data (MAM id, job name, counts) and `url` left out without `web_url`. For Home Assistant, n8n, Node-RED and custom scripts. |
| `ntfy` | The message as the body, with `Title`, `Tags` (`warning` for problems, `books` for grabs and links, `white_check_mark` for `job_recovered`,
`information_source` for the rest) and `Click` (the link) headers, and `Priority: high` for `mam_refused` and `job_failing`. A title that isn't plain ASCII is sent as an RFC 2047 encoded word, which ntfy decodes. |
| `gotify` | `{"title", "message", "priority"}`, with priority 8 for problems and 4 otherwise, and the link as `extras["client::notification"].click.url`. |
| `discord` | `{"content": null, "embeds": [{"title", "description", "url", "color"}]}`, red for problems, green for `job_recovered`, blue otherwise. |
| `apprise` | `{"title", "body", "type"}` for an [Apprise API](https://github.com/caronc/apprise-api) server, which forwards to any of Apprise's services. The link ends the body, and `type` is `failure`, `warning`, `success` or `info`. |

Problems are `mam_refused`, `rate_limited`, `job_failing`, `job_errors`, `hit_and_run` and `unsatisfied_not_seeding`.

One block for each of the five targets:

```toml
# ntfy: any topic on ntfy.sh, or on a server of its own. A protected topic needs an access token.
[[notify]]
name = "Phone"
url = "https://ntfy.sh/fetchshelf-x7k2"        # the topic name is the secret: make it hard to guess
format = "ntfy"
token = "tk_replace-with-an-access-token"
events = ["mam_refused", "job_failing", "job_recovered", "grabbed"]

# Gotify: the application token goes in the URL.
[[notify]]
name = "Gotify"
url = "https://gotify.example.net/message?token=replace-with-an-application-token"
format = "gotify"
events = ["mam_refused", "job_failing", "hit_and_run"]

# Discord: a webhook, from Server Settings → Integrations → Webhooks.
[[notify]]
name = "Discord"
url = "https://discord.com/api/webhooks/123456789/replace-with-the-webhook-token"
format = "discord"
events = ["mam_refused", "job_failing", "job_recovered", "linked"]

# Apprise API: the stateless endpoint, with the key of a saved configuration.
[[notify]]
name = "Apprise"
url = "http://apprise:8000/notify/fetchshelf"
format = "apprise"
events = ["mam_refused", "job_failing", "budget_spent"]

# Anything that takes a JSON POST: Home Assistant, n8n, Node-RED, a script.
[[notify]]
name = "Home Assistant"
url = "http://homeassistant:8123/api/webhook/fetchshelf"
events = ["all"]
```

Keep the URLs out of a file that is shared by putting each in a file of its own with `url_file`, for example a
Docker secret.

## Reference data

### Media types

Used by `media_type`, in a torrent filter and in [`[audiobookshelf]`](#audiobookshelf). Names are case-insensitive.

`Audiobook`, `Ebook`, `Musicology`, `Radio`, `Manga`, `ComicBook`, `PeriodicalEbook`,
`PeriodicalAudiobook`.

For `categories` and the format lists these group into four main types: **audio** (Audiobook, Periodical
Audiobook), **ebook** (Ebook, Manga, Comic Book, Periodical Ebook), **musicology** and **radio**.

### Categories

Used inside `categories`. Names are case-insensitive, and obvious simplified spellings are accepted.

- **Audio:** Action/Adventure, Art, Biographical, Business, Computer/Internet, Crafts, Crime/Thriller,
  Fantasy, Food, General Fiction, General Non-fic, Historical Fiction, History, Home/Garden, Horror,
  Humor, Instructional, Juvenile, Language, Literary Classics, Math/Science/Tech, Medical, Mystery,
  Nature, Philosophy, Pol/Soc/Relig, Recreation, Romance, Science Fiction, Self-Help, Travel/Adventure,
  True Crime, Urban Fantasy, Western, Young Adult.
- **Ebook:** the same names plus Comics/Graphic Novels, Illusion/Magic, Magazines/Newspapers and
  Mixed Collections.
- **Musicology:** Guitar/Bass Tabs, Individual Sheet, Individual Sheet MP3, Instructional Book with
  Video, Instructional Media - Music, Lick Library - LTP/Jam With, Lick Library - Techniques/QL,
  Music - Complete Editions, Music Book, Music Book MP3, Sheet Collection, Sheet Collection MP3.
- **Radio:** Comedy, Drama, Factual/Documentary, Reading.

An unrecognized category name is a configuration error.

### Genres

Used in `allow_genres` and `deny_genres` of a [`[[library]]`](#libraries-by-genre), with `genres = true`. MAM's names,
as on its search form, compared ignoring case, spaces and punctuation:

Accompanying music, Action/Adventure, Art/Photography, Biographical, Business/Money, Comedy, Complete Editions - Music,
Computer/Internet, Contemporary Fiction, Crafts, Crime, Dramatization/Full Cast, Education/Textbook, Erotica/Sexual
Content, Factual News/Current Events, Fantasy, Food/Wine, Guitar/Bass Tabs, Health/Fitness/Diet, Historical,
Home/Garden, Horror, Humor, Individual Sheet, Instructional, Juvenile, Language, LGBTQIA+, Literary Classics, Literary
Fiction, LitRPG, Math, Medicine/Psychology, Military/War, Music, Music Book, Mystery, Nature, Occult / Metaphysical
Practices, Paranormal, Philosophy, Plays/Drama, Poetry, Politics/Sociology, Progression Fantasy, Reference,
Religion/Spirituality, Romance, RPG, Science, Science Fiction, Self-Help, Sheet Collection, Slice of Life,
Sports/Hobbies, Superheroes, Technology, Thriller/Suspense, Travel, Urban Fantasy, Western, Young Adult.

These are not the [categories](#categories) above, which are MAM's older classification; some names appear in both.

### Flags

Used inside `flags`. Names are case-insensitive.

| Flag | Accepted names |
|---|---|
| Crude language | `crude_language`, `crude`, `language` |
| Violence | `violence` |
| Some explicit | `some_explicit` |
| Explicit | `explicit` |
| Abridged | `abridged` |
| LGBT | `lgbt` |

### Languages

Used by `languages`, at the top of the file and in filters. Names are case-insensitive and common aliases work (for example `Brazilian`,
`Castilian`, `Scottish`).

English, Chinese, Gujarati, Spanish, Kannada, Burmese, Thai, Hindi, Marathi, Telugu, Tamil, Javanese,
Vietnamese, Punjabi, Urdu, Russian, Afrikaans, Bulgarian, Catalan, Czech, Danish, Dutch, Finnish,
Scottish Gaelic, Ukrainian, Greek, Hebrew, Hungarian, Tagalog, Romanian, Serbian, Arabic, Malay,
Portuguese, Bengali, French, German, Japanese, Farsi, Swedish, Korean, Turkish, Italian, Cantonese,
Polish, Latin, Other, Norwegian, Croatian, Lithuanian, Bosnian, Brazilian Portuguese, Indonesian,
Slovenian, Castilian Spanish, Irish, Manx, Malayalam, Ancient Greek, Sanskrit, Estonian, Latvian,
Icelandic.

## Complete example

```toml
mam_id = "your-mam-session-id"
min_ratio = 2
unsat_buffer = 10
wedge_buffer = 5
search_interval = 15
link_interval = 10
ebook_types = ["epub", "pdf", "mobi"]
audio_types = ["m4b", "mp3"]

[search]
wedge_over = "100 MiB"

[audiobookshelf]
url = "http://192.168.1.10:13378"
token = "abs-api-token"

[hardcover]
token = "hardcover-api-token"

[[qbittorrent]]
url = "http://qbittorrent:8080"
username = "admin"
password = "replace-with-your-qbittorrent-admin-password"

[qbittorrent.path_mapping]
"/downloads" = "/data/torrents"

[qbittorrent.on_cleaned]
tags = ["superseded"]

# Free bookmarked books, then small ones with ratio, then wedges for the rest.
[[autograb]]
name = "Free bookmarks"
type = "bookmarks"
cost = "free"

[[autograb]]
name = "Small bookmarks"
type = "bookmarks"
cost = "all"
max_size = "30 MiB"

[[autograb]]
name = "Other bookmarks"
type = "bookmarks"
cost = "try_wedge"

# Watch for new Terry Pratchett ebooks, but not anthologies.
[[autograb]]
name = "New Terry Pratchett ebooks"
type = "new"
cost = "all"
query = '"Terry Pratchett"'
search_in = ["author"]
media_type = ["Ebook"]
languages = ["English"]
max_authors = 3

# Classify downloads so libraries can pick them up.
[[tag]]
categories = { audio = false, ebook = true }
category = "ebooks"

[[tag]]
categories = { audio = true, ebook = false }
category = "audiobooks"

[[library]]
name = "Ebooks"
category = "ebooks"
library_dir = "/data/library/ebooks"

[[library]]
name = "Audiobooks"
category = "audiobooks"
library_dir = "/data/library/audiobooks"

# Search MAM for the books marked Want to Read on Hardcover.
[[hardcover_list]]
name = "Want to Read"
status = "want_to_read"
prefer_format = "audio"

[[hardcover_list.grab]]
cost = "free"
languages = ["English"]

# Search MAM for the books on the to-read shelf of a Goodreads export, kept next to config.toml.
[[file_list]]
name = "Goodreads"
path = "goodreads_library_export.csv"
shelf = "to-read"

[[file_list.grab]]
cost = "free"
languages = ["English"]
```
