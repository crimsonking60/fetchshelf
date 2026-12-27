# Plan: values from environment variables and files in config.toml (#369)

## Problem

Some secrets can only be written in `config.toml` itself:

| Setting | Environment variable | File |
|---|---|---|
| `mam_id` | `FETCHSHELF_CONF_mam_id` | `mam_id_file` |
| `[hardcover] token` | `FETCHSHELF_CONF_hardcover_token` | `token_file` |
| `[opds] password` | `FETCHSHELF_CONF_opds_password` | `password_file` |
| `password_hash` | `FETCHSHELF_CONF_password_hash` | none |
| `[[notify]] url` | none | `url_file` |
| `[[qbittorrent]] username`, `password`, `url` (a qui proxy URL carries its key) | none | none |
| `[audiobookshelf] token` | none | none |
| `[[notify]] token` | none | none |

`FETCHSHELF_CONF_<setting>` can't reach repeated blocks (`[[qbittorrent]]`, `[[notify]]`): the name can't say which
block. A `_file` key per secret would cover them, but each new secret would need one.

## Decision

Substitution in any string value of `config.toml`:

- `${NAME}`: the environment variable `NAME`.
- `${file:/full/path}`: the contents of the file, its trailing newline left out (as `mam_id_file` reads, through
  `ReadSecretFile`).
- `$${` writes a literal `${`.

It works in every section, repeated blocks included, for the whole value or part of it:

```toml
[[qbittorrent]]
url = "http://qui:7476/proxy/${QUI_KEY}"
username = "admin"
password = "${file:/run/secrets/qbittorrent_password}"
```

The existing `_file` keys and `FETCHSHELF_CONF_*` overrides stay as they are; nothing in a working configuration
changes meaning unless it already contains `${`, which no setting has a use for.

The lists set on the Lists page (stored as TOML blocks in the database, `PageListBlock`) are **not** substituted: they
hold no secrets, and a list name typed on a page shouldn't read the server's environment or files.

## Design

### Where

In `ConfigLoader`, on the model `ReadTomlDocument` builds, before `RejectRemovedSections`, the table-shape check and the
YAML step. One recursive walk replaces every string value (in tables, arrays and arrays of tables; keys are left alone).
Nothing in the setting classes changes, and every later check (validation, `_file` keys, environment overrides) sees
the substituted values.

`LoadWith` joins the file's text and the page blocks into one text today. To substitute the file only, `LoadText`
reads the two separately: the file's model is substituted, then the blocks' model (each block is one array-of-tables
entry with its nested grab blocks) is appended to the file's arrays of tables, as joining the texts did. Tests make sure
the merged model equals what the joined text gave (split arrays, nested `grab` blocks).

### Rules

- `NAME` is letters, digits and `_`, not starting with a digit. `file:` takes a full path (as `mam_id_file` does).
- An unset variable is an error: "Invalid configuration: '{setting}' uses ${NAME}, but the environment variable NAME is
  not set." A variable set to the empty string gives an empty value, and the setting's own checks follow.
- A file that can't be read is an error naming the setting and the path, as `mam_id_file`'s is.
- An unclosed `${`, an empty `${}`, or anything else inside the braces is an error naming the setting.
- `{setting}` is the key's path as written (`qbittorrent[2].password`, `audiobookshelf.token`), so the place is found
  in the file.
- **No error or log line contains a substituted value**, only the variable name or file path. The values pass through
  the same paths as values written in the file, so the existing secret handling (shown only as set on the Config page
  and in `--check-config`, the `[[notify]]` URLs kept out of every log line and error message) is unchanged.
- The values of `FETCHSHELF_CONF_*` variables are not substituted: they are already from the environment.

### What shows the file's text

`settings.Source` keeps the file's text as read, with `${…}` in it. Only `LoadWith` reads it (nothing shows it), so
this matters only in that it never holds a secret from outside the file. The Config page and `--check-config` show the
substituted values, by the rules they already have for secrets. (Those rules show a `[[qbittorrent]] url` in full, so a
qui key in it shows there, substituted or written in the file alike.)

## Changes

1. `ConfigSubstitution` (Data, `Configuration/`), the walk and the parser of `${…}`, with the key path for
   messages. Reads environment variables through an injected lookup (`Func<string, string?>`, defaulting to
   `Environment.GetEnvironmentVariable`) so tests don't touch the process environment.
2. `ConfigLoader.LoadText`: substitute the file's model; page blocks read and merged separately.
3. Docs:
   - `docs/configuration.md`: a "Values from the environment and from files" section next to the environment overrides,
     with the qBittorrent example and a Docker secrets example. The rows of the secrets without their own `_file` key or
     environment variable (`[[qbittorrent]]` `username`/`password`/`url`, `[audiobookshelf] token`, `[[notify]] token`,
     `password_hash`) point to it.
   - `docs/getting-started.md`, where Docker setup is described: a line pointing to it for keeping secrets out of
     the file.
4. `docs/config-examples/`: unchanged; the docs carry the example, as the examples must load without variables set.
5. README Untested list: "`${…}` values from the environment and from files in `config.toml`." if it isn't confirmed in
   Docker before the release.

## Tests

`ConfigSubstitutionTests` (pure, with a fake lookup and temporary files):

- whole value, part of a value, several in one value;
- in a nested table, an array of strings, an array of tables;
- `$${` gives `${`; a lone `$` is left alone;
- unset variable, unreadable file, unclosed, empty and malformed references give errors naming the setting path, and
  the message never contains the value;
- empty variable gives an empty value;
- non-string values untouched; keys untouched.

`ConfigLoaderTests`:

- a qBittorrent password and an Audiobookshelf token from variables and from a file reach the settings;
- `FETCHSHELF_CONF_*` overrides still apply on top;
- `LoadWith`: page blocks with `${…}` keep it literally; merged blocks give the same settings as before (split arrays of
  tables, nested grab blocks);
- `Source.Text` keeps the `${…}` text.
