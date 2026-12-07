# Settings in the file or on the pages

## Why

Fetchshelf keeps lasting choices in two places:

- **On the pages (in the database):** shelves and magic shelves, follows and their mode, per-torrent choices (split
  or whole, hand-edited metadata, the first published year), dismissed finds, shelves kept in Audiobookshelf.
- **In `config.toml`:** everything else, including the lists (`[[hardcover_list]]`, `[[file_list]]`,
  `[[bookmarks_list]]`) and the autograbs (`[[autograb]]`).

The pages suit things that are changed often and tried out: they take effect at once, check what is entered, and show
what the change does. The file suits things set up once, things that hold secrets, and things a deployment keeps under
version control. Watching a new Hardcover list today means editing a file outside the app and restarting it, while
making a shelf is a click on the Books page. That split follows how the features grew, not a rule.

This plan moves the lists to the pages, as phase 1 decided below, and leaves everything else in the file. Phase 2
lays the shared ground, phase 3 moves Hardcover lists, phase 4 file and bookmarks lists. Whether anything else moves
is decided again once the lists are done.

## Constraints

- Configuration files written for released versions must keep working. Anything moved to the pages is still read from
  the file (phase 1).
- Secrets stay in the file or in files it names: `mam_id`, API keys and tokens, `[[notify]]` URLs, `password_hash`
  and the `[opds]` login. A page never shows a secret.
- What lives in the database must survive a backup and restore (the Backup job already copies the database) and a
  move to a new host.
- `check-config` only sees the file. Settings on the pages need the same checks on the page that saves them, from the
  same code (`ConfigValueValidator` or what is split out of it).
- Every job is now registered at start-up from the file (`FetchshelfJobs`, `JobServices`). Lists and autograbs on the
  pages need jobs that can be added, changed and removed while running.
- The MAM access rules and `MamAccessGate` don't change: settings on the pages make no new kind of MAM request.

## Phase 1: what goes where (decided)

### Placement

| Section | Placement | Why |
|---|---|---|
| `[[hardcover_list]]` | Both | Lists come and go; the Lists page already shows them; the token stays in `[hardcover]`. |
| `[[file_list]]` | Both | The file on disk stays; its path, name, mode and grab blocks are set on the Lists page. |
| `[[bookmarks_list]]` | Both | Its mode and grab blocks are tuned like a list's. Only one is allowed, in the file or on the page, not both. |
| `[[…grab]]` blocks of lists | With their list | They are part of the block they belong to. |
| `[[autograb]]` | File, for now | Rarely changed once set up, and its editor (the shared filter) would be the largest piece of work. Decided again after the lists. |
| `[[follow]]`, `[follow]` | File | Few settings, set once; the follows themselves are already on the pages. |
| `[upgrade]`, `[bonus]`, `[seeding]`, `[backup]` | File | Set once. |
| `[[library]]`, `[[tag]]`, folder naming | File | Changes move files and the two refer to each other; Docker setups map the folders in the same place. |
| `[[qbittorrent]]`, `[audiobookshelf]`, `[hardcover]`, `[opds]`, `[[notify]]` | File | Connections and secrets. |
| Top-level: host, port, `allowed_hosts`, `password_hash`, logging, metrics | File | Needed to start, or to reach the pages at all. |
| Top-level: format lists, `languages`, `genres`, `covers`, intervals | File | Harmless to change, but rarely changed; an editor costs more than it gives. |
| Top-level: `min_ratio`, `unsat_buffer`, `wedge_buffer` | File | Safety limits on the MAM account: rarely changed, and a mistake costs ratio or wedges. |

### How existing files carry over: both, side by side

- Lists in the file stay as they are, and show on the Lists page as *from config.toml*, read-only.
- Lists added on the page are kept in the database and are edited and removed there.
- A list from the file has **Copy to the page**: it makes a page list with the same settings, keeping the list's rows
  and job history (see the ids below). The file's block is then removed by hand; until it is, the page list is not
  run, and the Lists page says why. Fetchshelf never writes the file.
- No step is needed on upgrading: released files work as before.

### Other decisions

- **Ids:** a page list keeps the `ListEntity.Id` it gets on creation, so a rename keeps its rows. Its job is named
  after the list, as everywhere else; a rename moves its job history and queued selections to the new name
  (`ListRenames`, from the job name each list row records). A renamed file list in config.toml is found by its file,
  which its row records too, and its rows move with it. Events keep the name they were written with.
- **When a change takes effect:** at the next run; a run that is going keeps the settings it started with. Saving a
  new list, or a change to its search settings, has its first run start soon, as **Schedule search** does.
- **Removing a page list:** asks for confirmation, then removes its rows, its job and its job history. Torrents it
  already grabbed are untouched.
- **The Config page:** a line under the lists, "N lists set on the Lists page", linking there.

## Phase 2: the shared ground

- **Jobs that can be added, changed and removed while running:** `IJobRegistry` gains removal, and the interval
  scheduling of list jobs moves from one `IntervalJobScheduler` per job registered at start-up to something that
  follows the lists as they change. The Jobs page drops a removed job.
- **A list's settings in the database:** a table for page lists (name, kind, source settings, `mode`, search and
  grab blocks), read beside the file's lists into the same settings records the list jobs use today, so
  `ListImporter` doesn't care where a list came from.
- **Checks:** the rules `check-config` applies to a list block are split out so the page that saves a list applies
  the same ones, with the errors next to the fields.
- **Renaming a file list:** checked, and made to keep its rows if it doesn't.
- **The Config page and `check-config`:** say which lists come from the page.
- **Data:** a migration for the new table. No data upgrade.

## Phase 3: Hardcover lists on the Lists page

- **Add, edit, remove** a `[[hardcover_list]]`: its Hardcover list or status, name, `mode`, search settings and grab
  blocks. The token stays in `[hardcover]`; without it, adding is not offered.
- **Copy to the page** for Hardcover lists from the file.
- **Docs:** a section in `configuration.md` on lists set on the page, the Lists page in the user guide, the README's
  Untested list.

## Phase 4: file and bookmarks lists on the Lists page

- **`[[file_list]]`:** the same, with the path to the file on disk. The path is checked to be a readable file when
  saving; an upload instead of a path is not in this plan.
- **`[[bookmarks_list]]`:** the same, refused while the file has one.
- **Docs:** as for phase 3.

Each phase is its own pull request.

## Not in this plan

- User accounts or roles (the pages keep their one optional password).
- Editing `config.toml` from the pages. The file stays something the user edits; Fetchshelf never writes it.
- Moving `[[autograb]]` or any other section to the pages; decided again after phase 4.
- Changing what any setting does. This plan only moves where settings are made.
