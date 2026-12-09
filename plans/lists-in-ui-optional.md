# Lists set on the Lists page: optional and experimental

## Why

Setting lists on the Lists page (plan `done/config-or-ui.md`, phases 2–4) works, but its pages need simplifying
before it is something to recommend. Until that is done, the feature is turned on with a setting, off by default, and
the docs call it experimental. Simplifying the pages is a plan of its own, later.

## The setting

- `lists_in_ui`, top level, boolean, default `false`. On, the Lists page offers adding, editing, removing and
  copying lists as it does today.
- `FetchshelfSettings.ListsInUi`; no other setting depends on it, and it needs no check beyond being a boolean.

## Off: what goes away

- **Lists page (`Lists/Index`):** no **Add a Hardcover list**, **Add a list file** or **Add the bookmarks list**.
- **A list's page (`Lists/Detail`):** no **Edit**, **Remove**, **Copy to the Lists page** or **Remove the copy**. The
  `Remove` and `Copy` handlers answer 404.
- **`Lists/Edit`:** answers 404, GET and POST.
- What stays: the lists themselves, their pages, **Download**, **Dismiss**, **Schedule search**, **Stop searching**,
  and the bulk bar. These are not part of setting a list.

## Off: lists already set on the page

A database may already hold lists set on the page (live has some). Turning the setting off doesn't drop them:

- They keep running, as before, and keep showing on the Lists page as *set on this page*.
- Their page says, in place of the hidden buttons: "Set on this page. Changing or removing it needs
  `lists_in_ui = true`."
- A list that isn't run (a problem, or a copy waiting for its config.toml block to go) keeps showing why, as now.
- `check-config` keeps listing them as now, and adds a line when the setting is off and some exist.
- The Config page keeps its "N lists set on the Lists page" line.

The alternatives were to stop running them while off, which silently drops a working list on upgrade, or to refuse to
start, which is out of proportion. Keeping them running with no way to change them asks only that the setting is
turned on to change them.

## Docs

- **`configuration.md`:** a `lists_in_ui` row among the top-level settings, marked *Experimental*. The three places that
  say a list "can also be set on the **Lists** page" add "with `lists_in_ui = true` (experimental)".
- **User guide, *Lists set on the page*:** starts with an *Experimental* note: off unless `lists_in_ui = true`, the
  pages may change, and config.toml is the way recommended for now. It also says what happens to lists already set
  there when the setting is off.
- **`5-everything.toml`:** `lists_in_ui = true` with a comment saying it is experimental.
- **README:** the Untested line on lists set on the Lists page says it is experimental and needs `lists_in_ui = true`.
- **RELEASES.md, Upgrading (at the next release):** lists already set on the Lists page keep running; set
  `lists_in_ui = true` to change or remove them, or to add more.

## Tests

- **Off (default):** no add links on the Lists page; no Edit, Remove or Copy on a list's page (one from the page, and
  one from config.toml); `Lists/Edit` and the Remove and Copy handlers answer 404; a list already set on the page is
  still run and shown, with the note.
- **On:** the existing page-list tests (`PageListsTests`, `ListServiceTests` and others) run with
  `lists_in_ui = true` added to their configs, unchanged otherwise.
- **`check-config`:** the line when it is off and page lists exist.
- `ExampleConfigTests` covers the new setting through `5-everything.toml`.

## Not in this plan

- Simplifying the pages for setting a list. A plan of its own, once it is clear what the simpler pages look like.
- Removing the feature, or moving the lists already on the page into config.toml.
- Any change to how lists run, or to lists in config.toml.

One pull request.
