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

This plan first decides what belongs where (phase 1, no code), then lays the shared ground for settings kept on the
pages (phase 2), then moves what phase 1 picks, one feature per phase.

## Constraints

- Configuration files written for released versions must keep working. Anything moved to the pages is still read from
  the file, or imported from it once (decided in phase 1).
- Secrets stay in the file or in files it names: `mam_id`, API keys and tokens, `[[notify]]` URLs, `password_hash`
  and the `[opds]` login. A page never shows a secret.
- What lives in the database must survive a backup and restore (the Backup job already copies the database) and a
  move to a new host.
- `check-config` only sees the file. Settings on the pages need the same checks on the page that saves them, from the
  same code (`ConfigValueValidator` or what is split out of it).
- Every job is now registered at start-up from the file (`FetchshelfJobs`, `JobServices`). Lists and autograbs on the
  pages need jobs that can be added, changed and removed while running.
- The MAM access rules and `MamAccessGate` don't change: settings on the pages make no new kind of MAM request.

## Phase 1: decide what goes where (no code)

The deliverable is a table: each section and setting placed in the file, on the pages, or in both, with a reason.
Then a short note on how existing files carry over. That note goes into this plan, phases 3 onwards are rewritten from
it, and the plan is reviewed before any code.

### Questions to answer for each setting

1. **How often is it changed?** Often or tried out: the pages. Set once: the file.
2. **Does it hold or need a secret?** Yes: the file.
3. **Does a change move files or reshape the library?** For example `[[library]]` folders, `folder_template`,
   `layout`. The pages would then need a preview and a confirmation, as the Relink actions have. Otherwise it stays in
   the file.
4. **Does it decide whether Fetchshelf can run at all?** Connections, the web host and port, logging. Yes: the file.
   A wrong value would also lock the pages out.
5. **Is it a safety limit on the MAM account?** `min_ratio`, `unsat_buffer`, `wedge_buffer` and the budgets. These
   are rarely changed and a mistake costs ratio or wedges. Leaning to the file; phase 1 decides.
6. **Do other settings point at it?** For example `[[tag]]` rules and `[[library]]` categories, or a list block's
   `[[…grab]]` blocks. Settings that refer to each other move together or not at all.
7. **Does a page already show it?** The Lists and Jobs pages show the list and autograb blocks, and the Following page
   the follows. A page that already shows a thing is the natural place to edit it.

### A first sorting, to be checked in phase 1

| Section | First guess | Why |
|---|---|---|
| `[[hardcover_list]]` | Pages | Lists come and go; the Lists page already shows them; the token stays in `[hardcover]`. The prime case. |
| `[[file_list]]` | Pages, or both | The file on disk stays; its path, name and mode could be set on the Lists page. An upload instead of a path would be an addition. |
| `[[bookmarks_list]]` | Pages, or both | Only one block is allowed, but its mode and grab blocks are tuned like a list's. |
| `[[autograb]]` | Open | Tuned often while setting up, then left alone; many settings (the shared filter). An editor would be the largest piece of work. |
| `[[…grab]]` blocks (lists, follow, upgrade) | With their parent | They are part of the block they belong to. |
| `[follow]` | Open | Its settings are few; the follows themselves are already on the pages. |
| `[upgrade]`, `[bonus]`, `[seeding]`, `[backup]` | File | Set once. |
| `[[library]]`, `[[tag]]`, folder naming | File | Changes move files and the two refer to each other; Docker setups map the folders in the same place. |
| `[[qbittorrent]]`, `[audiobookshelf]`, `[hardcover]`, `[opds]`, `[[notify]]` | File | Connections and secrets. |
| Top-level: host, port, `allowed_hosts`, `password_hash`, logging, metrics | File | Needed to start, or to reach the pages at all. |
| Top-level: format lists, `languages`, `genres`, `covers`, intervals | Open | Rarely changed, but harmless to change at run time. |
| Top-level: `min_ratio`, `unsat_buffer`, `wedge_buffer` | File (question 5) | Safety limits. |

### How existing files carry over (pick one in phase 1)

- **Both, side by side:** blocks in the file stay as they are and show on the page as "from config.toml", read-only.
  Blocks added on the page are kept in the database and can be edited there. Nothing breaks, but there are two kinds
  of the same thing. The `audiobookshelf_series` follows already work this way: follows added from Audiobookshelf sit
  beside follows added by hand.
- **One-time import:** at the first start of the new version, the file's blocks are copied into the database. After
  that the file's blocks are ignored and a warning says to remove them. There is one place for each thing, but the file
  quietly stops being the truth, and a later edit of an imported block does nothing.
- **File wins:** the pages can add and edit, but a block of the same name in the file overrides the page's. This is
  the most confusing; only listed for completeness.

The first guess is **both, side by side**, as it keeps released files working without any step and lets the file stay
the place for setups that are kept in version control.

### Also decided in phase 1

- **Which job names belong to page-made blocks.** They need stable ids rather than the position in the file, so that
  a job's history and the Lists page's rows survive a rename. `ListEntity.Id` is a candidate.
- **Whether a page change takes effect at once or at the next run.** The first guess is the next run: a run that is
  going keeps the settings it started with.
- **What the Config page shows** for settings that live on the pages.

## Phase 2: the shared ground (after phase 1)

To be detailed from phase 1's decisions. Likely contents:

- Jobs that can be added, changed and removed while running. This affects `IJobRegistry`, the interval schedulers,
  and the Jobs page and the job history of a removed job.
- A way to keep a block's settings in the database, checked by the same rules as the file's, with the errors shown
  next to the fields.
- The Config page and `check-config` saying which settings come from where.
- Docs: a section in `configuration.md` on what can be set on the pages, and the user guide for each page.

## Phase 3 onwards: one feature per phase

Likely first: `[[hardcover_list]]` on the Lists page (add, edit, remove; its grab blocks and `mode`). Then whatever
phase 1 places on the pages, each in its own phase and pull request.

## Not in this plan

- User accounts or roles (the pages keep their one optional password).
- Editing `config.toml` from the pages. The file stays something the user edits; Fetchshelf never writes it.
- Changing what any setting does. This plan only moves where settings are made.
