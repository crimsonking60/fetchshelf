# Configurable menu

## Goal

A single top-level setting, `menu`, decides what the top bar holds and in what order:

- which sections there are, what they are called and which pages each one holds;
- which pages sit on the top bar on their own.

Pages the setting leaves out go to an automatic last section, **Others**. A page name Fetchshelf doesn't know stops
start-up with a configuration error, as unknown keys do today. Without `menu`, the menu is the same as now.

A second top-level setting, `home_page`, names the page that `/` and the brand link open. By default it is the first
page of the menu, which for the default menu is Books, as now.

## Syntax

The suggested syntax was nested arrays with the section name as the first item:
`[["Library", "Books", "Following"], "Search MAM", ["Manage", ...]]`. Two changes make it easier to read and to check:

1. **A section is an inline table that names its parts.** `{ section = "Library", pages = [...] }` cannot be mistaken
   for a list of pages, and an error can say "section Library" rather than "the first item of the third array".
2. **Pages are named by fixed keys, not by their labels.** Labels have changed before (*Unsatisfied burndown* became
   *Unsats burndown*, *MAM API* became *MAM API stats*, *Search* became *Search MAM*). A key such as `mam_api` stays put,
   so a config written today keeps working when a label changes. Keys are snake_case, like every other setting.

A page may also be written `{ page = "...", label = "..." }` to give it a different label. That is what lets the old
menu be written out with its old labels.

```toml
menu = [
  { section = "Library", pages = ["books", "following", "series", "lists", "library_check"] },
  "search",
  { section = "Manage", pages = ["torrents", "queue", "jobs", "errors", "duplicates", "config"] },
  { section = "Insight", pages = ["account", "events", "statistics", "unsatisfied", "mam_api"] },
]
```

Each item of `menu` is one of three things:

- **a page key**, which puts that page on the top bar by itself, like *Search MAM* today;
- **`{ page, label }`**, the same page with a different label;
- **`{ section, pages }`**, a section. Each item of `pages` is a page key or `{ page, label }`. Sections don't nest.

Mixed arrays and inline tables are TOML 1.0, which Tomlyn 2.11 reads. In TOML 1.0 an inline table must fit on one
line; the array around it may span lines, as above.

### Page keys

| Key             | Page                                                      | Default label   |
|-----------------|-----------------------------------------------------------|-----------------|
| `books`         | Books (also owns Shelves)                                 | Books           |
| `following`     | Following (only with `[follow]`)                          | Following       |
| `series`        | Series                                                    | Series          |
| `lists`         | Lists (only when lists are configured or can be added)    | Lists           |
| `library_check` | Library check                                             | Library check   |
| `search`        | Search (also owns a search result's page)                 | Search MAM      |
| `torrents`      | Torrents                                                  | Torrents        |
| `queue`         | Queue                                                     | Queue           |
| `jobs`          | Jobs                                                      | Jobs            |
| `errors`        | Errors                                                    | Errors          |
| `duplicates`    | Duplicates                                                | Duplicates      |
| `config`        | Config                                                    | Config          |
| `account`       | Account (only with a MAM account)                         | Account         |
| `events`        | Events                                                    | Events          |
| `statistics`    | Statistics                                                | Statistics      |
| `unsatisfied`   | Unsats burndown (only with `[seeding]`)                   | Unsats burndown |
| `mam_api`       | MAM API stats (only with a MAM account)                   | MAM API stats   |

## Rules

- **Unknown key:** a configuration error at start-up and in `check-config`, naming the key and listing the known ones.
  For example: `menu: unknown page "librarycheck"; known pages: books, following, …`.
- **Other errors** come out the same way:
  - a page listed twice (in any section, or both in a section and on its own);
  - a section without a name, or with no pages;
  - two sections with the same name;
  - a section called `Others`, which is reserved;
  - a section inside a section;
  - an item that is neither a string nor one of the two tables, or a table with other keys.
- **Pages that depend on the configuration** (Following, Lists, Account, Unsats burndown, MAM API stats) keep their
  conditions. A listed page whose condition isn't met is simply left out; listing it is not an error. This lets one
  `menu` value serve configs with and without `[follow]` and `[seeding]`.
- **Shown pages:**
  - A section none of whose pages are shown is left out.
  - A section with one page shown has no second bar, as *Search MAM* has today.
  - A page on its own on the top bar uses its label as the link's text.
- **Others:** the pages that would be shown but aren't in `menu`, in the order of the table above, as a last section
  called **Others** to the right of the rest. Without such pages there is no Others section. With `menu` unset, the
  default above is used, so there is never an Others section.
- **Badges** are unchanged: on the page's link, and summed on its section's link.
- **Unchanged:**
  - the keyboard shortcuts (`g` then a letter), which point at pages, not menu positions;
  - the theme menu, the run status and Log out, which stay at the right of the top bar.

## Home page

`home_page` is a page key from the table above, such as `home_page = "search"`. It decides where `/` leads, and with
it the brand link, the page after logging in without a page to return to, and any other link to `/`.

- **Default:** the first page of the menu as shown, reading left to right and a section's pages in order. With `menu`
  unset that is Books, so nothing changes. With the menu before the two-level bar (below) it is Search MAM, the home
  page of that time, without setting `home_page`.
- **Unknown key:** a configuration error at start-up and in `check-config`, worded as for `menu`:
  `home_page: unknown page "serch"; known pages: books, following, …`.
- **A page whose condition isn't met** (for example `following` without `[follow]`): `/` leads to the default instead,
  and a warning is logged at start-up and printed by `check-config`. As with `menu`, one value can then serve configs
  with and without the section.
- **Independent of `menu`:** the home page need not be in `menu`; a page left out of it, in Others, can be the home
  page.
- **Old search links:** `/` with a query string still leads to the Search page, as an old link to a search does today,
  whatever the home page is.
- **Redirect, not a second address:** `/` redirects to the page's own address (`/books`, `/search`, …), as it does
  today, so the menu lights the right section and each page keeps one address.

## Implementation

1. **Settings (Data):**
   - `MenuItem` is either `MenuPage(Key, Label?)` or `MenuSection(Name, IReadOnlyList<MenuPage>)`.
   - `FetchshelfSettings.Menu` (`menu`, an `IReadOnlyList<MenuItem>?`, default null) is read by a `MenuItemYamlConverter`,
     following `CategoryListOrBoolYamlConverter`'s pattern: a scalar is a page; a mapping with `section` is a section,
     and one with `page` is a renamed page. Anything else, including unknown keys in the mapping, is an error.
   - A first test checks that a mixed TOML array of strings and inline tables survives the TOML → YAML step.
2. **Validation (Data):**
   - `ConfigValueValidator.ValidateMenu` checks the rules above against the list of page keys.
   - The keys live in Data (`MenuPageKeys`), because the loader validates without referencing Web. Web maps each key to
     its page path and default label. A test checks that every key has a page and that no page in the menu lacks a key.
3. **NavModel (Web):**
   - `NavModel.Build(NavInputs, IReadOnlyList<MenuItem>?)` keeps one table of pages (key, path, default label, condition,
     badge, folders also owned) and builds the sections from `menu`, or from the default when it is unset, adding Others.
   - `AlsoOwns` moves from the section to the page (`books` owns `/Shelves/`, `search` owns `/Search/`), so a moved page
     takes its folders along.
   - A page on its own becomes a one-page section, labelled with the page's label. The view component and
     `Default.cshtml` need no change beyond that.
4. **Home page:**
   - `FetchshelfSettings.HomePage` (`home_page`, a string, default null), checked against `MenuPageKeys` by
     `ConfigValueValidator`.
   - `NavModel` resolves the home page's path: `home_page` when its page is shown, else the first shown page of the
     built menu.
   - The `/` endpoint in `FetchshelfApp` redirects to that path (keeping the query-string rule for old search links),
     and the layout's brand link uses it, instead of the fixed `/books`.
5. **Config check:** `check-config` prints the menu it will use, one line per section with Others, and the home page,
   with the warning when `home_page` names a page that isn't shown, so a config can be checked before restarting.
6. **Tests:**
   - `NavModelTests`:
     - the default, unchanged;
     - a custom order;
     - renamed pages;
     - Others gets what was left out, in table order;
     - no Others when everything is listed;
     - conditional pages left out when not configured, and their section with them;
     - Shelves and search results still light the section that holds Books and Search;
     - the home page: Books by default, the first shown page of a custom menu (also when that is a section's first
       page, and when the menu's first page isn't shown), `home_page` when set, a page in Others, and the default when
       `home_page` names a page that isn't shown.
   - `ConfigLoaderTests`: each error above, with its message, and an unknown `home_page`.
   - `MainNavPageTests`: a custom `menu` rendered on a page; the brand link pointing at the home page.
   - Web: `/` redirecting to the home page, and `/?Q=…` still to the Search page.
   - `ExampleConfigTests`: `5-everything.toml` gets a `menu` and a `home_page`.
7. **Docs:**
   - `configuration.md`:
     - `menu` and `home_page` rows in *Top-level settings*;
     - a `### The menu` subsection with the syntax, the key table, the rules, `home_page` and two examples:
       - **the current menu**, the default written out as above;
       - **the menu before the two-level bar** (before 2026-12-03). It renders as top-level pages and sections, as
         today; the old bar's dropdowns are not brought back. Its first page is Search, so the home page is Search
         MAM, as it was then.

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
   - `user-guide.md`: *First start* and the places that say "the **Library** menu" add that the menu can be changed
     with `menu`, linking to the subsection; they keep describing the default.
   - README: an Untested line for `menu` and `home_page`.

## Upgrading

Nothing to do: without `menu` and `home_page` the menu and the home page are as before.

## Not in scope

- Hiding a page from the menu altogether. Every page stays reachable, which is why pages left out go to Others.
- The second bar's look or the old dropdowns.
- Editing the menu on a page.
