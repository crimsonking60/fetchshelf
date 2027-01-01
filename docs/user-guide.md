# Fetchshelf user guide

This guide is for people who run Fetchshelf. It assumes you use Docker, optionally with Docker Compose,
are comfortable editing a text file, and know how MAM works: ratio, unsatisfied snatches, freeleech, wedges
and VIP are not explained here. It does not cover building Fetchshelf from source.

Setting Fetchshelf up for the first time? [Getting started](getting-started.md) takes you through a first setup step
by step, with only what you need for it. This guide is the full reference.

<!-- github-only:start -->
> [!NOTE]
> Development happens on `main`, so this page may describe changes that are not released yet. For the version you
> run, use the documentation linked under [Latest release](../README.md#latest-release) in the README.
<!-- github-only:end -->

## Contents

- [What is Fetchshelf?](#what-is-fetchshelf)
- [Before you start](#before-you-start)
- [Installing with Docker](#installing-with-docker)
- [Installing with Docker Compose](#installing-with-docker-compose)
- [First start](#first-start)
- [Configuring Fetchshelf](#configuring-fetchshelf)
- [Connecting to MAM](#connecting-to-mam)
- [Connecting to qBittorrent](#connecting-to-qbittorrent)
- [Setting up your library](#setting-up-your-library)
- [Connecting to Audiobookshelf](#connecting-to-audiobookshelf)
- [Reading on an e-reader (OPDS)](#reading-on-an-e-reader-opds)
- [Browsing your books](#browsing-your-books)
- [Finding and downloading books](#finding-and-downloading-books)
- [Automatic downloads](#automatic-downloads)
- [Books you want, from Hardcover](#books-you-want-from-hardcover)
- [Books you want, from a file](#books-you-want-from-a-file)
- [Your MAM bookmarks as a list](#your-mam-bookmarks-as-a-list)
- [Completing series and following authors](#completing-series-and-following-authors)
- [Protecting your account](#protecting-your-account)
- [How finished downloads are organized](#how-finished-downloads-are-organized)
- [Using the web interface](#using-the-web-interface)
- [Background jobs](#background-jobs)
- [Getting notified](#getting-notified)
- [Common setups](#common-setups)
- [Updating Fetchshelf](#updating-fetchshelf)
- [Backups and moving to a new machine](#backups-and-moving-to-a-new-machine)
- [Security and privacy](#security-and-privacy)
- [Troubleshooting](#troubleshooting)
- [Frequently asked questions](#frequently-asked-questions)
- [Getting help](#getting-help)

## What is Fetchshelf?

Fetchshelf is a self-hosted service that connects MAM with the BitTorrent client qBittorrent. It downloads
and organizes anything MAM carries: ebooks, audiobooks, comics and manga, periodicals, musicology and radio.
It runs in the background, has a web interface for looking at what it is doing, and is configured with a
single text file.

It has two halves that you can use together or separately:

- **The auto-downloader** finds torrents on MAM that match rules you write (your bookmarks, a favourite
  author, new uploads in a category, and so on) and adds them to qBittorrent. While doing so it protects your
  account: it keeps your ratio above a limit, leaves some unsatisfied-snatch slots free and holds back a
  number of freeleech wedges. It can also look for the books on your *Want to Read* shelf or your lists on
  [Hardcover](https://hardcover.app).
- **The library organizer** watches qBittorrent for finished torrents and links the files into a tidy
  `Author/Series/Title` folder tree. Next to every title it writes a `metadata.json` file with the
  authors, series, description, ISBN, genres and more, taken from MAM (see
  [`metadata.json`](#metadatajson)), and, if you want, a [`metadata.opf`](#metadataopf) for Calibre. When a better format of a title arrives, it retires the older copy.

If you only want a tidy library, skip the auto-downloader. If you only want automatic downloads, skip the
organizer.

The library is plain folders and files, so you can point whatever you like at it: an ebook or comic
reader, an audiobook or music player, a file manager, a backup tool or your own scripts. Fetchshelf also
has an optional integration with [Audiobookshelf](https://www.audiobookshelf.org) (see
[Connecting to Audiobookshelf](#connecting-to-audiobookshelf)), but nothing else in Fetchshelf depends on
it.

This guide says **book** for any title on MAM, whatever its media type.

Fetchshelf is **not** a torrent client (qBittorrent does the downloading), not a reader or player (the apps
you point at your library do that) and has no user accounts of its own, only an optional password. See
[Security and privacy](#security-and-privacy).

## Before you start

You need:

- **A MAM account in good standing.** Fetchshelf acts on your behalf. You remain responsible for following
  MAM's rules, including ratio, seeding and unsatisfied-snatch requirements. Start with conservative
  settings (see [Protecting your account](#protecting-your-account)).
- **qBittorrent** with its Web UI enabled, reachable from the machine that runs Fetchshelf. MAM only allows
  certain client versions and changes the list over time, so check MAM's current list of approved clients
  before you install or upgrade qBittorrent.
- **Docker**, and optionally Docker Compose.
- **Audiobookshelf**, only if you want Fetchshelf to keep it up to date. Any other app that reads your
  library needs nothing from Fetchshelf.
- **Disk layout that allows hardlinks**, if you want files to appear in the library without using extra
  space. Hardlinks only work when the download folder and the library folder are on the **same
  filesystem** and, in Docker, reach Fetchshelf through the **same mount**. Otherwise Fetchshelf copies
  the files, which takes as much space again (see [Link methods](#link-methods)).

## Installing with Docker

The image is published to the GitHub Container Registry as `ghcr.io/crimsonking60/fetchshelf`, built for
64-bit x86 (`linux/amd64`), 64-bit ARM (`linux/arm64`, for example a Raspberry Pi 4 or 5 or most ARM-based
NAS devices) and 32-bit ARM (`linux/arm/v7`, for example a Raspberry Pi with a 32-bit operating system).
Docker picks the right one for your machine automatically. These tags are available:

| Tag | What it is |
|---|---|
| `latest` | The newest release. The examples in this guide use it. |
| A version, such as `2026.10.2` | One specific release. It never changes, so use it to upgrade only when you choose to. |
| `edge` | The current development build, the head of `main`, for testing only. It can change several times a day and can break your setup. |

**NEVER run the `edge` image against a database or library you consider valuable. You risk losing both.**

Versions are written `YYYY.MM.N`: the year and month of the release, then a number that counts releases
within that month from `1`. Every release and what changed in it is listed in
[RELEASES.md](../RELEASES.md).

1. Create folders on the host for Fetchshelf's configuration and database:

   ```sh
   mkdir -p /srv/fetchshelf/config /srv/fetchshelf/database
   ```

2. Start the container. This example also mounts a shared media folder, which holds the downloads and
   the library (see [Setting up your library](#setting-up-your-library)):

   ```sh
   docker run -d \
     --name fetchshelf \
     --restart unless-stopped \
     -p 3157:3157 \
     -e PUID=1000 \
     -e PGID=1000 \
     -v /srv/fetchshelf/config:/config \
     -v /srv/fetchshelf/database:/database \
     -v /srv/media:/media \
     ghcr.io/crimsonking60/fetchshelf:latest
   ```

3. Check that it is running:

   ```sh
   docker logs fetchshelf
   ```

   Then open `http://<your-host>:3157` in a browser.

   About a minute after starting, `docker ps` shows the container as `(healthy)`. See
   [Health check](#health-check).

What the options mean:

| Option | Meaning |
|---|---|
| `-p 3157:3157` | The web interface listens on port 3157 inside the container. Change the left number to use another port on the host. |
| `/config` volume | Holds `config.toml`. |
| `/database` volume | Holds the database (`data.db`), where Fetchshelf remembers torrents, selections and events. |
| `/media` volume | Not required by Fetchshelf itself. A folder that holds both your downloads and your library, mounted as one, so linking can work. Give qBittorrent and, if you use it, Audiobookshelf the parts they need at the same paths (see [Together with qBittorrent and Audiobookshelf](#together-with-qbittorrent-and-audiobookshelf)). |
| `PUID` / `PGID` | The user and group id that Fetchshelf runs as inside the container. Set them to the owner of your config, data and media folders (run `id` on the host to see yours) so files are created with the right owner. Both default to `1000`. |

The container starts as root only to adjust ownership of `/config` and `/database`, then runs Fetchshelf as the
`PUID`/`PGID` user. If you start the container with a fixed user instead (`--user` or `user:`), `PUID` and
`PGID` are ignored and you must make sure that user can write to `/config` and `/database`.

Other environment variables you can set:

| Variable | Default | Meaning |
|---|---|---|
| `FETCHSHELF_CONFIG_FILE` | `/config/config.toml` | Where the configuration file is. |
| `FETCHSHELF_DATA_FILE` | `/database/data.db` | Where the database is. |
| `FETCHSHELF_LOG` | `information` | Log level: `verbose`, `debug`, `information`, `warning` or `error`. Any other value is ignored, with a warning in the log. |
| `FETCHSHELF_LOG_DIR` | empty | If set, also write log files to this folder: one a day, named like `fetchshelf20261121.log`, and a new one (`fetchshelf20261121_001.log`) whenever a file reaches 100 MB. The newest 31 files are kept and older ones deleted. Logs always go to the container output. |
| `FETCHSHELF_CONF_<setting>` | | Override a configuration setting. See [Configuring Fetchshelf](#configuring-fetchshelf). |

### Health check

The image has a built-in health check. Every 30 seconds Docker asks Fetchshelf whether it is running and can
open its database, and `docker ps` shows the container as `healthy` or `unhealthy`. The check follows
`web_port`, so it keeps working if you change the port. It does not check MAM, qBittorrent or
Audiobookshelf: problems with those show up on the **Jobs** and **Errors** pages instead.

The same check is available at `http://<your-host>:3157/health` for monitoring tools and reverse proxies.
It answers `Healthy` with status 200, or `Unhealthy` with status 503. Docker itself does not restart an
unhealthy container; use the health status for monitoring, or with a tool that acts on it.

## Installing with Docker Compose

Compose keeps all of this in one file. Save this as `docker-compose.yaml`:

```yaml
services:
  fetchshelf:
    image: ghcr.io/crimsonking60/fetchshelf:latest
    container_name: fetchshelf
    restart: unless-stopped
    ports:
      - "3157:3157"
    environment:
      PUID: "1000"
      PGID: "1000"
    volumes:
      - /srv/fetchshelf/config:/config
      - /srv/fetchshelf/database:/database
      - /srv/media:/media
```

Common commands, run in the folder that contains the file:

| Command | What it does |
|---|---|
| `docker compose up -d` | Create and start the container. |
| `docker compose logs -f fetchshelf` | Follow the log. |
| `docker compose exec fetchshelf dotnet /app/Fetchshelf.Web.dll --check-config` | Check `config.toml` without restarting: prints what Fetchshelf would load, or why it would not start. |
| `docker compose restart fetchshelf` | Restart, for example after editing `config.toml`. |
| `docker compose stop` / `docker compose down` | Stop, or stop and remove the container. Your config and data stay in the mounted folders. |

### Together with qBittorrent and Audiobookshelf

If you run all three in one Compose project, keep one media folder on the host, `/srv/media`, with the
downloads in `/srv/media/torrents` and the library in `/srv/media/library`. Each container mounts only what
it needs, but always at the same path inside the container:

| Container | Needs | Mount |
|---|---|---|
| qBittorrent | The downloads. | `/srv/media/torrents:/media/torrents` |
| Audiobookshelf | The library. | `/srv/media/library:/media/library` |
| Fetchshelf | Both, through **one** mount. | `/srv/media:/media` |

Because the paths are the same everywhere, the path that qBittorrent reports for a download is also valid
inside Fetchshelf, so no `path_mapping` is needed, and Audiobookshelf sees each book at the same path as
Fetchshelf, which it needs to match them.

Fetchshelf must mount the shared parent folder, not `torrents` and `library` separately. A hardlink cannot
cross from one mount to another, even when both are on the same disk, so with two separate mounts every
hardlink fails and Fetchshelf copies the files instead, using twice the space.

If you do not use Audiobookshelf, leave out its service. Any other app that reads your library just needs
access to `/srv/media/library`.

Create the folders before the first start, so they belong to your user rather than to root:

```sh
mkdir -p /srv/media/torrents /srv/media/library
```

```yaml
services:
  qbittorrent:
    # Use a version tag from MAM's list of approved clients instead of latest.
    image: lscr.io/linuxserver/qbittorrent:latest
    container_name: qbittorrent
    restart: unless-stopped
    environment:
      PUID: "1000"
      PGID: "1000"
      WEBUI_PORT: "8080"
    ports:
      - "8080:8080"                # keep both numbers equal to WEBUI_PORT
    volumes:
      - /srv/qbittorrent/config:/config
      - /srv/media/torrents:/media/torrents

  audiobookshelf:
    image: ghcr.io/advplyr/audiobookshelf:latest
    container_name: audiobookshelf
    restart: unless-stopped
    ports:
      - "13378:80"
    volumes:
      - /srv/audiobookshelf/config:/config
      - /srv/audiobookshelf/metadata:/metadata
      - /srv/media/library:/media/library

  fetchshelf:
    image: ghcr.io/crimsonking60/fetchshelf:latest
    container_name: fetchshelf
    restart: unless-stopped
    depends_on:
      - qbittorrent
    ports:
      - "3157:3157"
    environment:
      PUID: "1000"
      PGID: "1000"
    volumes:
      - /srv/fetchshelf/config:/config
      - /srv/fetchshelf/database:/database
      - /srv/media:/media
```

With this layout, `config.toml` can address qBittorrent by service name, `url = "http://qbittorrent:8080"`.
For Audiobookshelf, use the address you open it at in a browser, such as `http://192.168.1.10:13378`, so
that the links Fetchshelf shows to Audiobookshelf also work in your browser (see
[Connecting to Audiobookshelf](#connecting-to-audiobookshelf)). The library folders are
`/media/library/audiobooks` and `/media/library/ebooks`, and the Audiobookshelf libraries use the same
folders (see [Connecting to Audiobookshelf](#connecting-to-audiobookshelf)).

After the first `docker compose up -d`, set up qBittorrent before you connect Fetchshelf to it:

1. Find the temporary Web UI password in `docker compose logs qbittorrent`. The user name is `admin`.
   qBittorrent makes a new temporary password on every start until you set your own.
2. Open qBittorrent at `http://<your-host>:8080` and sign in.
3. In **Options → Web UI**, set your own password. Fetchshelf needs a password that does not change.
4. In **Options → Downloads**, set **Default Save Path** to `/media/torrents`. Unless a block or `[[tag]]`
   rule sets a `save_path`, Fetchshelf leaves the folder to qBittorrent, so without this downloads end up in
   `/downloads`, outside `/media`, where Fetchshelf cannot see them. If you turn on **Keep incomplete torrents in**, or give categories their own save
   paths, keep those under `/media/torrents` too: it is the only media folder qBittorrent can write to.

If port 8080 is already taken on your host, change `WEBUI_PORT` and both numbers in the port mapping
together, for example `WEBUI_PORT: "8090"` and `"8090:8090"`, and use `http://qbittorrent:8090` in
`config.toml`. qBittorrent refuses requests that arrive on a different port from its own.

## First start

On the first start, if there is no configuration file, Fetchshelf creates `config.toml` in your config
folder containing only an empty `mam_id`. The web interface starts, but **no background job runs** until
you set `mam_id`. That is intentional: you can look around before anything happens on your account.

1. Open `http://<your-host>:3157`.
2. The top bar has the sections **Library**, **Search MAM**, **Manage** and **Insight**, and the theme menu (◐).
   See [Using the web interface](#using-the-web-interface). The menu and the home page can be changed with
   [`menu` and `home_page`](configuration.md#the-menu).
3. Open **Config** to see the settings Fetchshelf loaded. It is read-only, and secrets are hidden.
4. Edit `config.toml` in the config folder you mounted, check it with `--check-config` (see
   [Configuring Fetchshelf](#configuring-fetchshelf)), then restart the container.

When it is working, the **Jobs** page lists your jobs with their last run time and result, and the
container log shows each job starting and finishing.

## Configuring Fetchshelf

All settings live in one TOML file, `config.toml`, in the folder mounted at `/config`.

- **Where to start.** Pick the closest of the [numbered examples](config-examples/README.md), copy it to
  `config.toml` and replace the `replace-with-...` placeholders. Example 1 is the smallest, example 5
  shows every option.
- **Reference.** Every setting is described in the [configuration reference](configuration.md).
- **Mistakes are caught at startup.** Fetchshelf refuses to start with a setting it does not know, a missing
  required value, a number out of range (such as `min_ratio = 0` or a negative interval), or an unrecognized
  name or value in any filter (for example a misspelled language, category or size). The error message names
  the setting and the section it is in. Check `docker logs fetchshelf`.
- **Check before restarting.** After editing `config.toml`, run
  `docker exec fetchshelf dotnet /app/Fetchshelf.Web.dll --check-config`. It loads the file the way a restart
  would, and prints either the libraries and jobs it found or the error that would stop Fetchshelf, without
  touching the running instance. See [Checking a configuration](configuration.md#checking-a-configuration).
- **Changes need a restart.** Fetchshelf reads the file when it starts. After editing it, restart the
  container. Restarting is safe at any time: queued selections, known torrents, events and errors are kept
  in the database and picked up again after the restart. A job that the restart cuts off does its work on
  its next run, and a download that already reached qBittorrent is recognised there rather than added
  twice. The **Jobs** page keeps each job's last run and history, and a cut-off run shows as *Interrupted*.
  See [when a job first runs after a restart](#when-a-job-first-runs-after-a-restart).
- **Environment overrides.** Any simple top-level setting can be set through an environment variable named
  `FETCHSHELF_CONF_<setting>` with the setting name in lower case, for example
  `FETCHSHELF_CONF_mam_id`. Environment variables win over the file. This is one way to keep a secret such
  as `mam_id` out of a file you share; `mam_id_file` is another (see
  [Keeping the session id in a separate file](#keeping-the-session-id-in-a-separate-file)). Sections such
  as `[[qbittorrent]]` cannot be overridden this way.
- **Intervals** are in minutes. `0` means "never on a schedule, only when I press **Run now**".

## Connecting to MAM

Fetchshelf logs in to MAM with a session id, the value of a session cookie that you create yourself.

1. Sign in to MAM and open your security preferences.
2. Create a new session. MAM ties a session to an address, so choose how it is locked to match where
   Fetchshelf runs. If your home IP address changes, pick the option that tolerates that.
3. Copy the session id and put it in `config.toml`:

   ```toml
   mam_id = "your-session-id"
   ```

4. Optionally, check that MAM accepts the session id. On the machine that runs Fetchshelf, run:

   ```sh
   curl -b "mam_id=your-session-id" https://www.myanonamouse.net/json/checkCookie.php
   ```

   If the answer contains `"Success":true`, the session id works;
   anything else means MAM did not accept it. Because a session is locked to an address, run the command
   where Fetchshelf's traffic comes from: if Fetchshelf goes through a VPN, so must the command.

5. Restart the container. The jobs now start.

For more about sessions and how MAM locks them, see MAM's own documentation.

### Keeping the session id in a separate file

Instead of `mam_id`, you can set `mam_id_file` to the full path of a file that holds only the session id.
That keeps it out of `config.toml`, so you can share the config file without it. Set one or the other:
setting both stops Fetchshelf from starting. A trailing newline in the file is fine.

With Docker Compose, a secret is a convenient way to provide the file. Save the session id in
`/srv/fetchshelf/secrets/mam_id` on the host, make it readable by the `PUID` user, and add:

```yaml
services:
  fetchshelf:
    # ...as before...
    secrets:
      - mam_id

secrets:
  mam_id:
    file: /srv/fetchshelf/secrets/mam_id
```

Compose makes the secret available inside the container as `/run/secrets/mam_id`, so `config.toml` has:

```toml
mam_id_file = "/run/secrets/mam_id"
```

With `docker run`, mount the file yourself: `-v /srv/fetchshelf/secrets/mam_id:/run/secrets/mam_id:ro`.
Fetchshelf reads the file when it starts, so after changing it, restart the container. To check the session
id in the file, without typing it into your shell history:

```sh
curl -b "mam_id=$(cat /srv/fetchshelf/secrets/mam_id)" https://www.myanonamouse.net/json/checkCookie.php
```

Things to know:

- **Treat `mam_id` like a password.** Anyone who has it can act as you on MAM.
- **Fetchshelf always uses the `mam_id` from your configuration.** It does not store or switch to a newer
  session id, so the one you set is the one it sends until you change it and restart.
- **Rate limits.** If MAM answers "too many requests", the job fails with an error and tries again at its
  next interval.
- **Blocked account.** If MAM temporarily blocks the account, any running download aborts. Wait, then
  check the account on MAM before running jobs again.
- **Expired or invalid session.** When MAM refuses a request (HTTP 403), usually because the session has
  expired or is locked to a different address, Fetchshelf pauses all its MAM requests for 30 minutes, and
  the job's error says until when. Check the session id with the `curl` command above. If MAM does not
  accept it, create a new session, update `mam_id` (or the file `mam_id_file` points to) and restart:
  restarting also ends the pause.

## Connecting to qBittorrent

1. In qBittorrent, enable the Web UI (**Options → Web UI**) and note the address, user name and password.
2. Add the connection to `config.toml`:

   ```toml
   [[qbittorrent]]
   url = "http://qbittorrent:8080"
   username = "admin"
   password = "your-password"
   ```

3. Restart Fetchshelf and look at the log or the **Torrents** page. The **Check qBittorrent** button on
   the Torrents page asks qBittorrent about every torrent Fetchshelf knows and shows how many were found.

New downloads go to the **first** `[[qbittorrent]]` entry, unless a `client` setting or the Search page
chooses another (see [How the pieces fit together](configuration.md#how-the-pieces-fit-together)), and linking checks
every entry. If you also
run another qBittorrent, for example on a second machine, add it as another entry: the torrents you add
there yourself are then linked into your library too. Fetchshelf must be able to reach that client's
download folder, directly or through that entry's own `path_mapping`.

### Paths: `path_mapping`

qBittorrent reports where it saved a download as a path **on its own machine or container**. Fetchshelf
needs the same location as **it** sees it. If both see the same path (for example both mount `/media`),
you need nothing. If they differ, map one to the other:

```toml
[qbittorrent.path_mapping]
"/downloads" = "/media/torrents"
```

This reads: where qBittorrent says `/downloads`, Fetchshelf should use `/media/torrents`. The longest
matching prefix wins.

A block or [`[[tag]]` rule](configuration.md#tag) can set a `save_path`, and qBittorrent then saves the
download there. Without one, Fetchshelf does not tell qBittorrent where to save a download, so the **Default
Save Path** in qBittorrent's **Options → Downloads** decides it. Make sure each of these folders is one
Fetchshelf can reach, directly or through `path_mapping`. A wrong or missing mapping is the most common cause of linking errors (see
[Troubleshooting](#troubleshooting)).

### Categories and tags

Fetchshelf puts a **category** and **tags** on each torrent it adds, based on your `[[tag]]` rules (see
[Setting up your library](#setting-up-your-library)). It creates a category in qBittorrent if it does not
exist yet.

### `on_cleaned`

When a better format of a book is linked, the older copy is retired. `on_cleaned` says what to do to the
old torrent in qBittorrent, such as moving it to a category or adding a tag, so you can find it and decide
what to do with it:

```toml
[qbittorrent.on_cleaned]
tags = ["superseded"]
```

Fetchshelf never deletes the downloaded data itself in this step. It removes only the library files it
linked.

### `on_unlinked`

The same for a book you take out of the library yourself with **Unlink** (see
[Unlinking a book you don't want](#unlinking-a-book-you-dont-want)), for example to move it to a category
no library uses:

```toml
[qbittorrent.on_unlinked]
category = "unlinked"
```

## Setting up your library

A `[[library]]` tells Fetchshelf where finished books go. For each finished torrent the **first** library,
in file order, that accepts it is used. A library accepts a torrent in one of two ways, and you must choose
exactly one:

- by **category**: the torrent has that qBittorrent category; or
- by **download folder**: the torrent was saved under that folder.

```toml
[[library]]
name = "Audiobooks"
category = "audiobooks"
library_dir = "/media/library/audiobooks"

[[library]]
name = "Ebooks"
category = "ebooks"
library_dir = "/media/library/ebooks"
```

Categories come from `[[tag]]` rules, which also apply to downloads you start from the Search page. A
torrent you add in qBittorrent yourself gets them only when you apply a rule on the **Config** page:

```toml
[[tag]]
categories = { audio = false, ebook = true }
category = "ebooks"

[[tag]]
categories = { audio = true, ebook = false }
category = "audiobooks"
```

The first matching rule that sets a category decides the category. Tags from every matching rule are
added. An `[[autograb]]` or a `[[hardcover_list]]` can also force a category with its own `category`
setting.

Libraries are not limited to audiobooks and ebooks: add one for anything you want kept apart. For
example, to give comics and manga their own folder, put this rule **before** the ebooks rule, so it
claims them first:

```toml
[[tag]]
media_type = ["ComicBook", "Manga"]
category = "comics"

[[library]]
name = "Comics"
category = "comics"
library_dir = "/media/library/comics"
```

Rules leave out Musicology and Radio unless you include them, so a rule for those needs both the media
type and the category switch, for example `media_type = ["Radio"]` with `categories = { radio = true }`
(see the [shared torrent filter](configuration.md#the-shared-torrent-filter)).

You can narrow a library with `allow_tags` (the torrent needs at least one) and `deny_tags` (the torrent
is rejected if it has any), and give it its own `audio_types` / `ebook_types` / `comic_types` to control which files are
linked into it. Those lists also decide what is downloaded for it: a torrent with no format the library it would be
linked into lists, such as a PDF of a novel for a library with `ebook_types = ["epub", "mobi"]`, isn't selected, and a
list looks for another upload of the book instead.

### Sorting books by genre

MAM classifies every torrent twice: by a **main category**, fiction or nonfiction, and by **genres**, such as
*Historical*, *Romance* or *Military/War*. The two are separate: a *Historical* book can be a novel or a history. With
`genres = true` at the top of the configuration, a library can take only books of certain genres, of fiction or of
nonfiction, so books arriving in one qBittorrent category are split between libraries:

```toml
genres = true

[[library]]
name = "History"
category = "ebooks"
library_dir = "/media/library/history"
fiction = "nonfiction"
allow_genres = ["Historical", "Military/War"]

[[library]]
name = "Ebooks"
category = "ebooks"
library_dir = "/media/library/ebooks"
```

A nonfiction *Historical* book goes to History; every other ebook goes to Ebooks, the first library in the file that
takes it. `deny_genres` keeps books with a genre out, and names are MAM's, as on its search form; see
[libraries by genre](configuration.md#libraries-by-genre) for every rule and [the list of genres](configuration.md#genres).

- **Keep a library without genre conditions last.** A book none of the genre libraries takes goes there. Without one,
  the book isn't linked: the **Errors** page says *No library takes its genres* and names its main category and
  genres, and once the configuration changes so that a library takes it, the next Link run links it.
- **Changing the split later** doesn't move anything by itself. Books whose genres now pick another library show as
  *Different library* on the **Torrents** page (see [When the folder no longer matches](#when-the-folder-no-longer-matches));
  tick them and choose **Relink selected** to move them.
- **Books without genres**, such as ones entered by hand, are taken only by a library without `allow_genres` or
  `fiction`. A book's main category and genres can be set by hand on its **Edit** page, as can a misclassified one's.
- **Genre names in files.** With `genres = true`, `metadata.json`, `metadata.opf`, Audiobookshelf and the OPDS catalog
  get MAM's genre names, such as *Politics/Sociology* rather than *Politics*, and *Fiction* or *Nonfiction* as one more
  genre. Files already written keep the old names until they are written again: tick the books on the **Torrents**
  page and choose **Relink selected**, or a book's own **Refresh and relink**. Audiobookshelf gets the new names
  then too. With `genres = false` they stay as they were.

### Link methods

`method` controls how a file gets from the download folder to the library:

| Method | Behaviour | When to use it |
|---|---|---|
| `hardlink` | A second name for the same file. No extra space. Needs the same filesystem; fails otherwise. | Downloads and library share a filesystem, and you would rather see an error than use space on a copy. |
| `hardlink_or_copy` (default) | Hardlink, falling back to a copy when a hardlink isn't possible, such as on another disk. | Most setups: no extra space where hardlinks work, a copy where they don't. |
| `hardlink_or_symlink` | Hardlink, falling back to a symbolic link when a hardlink isn't possible. | As above, but you prefer links to copies. |
| `copy` | A full copy. | The library is on a different disk. Uses extra space. |
| `symlink` | A symbolic link to the download. | Rarely. Some programs cannot follow links. |
| `no_link` | Records metadata only; no files are placed. | You only want tracking. |

Seeding keeps working with hardlinks and symlinks, because the original files stay where qBittorrent put
them.

The fallback is only for a hardlink that can't be made there. A full disk, a permission problem or a read-only
library folder is reported as itself on the **Errors** page, with its name (such as `ENOSPC` or `EACCES`), rather
than turning into a copy that fails too.

To use the same method for all your libraries, set it once at the top of the file instead of in each
`[[library]]`. A library's own `method` still wins:

```toml
link_method = "hardlink"
```

### Folder names

Books go into `Author/Series/Series #1 - Title {Narrator}` folders by default. Two settings per library
change that; see [folder naming](configuration.md#folder-naming) for the details.

- `folder_names = "portable"` keeps out the characters Windows refuses, such as `:` and `?`
  (`Dune: Part One` becomes `Dune - Part One`). Choose it when the library is on an SMB share or a NAS
  that Windows machines use, on an exFAT or NTFS disk, or synced to Windows or Android by a sync tool. On
  a library only Linux programs read, the default `posix` is fine.
- `folder_template` sets the layout. A comics library, for example, is easier to browse by series than
  by author:

  ```toml
  [[library]]
  name = "Comics"
  category = "comics"
  library_dir = "/media/library/comics"
  folder_names = "portable"
  folder_template = "{series}/[{series_number} - ]{title} ({year})"
  ```

Folder names longer than the file system allows (255 bytes) are shortened, keeping the series number,
edition and narrator.

Changing either setting on a library that has books in it flags the books it affects as *Different
folder*. Tick them on the **Torrents** page and use **Relink selected** to move them.

### Comics and manga for Komga

Every layout above gives each book its own folder, which suits Audiobookshelf. Komga reads a library the other way
round: every folder that holds files is a series, and each file in it is a book. `layout = "series"` links a library
that way, one folder per series and one renamed file per book:

```toml
[[library]]
name = "Comics"
category = "comics"
library_dir = "/media/library/comics"
layout = "series"
folder_names = "portable"
```

```
comics/Saga/Saga #001 - Saga, Volume 1.cbz
comics/Saga/Saga #002 - Saga, Volume 2.cbz
comics/Saga/series.json
comics/_oneshots/Some Standalone Graphic Novel.cbz
```

To read it in Komga:

1. Make the library folder visible to the Komga container, read-only is enough, and add a Komga library with that
   folder as its root.
2. In the library's options, set **One-Shots directory** to `_oneshots` (or the library's `oneshots_dir`), so books
   without a series show as standalone books rather than one series of them.
3. Leave *Import Mylar series.json* on: Komga then takes each series' title from the `series.json` Fetchshelf writes,
   which keeps characters such as `:` that the folder name can't hold.

Komga's main source of book details is a `ComicInfo.xml` inside the archive. Fetchshelf writes none: with hardlinks,
the archive in the library is the file qBittorrent seeds, and changing it would break the seed. Komga orders the
books by their file names, which is why the numbers are padded (`#001`, `#002`, ... `#010`).

A series library links only comics, manga and other ebooks, and leaves the Audiobookshelf job out. See
[series layout](configuration.md#series-layout) for the details.

## Connecting to Audiobookshelf

Skip this section if you do not use Audiobookshelf. It is the one app Fetchshelf talks to directly, but
the library and its `metadata.json` files are the same with or without it.

Even without this section, Audiobookshelf reads the `metadata.json` file that Fetchshelf writes next to
every book. With it, Fetchshelf also:

- finds each linked book in Audiobookshelf and stores the link, shown on the torrent's page;
- pushes updated metadata to Audiobookshelf after linking or a refresh;
- deletes the old Audiobookshelf item when a book is replaced by a better format in another folder, or
  when you **Unlink** it;
- keeps the shelves marked **Show in Audiobookshelf** as collections there (see
  [Shelves in Audiobookshelf](#shelves-in-audiobookshelf)).

1. In Audiobookshelf, open **Settings → API Keys** and create a key for a user that can see your libraries.
2. Add the section:

   ```toml
   [audiobookshelf]
   url = "http://192.168.1.10:13378"
   token = "your-api-key"
   interval = 10
   ```

   Set `url` to an address that works from the Fetchshelf container, not `localhost`. Fetchshelf uses it to
   talk to Audiobookshelf, and for the **Open in Audiobookshelf** links on the torrent and book pages. A
   Compose service name such as `http://audiobookshelf:80` works for talking to it, but a browser outside
   Docker usually can't resolve that name; then add `browser_url`, the address you open Audiobookshelf at in a
   browser, and the links use that instead:

   ```toml
   [audiobookshelf]
   url = "http://audiobookshelf:80"
   browser_url = "http://192.168.1.10:13378"
   token = "your-api-key"
   ```

3. Make Audiobookshelf see your library at the **same path** as Fetchshelf, or tell Fetchshelf how the paths
   differ. Fetchshelf finds a book in Audiobookshelf only if one of the Audiobookshelf library's folders
   contains the path where Fetchshelf linked the book. If Fetchshelf's `library_dir` is
   `/media/library/audiobooks`, the simplest is to mount the same folder at `/media/library/audiobooks` in
   the Audiobookshelf container and add that folder to the Audiobookshelf library. To give Audiobookshelf
   only the library, at a path of its own such as `/audiobooks`, add a `path_mapping` from Audiobookshelf's
   path to Fetchshelf's, the same way round as qBittorrent's (see
   [`[audiobookshelf]`](configuration.md#audiobookshelf)):

   ```toml
   [audiobookshelf.path_mapping]
   "/audiobooks" = "/media/library/audiobooks"   # Audiobookshelf's path = Fetchshelf's path
   ```

   If the paths differ and no mapping translates them, no book is ever matched.

`interval` is how many minutes pass between matching runs. Remove the whole section to switch the
integration off.

### Turn off *Store metadata with item*

In Audiobookshelf, open **Settings** and turn off **Store metadata with item**. This is recommended with or
without the `[audiobookshelf]` section, to prevent a race between the two apps over each book's
`metadata.json`:

- With the setting on, Audiobookshelf writes its own `metadata.json` into the book's folder, in place of the one
  Fetchshelf wrote, and reads it back first on every later scan, so it outranks the audio files and their tags.
- Audiobookshelf scans a folder a few seconds after its files stop changing. A **Relink** removes a book's files
  and then places them again, so a scan can land halfway through. The `metadata.json` written from that scan
  describes the half-placed book (missing files, chapters in the wrong order), and later scans keep reading it
  even after the relink has finished.

With the setting off, Audiobookshelf keeps its own metadata in its `/metadata` folder, and the `metadata.json` in
the book's folder stays the one Fetchshelf writes. A book that already has a stale one comes right after a
**Relink** in Fetchshelf followed by a scan in Audiobookshelf.

## Reading on an e-reader (OPDS)

Fetchshelf can serve your ebook libraries as an OPDS catalog, the format e-readers and reading apps use to
browse a library and download books: KOReader, Moon+ Reader, Thorium, Panels, KyBook and many others.

1. **Turn it on** by adding an `[opds]` section to `config.toml`, empty to serve the ebooks in every
   library, or with the libraries to serve (see [`[opds]`](configuration.md#opds)):

   ```toml
   [opds]
   libraries = ["Ebooks"]
   ```

2. **Restart Fetchshelf.** The **Config** page shows the catalog address, for example
   `http://192.168.1.20:3157/opds`.
3. **Add it to your reader.** In KOReader: **Search → OPDS catalog → +**, with the catalog address as the
   URL. In other apps, look for "Add catalog", "OPDS" or "Library server". Leave the username and password
   empty, unless you set a login (see below).

The catalog offers:

- **Recently added,** **Authors** (each author's books by series and number) and **Series** (in series
  order), and **Libraries** when more than one is served. Each library has its own **Recently added**,
  **Authors** and **Series**, for browsing just your comics, say. Long lists come 50 to a page. **Series**
  leaves out the series you have only one book of; its first entry, *Every series, with those of one book*,
  lists them all.
- **Lists**, when a [`[[hardcover_list]]`](#books-you-want-from-hardcover), `[[file_list]]` or `[[bookmarks_list]]` has an ebook in the
  catalog: each list's ebooks in the library, in the list's order. A list of only audiobooks isn't shown.
- **Shelves**, when a [shelf](#shelves) has an ebook in the catalog: each shelf's ebooks, in the shelf's order, a
  [magic shelf](#magic-shelves)'s those its rules match. A shelf of only audiobooks isn't shown.
- **Search** by title, author or series, the same way as on the **Torrents** page. It always searches every
  served library.
- **Each book** with its title, authors, language and genres from MAM. Its series and number are shown at
  the start of its description, since OPDS has no series field.
- **Downloads** of the ebook file Fetchshelf linked for the book, named like `Title - Author.epub`. A book
  split into several files offers each part.
- **Comics as CBZ.** Many comic readers can't open CBR, the RAR form most comics come in, so a CBR is always offered
  as a CBZ. Fetchshelf turns it from RAR into a zip while it downloads, with the pages as they are, so nothing is
  written to disk and the library and seeding are left alone. The download has its size, so the reader shows its
  progress, but an interrupted one starts over. A CBR that is really a zip, as some are, is sent as it is under the
  CBZ name, and so is a CBZ; a CBZ that is really RAR is turned into a zip too. An encrypted, damaged or multi-volume
  RAR can't be turned into a zip and is sent as the CBR it is; the log says why.
- **Covers:** the image in the book's own folder, such as the `cover.jpg` that
  [`covers`](configuration.md#top-level-settings) writes, else the cover inside an EPUB file (or, when the EPUB names
  none, the one picture its cover page or first page shows on its own), the cover a MOBI, AZW or AZW3 file names, the first page of a CBZ or CBR comic, or the picture filling a PDF's first page, put together
  when a scan cut it into strips or into pictures of different sizes that fill the page, and turned into a JPEG when
  it is JPEG 2000. A PDF whose cover is drawn as text and shapes, made of pictures apart or layered over each other,
  or scanned in black and white (JBIG2 or fax pictures), a MOBI, AZW or AZW3 that names no cover, and other formats,
  have one only from their folder. Some scans keep a cover's text in a separate black-and-white layer, and their cover shows without it. In a series-layout library a series' books
  share a folder, so only covers inside the files are used. Covers are kept in a `covers` folder next to the
  database, so each book is only opened once; one added to or removed from a folder is noticed. Once a week the
  Clean job removes the cached covers of books no longer in the library.

What it serves: every linked book in a served library whose MAM media type is Ebook, Manga, Comic Book or
Periodical Ebook. Audiobooks are never served, nor is the PDF that comes with some audiobooks. A newly linked
book appears within a minute.

Without a login, anyone who can reach the catalog can browse and download your books. To ask for one, set a
username and password in `[opds]`, and give your reader the same two:

```toml
[opds]
username = "reader"
password_file = "/run/secrets/opds_password"   # or password = "..."
```

Only the catalog asks for the login; the rest of Fetchshelf doesn't. The reader sends it with every request as
HTTP Basic, which anyone listening on the network can read, so to read away from home, reach the catalog over
HTTPS through a reverse proxy, and keep the rest of Fetchshelf behind that proxy's own login or off the internet.
See [Security and privacy](#security-and-privacy).

## Browsing your books

The **Books** page, first in the **Library** menu, shows every book Fetchshelf has linked, audiobooks included, as
a grid of covers with title, authors and series, or as a [list](#the-gallery-and-the-list) to sort by column. It is for finding a book and opening it where it is best read or
heard; it doesn't play or show books itself. The **Torrents** page is for managing the same books, and the
**Series** page for completing series.

![The Books page, showing recently added books as a grid of covers with their titles, authors and series](images/books-recently-added.png)

Along the top:

- **All books**, the default, shows every book.
- **Authors**, **Narrators** (when a book has one), **Series**, **Lists** (when a list is configured) and **Libraries**
  list names, each with its number of books and leading to them: an author's or a narrator's books by series and number,
  a series' books in order (with a link to the series on the **Series** page and its missing books), a list's books in
  the list's order.
- **Authors** and **Narrators** are sorted **A-Z** or by **Most books**.
- **Series** hides the series you have only one book of, a later book of a series or a book of a collection, and
  says how many it hides, with **Show them**. Sort it **A-Z** or by **Most books**. A series of one book is still
  found by filtering the list, and from its book.
- **Lists** has each `[[hardcover_list]]`, `[[file_list]]` and `[[bookmarks_list]]` with a book in the library, with
  how many of its books are (*2 of 12 books in the library*; a book with both an audiobook and an ebook counts once),
  sorted **A-Z**, **Newest** (the list Fetchshelf first read most recently on top) or by **Most books** in the
  library. A list's own page has the rest. A list's book is the one Fetchshelf found for it: its torrent, the copy in
  the library it was a duplicate of, or the better copy that replaced it; else, for a format the list found in the
  library or selected, a book in that format with the same title and one of its authors. Books no longer on the list
  are left out; books no longer searched for (**Stop searching**) stay.
- **Libraries**, when more than one `[[library]]` has books, lists them A-Z, each leading to its books, newest first.
- **Shelves** lists the [shelves](#shelves), each with how many of its books are in the library now, and has **New
  shelf** and **New magic shelf**.

Below them, where books are shown, a line of choices that apply as soon as one is chosen:

- **Sort**: the view's own order first, the default (**Recent**, newest first, for all books; **Series order** for an
  author, a narrator or a series; **List order** for a list), then **Recent**, **Title**, and **Published, oldest
  first** and **Published, newest first**, by the year each book was [first published](#first-published-years).
  Books without a year come last, the newest added first among them.
- **Fiction**, with [`genres = true`](#sorting-books-by-genre): only fiction, nonfiction or neither.
- **Media type**: Audiobook, Ebook, Comic book (MAM's Comic Book / Graphic Novel), Manga, Periodical (ebook) and so on. A
  book is of its torrent's media type, so an audiobook with a companion PDF is an audiobook.
- **Language**, A-Z by name, only when the books shown are in more than one language (or one is chosen).
- **Genre**, with `genres = true`: only the books of one of MAM's genres, or of none.
- **Read or not**, with [`read_status = true`](#marking-books-as-read): only the books marked as read, or only the
  others.

**Fiction**, **Media type**, **Language** and **Genre** each offer only what the books shown have, given the other choices and the filter box below, so no choice
finds nothing; the one in use stays offered. **Clear filters**, beside them while one is in use, removes them and keeps
the filter text, the sort and the author, series, list or shelf shown.

The box below filters as soon as typing pauses. Where books are shown it keeps those with every word typed in their
title or authors, so *tolkien hobbit* finds The Hobbit; on **Authors**, **Narrators**, **Series**, **Lists** and
**Libraries** it filters the names instead (a filtered **Series** list includes the series of one book). Case, accents
and punctuation are ignored, so *jrr tolkien* doesn't find J.R.R. Tolkien but *j r r tolkien* and *tolkien* do. A view
chosen along the top starts afresh, without the choices and the filter.

Each book:

- **Authors** and the series on a card lead to their books. A card's authors stop at three; for a book with more, **... more** opens the book, like its cover, with all
  of them.
- **Covers** come from the book's folder or its file, as in the OPDS catalog, and for audiobooks also from the
  cover inside an m4b, m4a or mp3 file. A book without one shows its title's first letter.
- **A book** opens over the page with its details, its files and sizes, and links: **Open in Audiobookshelf** when
  Fetchshelf has matched it there (see [Connecting to Audiobookshelf](#connecting-to-audiobookshelf)), and **Torrent
  details**, its page under **Torrents**, which has **Open in Books** to come back, **Open on MAM**, then **Open on Hardcover** when a book lookup found it at Hardcover (see
  the lookup on the torrent's page). A book on one of the [lists](#lists) has a **Lists** row naming them, each a
  link to the list's books here, under **Lists**, and with [`genres = true`](#sorting-books-by-genre) each genre leads
  to its books. On a phone the cover shows above the details, with each name above its value.
- **Upload cover**, in a book's details, saves an image as the book's cover in its folder: see [Covers](#covers).
- **Follow**, in a book's details with a [`[follow]`](configuration.md#follow) section, follows its series or an author,
  as on a torrent's page: see [Completing series and following authors](#completing-series-and-following-authors). One already followed shows
  as a link to its page on the **Following** page.
- **I have read this**, in a book's details with [`read_status = true`](#marking-books-as-read), marks it as read.

**Downloads.** A book's files, audiobooks included, can be downloaded from it. Like the page, the downloads ask for
the pages' password when [`password_hash`](configuration.md#logging-in-to-the-web-pages) is set, and for nothing
otherwise; to keep them from anyone who can reach Fetchshelf, set it. A downloaded file is named like `Title - Author.m4b`, with the part number when
a book has several.

- **A CBR comic** can also be downloaded as a CBZ, with **Download as CBZ** beside it, for comic readers that can't
  open RAR. It is turned into a zip while it downloads, as the [OPDS catalog](#reading-on-an-e-reader-opds) does.
- **An audiobook in several files** can also be downloaded as one zip, `Title - Author.zip`, with the files as
  Fetchshelf placed them, `Disc N` folders included. The zip is built while it downloads, so the browser can't show
  how long is left, and an interrupted download has to start over; for a large book over a slow connection,
  download the files one by one instead.
- **An audiobook** has a **Listen** player: the browser's own, with a **Speed** choice (0.75× to 2×, remembered by
  the browser for every book). A book in several files plays them one after the other, in the order listed; each
  file has a **Play** button that starts there, **Previous** and **Next** move between them, and the line under the
  player says which file is playing. On a phone the book shows on the lock screen, with its buttons to skip back 15
  seconds, forward 30 seconds, or to the next or previous file. The player remembers no position and shows no
  chapters inside a file, and leaving the page, or closing the book's dialog on the **Books** page, stops it; for
  long listening use Audiobookshelf, or download the files.
- **An audiobook's quality** shows under **Files**, read from the files' own headers once the book is shown: the
  codec, the bitrate (a range, with the average, when the files differ, and *CBR* or *VBR* for MP3), the sample rate,
  mono or stereo, and the length. A book in several files shows each file's on its line as well. MP3, M4B and M4A
  (AAC, ALAC), FLAC, Opus and Vorbis are read; a file that can't be read, such as a damaged one, is left out and
  counted.
- **An epub or a comic** (CBZ or CBR) has **Read** beside its download, which opens it on a page of its own a chapter
  or a page at a time, under a check of the file: see
  [Reading and checking an epub or a comic](#reading-and-checking-an-epub-or-a-comic).

### Reading and checking an epub or a comic

**Read**, beside an epub in a book's details, opens a page that shows the book one chapter at a time, to see whether a
file is good without downloading it: whether it opens, whether the text and pictures are there, and whether it is
DRM-locked. It is meant for spot checks, not for reading a book through: there are no pages, no saved position and no
bookmarks. Audiobookshelf and [OPDS readers](#reading-on-an-e-reader-opds) cover those. A comic (CBZ or CBR) has
**Read** too, which shows it a page at a time (see [The comic reader](#the-comic-reader)). Other formats have no
**Read**: a PDF opens in the browser through its download link already.

- **Moving around.** The **Chapter** dropdown lists the book's reading order, named by its table of contents (or by
  file name where it names none). **Previous**, **Next** and the left and right arrow keys move a chapter at a time.
  The chapter is in the page's address, so a chapter can be linked to and reloaded.
- **How it shows.** The chapter is shown by the browser as the book's own stylesheet lays it out, on a white page,
  also with a dark theme, as most books assume one.
- **Safe to open.** Scripts in a book never run, whether the chapter is shown on the page or its address is opened
  directly, and nothing a book names on the internet, such as a remote image or font, is loaded. A link in the book
  can't take over the page. The check lists any of these the book has.

**The check**, above the chapter, reads the whole file each time the page is shown, and nothing is stored. It opens by
itself when it finds an **Error** (the book won't read properly) or a **Warning** (it may not, or something is
unusual), and stays closed when it has only **Notes** (worth knowing). It looks at three areas:

- **Structure**: whether the file is a zip and an epub at all (its `mimetype`, `META-INF/container.xml` and package
  document), files the package lists that are missing, chapters that aren't well-formed XHTML, DRM (Adobe ADEPT,
  Readium LCP, Apple FairPlay, or content encrypted in `META-INF/encryption.xml`; obfuscated fonts alone are a note),
  the table of contents and where it points, files the package doesn't list, the EPUB version, fixed layout, and the
  sizes.
- **Metadata**: a missing or placeholder title or author ("Unknown", "Untitled", a file name), a title, authors or
  language unlike the book's on the **Books** page (case, punctuation, a leading "The", a subtitle and "Last, First"
  order don't count), a missing identifier, an ISBN that fails its checksum, and a missing or broken cover. The
  publisher, date, series and description length show as they are.
- **Content**: what a book doesn't need: scripts (script elements, event attributes, `javascript:` links, `.js` files,
  items marked scripted), remote images, stylesheets and fonts (links to websites in the text are normal and not
  listed), frames, objects, forms and page refreshes, programs and archives inside the epub, unsafe file names in the
  zip, and files very large or compressed as a zip bomb is. Each finding names the files. XHTML, SVG and CSS files are
  read up to 10 MB each and 200 MB in all; the check says so when it stopped there.

The check only reports: Fetchshelf never changes a book's file.

#### The comic reader

**Read**, beside a CBZ or CBR file, shows the comic one page at a time, with the same kind of check above it. A comic
is read by what the file is, not by its extension: a `.cbr` that is really a zip opens as well.

- **Moving around.** The **Page** dropdown lists the pages with their file names, in natural order (`page2` before
  `page10`, case ignored, each folder's pages together). **Previous**, **Next**, the left and right arrow keys, and a
  click on the left or right half of the page move a page at a time. The page is in the address (`?p=12`), so it can
  be linked to and reloaded. The next page is loaded ahead.
- **Fit** shows the page to the window's width, to its height, or at its own size; the browser remembers the choice.
- **Right to left.** When the comic's `ComicInfo.xml` says it reads right to left (`<Manga>YesAndRightToLeft</Manga>`),
  the left side, the left arrow key and the button on the left go forward, and a line under the controls says so.
- **Safe to open.** Only the pages' images are shown, and a page is shown only when its first bytes are a JPEG, PNG,
  GIF, WebP or AVIF image, so nothing in a comic can run in the browser. A page over 50 MB isn't shown.

Its check looks at four areas:

- **Structure**: whether the file is a zip or a RAR archive at all, an encrypted comic, one part of a multi-volume RAR
  set, no images, pages that can't be read, a file named as the other kind (a `.cbr` that is a zip, which readers that
  go by the extension may refuse), a solid RAR archive (pages further in take longer to show), pages in more than one
  folder, and the sizes.
- **Pages**: each page's first bytes are read (up to 2,000 pages or 2 GB) for its type and size: a page that isn't the
  image its name says, and these notes: gaps in the numbering when every page name ends in a number (a spread named
  like `004-005` counts for both; a scan with the ads left out has gaps too), names that readers sorting plainly would
  put out of order (`1, 10, 2`), double-page spreads, pages much smaller than the rest such as stray thumbnails or a
  scanner's credits, and very large pages, slow on an e-reader.
- **Metadata**: a missing `ComicInfo.xml` (a note), one that isn't well-formed, a page count unlike the pages found, and
  a title or series, writer or number unlike the book's. The series and number, title, writer, volume, year,
  publisher and manga show as they are.
- **Content**: programs and archives inside the comic, unsafe file names, files very large or compressed as a zip
  bomb is, and other files besides the pages and `ComicInfo.xml`, such as text files, `Thumbs.db` and `__MACOSX`.

### The gallery and the list

The two icons at the end of the filter box's line switch how the books are shown: the **gallery** of covers, the
default, or the **list**, a table with a row per book. The browser remembers the choice, so the page opens in it next
time, and each keeps its own page size (the list shows 100 a page until another size is chosen). The list's columns
are a small cover, **Title** (opening the book as a cover does), **Authors** (with *Narrators:* under them when a
book has any) and **Series** (each name leading to its books), **Published** (the year it was
[first published](#first-published-years)), **Pages** (as the [book lookup](#first-published-years) found them),
**Type**, **Formats**, **Language**, **Library** (when more than one library has books, and not on one library's
books), **Size** and **Added**. On a tablet in portrait, **Pages**, **Type**, **Language** and **Library** give way;
the book shows them all, and its genres.

Click a column heading to sort by it, and again to reverse it: text A-Z first, **Size** and **Added** largest and
newest first. **Sort** then says what the books are sorted by, such as *Size* or *Title, reversed*, and switching to
the gallery keeps the order. Choosing in **Sort** goes back to that choice's own direction. Books without an author or
series come last when sorting by them, and those without a year or pages when sorting by **Published** or **Pages**
(fewest first).

### Shelves

A shelf is a collection of books you choose by hand, such as *Read next*, *Holiday* or *For the kids*. Shelves are
kept in Fetchshelf's database, not in `config.toml`, and backed up with it.

- **Making one:** **New shelf** on the **Shelves** view, a book's **Shelves** row, or **Put these on a shelf** below a
  view's books. The name is yours; two shelves can't share one, whatever the case.
- **Putting one book on:** a book's details (its dialog, or its own page) have a **Shelves** row with a box for each
  shelf. Ticking or unticking one saves it at once; the box beside them puts the book on a new shelf. A book is one
  format of one copy, as everywhere on the Books page: an audiobook and its ebook are put on a shelf apart.
- **Putting many on:** below the books of any view (all books, an author's, a series', a list's, a library's, another
  shelf's, with the filter box and the choices above it), **Put these on a shelf** puts every book the view shows, all
  pages of it, on the shelf chosen, or on a new one. This is how a whole series goes on a shelf.
- **A shelf's page** shows its books, the latest put on first, or in the shelf's own order: *Title*, *Author*,
  *Series order*, *Recently added to the library* or *First published*. **Sort** and the filters above work on it as on
  any view. **Configure**, under the shelf's name, opens **Rename**, **Shelf order** and **Delete shelf** (the books
  stay in the library), and each book has **Take off this shelf**.

A book replaced by a better copy shows on its shelves as that copy. An unlinked one isn't shown, and is back on its
shelves if it is linked again. **Remove record** takes a book off every shelf. A split collection's books stay on
their shelves when it is relinked; put back together as one book, they are gone, and so are they from their shelves.

#### Magic shelves

A magic shelf's books aren't put on it: they are the books its rules match, such as *Audiobooks added in the last
6 months* or *Fantasy not on Read next*. The rules are tested each time the shelf is opened, so it stays up to date as
books are added. **New magic shelf** on the **Shelves** view, or **Edit rules** on a magic shelf's page, opens the
rule editor:

- **Rules** each test one thing about a book: its title, author, narrator, series or number in it, media type,
  language, file format, size, library, when it was added, the year it was [first published](#first-published-years),
  whether its series has books missing (as the **Series** page finds them, among the books on the Books page), whether
  it is on one of the plain shelves or on a configured list, what grabbed it (an autograb or a list by its name, any
  follow, the Upgrade job, the Search page, or nothing, for a book Fetchshelf didn't grab), or its description; with
  [`genres = true`](configuration.md#top-level-settings) also its genres and main category. A rule can look for any of
  several names or values (*Author is any of*), none of them, or with a genre all of them.
- **Groups** join rules: *all of these* or *any of these*. **Add a group** puts a group inside another, as deep as
  needed, such as *Audiobooks* and (*added this year* or *on Read next*). A group with no rules matches every book.
- **The preview** beside the rules says how many books match, and names the newest, at every change. Nothing is kept
  until **Save**.

A rule that can't be tested matches no book, and is marked: a value left empty, or a library, shelf or list it names
that has since been renamed, deleted or taken out of the configuration. The editor won't save one with a value
missing; on the shelf's page, a rule whose library, shelf or list is gone is named above the books.

A magic shelf's page has no **Take off this shelf**, and its books' **Shelves** rows don't list it. Its own order is
the newest added first; the others are as a plain shelf's. Magic shelves are listed with the plain ones, in the Books
page's **Shelves** view and in the OPDS catalog.

#### Shelves in Audiobookshelf

With [`[audiobookshelf]`](#connecting-to-audiobookshelf) set, a shelf's **Configure** has **Show in Audiobookshelf**. Ticked, the
**Audiobookshelf** job keeps the shelf as a collection of the same name in Audiobookshelf, plain or magic alike: after
matching books, each run puts the shelf's books that Audiobookshelf has (those matched to an item) in the collection,
in the shelf's order, takes out those no longer on the shelf, and follows a rename. An Audiobookshelf collection holds
one library's books, so a shelf with books in two Audiobookshelf libraries is a collection in each.

- Changes made to the collection in Audiobookshelf come back to the shelf at the next run: a book added there is put
  on the shelf, and one taken out there is taken off it. When a book was changed on both sides since the last run,
  the shelf wins.
- A book added there that can't go on the shelf stays in the collection, after the shelf's books: one Fetchshelf has
  no record of, or any book added to a magic shelf's collection, as its rules choose its books. A magic shelf's own
  books taken out there are put back.
- The order and the name are the shelf's: a book moved in Audiobookshelf is put back in the shelf's order, and a
  collection deleted there is made again. Collections made in Audiobookshelf itself are never touched.
- Unticked, or the shelf deleted, the next run deletes its collections. A collection with no books left is deleted
  too, as Audiobookshelf keeps no empty collection, and is made again when the shelf has books there.
- The Audiobookshelf API key's user needs permission to update and delete in Audiobookshelf.
- The job's result counts the collections made, updated and deleted, and the books put on or taken off shelves for
  changes made in Audiobookshelf; a collection that fails is named in the log.

### Marking books as read

With `read_status = true` in `config.toml` (off by default), a book's details, its dialog on the **Books** page or its
own page, have a **Read** row with **I have read this**. Ticking or unticking it saves at once. The **Books** page then
has a **Read or not** choice, to show only the books read, or only those not read.

Below the books, under **Put these on a shelf**, **Mark these books as read** marks every book the view shows, all pages,
with its filters (**Mark this book as read** for one). Once all of them are read it is **Mark these books as unread**
instead. With more than one book it asks before it does.

- Each book on the **Books** page is one format of one copy, so an audiobook and an ebook of the same title are marked
  each on its own.
- A book marked as read that a [better copy replaces](#better-formats-replace-worse-ones) stays read as the new copy;
  unticking the new copy unmarks both.
- A book's read mark goes when its record is removed (**Remove record**), and isn't sent anywhere: not to
  Audiobookshelf, Hardcover or the OPDS catalog.
- Turning `read_status` off hides the box and the choice; the marks stay in the database for when it is turned on
  again.

#### Read on Hardcover

With `read_status_from_hardcover = true` as well, and the [`[hardcover]`](configuration.md#hardcover) token, the
**Hardcover read** job marks the books on your Hardcover *Read* status as read, every `hardcover_read_interval`
minutes (hourly by default, `0` for the **Jobs** page only):

```toml
read_status = true
read_status_from_hardcover = true
hardcover_read_interval = 60
```

- A book on Hardcover is found in the library by the Hardcover book a [lookup](#first-published-years) matched it to,
  by an ISBN or ASIN of one of its editions, or by its title and an author. A book a lookup matched to another
  Hardcover book is that book, and isn't marked for this one.
- Every format found is marked, the audiobook and the ebook alike, as Hardcover doesn't say in which one you read it.
- It only marks books. Taking a book off *Read* on Hardcover unmarks nothing, and a mark taken off here stays off: each
  book is marked once for each Hardcover book. A copy downloaded later is marked on the next run.
- Nothing is written to Hardcover. The token needs only `read:me` and `read:library`, as a
  [`[[hardcover_list]]`](#books-you-want-from-hardcover) on a reading status does.
- The run's result on the **Jobs** page says how many books it marked, and how many of the books read on Hardcover
  aren't in the library.

### First published years

MAM knows when a torrent was uploaded, not when the book was written. With
[`metadata_lookups`](configuration.md#top-level-settings) set, each Link run looks that many linked books up, newest
first: at Hardcover (with the [`[hardcover]`](configuration.md#hardcover) token) by the edition's ISBN or, for an
audiobook, its ASIN, else by title and first author; then at Open Library, by ISBN or by title and author. Only those
details are sent. A title search counts only when the title and one of the authors match the book's. What is found is
kept apart from MAM's metadata:

- **The year the book was first published**, not the edition's: a 2012 paperback of *The Hobbit* is 1937. When
  Hardcover finds the book without a year, Open Library is asked for the year alone. A year is checked for sense: one
  after next year is no year, and one before printing (1450) is kept only when Open Library finds the book that old
  too, as it is more often a slip (*19* for a novel of 1889) than an old text. Open Library's year is used instead
  when it is a likely one; otherwise the book has no year. The Books page sorts by it and shows it, and a book's
  details say *First published 1937*.
- **Its series and number, pages, genres, description and ISBN**, from Hardcover; the pages and ISBN only from Open
  Library. A torrent's page shows them under **Looked up**, with where the book was found and how, and a link to it
  there. The pages are also in the book's details on the **Books** page and in the list's **Pages** column. The
  book's details also give its ISBN: MAM's when it is a valid one, else the looked-up one when it fills a gap, as for
  the metadata files.

Where it is used:

- **Metadata files, Audiobookshelf and OPDS.** The year goes into `metadata.json` as `publishedYear`, into
  `metadata.opf` as `dc:date`, to the book's Audiobookshelf item, and into OPDS as `dc:issued`. With
  [`genres = true`](configuration.md#top-level-settings) the looked-up genres follow MAM's in the metadata files and
  Audiobookshelf. When a lookup changes any of these, the book's `metadata.json` and `metadata.opf` are written again
  and its Audiobookshelf item is updated, without waiting for a relink.
- **The description**, with [`description = "lookup"`](configuration.md#top-level-settings): Hardcover's description
  in place of MAM's (the uploader's, often with release notes mixed in) in the metadata files, Audiobookshelf, OPDS and
  the Books page; MAM's where none was found. A torrent's page shows both under **Looked up**, saying which is used.
- **An ISBN MAM lacks.** An ebook found by its title, or an audiobook found by its ASIN, gets the ISBN found: the
  [cover](#covers) is looked for again with it, and a [list](#books-you-want-from-hardcover)'s book with that ISBN is
  taken as already in the library, whatever its title there. An audiobook found by title doesn't, as the ISBN found
  would be a printed edition's.
- **A year set by hand.** A torrent's **Edit** page has *First published*: a year entered there is used in place of the
  looked-up one everywhere, and kept through **Refresh** and later lookups; emptied, the looked-up year is used again.
  Setting the year alone doesn't mark MAM's details as edited by hand. It reaches the metadata files and
  Audiobookshelf at the book's next relink, as other edits do.

Ebooks, audiobooks, comics and manga are looked up, each book of a split collection by its own title and author. A
comic is looked up by its ISBN only: the sources list collected volumes and graphic novels, not single issues, which
seldom have one. A
collection torrent and an omnibus entry (*1-3*) aren't, as the answer would be one of their books', nor are
periodicals. A book not found is looked up again after 90 days, one found after a year, and one refreshed from MAM
(**Refresh**, **Refresh and relink**) on the next run, as is a split collection's book whose place a relink gives to
another book. **Look up again** on its page forgets what was found, so the
next run looks it up afresh. The Link job's result counts the lookups.

### Series suggestions

A book's series decides its folder, so a looked-up series is never applied on its own. When Hardcover has a series
that MAM's metadata lacks, or the same series with other numbers, the torrent's page shows it under **Looked up** as a
*series suggestion*, and its **Edit** page offers *Use Hardcover's series: Discworld #4*. That fills in the series
field (keeping MAM's spelling of a series it has, and its other series), and **Save** keeps it, with a relink as for
any edit. A name spelled only a little differently counts as the same series, as does Hardcover's with a sub-series in
brackets after MAM's (*Discworld (Rincewind)* for *Discworld*). A book found by its title and author is marked as such,
as it is the likeliest to be another book.

**Series suggestions**, under *Problems* on the **Torrents** page, lists the linked books with one, so that a
collection's books, say, can be looked through together. *Any problem* leaves them out. Each is applied by hand, one by
one.

## Finding and downloading books

The **Search** page, **Search MAM** in the menu, searches MAM. Use it to search MAM yourself and download a book by hand.

![The Search page with the results of a search for an author: each torrent's format, its status in Fetchshelf and qBittorrent, its size and its cost, with Download buttons for the one not downloaded yet](images/search-results-for-an-author.png)

- **Search** looks for your text in the title and author of every torrent on MAM. With the box empty, the
  page shows the newest torrents on MAM instead. The text goes to MAM as typed, so MAM's search operators work
  in it (quotes for a phrase, `|` for or, `-` or `!` for not, `@author` for a field). When MAM can't read it, as with
  the `/` in `Fiction/Science Fact`, its plain words are searched for instead, and the page says so above the
  results. A text with no plain words to fall back on gets MAM's reason.
- **Search in**, the row of checkboxes below the box: title, author, series, narrator, description, tags
  and file names. Tick the ones to look in; with none ticked, title and author are used.
- **The type list** limits what is searched: *All torrents*, *Freeleech*, *Freeleech or VIP*, *VIP*,
  *Bookmarked on MAM* (the account's bookmarks), or *Not snatched yet*. MAM can't be asked for torrents the
  account hasn't snatched, so that last one searches everything and leaves out, on each page, the ones it has;
  the line below the results says how many. Whatever the type, a result the account has snatched before is
  marked **Snatched**, unless the row already shows it was downloaded: *Downloading*, *Downloaded*, *Linked*
  or a qBittorrent mark. So the mark points out snatches from outside Fetchshelf or from before, also on a
  *Selected* result that is about to be downloaded again.
- **The sort list** sets the order: *Best match*, *Newest*, *Oldest*, *Most seeders*, *Most snatched*,
  *Largest* or *Title*. *Best match* is MAM's own order: by how well a result matches the search text; with
  the box empty, newest first, and for *Bookmarked on MAM* the newest bookmarks first.
- **Pages.** A page holds 100 results. The line below them says which results these are out of how many MAM
  found, with the page numbers, **Prev** and **Next** to move between pages. Changing the search, the type, the sort or
  where to search in starts again at the first page. The address holds all of it, so a search can be
  bookmarked or shared.
- **The language list** next to the box limits the search to a language. It starts at *Your languages*, the
  top-level `languages` in your configuration (see [Filtering](#filtering)); choose *Any language* or one
  language for a search of its own. Without a top-level `languages`, it starts at *Any language*. Unlike the
  filters below, the language is part of what is asked of MAM, so it does change which results come back.
- **Hide downloaded torrents**, in the row right above the results, hides every result that has a status or
  is in qBittorrent (see below), so only torrents you don't have yet remain.
- **Show** limits the list to one kind of torrent:

  | Choice | Shows |
  |---|---|
  | All | Every result. |
  | Ebooks | Ebooks and periodical ebooks. |
  | Audiobooks | Audiobooks and periodical audiobooks. |
  | Comics | Manga, and comic books and graphic novels. |
  | Other | Everything else, such as musicology and radio. |

  These two filters only hide rows in the results already on the page, and the line below the results says
  how many they hide. They do not change what is asked of MAM, so they cannot bring in more results, and they
  are reset by a new search or a change of page.
- **Fiction** and **Genre**, with [`genres = true`](#sorting-books-by-genre), at the top of the same box: show only
  fiction or nonfiction, and only the results with one of MAM's genres, or with none. Like the two filters below them,
  they hide rows of the page already shown, without asking MAM again, are counted in the same line below the results,
  and are reset the same way. A result's details show its main category and genres by MAM's names.
- Click a result's title for everything MAM returns for it: narrators, series, language,
  categories, flags, tags, ISBN or ASIN, files, uploader, seeders and leechers, the description, the media
  info (duration, format, bitrate and more, where MAM has it) and every raw field, plus whether Fetchshelf
  and qBittorrent have it. Under the title are the result's own buttons, **Download** and **Wedge download**, or **Import**:
  they use the category and qBittorrent chosen on the page, and close the details. The details open over your results, which stay as they were, filters and all:
  **Close**, Escape or a click beside the details takes you back. Open the title in a new tab for a page of
  its own. With `covers = true` in `[search]`, the details also show a cover, from the same sources as the
  [Link job's covers](#covers) (Hardcover, Open Library, Audnexus) by the result's ISBN, ASIN, title and author;
  never from MAM. When none of them has one, the details show no cover.
- **More like this.** An author's or narrator's name in a result, and every author, narrator and series in the details, is a link
  to a new search for more of the same: the name as a phrase, in that field only (`"Brandon Sanderson"` in
  **Author**), in the language you have chosen. Open it in a new tab to keep your results.
- The columns are **Title** (with the authors, and the narrators under them when MAM lists any, as for audiobooks and radio), **Format** (the media type, with a quality pill under it),
  **Status**, **Size** and **Cost**. The status says where the torrent is
  in Fetchshelf: **Selected** (waiting to be downloaded), **Downloading** (added to qBittorrent and not
  finished yet), **Downloaded** (finished, or recorded in Fetchshelf, but not in your library) or
  **Linked** (in your library). It is empty for torrents Fetchshelf has not handled. Until a torrent is
  **Linked**, its status checks again by itself, every 10 seconds for the first minute and then every
  30 seconds, so it moves on without a reload; it stops checking after about two hours. The download itself
  is followed by Fetchshelf, not by the page (see [How finished downloads are organized](#how-finished-downloads-are-organized)),
  so it is linked whether the page stays open or not. A finished torrent shows **Downloaded** when no
  library accepts it.
- **The quality pill**, under the media type, rates the torrent's formats and how complete its information on MAM is, which together decide
  how well Fetchshelf can download, name, file and describe the book. Point at the pill to see why: a line
  about the formats when something is wrong with them, then what the information is missing.

  The formats are checked against the format list for the torrent's media type (`audio_types`,
  `ebook_types`, `comic_types`, `music_types` or `radio_types`), whose first entry is the format you want most. With
  `ebook_types = ["epub", "mobi", "pdf"]`, an ebook with an `epub` is fine, one with only a `mobi` or a `pdf`
  is at best *Lacking*, and one with none of the three is *Poor*, since Fetchshelf won't download it. The
  pill shows the worse of the two ratings: an upload with perfect information in a second-choice format is
  *Lacking*. Without `comic_types`, ebooks, comics and manga share `ebook_types`, so a comic or manga prefers the first comic format
  in it (`cbz`, `cbr`, `cb7` or `cbt`), and any other ebook the first format that isn't one; a comic in
  another format from the list, such as `pdf`, is *Lacking*, not *Poor*.

  | Pill | Means |
  |---|---|
  | **Good** (green) | The first format in the list, and author, file types, description, cover, genres, a narrator for audiobooks, and an ISBN or ASIN, or all but one small item. |
  | **Lacking** (yellow) | Only formats further down the list, no real description, or two small items missing. |
  | **Poor** (red) | None of the formats in the list, no author (such a torrent can't be linked into a library), no file types (Fetchshelf can't tell its format, so it never downloads it), or more missing than for *Lacking*. |

  A description with fewer than 80 characters of text counts as missing. When several uploads of the same
  book are on offer, the pill helps pick the one in the format you want, whose library folder and
  `metadata.json` will come out best.
- Next to the status, **qBittorrent: *category*** marks a torrent qBittorrent has, with its category there, also when
  you added it outside Fetchshelf. Fetchshelf recognises those by the MAM id MAM writes into every
  `.torrent` file; this needs qBittorrent 5. **Not in qBittorrent** marks a torrent Fetchshelf downloaded
  or linked that qBittorrent no longer has. Fetchshelf reads qBittorrent's torrent list at most every two
  minutes, in the background. A torrent Fetchshelf added after the last read shows neither mark until the
  next one, which that search starts, so the following search shows where it is.
- The **Cost** column marks **FL** (freeleech), **Personal FL** (personal freeleech) and **VIP** torrents.
- **Download into**, above the results, chooses the qBittorrent category a download gets, and with it the
  library it ends up in. It offers each library's category, then the `extra_categories` from your
  configuration, then every other category qBittorrent has torrents in. Left at *the category the tag rules give*, the `[[tag]]` rules decide, as for automatic
  downloads. Tags always come from the `[[tag]]` rules. The browser remembers the choice, and the message
  after a download names the category used. A remembered category that is no longer offered, for example
  while qBittorrent doesn't answer, falls back to the tag rules.
- **in qBittorrent**, next to it, shows when `[[qbittorrent]]` blocks have a `name`, and chooses which of them a
  download goes to; a block without a `name` is not offered. Left at *the one the tag rules give, else the first*, a `[[tag]]` rule's `client` decides,
  and without one the first `[[qbittorrent]]` gets it. The browser remembers this choice too, and the message after a
  download names the qBittorrent chosen.
- **Download** adds the torrent as it is. **Wedge download** spends a freeleech wedge so the torrent
  costs no ratio. A message at the top of the page says whether the torrent was selected, and if not, why:
  for example, that a copy is already in your library. A selected torrent's status then follows it into the
  library by itself (see below). With `download_after_selection = false` the buttons say **Select** and
  **Wedge select**, since the torrent then waits on the **Queue** page for the next Download run; the buttons on the **Following** and
  **Lists** pages do the same.
- **Can't download** replaces the download buttons on a torrent Fetchshelf would refuse anyway: one whose
  MAM listing has no file types, or whose file types are all missing from your format list for its kind of
  book (`ebook_types`, `comic_types`, `audio_types`, `music_types` or `radio_types`). Point at it to see which. In the
  second case, adding one of its file types to that list makes it downloadable.
- **Import** replaces the two download buttons on a torrent qBittorrent already has but Fetchshelf doesn't
  know, such as one you added by hand, or has only selected; importing takes it off the **Queue**. It records the torrent with MAM's details without downloading
  anything, so it shows on the **Torrents** page. Its category in qBittorrent stays as it is: if a library
  uses that category, the next Link run links it; otherwise give it one with **Set category** on the
  **Torrents** page. A torrent that Fetchshelf already has and qBittorrent too gets no buttons.
- If you set `wedge_over` in the `[search]` section, results larger than that size have the
  **Wedge download** button highlighted in the theme's accent colour, with a tooltip saying why:

  ```toml
  [search]
  wedge_over = "100 MiB"
  ```

A manual download goes through the same steps as an automatic one. It becomes a **selection**, which the
downloader processes with the ratio, unsatisfied-slot and wedge checks (see
[Protecting your account](#protecting-your-account)) and then adds to qBittorrent with the category and tags
from the `[[tag]]` rules, or the category chosen under **Download into**. The download starts straight away,
unless `download_after_selection = false`
makes selections wait for the next scheduled Download run. You can follow it on the **Queue** page.

Only one thing talks to MAM at a time (see [Background jobs](#background-jobs)). While a job is talking to
MAM, a search, a **Download**, an **Import** or a result's details wait up to 10 seconds for it, then say which job
is busy, such as *MAM is busy with Autograb Freeleech; try again in a moment.*, without asking MAM anything or
downloading anything. For a search or a result's details, **Try again** repeats it; for a **Download** or an
**Import**, press its button again. An autograb holds MAM for its whole run, which can
take a few minutes. A download from this page never runs at the same time as an automatic selection, so the
same book can't be selected twice by the two at once.

If qBittorrent already has the torrent, in any category, Fetchshelf doesn't add it again and spends no
wedge on it. It records the torrent, which then shows on the **Torrents** page, and leaves its category in
qBittorrent as it is. The Link job links it once its category or save path matches one of your libraries.

## Automatic downloads

An `[[autograb]]` block is a search that Fetchshelf runs on a schedule. Everything that matches, and that
you can afford, is selected and downloaded.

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
```

### What to search: `type`

| `type` | Searches |
|---|---|
| `"bookmarks"` | Your MAM bookmarks. |
| `"freeleech"` | MAM's global freeleech list. |
| `"new"` (or `"torrents"`) | All torrents on MAM, newest first. |
| `"mine"` | Your own uploads. |
| `{ uploader = 12345 }` | One uploader's torrents. |

`type` is required. The name `new` is misleading: it searches **all** torrents on MAM, and "new" only
describes the default ordering, newest first.

### How much a run reads: `max_pages`

`max_pages` counts hundreds of results: it is the most results one run reads, in hundreds. Fetchshelf asks MAM
for up to 1,000 results at a time, so a run that reads 5,000 makes 5 requests, not 50:

| `type` | Default `max_pages` | So a run reads at most |
|---|---|---|
| `"bookmarks"`, `"freeleech"`, `"mine"` | 50 | 5,000 results (5 requests), in practice the whole list |
| `"new"`, `{ uploader = ... }` | 1 | the first 100 results (1 request) |

A run reads from the first result on, up to 1,000 a request. It stops early when MAM has no more results, or when
it has selected as many torrents as it may (see [Protecting your account](#protecting-your-account)); a stop part-way
through a request's results makes no further request.

- **Results are not yet matches.** Fetchshelf asks MAM to narrow the search with your `query` and as much of
  the filter as MAM supports, then checks the full filter itself. 100 results can therefore hold fewer than 100
  torrents that pass your filter.
- **Every run starts again from the first result.** Fetchshelf does not remember where the last run stopped.
  Torrents it has already selected or has in your library are recognised and skipped, but they still count
  towards `max_pages`.
- **One page keeps up with new uploads.** With the default order and one page, each run sees the 100
  newest results. That is enough for a block that runs every few minutes or hours, as long as fewer than
  100 new results can appear between two runs. It never looks further back.
- **More pages look further back,** for example for a backfill. Every 10 pages are one more request to MAM on
  every run, so use as few as do the job. A block with many pages that you only need once is best
  run by hand with `search_interval = 0` (see [Trying a block out safely](#trying-a-block-out-safely)).

### In what order: `sort_by`

`sort_by` decides the order of the results, and with it which ones a run reaches within its `max_pages`:

| `sort_by` | Order |
|---|---|
| `"newest_first"` (default) | Newest uploads first; for `bookmarks`, the newest bookmarks first. |
| `"oldest_first"` | Oldest uploads first. Together with a higher `max_pages`, good for a one-off backfill. |
| `"random"` | A different random selection on every run. |
| `"low_seeders"` | Fewest seeders first: torrents that need seeding most. |
| `"low_snatches"` | Fewest completed downloads first. |
| `"high_seeders"` | Most seeders first. |
| `"high_snatches"` | Most completed downloads first: the most popular. |
| `"largest_first"` | Largest torrents first. |
| `"title"` | By title, A to Z. |

### Filtering

Every autograb can use the same filter fields: media type, categories, languages, flags such as `explicit`
or `abridged`, file size, uploader, upload date, seeders, leechers, times snatched, and `max_authors` (which
skips anthologies, keeping a book like Good Omens with two authors). A torrent must satisfy **every** field
you set. The details are in the [configuration reference](configuration.md#the-shared-torrent-filter).

Two of these fields limit a block even when you leave them out:

| Field | Left out | To take everything |
|---|---|---|
| `categories` | Audiobooks and ebooks only: **no Musicology or Radio** | `categories = { musicology = true, radio = true }` (audio and ebook stay on) |
| `languages` | The top-level `languages`; any language when that isn't set either | `languages = []` |

Both are sent to MAM with the search, so MAM leaves out what they exclude: those torrents aren't among the
run's search results, and its history doesn't list them. Music and other torrents without a spoken
language are often marked *Other* on MAM, so a block limited to English misses them too.

If most of what you want is in the same languages, set them once at the top of the file instead of in every
block:

```toml
languages = ["English"]          # the default for every autograb and list grab block

[[autograb]]
name = "New ebooks"              # no languages here: English, from the top
type = "new"
cost = "free"

[[autograb]]
name = "Freeleech in any language"
type = "freeleech"
cost = "free"
languages = []                   # any language, whatever the top-level setting says
```

A block's own `languages` always wins, and `languages = []` means any language. The Search page starts at
these languages too. **`[[tag]]` rules are the exception: they never use the top-level `languages`.** A tag
rule without its own `languages` matches every language, so a book selected in another language still gets
its category and reaches its library.

### What to pay: `cost`

| `cost` | Meaning |
|---|---|
| `free` (default) | Only freeleech or VIP torrents. |
| `ratio` or `all` | Pay with ratio. Free torrents still cost nothing. |
| `wedge` | Always use a wedge on torrents that are not already free. With no wedge to spare above `wedge_buffer`, the torrent waits on the **Queue** page. |
| `try_wedge` | Use a wedge if one is available above your reserve, otherwise pay with ratio. |
| `metadata_only` | Never download; just refresh the details of books Fetchshelf already has. |
| `metadata_only_add` | Like `metadata_only`, but also records the books Fetchshelf does not have yet, still without downloading them. Fetchshelf then treats those books as already in your library: it will not download them again unless it finds a better format. |

VIP, freeleech and personal-freeleech torrents are always downloaded for free, whatever `cost` says:
`ratio` spends no ratio on them and `wedge` no wedge, also when a torrent turns free while it waits to be
downloaded. So a `free` block is only needed when you want nothing
*but* free torrents.

### Using several blocks together

Blocks are independent, so a common pattern is one block per cost level:

```toml
[[autograb]]
name = "Free bookmarks"         # take everything that is free
type = "bookmarks"
cost = "free"

[[autograb]]
name = "Small bookmarks"        # small files cost little ratio
type = "bookmarks"
cost = "all"
max_size = "30 MiB"

[[autograb]]
name = "Other bookmarks"        # use wedges for the rest
type = "bookmarks"
cost = "try_wedge"
```

Give each block a `name`. Each block is its own job, and the **Jobs** page lists it, with its **Run now**
button, under that name, so you can tell "Free bookmarks" from "Small bookmarks" at a glance. Without
names the jobs are only called `autograb[0]`, `autograb[1]` and so on, by their position in the file. The
name also shows on the **Queue** page and in **Events** as what chose each torrent, and in the log
lines of each run. Without a name the log only gives the block's `type`, which is the same for all three
blocks above.

These blocks take your bookmarks in English and in the audio and ebook categories only, if your top-level
`languages` is English, as described in [Filtering](#filtering). You bookmarked every torrent on purpose, so
for bookmarks it often makes sense to take everything:

```toml
languages = []
categories = { musicology = true, radio = true }
```

### Trying a block out safely

- **Dry run** on the **Jobs** page runs an autograb, a list, Follow or Upgrade once as a dry run: the
  whole search and selection, but nothing is selected, recorded or downloaded. To try out a new block:

  1. Add the block with `search_interval = 0`, so it doesn't run by itself yet, and restart Fetchshelf.
  2. On the **Jobs** page, press **Dry run** for it.
  3. Open the job's history (its name on the **Jobs** page) and unfold the run's lines: each torrent it
     would select, and each one it would turn down for a reason worth seeing (a duplicate, no preferred
     format, not free), with links to their details. An autograb lists every search result: also those already
     in the library, already selected, in `ignore_torrents`, or rejected by its filter, with the setting they
     fail. A run shows at most 100 such lines, 50 of them for torrents turned down, and says how many more
     there were. The log has them all at the `debug` level.
  4. If the list is not what you want, change the block's settings, restart and press **Dry run** again.
  5. When it is, remove `search_interval = 0` (or press **Run now**), and it runs for real.

  `dry_run = true` in the block does the same on every run, also on its schedule; such a block has no
  separate **Dry run** button. A dry run doesn't count for the failing streak or notifications, and never
  starts a Download run.

  "Would be selected" means the torrent would be queued. Your ratio, unsatisfied-snatch slots and wedges
  are only checked when a download starts, so a queued torrent can still wait on the **Queue** page.
- `search_interval = 0` stops the block running by itself. Start it from the **Jobs** page with **Run now**.
  This suits a one-off backfill: a block that runs only when you press **Run now**, usually with
  `sort_by = "oldest_first"` and a higher `max_pages`. Check it with `dry_run = true` first, as above, then
  remove `dry_run`, restart and press **Run now** once.
- `max_active_downloads` (which needs a `name`) caps how many of one block's selections may wait on the **Queue** page to be
  downloaded. An autograb that sets none has a cap of 20 (the autograbs without a name share one), so a broad filter
  doesn't fill the queue. A run selects what it matches up to the cap whether or not an unsatisfied-snatch slot is
  free; the Download job starts each torrent when the account allows.

Examples of each pattern are in [`4-targeted-searches.toml`](config-examples/4-targeted-searches.toml).

## Books you want, from Hardcover

[Hardcover](https://hardcover.app) is a site for keeping track of what you read and want to read. A
`[[hardcover_list]]` follows one reading status there, usually *Want to Read*, or a Hardcover list, one of
your own or another user's public one, and searches MAM for each book on it. What it finds goes through the same rules as an autograb's,
so your ratio, unsatisfied-snatch slots and wedges are protected the same way. Fetchshelf only reads from
Hardcover; it never changes anything there.

1. **Create a token.** On Hardcover, open **Settings → Hardcover API** and choose **New API Key**. Give it
   the permissions `read:me`, `read:library` and, if you will follow a list, `read:lists`, and an expiry
   date you will remember: when it passes, the token stops working.
2. **Add it to `config.toml`**, or to a file named by `token_file`:

   ```toml
   [hardcover]
   token = "your-hardcover-api-token"
   ```

3. **Add a `[[hardcover_list]]`** with one or more `grab` blocks, which work like an autograb's `cost` and
   filter:

   ```toml
   [[hardcover_list]]
   name = "Want to Read"
   status = "want_to_read"
   prefer_format = "audio"     # leave out to get both the audiobook and the ebook

   [[hardcover_list.grab]]
   cost = "free"
   languages = ["English"]
   ```

   For one of your lists, write `list = "books-to-fetch"` instead of `status`, with the last part of the
   list's address. For another user's public list, such as an award's winners, give its address as the
   browser shows it, `list = "https://hardcover.app/@someone/lists/award-winners"`, or `list =
   "@someone/award-winners"`.

   To send a list's downloads to a library of their own, give it a `category`. For example, with fiction
   and nonfiction kept in separate libraries:

   ```toml
   [[hardcover_list]]
   name = "Fiction"
   list = "fiction"
   prefer_format = "ebook"
   category = "MAM_fiction"     # a [[library]] with category = "MAM_fiction" picks these up

   [[hardcover_list.grab]]
   cost = "free"

   [[hardcover_list]]
   name = "Nonfiction"
   list = "nonfiction"
   prefer_format = "ebook"
   category = "MAM_nonfiction"

   [[hardcover_list.grab]]
   cost = "free"
   ```

4. **Restart Fetchshelf.** The list gets a job on the **Jobs** page, and **Lists** appears in the menu.
   Press **Run now** to try it straight away.

On each run Fetchshelf reads the list from Hardcover and, for every book still missing a format, first
checks your library (including books recorded as metadata only), then searches MAM by title and author with
each `grab` block in turn. The author's initials match with or without a full stop and written together or apart
("A.E." or "A E"), and a suffix such as "Jr." is left out, as lists and MAM often write names differently. Each block only takes a torrent its `cost` accepts, so blocks like `free`, then
`wedge`, then `ratio` try the cheapest way first. One block with the most you are willing to pay works as
well: VIP and freeleech torrents are always downloaded for free, whatever the cost says. A result must match
the title and an author closely; Hardcover and MAM sometimes
name a book differently, so the **Lists** page has a **Search MAM** link on every book for the ones it
misses. A book that is still missing a format is searched for again once a day, not on every run, and once
a week after MAM has had nothing for it for a week; and
books you take off the list on Hardcover are no longer searched for.

Use `dry_run = true` first to see in the log what a list would select. See
[`[[hardcover_list]]`](configuration.md#hardcover_list) for every setting.

### Looking through a list instead of downloading it all

A list kept by someone else, such as an award's winners, is often more useful to look through than to download
in full. Set `mode = "follow"` on the `[[hardcover_list]]`, `[[file_list]]` or `[[bookmarks_list]]`:

```toml
[[hardcover_list]]
name = "Award winners"
list = "@someone/award-winners"
mode = "follow"

[[hardcover_list.grab]]
cost = "ratio"
```

The list is read and searched as before, but nothing is selected: each match is listed on the list's page as
*Found on MAM* with the torrent's size (*Found on MAM, 1.2 GiB*), to help choose between **Download** and **Wedge
download**, and with **Dismiss**. **Download** asks MAM for the torrent again, so
the cost is today's, and selects it as the list would, with its category and buffers; **Dismiss** puts the format
aside for good, and **Undo dismiss** brings it back. The `grab` blocks still decide which torrents count as the
book: a match no block's `cost` accepts is still *On MAM, but it costs more than the list's grab blocks allow*, and
has **Download** and **Wedge download** too, on a followed list or not. A found book is searched again on the
usual schedule, so a better upload can take its place.

As nothing is selected, the run isn't limited by the account's unsatisfied slots or by `max_active_downloads`.
Switching the list back to `mode = "auto"` selects its found books on the next run; dismissed ones stay dismissed.

Hardcover's API is still in beta, so Hardcover may change it or reset tokens without notice. If the job
starts failing, see [A Hardcover list fails](#a-hardcover-list-fails).

### Matching a book by hand

Some books are on MAM but a list's runs never match them: the title is written very differently (*Tide Songs*
uploaded as *The Collected Tide Songs of the Northern Coast*), the author is *Anonymous* on one side, or the upload
has no ISBN. Such a book stays *Not found on MAM*. On the list's page, each format that is not searched for yet, not
found, found, too dear or dismissed has **Match by hand**, and so does one whose torrent still waits in the queue: the
match takes that torrent off the queue, and the new one waits for **Download** like any other match by hand:

1. Enter the torrent's MAM id (`123456`) or its link on MAM (`https://www.myanonamouse.net/t/123456`), and press
   **Look up**.
2. The torrent opens in a dialog, with its title, authors, narrators, series, format, files, size and cost. When its
   title or authors are far from the book's, the dialog says so; that is a warning, not a refusal.
3. **This is the one** saves the match, **Cancel** leaves everything as it was.

The match is for the torrent's own format: an audiobook torrent matches the book's audiobook, an ebook torrent its
ebook. A torrent of a format the list doesn't look for is refused. The format then shows *Found on MAM · matched by
hand*, with **Download** and **Wedge download**. The list's runs don't search for it, and never replace or select its
torrent, on a list with `mode = "auto"` too; the download is always by hand, and goes through the usual selection
rules. A torrent already in the library or selected marks the format so. **Clear match** undoes the match, and the
list's next run searches for the format again. A match on a found or too dear format replaces its torrent, which puts
right a torrent a run matched wrongly; on a dismissed format it undoes the dismissal.

A book can also be matched from a search: **Search MAM** on the book (or **search MAM** next to **Look up**) opens the
Search page with the search a run would make, and with the book along. A banner above the results names the book and
its list, with a link back to the list. The search can be changed as any other; the book stays along until
**Search without the book**. Each result of a format the book still misses, in the table and on the result's own page
or dialog, has **This is the one**. It opens the same dialog as **Look up**, with its note when the title or authors
are far from the book's; its **This is the one** saves the match and goes back to the list's page, saying what was
matched.

## Books you want, from a file

A `[[file_list]]` reads the books you want from a file instead of Hardcover, and searches MAM for them in the
same way. The file can be an export from Goodreads or StoryGraph, a spreadsheet saved as CSV, or a list typed by
hand. It needs no account and no token.

1. **Make the file.**
   - **Goodreads:** open **My Books**, then **Import and export** under *Tools*, and choose **Export Library**.
     The export holds every shelf; `shelf = "to-read"` keeps only *Want to Read*.
   - **StoryGraph:** open your profile, then **Manage Account**, and choose **Export StoryGraph Library**. Its
     `Read Status` column is matched by `shelf` the same way.
   - **By hand:** one book per line, as `Title by Author`, `Title - Author` or just the title. Lines starting
     with `#` are skipped:

     ```text
     # Books to find
     The Left Hand of Darkness by Ursula K. Le Guin
     Project Hail Mary - Andy Weir
     Good Omens by Terry Pratchett & Neil Gaiman
     ```

     A spreadsheet works too: save it as CSV with a `Title` column, and `Author`, `Series` and `ISBN` columns
     if you have them.
2. **Put it next to `config.toml`**, in `/config` under Docker, or anywhere Fetchshelf can read it.
3. **Add a `[[file_list]]`** with one or more `grab` blocks, as for a Hardcover list:

   ```toml
   [[file_list]]
   name = "Goodreads"
   path = "goodreads_library_export.csv"   # relative to the folder config.toml is in
   shelf = "to-read"
   prefer_format = "audio"

   [[file_list.grab]]
   cost = "free"
   languages = ["English"]
   ```

4. **Restart Fetchshelf**, and check the log or the **Lists** page after the list's first run. Before
   restarting, `--check-config` (see [Checking a configuration](configuration.md#checking-a-configuration))
   says how many books it found in the file.

The file is read again on every run, so a new export, or a line added by hand, is picked up on the next run
without a restart: save the new export under the same name. Books are known by their ISBN, else by title and
author, so what was found for them stays. A book taken out of the file is no longer searched for. A line that
can't be read is left out; the run's result says how many, and the log names them.

Matching works as for Hardcover lists, except that a file has no covers or links, and a book without its author
is matched on the title alone, which finds the wrong book more often. Use `dry_run = true` first. See
[`[[file_list]]`](configuration.md#file_list) for every setting.

## Your MAM bookmarks as a list

An autograb with `type = "bookmarks"` downloads your MAM bookmarks, but what happened to each one is spread over
the log, the **Queue** page and the **Duplicates** page. A `[[bookmarks_list]]` downloads them too, and shows
every bookmark on the **Lists** page with what happened to it: selected, already in the library, costing more
than its `grab` blocks allow, or taken by none of their filters.

```toml
[[bookmarks_list]]
name = "MAM bookmarks"

[[bookmarks_list.grab]]
cost = "free"

[[bookmarks_list.grab]]
cost = "wedge"
```

Each run reads the bookmarks from MAM and puts every torrent through the `grab` blocks in order. A bookmark not
yet selected or in the library is looked at again on every run, so one that turns freeleech is taken the next
time the list runs. Each bookmark on the list's page links to the torrent's details on the **Search** page.

Use either the list or a bookmarks autograb, not both: Fetchshelf refuses to start with both, as they would select
the same torrents. To switch, replace the autograb with a `[[bookmarks_list]]`; its `cost` becomes the
`cost` of a `grab` block, and its filter settings go into that block. See
[`[[bookmarks_list]]`](configuration.md#bookmarks_list) for every setting.

With [`lists_in_ui`](configuration.md#top-level-settings) on, the Lists page offers **Add the bookmarks list** only while
config.toml has no bookmarks autograb; with one, it says which autograb to remove first. A bookmarks list already set
on the page isn't run while config.toml has a bookmarks autograb, and the Lists page says so.

## Completing series and following authors

The **Series** page lists every series in the library: its authors, the books it has (*1–4, 6*), the books
missing between them (*5*), and the media types. Books with a number like 1.5, usually novellas between two
books, are shown when owned but never counted as missing. It can be limited to series with missing books,
series on *Auto* or followed, or ignored ones, and searched by series or author name. Each series name leads to its books
on the **Torrents** page.

![The Series page: each series with its authors, the books in the library and those missing, its media types, and the Follow, Auto and Ignore buttons](images/series.png)

Following needs a [`[follow]`](configuration.md#follow) section in the configuration. Without one, the
**Series** page only lists series, without its **Follow**, **Auto** and **Ignore** buttons; there are no
**Follow** buttons for a series or author on a torrent's page, in a book's details on the **Books** page, next to a
filter on the **Torrents** page or on the **Search** page;
and the **Following** page isn't in the menu. A minimal section:

```toml
[follow]
category = "audiobooks"        # optional: the library the books go to

[[follow.grab]]
cost = "free"
categories = { ebook = false }
```

- **Follow** a series on the **Series** page to have what is found listed, with **Download**, **Wedge
  download** and **Dismiss** buttons, and nothing downloaded by itself.
- **Auto** instead has the Follow job download the series' missing books, and new ones as they are uploaded,
  through the same rules as automatic downloads. They are selected even when no unsatisfied-snatch slot is free, and
  wait on the **Queue** page until the Download job can start them.
- **Ignore** a series to leave it out of the series with missing books.
- Once a series is followed, its buttons read **Change to Auto** or **Change to Followed** and **Stop following**, as on
  the **Following** page; an ignored one has **Stop ignoring**.
- **Follow** a series or an author with the button on a torrent's page, in a book's details on the **Books** page
  (in its dialog, following comes back to the **Books** page as it was), or next to an author or series filter on
  the **Torrents** page. One with nothing in the library yet can be followed from MAM's search results: a search
  result's page and its dialog on the **Search** page have the same buttons for its series and authors, and a search
  for one name in the **Series** or **Author** field only, as the links to more in a series or by an author on a
  search result are, has a button above the results for that series or author, as MAM spells it. It is followed to
  begin with: new books are listed, not downloaded. On the
  **Following** page and on each series' or author's own page, **Change to Auto** and **Change to Followed**
  switch between downloading automatically and only listing. A series' or author's own page also has **Search for**,
  beside those buttons: *audiobooks and ebooks* (the default), *audiobooks only* or *ebooks only*, where ebooks
  include comics, manga and periodicals. It narrows what the `[[follow.grab]]` blocks take, for that one series or
  author: a find in another format isn't listed, counted or downloaded, on *Auto* or not.
- **Languages**, under those buttons on a series' or author's own page, looks for that one series or author in other
  languages than the rest. It starts at *Default*: the languages of the `[[follow.grab]]` blocks, which are the
  top-level `languages` unless a block has its own. *Any language* takes them all, and *Only these* the ones ticked, in
  place of the default: for both English and Hungarian, tick both. Press **Save**. The blocks' other filters and cost
  still apply. The next search then reads everything MAM has for that series or author, so older books in a language
  just added are found too; **Search now** does it at once. What waits in a language left out is removed by that search.

> [!WARNING]
> **Auto** downloads *anything* MAM lists as part of the series, or by the author, that the
> `[[follow.grab]]` blocks' cost and filters allow. Which series and authors a torrent belongs to is
> entered by whoever uploaded it, so for a series this can be an omnibus or box set of several books, a
> companion guide or something only loosely connected to it, and for an author an anthology with one story
> of theirs, or an upload credited to them by mistake. Fetchshelf leaves out books you already have, but it
> doesn't recognise a collection as made of books you own. With blocks that take two languages, **Auto** downloads
> both editions of every book the blocks accept. Start a series or author on **Follow**, look at
> what is found, and switch to **Auto** once its finds look right; filters in the `[[follow.grab]]` blocks,
> such as `max_authors` or `max_size`, can keep out the worst of it.

At the top, the **Following** page says in plain words what the `[[follow.grab]]` blocks let the Follow job
download by itself, one line per block, such as "Ebooks in English: free ones, and others paid with ratio."
A book on *Auto* that isn't downloaded usually costs more than that.

The **Following** page lists every series and author on *Auto* or followed, one row each: whether it is on
*Auto* (and *audiobooks only* or *ebooks only* when **Search for** says so, and its languages when it has its own), how many of its finds are to look at, not free, selected and in the library, and when it was last
searched and will be searched again at the earliest. It can be searched by name, limited to series or authors,
to those on *Auto* or followed, or to those with books to look at, sorted by name, by what is to look at or by
when they were searched (click a column heading, as on the **Torrents** page), and paged like it. Each row has the **Change to Auto** or **Change to
Followed**, **Search now** and **Stop following** buttons.

![The Following page: what the grab blocks download by themselves, then one row per followed series or author with its counts, when it was searched and its buttons](images/following.png)

A series' or author's name opens its own page, with the same buttons and what was found for it: each torrent's
format, as MAM's media type (*Comic book*, *Periodical (ebook)* and the like, as on the **Search**
page; a find recorded before media types were kept shows *Audiobook* or *Ebook* until a search sees it again) with the
[quality pill](#finding-and-downloading-books) under it (the information as MAM had it when last found, the formats
against the format lists as they are now; a find recorded before this has none until the next search of its series or author), its size, and,
for a series, its book number. The **Format** filter still has only audiobooks and ebooks. It lists all of it to begin with; the counts at the top, or the
*Show* filter, list instead what is to look at (with what was downloaded from it until it is in the library), what is
not free, selected, in the library, or dismissed.
The list can be limited to ebooks or audiobooks, sorted by title, book number, size or when it was found (click a
column heading; an arrow shows the column sorted by and which way), and paged. A series lists its books by number to
begin with, with the number first, and an author the newest found first. **To look at** on the **Following** page lists what waits to be downloaded or dismissed for every series
and author together, which is what the count on the menu link counts. A find that reaches the library or the
selection queue by another route, such as another follow, an autograb or the **Search** page, leaves **To look at** at
the next Follow run, whether its own follow is searched in that run or not. On both, a torrent's title opens its
details from MAM over the page, as on the **Search** page, with the row's own buttons under the title: **Download**,
**Wedge download** and **Dismiss** act on the find, and close the details. **Close** goes back to the list. Tick several finds
to **Download**, **Wedge download** or **Dismiss** them at once, with the buttons of the bar that stays at the bottom
of the window while finds are ticked. These run in the background, like the bulk actions on the Torrents page: the
page comes back at once and shows their progress above the list, with **Cancel**, which stops after the find it is
on, and when they end, how they went and which finds weren't done, until **Dismiss**. Only the page that started one
shows it. A bulk download waits while another job uses MAM, and stops at the first MAM failure. A dismissed find is
listed under *Show* → *Dismissed*, with **Undo dismiss**, alone or for the ticked ones, to put it back to look at with
its buttons. Whether
it was *not free* isn't kept: it comes back as to look at, and on Auto the next Follow run marks it *not free* again,
or downloads it if a `[[follow.grab]]` block now pays for it.

Once a find is downloaded, its status moves on by itself as on the **Search** page, *Selected*, *Downloading*,
*Downloaded*, *Linked*, and it is linked as soon as qBittorrent has finished it, whether the page stays open or not. A find marked *not free* matched, but none of the
`[[follow.grab]]` blocks pays for it; **Download** or **Wedge download** still takes it. Only a block with
`cost = "free"` turns a torrent down for its cost, so without one nothing is ever not free, and the pages leave
*not free* out. A find waiting in a
format no `[[follow.grab]]` block takes any more, such as an audiobook found before the blocks were limited to
ebooks, is no longer listed or counted; it shows again if a block takes its format again.

A find still waiting (to look at, or *not free*) that no `[[follow.grab]]` block takes any more, such as a book with four
authors once a block has `max_authors = 3`, is removed at the follow's next search that returns its torrent. A search
that reads every page, the first one, one every 30 days and **Search now**, also removes those it didn't return at all,
such as audiobooks after the blocks were limited to ebooks. So after a block is narrowed, **Search now** clears a
follow's list of what no longer fits. Dismissed, selected and owned finds stay. A find that fits again after a block is
widened comes back at the next search that reaches its torrent. A find still waiting in a format **Search for** leaves
out stops being listed at once, and the follow's next search removes it, whether it returns its torrent or not; changed
back before that search, it is listed again. **Search now** puts a
series or author first in line, starts the Follow job and waits for it, so the page comes back with what it
found; a run that takes longer than 15 seconds carries on, and the Jobs page shows when it is done. A run that
didn't get to it, such as one stopped at `max_active_downloads`, says so, and it is searched first in the next one.

What the library already has is never offered: the same torrent, another copy of the same book, or, for a
series, an entry owned in that format and language. Such a book is listed once, as *In the library* (or *Selected*
when it is queued), so a follow's page shows the whole series or author, and its *In the library* count says what is
had. A book found before the library had it, for example before a collection holding it was linked, moves
on to *In the library* at the follow's next search, also when that search no longer reaches its torrent: each search
reads only the newest uploads, and all of them only every 30 days. Each book and format is listed once, however many
uploads of it MAM has, and an extra listing left by an earlier version goes at the next search; a dismissed one stays.
A selected book stays *Selected* only while it is on its way: in the queue, or downloading. Once its torrent is linked,
or linked and then retired for a better copy, it counts as in the library; one whose torrent has gone from
Fetchshelf while the library has the book by another copy moves on to *In the library* at the next run of the Follow
job; and one taken off the queue without being downloaded is dismissed then, so an Auto follow doesn't select it
again. A book in two languages is two books: with `[[follow.grab]]`
blocks that take English and Hungarian, or both chosen under **Languages** on the follow's page, both editions of a series' books are found, each on its own, and the lists get a
**Language** column and filter when their finds are in more than one language. A collection counts for every book it holds, so with a *Discworld 1-40*
ebook collection in the library none of the novels 1 to 40 is offered as an ebook, however many single uploads
MAM has: each is listed once, as already owned. One torrent is listed for each book and format, however many uploads it has. For each series or author
searched, the log says how many torrents MAM returned, how many of them were already in the library or selected,
how many books the rest came to, and how many of those were new.

Each run searches at most `searches_per_run` series or authors (10 by default), each search one or more
requests to MAM: the first search, one every 30 days, and the next one after a series or author is put on *Auto*
(so it selects what it found to look at before) or its languages are changed, reads every page of results (up to 100). It searches each series or author
at most once every `search_again_after` hours (24); the **Following** page and each series' or author's own
page show when it was last searched and when it will be searched again at the earliest. Of the series and authors that
are due, those on *Auto* with finds to look at are searched first, as that search downloads them; then the ones
waiting longest. The Follow job's history
on the Jobs page shows what is coming up: which series and authors the next run searches, how many come due on
each day after that and the run expected to have searched them, and the ones searched last. Fifty series on the page are then each searched once a day,
in five runs. This keeps the number of requests to MAM low. Use
`dry_run = true` first to see in the log what the job would select.

### Series from Audiobookshelf

Series you already had before Fetchshelf, in Audiobookshelf, aren't on the **Series** page and can't be followed
from it. With [`[audiobookshelf]`](configuration.md#audiobookshelf) configured, `audiobookshelf_series` follows
all of them:

```toml
[follow]
audiobookshelf_series = "follow"    # or "auto" to download what is missing
```

Each Follow run then reads Audiobookshelf's series and follows the ones not followed yet, marked *from
Audiobookshelf* on the **Following** page. The books Audiobookshelf has count as owned, so only the missing ones
are listed or downloaded, and the **Series** page shows those series with the entries Audiobookshelf has. A series
you ignore or switch to another mode stays that way, and one you stop following isn't followed again. A large library adds many follows at once; they are
searched `searches_per_run` at a time, so the first rounds take a while. See [series from
Audiobookshelf](configuration.md#series-from-audiobookshelf) for the details.

### Authors and series followed on Hardcover

An author or series followed on Hardcover can be followed here too. With [`[hardcover]`](configuration.md#hardcover)
configured:

```toml
[follow]
hardcover_authors = "follow"    # or "auto" to download what is found
hardcover_series = "follow"
```

Each Follow run then reads what the token's user follows on Hardcover and follows the ones not followed yet, marked
*from Hardcover* on the **Following** page. Each is followed under the name MAM has: the library's spelling when it
has the same author or series, else Hardcover's. When a name is written very differently on MAM, such as a pen name,
the follow finds nothing: after a search that read every page, the **Following** page says *nothing on MAM under this
name* beside it. A `[[follow.hardcover_name]]` block in the configuration then names it as MAM has it, and the follow
moves to that name on the next run:

```toml
[[follow.hardcover_name]]
author = "A. Quill"     # as Hardcover has it
mam = "Ada Quill"       # as MAM has it, or "" to leave it out
```

As with Audiobookshelf, a follow you change keeps your choice, and one you stop following isn't followed again. See
[follows from Hardcover](configuration.md#follows-from-hardcover) for the details.

## Protecting your account

Fetchshelf will not start a download that would break these limits.

| Setting | Default | What it protects |
|---|---|---|
| `min_ratio` | `2` | Your upload/download ratio. A download that would push you below it is skipped. |
| `unsat_buffer` | `10` | Unsatisfied-snatch slots. MAM limits how many torrents you may have snatched but not yet fully seeded. Fetchshelf always leaves this many slots free. |
| `wedge_buffer` | `0` | Freeleech wedges. Fetchshelf never uses a wedge that would leave you with fewer than this many, so you always keep at least this many for your own use. This also applies to **Wedge download** on the Search page. |

Each autograb with a `name`, each `[[hardcover_list]]`, `[[file_list]]` and `[[bookmarks_list]]`, `[follow]` and `[upgrade]` can override `unsat_buffer` and
`wedge_buffer` for what it selects, and `[search]` can override both for downloads from the Search page, such as `unsat_buffer = 0` to let them use
every slot while the jobs keep theirs. The values are checked when a torrent is downloaded, not when it is queued, so after you change them and restart,
they also apply to torrents already waiting on the **Queue** page.

How a run works out how much it may download:

- **Slots:** your unsatisfied limit, minus the torrents already unsatisfied, minus the buffer. That is the
  most torrents one run may select. The Follow job is the exception: a series or author on *Auto* is searched and
  its missing books selected even with no slot free, and they wait on the **Queue** page until one is, while
  `max_active_downloads` in `[follow]` caps how many may wait.
- **Ratio:** free torrents cost nothing, and neither do `wedge` downloads, which use a wedge or wait for one. For
  the others, the size must fit within
  `uploaded / min_ratio − downloaded − data still being downloaded`: the most that can be downloaded while
  the ratio stays at `min_ratio`. With 100 GB uploaded, 40 GB downloaded and `min_ratio = 2`, that is
  10 GB. An account at or below `min_ratio` gets no ratio budget at all. The Download job logs the budget
  at the start of every run.
- **Wedges:** a wedge is used only while more than `wedge_buffer` remain, so you never drop below it.

When a limit is reached, the remaining torrents stay selected on the **Queue** page and are tried on the
next run.

Other safeguards:

- `max_active_downloads` caps, per autograb, list, `[follow]` or `[upgrade]`, how many of its
  selections may wait to be downloaded.
- `ignore_torrents = ["123456"]` lists MAM ids that must never be selected.
- `add_torrents_stopped = true` adds torrents to qBittorrent in the stopped state, so you can review them
  before they start.
- Fetchshelf only removes files it linked itself, plus the `metadata.json`, `metadata.opf`, `series.json` and
  `cover.jpg` (or `.png`, `.webp`) in the book's folder, whoever put them there. It never overwrites another
  torrent's files. Unlink, Clean and Relink leave a file in place when another book in the same folder also
  lists it, and leave those extra files alone in a folder another torrent shares.

Suggested starting point for a new setup: `min_ratio = 2`, `unsat_buffer = 10` or more,
`wedge_buffer = 5`, `cost = "free"` on your first autograb, and `dry_run = true` until the log looks right.

### Seeding torrents until MAM counts them as satisfied

MAM counts a snatch as satisfied once it has been seeded long enough, and a torrent removed from qBittorrent before
then becomes a hit-and-run; see MAM's own rules for the exact requirement. The **Account** page shows MAM's counts,
but not which torrents they are: the lists that say so aren't among the parts of MAM that may be automated. With a
[`[seeding]`](configuration.md#seeding) section, the Seeding job estimates it from qBittorrent's seeding time:

```toml
[seeding]
tag_unsatisfied = "unsatisfied"   # optional: a qBittorrent tag on the torrents that still need seeding
```

Every hour by default, it reads each torrent's seeding time from qBittorrent and compares it with the requirement,
`seed_hours` of seeding within `within_days` of the snatch (72 hours within 30 days unless you set them). It never
asks MAM. Each of Fetchshelf's torrents then looks:

- **satisfied**, once it has seeded long enough; it stays satisfied;
- **unsatisfied**, seeding or not: it still needs seeding, by a date;
- **past the period**, if it never got there in time: MAM likely counts it as a hit-and-run. Seeding it the rest
  can still make up for it.

Where it shows:

- The **Account** page puts the estimate next to MAM's counts, linking to the torrents. The two can differ:
  snatches from outside Fetchshelf or another client, torrents Fetchshelf only has as metadata, and seeding time
  counted differently by MAM. MAM's counts are what matter.
- The **Torrents** page has a *Seeding* filter, and the *Status* column says how many hours a torrent still
  needs.
- The **Unsats burndown** page (under **Insight**) starts with the same estimate and MAM's counts as the
  **Account** page, when the Seeding job last estimated, and MAM's own unsatisfied count with when it was read. Its
  table, *Projected*, starts from that count at the time MAM was read, and goes on hour by hour, taking off the
  torrents in qBittorrent with MAM as their tracker as qBittorrent's numbers say they are satisfied, or past their
  period, up to and including the first hour the count is at 0. MAM updates its count some time after a torrent is
  satisfied, and counts torrents qBittorrent doesn't have, so the count may not get to 0: the table then stops at its
  last change (four weeks ahead at the most).

  A torrent seeding now is taken to keep seeding until it is satisfied; one not seeding stays unsatisfied until its
  period ends. A count lower than the row before is highlighted, and pointing at it says how many were satisfied, or
  reached the end of their period, since then.
- A torrent's page says how far it has got and by when, from qBittorrent's numbers right then.
- **Unlink** and **Remove from qBittorrent with data** on a torrent that isn't satisfied say so before you confirm.
- The Clean job holds `on_cleaned` back for a retired copy that isn't satisfied, so a qBittorrent rule acting on that
  category can't remove it too early, and the Seeding job applies it once the copy is satisfied.
- `tag_unsatisfied` puts a tag on the torrents that still need seeding and takes it off once they don't, so
  qBittorrent's own rules can keep them.
- The `unsatisfied_not_seeding` notification says when a torrent stops seeding before it is satisfied.

### Spending bonus points

MAM's bonus points stop at 99,999; points earned above that are lost. With a [`[bonus]`](configuration.md#bonus)
section, the Bonus job spends them before that happens, every two hours by default: a wedge when one is due,
a VIP top-up if you ask for one, then upload credit, keeping `keep_points` back. Upload credit raises your ratio,
so ratio-cost downloads that wait for budget can start; wedges keep `wedge` costs supplied.

It is worth turning on when the points sit near the cap, or when downloads wait on the **Queue** page for
ratio budget. Without a `[bonus]` section nothing is bought, and the **Account** page says what the points
would buy.

```toml
[bonus]
keep_points = 55000      # keep a wedge's worth, plus 5,000, from upload credit
upload_amounts = [100, 50]
wedge_every = 24         # one wedge a day
dry_run = true           # check the log first, then remove this line
```

Every purchase is listed on the **Events** page, and the **Account** page shows what the next run would buy.

## How finished downloads are organized

Every `link_interval` minutes (default 10), Fetchshelf looks for torrents in
qBittorrent that are 100% complete, finds the matching library and links the wanted files in.

A torrent the Download job added doesn't wait for that. For 24 hours after it was added, Fetchshelf asks
qBittorrent how it is doing, every 10 seconds for a minute after a Download run and then every 30 seconds,
and starts the Link job as soon as it has finished, so it is in the library within a minute of finishing,
whether any page is open or not. This is one request to each qBittorrent for all such torrents together, and
it stops while nothing is downloading. A torrent that takes longer than 24 hours is linked by the Link job's
next scheduled run after it finishes. It needs the background jobs, so it doesn't run without a `mam_id`.

- **Which files.** From each torrent Fetchshelf links the files of at most two formats: the best audio
  format and the best ebook format it contains, where best means earliest in your format lists. The audio
  format comes from `music_types` for Musicology, `radio_types` for Radio and `audio_types` for everything
  else; the ebook format comes from `comic_types` for comics and manga when it is set, and from `ebook_types`
  otherwise. With the default lists, a torrent with both
  `m4b` and `mp3` files gets only its `m4b` files linked, and an audiobook that comes with a PDF gets the
  PDF as well. Other files are left alone.
- **Folder names.** Under `library_dir`:

  | Book | Folder |
  |---|---|
  | In a series | `Author/Series/Series #1 - Title` |
  | Not in a series | `Author/Title` |
  | With an edition | the above plus `, 2nd Edition` |
  | Audiobook with a narrator | the above plus ` {Narrator}` |
  | The same title in another language already there | the above plus ` (Greek)` |

  For example `Brandon Sanderson/Stormlight Archive/Stormlight Archive #1 - The Way of Kings {Michael Kramer}`.
  Set `exclude_narrator_in_library_dir = true` to leave the narrator out. The author is the first author.
  The series number is MAM's. When MAM names the series without a number and the upload's tags have one for that
  series, such as *The Tide Songs #2* for the series *Tide Songs*, the number is taken from the tags. Case
  and a leading *The*, *A* or *An* don't matter, but the tag must name the series itself, and tags giving two
  different numbers are ignored.
  A torrent with no author cannot be linked and shows up on the **Errors** page, where **Edit** adds one.
  When MAM gives no author but the title ends in "by" and a name, such as *Exploitation Film Posters by Graham
  Marsh*, that name is taken as the author and removed from the title. Only a name of two to four capitalized
  words counts, so titles like *Stand by Me* or *Murder by the Book* are left alone.

  A book in two languages is two books. When an edition in another language already has the plain folder, such as
  *Gamma* in English, the new one goes into `Gamma (Greek)`, so the two don't share a folder and Audiobookshelf sees
  two books. `language_in_folder = "other"` on the library marks every book not in your first language instead,
  whichever edition came first (see [languages in folder names](configuration.md#languages-in-folder-names)).
- **Multi-disc audiobooks.** Files in sub-folders named like `CD 1`, `Disc 2` or `Disk 3` go into a
  `Disc N` folder. Tracks outside the disc folders go into one more `Disc N` folder after the last, so that
  Audiobookshelf plays the discs in order (it sorts by disc only when every track has one, and otherwise puts every
  disc's first track first). Other folder structure is flattened.
- **Files with the same name.** When flattening would give two files of one torrent the same name (compared
  ignoring case), their sub-folder names go in front: `Part 1/01.mp3` and `Part 2/01.mp3` become
  `Part 1 - 01.mp3` and `Part 2 - 01.mp3`. When a different file of the same name is already in the book's folder,
  such as another upload of the same book, the new one is placed as `name (2).ext`. A file
  of the same size already there counts as the same file and is left as it is.
- **Interrupted copies.** A copy is written under a hidden temporary name and renamed when complete, so a copy
  cut off by a restart or a full disk never sits in the library looking complete.
- **Metadata files.** A `metadata.json` next to the files of every book, whatever its media type, and a
  `metadata.opf` in libraries that ask for one. See below.
- **Looking torrents up on MAM.** A torrent Fetchshelf doesn't know yet is looked up on MAM by its
  info-hash, to get its title, authors and series. A run makes at most 200 such lookups. Pointed at a
  qBittorrent that already holds thousands of books, Fetchshelf works through them over several runs,
  200 every `link_interval` minutes, while books it already knows keep being linked as usual.

### `metadata.json`

Every book folder gets a `metadata.json` file describing the book, built from MAM's information about the
torrent, unless its library sets `metadata_json = false`. It is plain JSON, so any program can read it: use it to search or catalogue your library, feed a
script, import into another app, or just look up what a folder is. Audiobookshelf reads it as it is. For
example:

```json
{
  "authors": [
    "Brandon Sanderson"
  ],
  "narrators": [],
  "series": [
    "Stormlight Archive #1"
  ],
  "title": "The Way of Kings",
  "subtitle": null,
  "description": "The first book of The Stormlight Archive.",
  "isbn": "9780765326355",
  "asin": null,
  "tags": [],
  "genres": [
    "Fantasy"
  ],
  "language": "English",
  "explicit": false,
  "abridged": false
}
```

| Field | Contents |
|---|---|
| `authors`, `narrators` | Lists of names. `narrators` is empty for anything that is not read aloud. |
| `series` | Each series with its number, such as `Stormlight Archive #1`. |
| `title`, `subtitle` | A title with a colon is split at the colon, unless the part before it is shorter than 4 characters. |
| `description` | The torrent's description on MAM. |
| `isbn`, `asin` | When MAM has them; otherwise `null`. |
| `genres` | The torrent's MAM category and genres, such as `Fantasy` or `Science Fiction`. With [`genres = true`](#sorting-books-by-genre), the genres have MAM's names, such as `Politics/Sociology`, and `Fiction` or `Nonfiction` is one more. |
| `tags` | `LGBT` when MAM flags the torrent so; otherwise empty. |
| `language` | The language, such as `English`. |
| `explicit`, `abridged` | From MAM's flags. |

### `metadata.opf`

Calibre keeps a `metadata.opf` next to each of its books, and imports one it finds next to a book. To get
one in every book folder of a library, set `metadata_opf = true` on that `[[library]]`. Leave out
`metadata.json` with `metadata_json = false` if no app of yours reads it. Set either at the top of the file
instead to change it for every library that doesn't set its own:

```toml
[[library]]
name = "Ebooks"
category = "ebooks"
library_dir = "/books/calibre-ingest"
metadata_opf = true
metadata_json = false
```

The file is an OPF 2.0 package with only metadata, the way Calibre writes it. Audiobookshelf reads it too.
For example:

```xml
<?xml version="1.0" encoding="utf-8"?>
<package unique-identifier="mam_id" version="2.0" xmlns="http://www.idpf.org/2007/opf">
  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
    <dc:identifier id="mam_id" opf:scheme="MAM">123456</dc:identifier>
    <dc:title>The Way of Kings</dc:title>
    <dc:creator opf:role="aut">Brandon Sanderson</dc:creator>
    <dc:creator opf:role="nrt">Michael Kramer</dc:creator>
    <dc:description>The first book of The Stormlight Archive.</dc:description>
    <dc:language>eng</dc:language>
    <dc:identifier opf:scheme="ISBN">9780765326355</dc:identifier>
    <dc:subject>Fantasy</dc:subject>
    <meta name="calibre:series" content="Stormlight Archive" />
    <meta name="calibre:series_index" content="1" />
  </metadata>
</package>
```

| Element | Contents |
|---|---|
| `dc:title` | The full title, subtitle included: Calibre has no separate subtitle. |
| `dc:creator` | The authors (`aut`), then the narrators (`nrt`). Calibre takes the authors; Audiobookshelf both. |
| `dc:description` | The torrent's description on MAM. Left out when there is none. |
| `dc:language` | The language as a three-letter ISO 639 code, such as `eng` or `deu`. Left out for MAM's *Other*. |
| `dc:identifier` | The MAM torrent id, and the ISBN and ASIN when MAM has them. Calibre shows them as `mam:`, `isbn:` and `asin:` identifiers. |
| `dc:subject` | The same genres as in `metadata.json`. Calibre shows them as tags. |
| `calibre:series`, `calibre:series_index` | Each series, with the first number of its entry. Calibre uses the first series. |

### When the metadata files are written and removed

The files are rewritten when you **Refresh and relink** a book, and removed with the book's other files when
a better copy replaces it or you **Unlink** it, unless another torrent still uses the same folder. With the
`no_link` method no files are placed, so no metadata files are written either. Changing `metadata_json` or
`metadata_opf` affects books linked from then on; to apply it to books already in the library, use **Relink
selected** on the **Torrents** page.

### Covers

A torrent's cover is whatever image the upload has, and Fetchshelf links only a book's audio or ebook files, not its
images. Audiobookshelf then uses a cover embedded in the files, or finds one itself; file browsers and some readers
show none.

With `covers` set to a number, such as `covers = 20`, the Link job writes a cover image into the folder of every
linked book that has no image file, under any name: `cover.jpg`, or `cover.png` or `cover.webp` for those types. A
cover put there by you, by Audiobookshelf or by an earlier run is never replaced. The cover comes from:

1. **The book's own files**, first: the cover inside an EPUB (or the one picture of its first page, when it names no
   cover and that page shows nothing else), the cover a MOBI, AZW or AZW3 file names, the first
   page of a CBZ or CBR comic, the picture embedded in an m4b, m4a or mp3 audiobook, or the picture filling a PDF's first page. This costs no request, so it isn't limited by the number, but each Link
   run spends at most about 20 seconds on it: a large library is filled in over a few runs, and the Link job never
   takes much longer than it did.
2. **Hardcover**, when the files have none and a [`[hardcover]`](configuration.md#hardcover) token is set: first the
   edition with the book's ISBN (or an audiobook's ASIN), then a search by title and first author. A search hit is
   only taken when its title and one of its authors are the book's, so a book of the same name by someone else, or a
   box set, isn't. Middle initials don't count: "Steve J McHugh" on MAM is "Steve McHugh" on Hardcover. The image comes from Hardcover's image host only, and the token is never sent there.
3. **Open Library**, for a book with an ISBN: only the ISBN is sent. No account or key is needed.
4. **Audnexus**, which serves Audible's details, for an audiobook with an ASIN: only the ASIN is sent, and the image
   is fetched from Amazon's image host, never from anywhere else Audnexus names.

At most `covers` books per run get a cover fetched, and the requests are spaced as the services ask (Open Library
allows about 100 lookups in 5 minutes, so one every 3 seconds), so a run with `covers = 100` can take about five
minutes longer. A service that refuses or asks to slow down is left alone for the rest of the run; the books only it
could find wait for the next one. Without Hardcover, a book with neither an ISBN nor an audiobook's ASIN gets no cover
fetched.

With `covers = true` in `[search]`, a search result's details show a cover from the same sources, as the Search page has
no files to read: see [Finding and downloading books](#finding-and-downloading-books). A cover, or the lack of one,
is remembered for an hour, so opening the same result again asks nothing.

The Link job's result says how many covers were written, from where, and how many are left for the next runs. A book is
looked at once: again only after **Refresh** or a relink. A book whose files have no cover, and no source has one for,
is logged and left without one.

A book left without a cover, or with the wrong one, can be given one by hand: **Upload cover** in its details on the
**Books** page takes a JPEG, PNG or WebP image of at most 5 MB and saves it as `cover.jpg` (or `cover.png`,
`cover.webp`) in the book's folder, in place of a cover of that name there. Other images in the folder are left alone,
and a cover the Link job linked from the torrent is replaced, not written over, so the torrent's own file stays as it
was. The new cover shows at once on the Books page and in the OPDS catalog.
A book in a series library has no **Upload cover**, as its folder is the whole series'.

A relink carries the images in the book's folder over to the folder it is placed in, whatever their names: a cover
written or fetched by Fetchshelf, put there by hand or by Audiobookshelf, or a `folder.jpg`. So a cover isn't fetched
again when a book moves, and its old folder doesn't stay behind for an image. A folder another book still uses keeps
its images for that one, and series folders are left as they are.

Series libraries are left out. There, every book of a series is a file in one shared series folder, and a `cover.jpg`
in it would be taken as the cover of them all: the first book's cover would show for the whole series, and the folder
would then count as having one. Comics and manga, which series libraries are mostly for, carry their cover inside the
file anyway, and readers show it per file.

The cover is removed with the book's metadata files.

The [OPDS catalog](#reading-on-an-e-reader-opds) and the [Books page](#browsing-your-books) show a book folder's cover
too, whoever put it there, so PDFs and audiobooks get one in both.

`covers` used to be called `covers_from_mam`, and the old name still works, with a warning in the log to rename it.
The covers used to come from MAM's image server, which isn't among the parts of MAM that its API documentation
authorizes automating; since 2026-11-22 it refuses Fetchshelf, and Fetchshelf no longer asks it for anything.

### Collections

A collection is one torrent holding several books: of one series, such as all of Discworld, or a run of comic issues;
of many series, such as a reading order across a publisher's comics; or of no series at all, such as a bundle of
classics by several authors. Linked as it is, it becomes one "book" in one folder. A collection can instead be split into one book each, placed as a
single download of it would be: its own folder (or, in a series library, its own file in the series folder), its own metadata files as the
library writes them, its own cover, and its own record on the **Torrents** page.

Whether a collection is split is decided, first that applies:

1. **The torrent's own choice:** **Split into its books** on its page, or **Split collections** on the **Torrents**
   page (see below).
2. **Its library's `split_collections`.**
3. **The top-level `split_collections`**, the default for every library that doesn't set its own. It is off unless
   set, so nothing is split until you ask for it.

- **What counts as a collection.** An ebook, comic, manga or periodical torrent whose files fall into at least two
  books, either from MAM's series giving a range such as `1-40`, or from at least three files named after one series and
  a number, such as `Ultimate Spider-Man 033.cbr`, `Ultimate Spider-Man 000.5.cbr`, `Ultimate Six 05 - The
  Ultimates.cbr` or `Doonesbury-1970.cbz`. A book is a sub-folder of the torrent when every file is in one and each
  folder's files share one name (a Calibre export); else the files in one folder that share a name once release tags
  in brackets are left out, so `Saga 001 (Digital).cbz` and `Saga 001.cbr` are one book in two formats, and a
  `Variant Covers` folder's files go with the issues above it. A book the torrent holds twice, with the same title,
  series and number (a series in two folders), is one book, its best copy kept. Disc folders mean one book. Audiobooks aren't split.
- **Reading orders.** When most names start with the book's place in a reading order, a number of one width before
  the name (`001_Nightfall - Year Zero.cbr`, `04417 Hollow House 11.cbr`), and MAM's series gives no range, every book
  with a place goes into one series named after the torrent, numbered by its place, so a library shows the books in
  reading order. The number is left out of the title, and the book's own series stays in it: `001_Nightfall - Year
  Zero` is *Nightfall - Year Zero*, #1 of *Nightfall Reading Order*. A count of files at the end of the torrent's title
  (`… 878 files`) is left out of the series' name. A book whose own name has no place takes its folder's, so the issues
  of `734_Lantern - Long Winter/Lantern v2 #69.cbz` are all #734. A number starting an issue's name there is its order
  in the folder: `746_…/005 Nightfall 138.cbr` is #746.005. Three books of one series among them, read without the
  places, make the torrent a collection.
- **Bundles of unrelated books.** A torrent whose books are mostly named `<Last>, <First> - <Title>` or
  `<First> <Last> - <Title>` (`Austen, Jane - Emma.pdf`), at least three of them and by at least two of the authors MAM
  lists for it, is a collection of books with no series. Each of them has its own author, the one MAM lists, and its title from the
  name; one whose name names no author MAM lists keeps the torrent's authors.
- **Magazine runs.** A torrent of a magazine's issues is a collection when at least three quarters of its books (and at
  least three) are named as issues, and they are different issues. An issue is named by:
  - an issue number: `Lantern Issue 1`, `Issue34`, `No 268 December 2022`, `1967 Issue 1 (November 09)`, or a number
    before a date, as in `Lantern 001 June 2010` or `Lantern 1 Fall 1978`;
  - a volume and number: `v10n04 (Apr 1986)`, `v034n01 [1968-01]`;
  - a year and month: `2013 03`, `1990-01`, `01 Jan 1950`, `10 1927`, or the date first, as in `1953, 10 (October)` and
    `2019 01-02 (Nightfall Stories Book 136)`.

  A double issue, such as `v14n11-12`, `Issue 281-282` or `2013 01-02`, is one book numbered with both
  (`#281-282`). Every issue of a run is numbered the same way, by the first of these that gives each issue a number of
  its own: the issue number, then the year and month (`#1990.01`; a season counts as its first month, fall as 9),
  then the volume and number (`#10.04`). A weekly magazine is therefore numbered by issue, as its months repeat. The
  series is MAM's series when MAM lists exactly one, so a magazine renamed along the way, and its other torrents,
  stay in one series. Otherwise it is the magazine name most issues use, or, when the names have none, the torrent's
  title without its years and words such as *Issues*. An issue's title is its name, with the series in front when the
  name doesn't start with the magazine: `2019 01-02` becomes *Nightfall Stories 2019 01-02*. A book among the issues
  that isn't one, such as an index, is in the series without a number. One magazine in several torrents can be
  numbered one way in one torrent and another way in the next.
- **The Link job's log says how each collection was split**, with the number of books and their series. The possible
  ways are by MAM's series range, as a magazine run (with its numbering), as a series numbered in its file names, as a
  reading order, or as a bundle. A torrent of several books left as one says why. A warning is logged, with a few of
  the names as examples, when the split had to guess:
  - a run whose issues have no numbering that numbers each one on its own (they are then not numbered);
  - issues that mix numberings, such as some with an issue number and some without;
  - books that don't read as issues;
  - several magazine names with no series from MAM;
  - books of a series left without a number while most have one.

  The Library check's **Collection not split** doesn't log these.
- **Each book's details.** The collection's authors, language, category and tags; the book's own title, series number,
  ISBN and description from its epub when it has them (a note of the series at the end of the epub's title, such as
  `(Lantern, #2)`, left out), else its title from its folder or file name (trailing groups in
  brackets, such as a Calibre id `(1019)`, a year `(2014)` or release tags `(Digital)`, and a trailing ` - author` left
  out, though a part of a story such as `(Part 2)` stays), and its number from a leading number in the name (`04 - Mort`),
  the series and number in brackets after the author (`Ada Quill - [Lantern 02] - Saga of Dusk`, a range such as
  `[Lantern 0.1-0.5]` by its first number), a
  number at its end (`Berserk v07`, `Vol. 7`, `Volume 7`, `#7`), a magazine's month and year (`Popular Mechanics
  10 1927` is #1927.10, so its issues sort by date), or a numbered list in MAM's description, which also
  matches a title cut short there. Names with underscores for spaces are read as spaced ones. A folder that names a
  volume gives it to its issues' series: `Daredevil 001` in the folder `Daredevil v2 ½-119` is *Daredevil v2* #1. When MAM gives no series and the series comes from the file names, the torrent's
  title names it instead if it holds every word of it (apart from a volume such as `Vol 1`, and words like "and"), and
  the words it adds name neither a collection ("Complete", "Collection", …), an author nor years:
  files named `Black  White Vol 1 #01.cbr` in *Batman: Black and White* are *Batman: Black and White Vol 1* #1. Files named after another series in
  the same torrent are books of that series: `Ultimate Spider-Man Annual 03` is *Ultimate Spider-Man Annual* #3.
- **The series its books get.** Most of a collection's books are in one series, its main one: MAM's series for a
  range, the series in the file names, the reading order, or the magazine. When the collection's title names an
  edition (*Deluxe Edition*, *Omnibus*, *2nd Edition*, …), the edition goes into that series' name, so a deluxe run
  and the plain one aren't one series with two books of each number: *Lantern (Deluxe Edition)* #1, #2, …, beside
  *Lantern* #1, #2, …. Not when the series' name holds the edition already, and not for a magazine run, where an
  edition is more often a misreading. The books keep the edition, and their folder and file names leave it out when
  the series names it. **Series for its books** on the collection's page chooses another name (see below).
- **Each book picks its own format** from its own files by your `ebook_types` (`comic_types` for comics and manga, when
  set), as the other formats of a collection are
  usually other books, not copies.
- **The books are books everywhere:** the Clean job, duplicates, selection, Hardcover lists, the Follow job, the Series
  page, OPDS and Audiobookshelf see each of them. A book held both from a collection and as a single torrent is two
  copies, and the Clean job keeps the better one, as for any two copies. Two books of one collection are never copies of
  each other, however alike their names, and when several of them match a single torrent's book none is retired. The Upgrade job leaves them alone: they came
  with their collection, and a large one would mean a search for each of its books, so they aren't marked *could be
  upgraded* either.
- **qBittorrent has one torrent, the collection's.** Its category, tags, **Start**, **Stop** and removal are on the
  collection's page, which lists its books; a book's page links back to it. Clean and Unlink act on one book, and apply
  `on_cleaned` or `on_unlinked` to the torrent only when the last of its books goes. **Unlink** on the collection's
  row on the **Torrents** page unlinks all its books.
- **On the Torrents page** a split collection is one row unless you ask for its books (see the **Show books from collections**
  checkbox), so a large collection doesn't fill the list. **Refresh** and **Relink** on a book
  act on the whole collection.
- **One torrent at a time:** every ebook or comic torrent's page has **Split into its books** by **Refresh and relink**,
  whatever the configuration says, ticked as its library's `split_collections` is. Tick or untick it and click **Refresh
  and relink**: the choice is kept for that torrent, overriding its library from then on, also for the Link job and bulk
  **Relink**. Choosing what its library does again makes it follow the library. The page says when the choice is the
  torrent's own: *Chosen for this torrent; the library doesn't split.*
- **Many torrents at once:** tick them on the **Torrents** page, choose under **Split collections** and click **Set
  and relink**:
  - **As the library does** clears each torrent's own choice, so its library's `split_collections` decides again;
  - **Split** splits each one, and **Don't split** links each one as one book. A choice that is what the library does
    anyway isn't kept as the torrent's own.

  Each torrent whose choice changed is then relinked in the background, as **Relink selected** does, with its progress
  above the list. A book's row acts for its collection, once. Audiobooks are passed over. The **Split choice** filter
  finds the torrents: *Override in the torrent* (either way), *Override: Split*, *Override: Don't split*, and *Linked as
  split collection* (split now, whatever decided it).
- **Putting a library back to its `split_collections`:** after torrents of a library were split (or kept whole) one by
  one, filter the **Torrents** page by that **Library** and *Override in the torrent*, tick the box at the top of the
  list's first column (it ticks every row on the page; a larger page size takes in more), choose **As the library
  does** and click **Set and relink**.
- **Collections linked before** stay as one book until you **Relink** them, which splits them when the settings ask for
  it. The [Library check](#checking-the-library) lists them as **Collection not split**, ready to relink. Relinking a split collection that is no longer to be split links it as one book again.
- A book of a collection gets the cover inside its own file, but none is fetched for it: a cover found by its details
  would be the collection's.

**Splitting is a best effort.** How the books of a collection are named, numbered and laid out in folders varies
widely from one uploader to the next, and Fetchshelf goes by what it can read from MAM's details and the file and
folder names. Some collections will not be split as expected: not taken for a collection at all, split into the wrong
books, or given the wrong series, numbers or titles. Look over a collection's books on its page after it is first
split. When they are wrong, there are several ways out:

- **Link it as one book.** Untick **Split into its books** on the collection's page and click **Refresh and relink**
  (or, for several, **Split collections** with **Don't split** on the **Torrents** page). The choice is kept for that
  torrent, so the Link job and bulk **Relink** leave it as one book from then on.
- **Give its books another series.** **Series for its books**, by **Split into its books** on the collection's page,
  names the main series of its books, in place of the one the split reads (and its edition): fill it in and click
  **Refresh and relink**, and the books move to the new series' folder. Books of other series the split found among
  the files, and books edited by hand, keep theirs; numbers and titles stay. The name is kept for that torrent, also
  for the Link job and bulk **Relink**, and the page says so under the field. To keep a collection's series without
  its edition, enter the plain name. Empty the field and **Refresh and relink** to go back to the split's own name. A
  bundle of unrelated books has no series to name.
- **Correct a book by hand.** **Edit** on a book's page changes its title, series, number and other details, and
  **Refresh and relink** then moves it to match. Details edited by hand are kept when the collection is relinked.
- **Take out a book that doesn't belong.** **Unlink** on the book's page removes just that book from the library,
  such as an extra, a preview or a variant cover that came out as a book of its own. Relinking the collection links
  it again, as it does every book of the collection.
- **Find what went wrong.** The **Library check** lists library folders that no record knows of and records whose
  files are gone, which is where a collection that was split, then linked again differently, can leave things behind.

### Better formats replace worse ones

Your format lists (`audio_types`, `ebook_types`, `comic_types`, `music_types` and `radio_types`) are in order of
preference. If two copies of the same book are linked, the one whose format comes earlier in the list is
kept. Between audiobooks in the same format, the higher bitrate is kept, read from the files' headers (bitrates within
5% of each other count as the same); otherwise, and when a file's headers can't be read, ties go to the larger copy. A copy is ranked by the format it was linked in, with its library's own
`audio_types`, `ebook_types` or `comic_types` when the library sets them; when the copies were linked into libraries with
different lists, all of them are ranked with the top-level list instead. With `ebook_types = ["epub", "pdf"]`, an
epub replaces a pdf of the same book.

Two audiobook copies whose lengths differ by more than 10% are left alone: they may be an abridged and an unabridged
recording, or one may be missing files. The Clean job logs them on each run, and **Unlink** on either's page takes
one out by hand.

Two torrents count as **the same book** when their titles match, they have the same media type (ebooks and
comics count as one), language and edition number, they share an author, and they share a narrator or both have none.
Only edition numbers keep copies apart: a *2nd Edition* and a *3rd Edition* are two books, and so are a *2nd Edition*
and a copy without an edition. An edition without a number, such as *UK Edition*, *Revised Edition*, *Illustrated
Edition* or *2020 Edition*, and an anniversary edition, such as *30th Anniversary Edition*, count as the same book as
each other and as a copy without an edition, so Clean keeps the better of them.
Titles are compared ignoring case, accents on Latin letters, punctuation, a leading *The*, *A* or *An*, and the
words *Volume* and *Vol*; titles in other scripts, such as Cyrillic, Greek, Arabic, Hebrew, Chinese, Japanese or
Korean, are compared letter for letter. Author and narrator names are compared ignoring case, spacing,
punctuation and accents, so *J. R. R. Tolkien* and *J.R.R. Tolkien* are the same author. The same rule decides
what a new download duplicates (see the **Duplicates** page).

The replaced copy has its linked files, its folder and the series and author folders above it (if empty),
its cover and its metadata files removed, is
tagged or moved in qBittorrent according to `on_cleaned`, and is marked *replaced* on its torrent page. Its *Cleaned* event on the
**Events** page names the better copy, with its format and a link to it. When the better copy
was linked into the same folder, `cover.jpg` and the metadata files stay, since they now belong to it. The
downloaded data itself is not deleted.

The Link job leaves a replaced torrent alone. To bring one back, for example after removing the better
copy, use **Refresh and relink** on its page or **Relink selected** on the **Torrents** page: it is linked
again and no longer marked replaced. If the better copy is still linked, the next Clean retires it again.

#### Finding better copies

A better copy is found by any search: an autograb, a list, the Follow job or the Search page. Such a
download is logged as *selected as a better copy than the library's*. To look for better copies on purpose:

- **Could be upgraded**, under *Problems* on the **Torrents** page, lists the linked books whose format isn't
  the first in its list (the library's own list when it sets one), such as an mp3 audiobook when `audio_types` starts with m4b. Each shows its format and
  the preferred one: *(mp3; m4b preferred)*. *Any problem* leaves them out; a worse format is no problem.
- A book's own page shows the same, with **Look for a better copy**: a Search page search for its title and
  first author, in the book's language.
- The **Upgrade** job, with an [`[upgrade]`](configuration.md#upgrade) section, searches MAM for each such book
  in turn and selects a better copy of the same book when one is there:

  ```toml
  [upgrade]
  libraries = ["Audiobooks"]   # optional: only these libraries
  ```

  It searches at most `searches_per_run` books per run (20), and each book at most once every
  `search_again_after` days (30), whether a better copy was found or not. The better copy gets the old copy's
  qBittorrent category when that is a library's, so it lands in the same library. Without `[[upgrade.grab]]`
  blocks it only takes free copies (VIP, freeleech or personal freeleech): a book already in the library is
  worth a better copy, but rarely worth ratio or a wedge. Add blocks with another `cost` to change that.

  The Upgrade job's history on the Jobs page shows what is coming up: the books the next run searches, how many
  come due on each day after that and the run expected to have searched them all, and the books searched last. Each
  book's page says when it was last searched and when it is due again, and a run that finds nothing due says when
  the next books are. The forecast assumes every run searches `searches_per_run` books: a run with no unsatisfied-snatch
  slots to spare searches none, and the rest wait.

  The Jobs page names the books a run searched, and each run leaves an *Upgrade run* event on the **Events** page with
  the same result, so the runs before the last one can be looked up there. The log has one line per book: the search sent to MAM, the
  book's language and linked format, how many results came back, how many of them were not known to Fetchshelf
  yet, the same book, and in a better format, and what became of the best one. With `FETCHSHELF_LOG=debug`, every
  result also gets a line saying why it was passed over: already known, not the same book, or not in a better
  format. When a run searches nothing, the Jobs page says why, for example that no book is due a search yet. A
  dry run (`dry_run = true`) doesn't record the search, so each dry run searches the same books again, which
  makes it the way to try out `[[upgrade.grab]]` blocks.

### Unlinking a book you don't want

To take a book out of your library while qBittorrent keeps seeding it, use **Unlink** on its torrent page,
or tick several on the **Torrents** page and choose **Unlink selected**. Fetchshelf then:

- removes the files it linked, `cover.jpg` and the metadata files (unless another torrent shares the folder),
  and the folder if that leaves it empty, along with series and author folders left empty, and deletes the
  book's Audiobookshelf item;
- applies `on_unlinked` to the torrent in qBittorrent, if you set it;
- keeps its record, marked *unlinked*, so the book still counts as one you have and is not downloaded again;
- leaves it alone in later Link runs, whatever its category.

The downloaded data is not touched. To bring the book back, use **Refresh and relink** on its page or
**Relink selected** on the **Torrents** page. **Remove record** is not the same: Fetchshelf then forgets the
book, and the next Link run links it again if a library still accepts it.

### When the folder no longer matches

If a book's metadata changes, or you change the configuration, the folder where it should be can differ
from where it is. The torrent is then flagged with a badge in the *Status* column on the **Torrents** page:

- **No library:** no library accepts the torrent any more. A torrent Fetchshelf knows but has never linked,
  such as one that was already in qBittorrent under another category, gets this flag too, and the log says
  which category it has. Give it a library's category with **Set category** and the next Link run links it.
- **Different library:** it now belongs in another library, for example after a category change, or, with
  [libraries by genre](#sorting-books-by-genre), after its genres or the libraries' genre settings changed.
- **Different folder:** it belongs in the same library, but in a different folder.

Open it and choose **Refresh and relink**, or tick several on the **Torrents** page and choose **Relink
selected**.

**Refresh and relink** links a book again from the download in qBittorrent. It picks the library from the
torrent's current category, save path and tags, and its genres when libraries ask for them, removes the files Fetchshelf placed before, and places the
wanted files in the folder the book's details now call for. It also puts back files that went missing from
the library, for example a folder deleted by hand. Details you edited by hand are kept; only their VIP
status follows MAM. Before touching any file it checks that the torrent is in qBittorrent, that a library
accepts it, and that its files are where qBittorrent says. If anything is missing it says so at the top of
the page and changes nothing.

It runs in the background, the way the Torrents page's bulk actions do, so the page comes back at once. A panel at
the top of the page shows how far it has got and updates itself, counting the files as they are placed, or the books
of a collection split into its books. You can leave the page meanwhile; the **Jobs** page lists it too. It waits while the Link or
Clean job or a bulk action works on library files, and **Cancel** stops it until it starts. When it ends, the page
reloads by itself to show the changes, and the panel says how it went until you **Dismiss** it. A book of a collection shows
its collection's on its page as well.

**Refresh** on its own only updates the details from MAM, without moving files, and replaces details you
edited by hand with MAM's.

## Using the web interface

There is no login. See [Security and privacy](#security-and-privacy).

The top bar holds four sections, and at the right the theme menu. A section opens its first page, and its pages are
listed on a second bar under the top bar while one of them is open. The home page is **Books**:

- **Library:** **Books**, **Following** when it applies, **Series**, **Lists** when it applies, and **Library check**.
- **Search MAM:** the search page, with no second bar.
- **Manage:** **Torrents**, **Queue**, **Jobs**, **Errors**, **Duplicates** and **Config**.
- **Insight:** **Account** when `mam_id` is set, **Events**, **Statistics**, **Unsats burndown** with a `[seeding]`
  section and, when `mam_id` is set, **MAM API stats**.

That is the default. [`menu`](configuration.md#the-menu) puts the sections and pages in another order, under other
names or labels, with the pages it leaves out in a last section, **Others**, and
[`home_page`](configuration.md#the-home-page) makes another page the home page. This guide describes the default.

A count on a page's link says something needs a look (**Errors**, **Following**, **Library check**), and its
section's link carries the sum, so it shows from every page. The theme menu offers four themes and **Match system**,
the default, which follows the device's light or dark setting. A pill in the bar names the jobs running, on every
page. On a phone the second bar scrolls sideways.

Each page starts with a short explanation, shown in full on the first visit and folded to one line after that. At
the bottom of every page are the Fetchshelf version and the keyboard shortcuts: <kbd>/</kbd> goes to the search box
of Search, Torrents, Books, Series, Following, Queue and Duplicates, and <kbd>g</kbd> then a letter to a page (<kbd>?</kbd> shows the list).

The lists' filters work alike: a dropdown applies as soon as something is chosen, and **Clear filters** is shown beside
them while one is in use. It keeps the search text, the sort and the page size. A list left empty by its filters says so,
with the same link, or **Clear the search** when only a search is in use.

| Page | What it is for |
|---|---|
| **Search MAM** | Search MAM and download books by hand. |
| **Jobs** | Every background job, in three groups (standard jobs, the jobs that come with a section of the configuration, and one per `[[autograb]]`), with its last run, how long it took and what it did, when it runs next, and a **Run now** or **Cancel** button. Updates live. Each job's name opens its history. Above them, the account's main numbers; at the end of the second group, the kinds of job that are not configured. |
| **Account** | The MAM account's numbers, and how much Fetchshelf may still download, select and spend. Only in the menu when `mam_id` is set. |
| **Statistics** | Totals of the library, and what was grabbed month by month and by whom. |
| **Unsats burndown** | MAM's own count of unsatisfied torrents going forward, hour by hour from when it was read until it gets to 0, with the hours where seeding completes highlighted. Only in the menu with a `[seeding]` section. See [Seeding torrents until MAM counts them as satisfied](#seeding-torrents-until-mam-counts-them-as-satisfied). |
| **MAM API stats** | Every call Fetchshelf made to MAM, as a chart and a table, to see the pattern behind a 429 (too many requests). Only in the menu when `mam_id` is set. See [MAM API](#mam-api). |
| **Queue** | Torrents that are chosen and not yet finished downloading, in the queue's order: those downloading first, then those waiting, numbered in the order the Download job starts them, each with its media type and size. Above them: how many there are and their size, split into those waiting, those paused and those downloading, and the queue by cost, by media type and by what picked it; with MAM set up, the account's numbers as on the **Jobs** page, and how many of those waiting they would let the Download job start. **Grabbed by**, **State** (*Waiting*, *Paused*, *Downloading*) and **Cost** show only some of the rows, 100 to a page, and **Clear filters** shows them all again. With a MAM account, **Why it waits** says what the next Download run would do with each waiting row (see [Why a torrent waits](#why-a-torrent-waits)). Click **#** for the queue's order, or **Title**, **Media type**, **Size** or **Cost** to sort by them. A title opens what Fetchshelf stored about the torrent when it was picked, with **Open on MAM**. Under each title is what picked it: an autograb by its name, a list as *List: name*, and following as *Follow: name*. See [The queue's order](#the-queues-order). |
| **Torrents** | Every torrent Fetchshelf knows. |
| **Books** (home) | Every linked book, audiobooks included, to find one and open it in Audiobookshelf or download it. See [Browsing your books](#browsing-your-books). |
| **Series** | Every series in the library, with its missing books; with a `[follow]` section, buttons to follow it, set it to Auto or ignore it. It lists the series not ignored unless **All series** or **Ignored** is chosen. |
| **Following** | The series and authors on Auto or followed, each with a page of what was found for it, and **To look at**, what waits to be downloaded or dismissed for all of them. Only in the menu with a `[follow]` section, with a count of the finds to look at. |
| **Events** | A log of what happened: grabbed, linked, cleaned, unlinked, updated, removed from MAM, deleted from a library by the Library check, bonus points spent, and each Upgrade run with what it did. |
| **Errors** | Jobs that keep failing, and the torrents and books the Download, Link, Clean, list, Follow, Upgrade and Audiobookshelf jobs couldn't handle. A count on its menu link says when something needs attention. |
| **Library check** | What the last Library check found: folders and files no book points at, books whose folder or files are gone, and collections linked as one book that their library would split. Under **Library**, with a count of the findings when there are any. |
| **Duplicates** | Torrents skipped because you already have or have selected the same book. |
| **Lists** | The books on your Hardcover lists and list files, and your MAM bookmarks, with what was found for each. Only in the menu when a `[[hardcover_list]]`, `[[file_list]]` or `[[bookmarks_list]]` is configured. |
| **Config** | A read-only view of the active configuration, with secrets hidden, and a **Send a test message** button for each `[[notify]]` block. |

### Account

The numbers every safety rule works from, and what Fetchshelf works out from them. When nothing is being
downloaded, the answer is usually here.

![The Account page: the account's numbers as MAM last gave them, and its snatches by kind](images/account.png)

The page shows what MAM said at its last read, with the time of that read. Fetchshelf reads the account once when it
starts, and the autograb, list and Download jobs read it on every run, so the page itself doesn't call MAM. **Refresh
from MAM** reads it again. Only one job talks to MAM at a time; if one is busy, Refresh waits a few seconds
and then says which job it is, leaving the numbers as they were. Until something has read the account after
a restart, a note takes the place of **From MAM** and **What Fetchshelf works out from it**; **Over time**,
**Bonus points** and **Connection to MAM** still show what Fetchshelf has kept.

**From MAM:** the account's name and class, ratio, uploaded and downloaded, unsatisfied snatches in use out
of the limit, wedges, and bonus points. Below them, **Snatches** lists every kind of snatch MAM counts, with
MAM's own labels, the count and the size. Three kinds are shown first as warnings when there are any, with a
link to the account's snatch lists on MAM: *Not Seeding - H&R - Not Yet Satisfied* (hit-and-runs), *Not Seeding - Not
Yet Satisfied*, which turn into hit-and-runs if left, and *Important Tracker Errors*. MAM keeps counting a tracker
error for 48 hours after it last occurred, so that warning stays for up to two days after the cause is fixed. With a `[seeding]` section, a
line below gives Fetchshelf's own estimate of which of its torrents those are (see
[Seeding torrents until MAM counts them as satisfied](#seeding-torrents-until-mam-counts-them-as-satisfied)).

**What Fetchshelf works out from it**, each with its formula:

- **Ratio budget:** how much more ratio-cost downloading `min_ratio` allows: uploaded / `min_ratio` −
  downloaded − torrents started but not finished at a cost that spends ratio and without a wedge, which MAM
  doesn't count as downloaded yet. At 0, the ratio is at or below `min_ratio`, and only free torrents and
  `wedge` downloads start.
- **Slots to start:** how many more torrents the Download job may start: the unsatisfied-snatch limit − those in
  use − `unsat_buffer`. An autograb, list, Follow or Upgrade with its own `unsat_buffer`, and the Search page with
  `[search] unsat_buffer`, gets a line of its own. These slots decide when a torrent starts, not what is selected.
- **Room in the queue:** how many more torrents a block may queue: its `max_active_downloads` − those it has
  waiting. Every autograb has a line, with 20 when it sets none (the autograbs without a name share one); a list,
  Follow or Upgrade has one when it sets `max_active_downloads`, and otherwise queues everything it matches.
- **Wedges to spend:** wedges − `wedge_buffer`, and a line for each block with its own `wedge_buffer`, and for the
  Search page with `[search] wedge_buffer`.
- **Queue:** how many torrents wait on the **Queue** page, and how many of them these numbers would let
  the Download job start. An estimate: the Download job also skips torrents that are already in qBittorrent
  or no longer free.

**Over time:** Fetchshelf keeps one snapshot of the account a day: the last time any job read it that day,
kept for two years. Nothing extra is asked of MAM, so a day without a read has no snapshot, and the history
starts on the day the version that keeps it first runs. The section shows the last 90 days as small charts of
the ratio, the upload, the bonus points, the wedges and the unsatisfied snatches, a gap marking a day without a
snapshot. Below them, a
table gives each month's last snapshot with the change since the month before: uploaded, downloaded and bonus
points. **Download every day as CSV** downloads every snapshot kept.

**Bonus points:** with a `[bonus]` section, its settings, what the next run of the Bonus job would buy from
the points as last read and why it would stop there, when the next wedge is due, and the last purchases.
Without one, how much upload credit the points would buy. See
[Spending bonus points](#spending-bonus-points).

**Connection to MAM:** when MAM last answered, whether MAM can reach the torrent client, and the last time MAM
refused the session (HTTP 403) or the account (HTTP 406). After a 403, Fetchshelf stops calling MAM for 30
minutes, and after a 429 for a minute; the page says until when, and why. A 403 usually means `mam_id` was
invalidated or is locked to another IP address: fix `mam_id` and restart Fetchshelf to resume sooner. A 429
needs nothing: the calls resume by themselves.

The **Jobs** page shows the ratio, the unsatisfied snatches, the wedges and the ratio budget above the job
list, with the pause notice when MAM calls are paused, and a link here.

### Statistics

Totals from what Fetchshelf has recorded, worked out at most once a minute:

- **Library:** how many books, and the size of their linked files; the books by media type, by language, by library
  and by format (the one the Link job chose, such as m4b or epub; a book linked in both an audio and an ebook format
  counts under each); and the books added in each of the last 12 months.
- **Downloads:** the torrents grabbed in each of the last 12 months, by what they cost: freeleech, VIP, personal
  freeleech, a wedge spent, or ratio; the size of what was grabbed, ratio against free; and which autograb, list,
  follow or other part of Fetchshelf grabbed them. A grabber no longer in the configuration shows as *Other*.
- **Jobs:** each job's runs in the last 30 days, with how many failed and how many ended with some items failed.
  Each job's name opens its history.

![The Statistics page: the library's books by media type, language, library and format, and the books added each month](images/statistics.png)

Months are calendar months in UTC. The ratio, upload and bonus points over time are on the **Account** page. For a
monitoring system such as Prometheus and Grafana, see [`metrics`](configuration.md#prometheus-metrics).

### MAM API

Every request Fetchshelf sends to MAM is recorded: when it started, how long it took, what MAM answered (the HTTP
status, or why there was no answer) and which job made it. A request sent again after a 502, 503 or 504, or after no
answer, counts as two calls. The calls are kept for 30 days. A long list, such as a bookmarks or freeleech autograb,
a `[[bookmarks_list]]` or a follow's first search, is read 1,000 results to a call.

![The MAM API page showing 24 hours in half-hour bars, with red lines for answers that were errors, and below it the statistics of the window](images/mam-api-day-by-half-hour.png)

- **The chart** counts the calls in each interval of 1, 10 or 30 minutes (**Group by**) over 1, 6 or 24 hours
  (**Show**). Each call MAM answered with a 4xx or 5xx is a red line, and each call without an answer a dashed red line.
  Pointing at a bar shows how many calls it holds, to what and by whom; pointing at a line shows that call. Below the
  chart, the arrows move a window back or forward. The latest window refreshes itself every 15 seconds.
- **In this window:** the number of calls, how many were answered with an error, the 429s and the last one, the most
  calls within any one minute and any ten minutes, the shortest gap between two calls, and how long MAM took to answer;
  then the calls by endpoint and by the job that made them. A call made by a page, such as a search on the Search
  page, shows as *No job (a page)*.
- **Calls:** every call in the window, newest first, up to 500.

### Selected

Shows each queued torrent with its cost, category, tags, what chose it (an autograb, a list, Follow, Upgrade
or the Search page), and when it was queued and started. A started torrent stays until its download finishes. You can remove entries, or change a queued torrent's cost,
category and tags before it starts. The cost can be changed to *Ratio*, *Wedge if one is left* or *Wedge* (the
`ratio`, `try_wedge` and `wedge` costs from the configuration); the free costs only record what MAM
reported, so they cannot be chosen by hand.

#### The queue's order

The queue is the backlog. An autograb, list, Follow or Upgrade run queues everything it matches, up to its block's
`max_active_downloads` (20 for an autograb that sets none), whether or not the account could download it now; the
Download job decides when each starts. A list book whose torrent waits says so on the list's page, as *Queued (number
12 of 40)* or *Queued, paused*, with a link to its row and, on the link, why it waits. Its torrent can still be swapped
for another with **Match by hand**, which takes the old one off the queue; **Remove selected** on the **Queue** page
gives the book back to its list, which searches for it again.

The Download job starts the waiting torrents from number 1 down, as far as the account allows: a torrent it can't
start yet, for want of an unsatisfied-snatch slot, ratio or a wedge, stays in its place and the job goes on to the
next. A torrent picked by hand (the Search page, or **Download** on a list's page or the **Following** page) goes in
at the top, as someone is waiting for it; one a job picks goes in at the bottom.

- **Moving rows:** each waiting row's arrows move it to the top, one place up, one place down or to the bottom.
  **Move to top** and **Move to bottom** under the list move the ticked rows, keeping their order among themselves.
- **Pausing:** **Pause** holds a waiting torrent back: it keeps its place, the Download job leaves it, and **Resume**
  lets it go again. A paused row is dimmed and says when it was paused. A paused torrent still counts for its
  block's `max_active_downloads`, so pausing a list's torrents doesn't make room for more of them; **Remove selected**
  gives a book back to its list. Picking a paused torrent again by hand says it is already in the queue, paused.
- **Finding rows:** the box above the list searches titles and authors: every word must be in them, and case and accents
  don't matter. It combines with the filters beside it: **Grabbed by**, state, media type and cost.
- **Every row the filters match:** with a filter or a search set, or more rows than one page shows, the bar under the list offers
  **All … matching the filters**. Ticked, **Move to top**, **Move to bottom**, **Pause**, **Resume** and **Remove selected** take every
  matching row, on every page: to pause everything a list picked, choose it under **Grabbed by**, tick a row, tick
  **All … matching the filters**, and press **Pause**. **Remove selected** then asks with the number it will remove.

A torrent that has started is in qBittorrent, and is paused or resumed there.

A book can reach the library by another route while its torrent waits: picked by hand, found by another list, or
linked from another copy. At the start of each run, before anything is asked of MAM, the Download job takes off the
queue every waiting torrent, paused ones too, whose book the library now has as good or better, by the same rule as
when it was picked. It is listed on the **Duplicates** page, a list book waiting on it says *In the library*, and the
run's result on the **Jobs** page says how many were taken off.

#### Why a torrent waits

With a MAM account (`mam_id`), the **Why it waits** column says what the next Download run would do with each
waiting torrent. It goes through the queue from number 1 with the Download job's own checks, against the account as
MAM last gave it; nothing is asked of MAM for it. When more than one thing holds a torrent back, the column names the
hardest to get past: a missing wedge first, as wedges have to be bought, while slots free up and the ratio budget
grows with time.

- *Starts at the next Download run.*
- *No wedge to spare (2 left, wedge_buffer 3).* Only for a torrent with the `wedge` cost; more wedges can be bought
  with bonus points.
- *No unsat slot (38/40, unsat_buffer 10).* No unsatisfied-snatch slot is free. A slot frees up when a torrent
  reaches its seeding time. The `unsat_buffer` named is that of the block that picked the torrent.
- *Over the ratio budget (1.2 GiB left, needs 3.4 GiB, min_ratio 2).* The budget grows with what the account
  uploads; a wedge cost (**Update**) downloads it without spending ratio.
- *Behind the 3 above it; then …*: by the account alone it would start, but the torrents above it take what is left.
  Moving it up lets it go first.
- *Paused*, until **Resume**.

The numbers are those a torrent meets once the torrents above it have taken their share, so two rows waiting for the
same reason can show different numbers. Before the first account read since Fetchshelf started, the column says so;
while MAM calls are paused, it says until when.

Below the reason, a row shows what the last Download run found that only MAM or qBittorrent could say: that the
torrent is *no longer free on MAM*, if it was picked by hand (it waits until it is free again, or until its cost is
changed with **Update**), that it *failed* (with a link to the **Errors** page), or that it was *not reached* because MAM stopped the run at a
torrent above it. Moving, resuming or updating the row clears it, as the next run may find otherwise. Click **Why it
waits** to sort the rows by their reason.

A torrent an autograb, a list, Follow or Upgrade picked for a free cost (VIP, personal or global freeleech) doesn't
wait once it is no longer free: the Download job takes it off the queue, so it doesn't hold a place under the block's
`max_active_downloads`, and says how many it took off in its result line. The block picks it again if it turns free
while its search still finds it. One picked by hand on the **Search**, **Following** or **Lists** page waits, as it
was chosen on purpose. The Download job asks MAM whether such a torrent is still free before fetching its file.

### Torrents

![The Torrents page: every torrent with its title, author and series, format, category, status and when it was added](images/torrents-list.png)

- **Search, sort and filter.** Search by title, author or series. Case and accents do not matter, and with
  several words each must appear somewhere in those, in any order. A torrent's info-hash, as qBittorrent shows it,
  or its first 8 or more characters, finds that torrent. The newest torrents come first; click the **Title**, **Format**, **Category**, **Status** or **Added** heading to sort by it, and click it again to
  reverse the order. The dropdowns in the **Filters** panel below the search box show only some of the
  torrents, and apply as soon as you choose; the browser remembers whether the panel is open:
  - *Status*: *Linked*, or *Not linked*, which covers the four kinds below. *Waiting to be linked* means the
    Link job hasn't linked it yet, because it is still downloading or no library accepts it (then it is also
    flagged *No library*). *Replaced* means the Clean job retired it for a better copy, and *Unlinked by
    hand* that you unlinked it. *Metadata only* is a book recorded with `metadata_only_add`, which Fetchshelf
    never downloads. A collection linked as its books counts as *Linked* while one of its books is, and as
    *Unlinked by hand* once none is.
  - *Library*: the `[[library]]` the torrent was linked into.
  - *qBittorrent category*: the torrent's category in qBittorrent, as of the last Link run or
    **Check qBittorrent**.
  - *Problems*: a library mismatch (the badge in the *Status* column), torrents **Check qBittorrent** found missing
    from qBittorrent, torrents removed from MAM (found by an autograb with
    [`mark_removed`](configuration.md#mark_removed)), or any of these; and, not problems as such, *Could be upgraded*
    and [*Series suggestions*](#series-suggestions).
  - *Media type* and *Language*. Clicking a media type or language in the list does the same.
  - *Fiction* and *Genre*, with [`genres = true`](#sorting-books-by-genre): *Fiction* or *Nonfiction*, and one of MAM's
    genres, or *No genre*. *Neither*, for books MAM gave neither main category, such as ones entered by hand, is offered
    only when there are any. A torrent's page lists its main category and genres, each a link to these filters.
  - **Show books from collections**, a checkbox by the search box, shown once a collection has been
    [split into its books](#collections). Off, the default, each such collection is listed once, marked *collection of
    146 books*, with its books on its page, also when searching or filtering: a search for a book of a collection
    finds it only with the box ticked. Ticked, every book is listed.
  - *Author*, *Narrator* and *Series*: click an author or series name in the list, or an author, narrator
    or series on a torrent's page, to see only that author's, narrator's or series' torrents. The filter
    shows above the list with the name; its **×** drops it. Names are matched the way duplicates are, so
    "J.R.R. Tolkien" and "J. R. R. Tolkien" are one author, and "The Expanse" and "Expanse" one series.

  Searching, sorting and filters combine, and **Clear filters** removes all filters but keeps the search.
  Pages hold 25 torrents; choose 50, 100, 500 or *All* under *Per page*, next to the export links or below
  the list. Your browser remembers the choice for this list. Use the page numbers, **Prev** and **Next** below
  the list to move between pages.
- **Columns.** The columns are *Title* (with authors and series), *Format* (media type and language),
  *Category*, *Status* and *Added*. *Status* is the torrent's state in qBittorrent as of the last check, with
  a badge when a linked book's folder no longer matches your library settings (see
  [When the folder no longer matches](#when-the-folder-no-longer-matches)). An unlinked book has
  *(unlinked)* after its title, and one MAM no longer has *(removed from MAM)* after its status.
  **Edit** on each row opens the metadata editor; **Cancel** there goes back to the torrent without saving.
- **Bulk actions.** Tick rows, then **Clean selected**, **Refresh selected**, **Relink selected**, **Unlink
  selected** or **Remove records**. The last two sit apart at the right of the bar and ask for confirmation first.
  - *Clean* looks for another linked copy of the same book and retires the worse of the two, which can be
    the other copy (see [Better formats replace worse ones](#better-formats-replace-worse-ones)).
    Retiring removes that copy from your library: the hardlinks, copies or symlinks Fetchshelf made, its
    `cover.jpg` and metadata files (unless the kept copy shares the folder), and its folder and the series and
    author folders above it if they are then empty. The downloaded data in qBittorrent is left alone. If no other copy of the book is linked, *Clean*
    does nothing. The Clean job does the same automatically after every link run.
  - *Refresh* re-reads its metadata from MAM. A torrent whose details were edited by hand is skipped and listed
    with the reason; **Refresh** on its own page replaces the edits, after asking.
  - *Relink* does what **Refresh and relink** does on a torrent's page, but with the details Fetchshelf already
    has, without asking MAM. That is what you want after a configuration change, or after **Refresh** or
    **Edit**. When it is done it says above the list how many were relinked and why any were not. One that
    can't be relinked doesn't stop the rest. For fresh details from MAM as well, use **Refresh selected** first.
  - *Unlink* takes the books out of your library and keeps qBittorrent seeding them (see
    [Unlinking a book you don't want](#unlinking-a-book-you-dont-want)). It asks you to confirm first.
  - *Remove* deletes Fetchshelf's record (not the files).
  - **In the background.** Clean, Refresh, Relink, Unlink and Set category run in the background, one torrent
    at a time, so the page comes back at once. A panel above the list shows how far it has got ("Relinking 7 of
    23: *title*", with "(book 37 of 332)" or "(file 37 of 303)" while a torrent's books or files are placed) and updates itself; the **Jobs**
    page lists it too. You can leave the page meanwhile: it keeps going, and the panel still shows it when you
    come back. **Cancel** stops it after the torrent it is on, leaving the rest as they were. A second bulk
    action waits for the first. When one ends, the panel says how it went, with **Reload the list** to see the
    changes, until you **Dismiss** it. A restart of Fetchshelf stops
    one that is running and forgets the panel; what was done to each torrent stays done. A bulk action and the
    Link and Clean jobs take turns, one torrent at a time, so they never work on the same files at once.
  - **Set category**, in the same bar between **Relink selected** and **Unlink selected**, and only when a library
    has a `category` or `extra_categories` is set, gives the ticked torrents one of the qBittorrent categories
    your `[[library]]` blocks use, or one of the `extra_categories` in your configuration, chosen from the
    dropdown. A library's category is how a torrent added outside Fetchshelf, or under another category, gets
    linked: the next Link run picks it up. An `extra_categories` one, marked *no library*, is for torrents that
    belong in no library. Moving an already linked torrent to another library's category marks it with a
    library mismatch; **Relink selected** then moves it. Moving it to a category no library uses marks it
    *No library* and leaves its library files where they are: **Unlink** it first to take it out of the library. In
    qBittorrent, a torrent in Automatic Torrent Management mode also moves its files to the new category's
    save path.
- **Check qBittorrent.** Updates the *Status* column for every torrent, and takes downloads that have
  finished off the **Queue**. Books recorded with
  `metadata_only_add` are skipped: Fetchshelf never downloaded them, so it has no info hash to look up.
- **Export.** **CSV** and **JSON** next to **Check qBittorrent** download the list as it is searched, filtered
  and sorted, every page of it: MAM id, title, authors, narrators, series, media type, language, the linked
  format, the torrent's size in bytes, library, folder, status, and when it was added and last linked, in UTC.
  In the CSV, lists are joined with `; `, and a text that starts with `=`, `+`, `-` or `@` gets a leading `'`,
  so a spreadsheet doesn't take an uploaded title for a formula. The JSON has the same names as keys, with lists
  as arrays.
- **Torrent page.** Click a title for the full details: authors, narrators, series, language, media type,
  its files as MAM lists them (how many, their formats and the total size), where the metadata came from, the
  library folder and linked files, the torrent's own files while qBittorrent has it (folded when there are more than
  20), the qBittorrent state, links to the
  torrent on MAM and, once the book is matched there, in Audiobookshelf, and the torrent's events. Notices
  show a library mismatch, an unlinked book, a book MAM no longer has (with the date that was found; the MAM
  link stays, as MAM may say why) and, for a replaced book, a link to the torrent that replaced it. Actions: **Clean**, **Refresh**, **Refresh and relink**, **Unlink**, **Start** and **Stop** in
  qBittorrent, **Remove from qBittorrent with data**, **Remove record** (which asks first), and, for a replaced book, **Clear
  replaced marker**. While qBittorrent has the torrent, you can also change its category and tags there:
  choose one of your libraries' categories or `extra_categories`, untick a tag to remove it, type new ones
  separated by commas, and press **Set category and tags**. Any other category no library uses is only offered
  when the torrent already has it.
- **Edit.** If MAM's metadata is wrong, **Edit** lets you correct the title, authors, narrators, series
  (one `Name #number` per line), description, ISBN, language, category and flags, and, with
  [`genres = true`](#sorting-books-by-genre), its main category (fiction, nonfiction or neither) and genres. The
  description is shown and edited as plain text; left as it is, MAM's description is kept as MAM wrote it, and one
  written here is used in place of a looked-up one, even with `description = "lookup"`. A changed ISBN must be a valid
  ISBN-10 or ISBN-13 (hyphens and spaces are dropped), or empty; one left as it is is kept even when it isn't valid.
  Everything else MAM said about the torrent, such as its ASIN and file types, is kept. A hand-edited torrent keeps your values
  through link runs, **Refresh and relink**, and autograbs, lists and Follow coming across the
  torrent again; only **Refresh** replaces them with MAM's details, and on a hand-edited torrent it asks first.
  To apply an edit to the library folder, use **Refresh and relink**, which keeps it. What an edit changed is recorded on the
  **Events** page as an update *Edited by hand*.

### Events

An audit log, newest first. Each entry says what happened to which torrent and, for metadata changes, which
fields changed: title, authors, narrators, series, language, category or flags (and the description and ISBN, for an
edit by hand), and whether they were
edited by hand or came from MAM (an autograb, list or Follow coming across a torrent already in the library,
**Refresh**, or a relink). Details longer than 200 characters, such as a long library path, show their first
180 characters and **... more**, which opens the whole text over the page. Events are never edited, so you can
use them to see why something happened. Filter
the list with the dropdowns above it: by event type, by the job that grabbed a torrent (an autograb, a list,
Follow, Upgrade or the Search page), by what a grab cost (*Ratio*, *Wedge*, *VIP*, a freeleech...), by when (the last
24 hours, 7, 30 or 90 days), or by the library that linked it. With the type set to *Updated*, a
further dropdown filters by the field an update changed. With the type set to *Grabbed*, or a cost chosen, each grab
shows its size and a line above the list says how many grabs there are and what they took in all, on every page:
*Ratio* with *Last 30 days* says how much of the ratio the last month's downloads cost, and the job that grabbed them. A choice applies straight away; **Clear filters** shows the whole list again, sorted as it was. Pages hold 25 events; choose 50, 100, 500 or *All* under *Per page* below the list. Your
browser remembers the choice for this list. Use the page numbers, **Prev** and **Next** to move between
pages.

### Errors

![The Errors page with two torrents the Link job couldn't handle, as MAM has no torrent with their info-hash](images/errors.png)

**Jobs that are failing** come first: every job whose latest run failed, with that run's error, since when it
has been failing and how many runs in a row, a link to its history, and **Run now**. A run that was cancelled,
or that Fetchshelf stopped during, doesn't count either way. A job leaves the list as soon as a run succeeds or
finishes with errors (it did its work); there is nothing to remove.
When MAM refuses `mam_id` (HTTP 403) or blocks the account (HTTP 406), every job that talks to MAM fails at
once; those jobs share one line, "MAM refused `mam_id` (HTTP 403) since …", naming them and saying what to do.

Below them, one entry per torrent or book and job, showing the job that ran into the problem, the torrent or
book, the error and when it last failed. Every job tries a failed item again on its next run: the entry is
updated while it keeps failing and disappears once the item succeeds. The jobs that record entries:

- **Download**, **Link** and **Clean**, described below.
- **Snatchlist**: a snatch list row that couldn't be imported, by MAM id, from before snatchlists were removed
  (see [`[[snatchlist]]` (removed)](configuration.md#snatchlist-removed)). Remove them once read.
- **Hardcover list**, **File list** and **Bookmarks list**: a book a list couldn't search MAM for, or a bookmark
  it couldn't handle, linking to its list. A refusal
  from MAM that stops the whole run is a failing job instead, not an entry per book.
- **Follow**: a series or author whose search failed.
- **Upgrade**: a linked book whose search for a better copy failed.
- **Audiobookshelf**: a linked torrent that couldn't be matched to an Audiobookshelf item, such as one with no
  author or in a folder no Audiobookshelf library contains. A book Audiobookshelf hasn't scanned yet is not
  an error and gets no entry.

The list can be narrowed to one job. The Link job tries a failed torrent again on every run: the
entry is updated while it keeps failing and disappears once it links. The exception is *MAM has no torrent
with this info-hash*: such a torrent is usually from another tracker or was removed from MAM, so it is
looked up again only once a day. Remove its entry to have the next run look it up straight away. A queued download whose MAM link
went stale, and couldn't be refreshed, is taken out of the queue instead; **Retry download** puts it back on the
**Queue** page. One that MAM no longer has (deleted or merged) is taken out with that reason and has no
**Retry download**. A download that failed for another reason, such as MAM or qBittorrent not answering, stays
queued for the next run and is listed here with the reason; its entry goes once a later run starts it. A run that MAM
stopped by refusing the account (blocked, too many requests, or a refused session) gets no entry: that concerns the
account, not one torrent, and the job's result and the [MAM refused notification](#getting-notified) say so.
A torrent that couldn't be linked because MAM gives it no author, and that Fetchshelf has no record of yet,
has **Edit**: it opens the metadata editor filled in with MAM's details, and saving with an author added
creates the record. The next Link run then links it.
Tick the entries you have dealt with and use **Remove selected**, which asks for confirmation first.

The **Errors** link in the menu carries a count when something needs attention: the failing jobs, and the
entries recorded or updated in the last day, such as "Errors 3", with what it counts on hover. Older entries
stay on the page but don't keep the count lit.

### Checking the library

Fetchshelf's records and the library folders can drift apart: after going back to a database backup, after files are
moved or deleted by hand, or after a `library_dir` changes. The **Library check** job compares every library's folder
with the records. It runs only when started, with **Run now** on the **Jobs** page or **Run the check** on its page,
as walking a large library on a NAS can take a while. It waits for, and holds off, the Link and Clean jobs while it
walks. Its findings are kept until the next check or a restart, and are on the **Library check** page. While a
check runs, the page shows the previous check's findings with their buttons turned off, as the new findings replace
them when it ends; the page reloads itself then. A check that ends within two seconds, as on a small library, comes
back with its findings straight away. With more than one library, a dropdown above the findings shows
**Any library** or one library's findings only, by its `name`, or by its `library_dir` when it has none.

![The Library check page with one folder no book points at](images/library-check.png)

Tick the findings to act on: a bar with the count and the buttons for those findings stays at the bottom of the window while
any are ticked, as on the **Torrents** page.

| Finding | Means | Actions |
|---|---|---|
| **Unknown folder** | A folder that no book's folder is, or is inside of, and that holds files: an old folder left behind, or a book Fetchshelf no longer knows. Or an empty one, with no files anywhere below it, such as an author or series folder that versions before 2026.11.9 left behind when they cleaned or moved a book. | **Delete selected**, **Ignore selected** |
| **Unknown file** | In a series library, a file in a series folder that none of its books lists; anywhere, a file in a library's own folder or in a folder above book folders, such as an author or series folder. Not a file inside a book's own folder (see below). | **Delete selected**, **Ignore selected** |
| **Folder missing** | A linked book whose folder is gone. | **Relink selected**, **Remove records** |
| **Files missing** | A linked book whose folder is there, but some of its files aren't. | **Relink selected**, **Remove records** |
| **Collection not split** | A torrent linked as one book that **Relink** would [split into its books](#collections): in a library whose `split_collections` is on, with no choice of its own on its page, linked before splitting was on or before its file names could be read as a collection's. Found from its file list in qBittorrent, with the number of books. | **Relink selected** |

- **A book's own folder is not checked for extra files**, except in a series library, where the series folder is the
  book's folder. A file put into a book's folder, by hand or by another program (such as an ebook reader's own cover
  and metadata files), is never reported, and neither is a subfolder inside it. Only the files a book links count, and
  only when they are missing (**Files missing**). For example, in
  `Terry Pratchett/Discworld/Discworld #27 - The Last Hero/`, a stray file in `Terry Pratchett/` or in `Discworld/` is
  an **Unknown file**, but one in the book's own folder is not.
- An unknown folder is shown at its outermost folder with files, with its size, number of files and newest file; an
  empty one at its outermost empty folder, marked *(empty)*, so an empty author folder with an empty series folder in
  it is one finding. A folder inside a book's own folder is never reported, empty or not. One
  that looks like a linked book, by its `metadata.json` or by its name beside the book's folder, says *an older folder
  of* that book: the common case after going back to a backup, and the one safe to delete.
- **Delete selected** asks for confirmation, then checks each folder or file again: it must still be inside a library's folder, and no book
  may use it by then. Folders left empty above it are removed too, up to the library's folder, and each deletion is an
  event. Audiobookshelf marks a deleted book's item missing on its next scan.
- For each book whose folder or files are gone, the check asks qBittorrent what **Relink** would run into, and *What to
  do* says:
  - **Relink**, when qBittorrent has the torrent and a library accepts it;
  - give it a library's category on its torrent page, then Relink, when no library accepts its qBittorrent category,
    save path or tags;
  - add an author on its Edit page, then Relink, when the book has no author;
  - **Remove records**, when qBittorrent no longer has the torrent (unless you add it to qBittorrent again);
  - check again later, when the torrent is still downloading;
  - move its files back to where qBittorrent keeps them, or use **Set location** in qBittorrent, then **Force
    recheck** and Relink, when qBittorrent can't find the torrent's files (its state *Missing files*: moved or deleted
    outside qBittorrent). Relink and the Search page's **Import** say the same for such a torrent.
- **Collection not split** is looked for only among torrents qBittorrent has and has finished, as their file lists
  come from it. A torrent whose page says not to split it (**Split into its books** unticked) isn't listed; to split
  one of those, tick the box on its page and click **Refresh and relink** there.
- **Relink selected** relinks each ticked book as on its torrent page. A book it relinks leaves the list; one it can't
  stays, with *What to do* brought up to date. **Remove records**, which asks first, makes Fetchshelf forget the book, as on its torrent
  page.
- **Delete selected** and **Relink selected** run in the background, like the bulk actions on the Torrents page: the page
  comes back at once and shows their progress at the top, with **Cancel**, which stops after the folder or book it is
  on, and when they end, how they went and what wasn't done, until **Dismiss**. They handle one finding at a time, so
  the Link and Clean jobs can run in between. **Run the check** waits until they have ended, as a new check would
  replace the findings they work through.
- Folders and files whose name starts with `.` or `@`, such as a NAS's `@eaDir`, are left out, and folder links aren't
  followed. A relative path, in the configuration or on record from an older configuration, is taken from Fetchshelf's
  working folder, as its file operations take it, and shown in full. Books in a `no_link` library have no folder of their own, so they are never missing.
- **Ignore selected** keeps unknown folders and files that are there on purpose, such as books placed by hand, a
  folder another program keeps or a readme beside the author folders: they leave the list at once, and every later
  check leaves them out, along with everything below an ignored folder. Nothing on the disk changes, so it asks for no
  confirmation and doesn't run in the background. The job's result says how many findings were ignored. Only unknown
  folders and files can be ignored; a book's findings are put right with **Relink selected** or **Remove records**.
- **Ignored**, at the end of the page and collapsed, lists what is ignored, following the library dropdown, with when
  each was ignored. A path that is gone is marked *no longer there*, but stays listed, as a library folder that is
  missing for a while, such as an unmounted share, would otherwise lose them all. **Stop ignoring selected** forgets
  the ticked ones; the next check lists them again if they are still unknown.
- Ignored folders and files are matched by their full path, so an ignored folder whose contents change stays ignored.
  After a library's `library_dir` changes, its ignored folders are listed as unknown again at their new place, and
  the old ones show as *no longer there*: ignore them again, and stop ignoring the old ones.
- Books you add by hand are best kept outside the libraries' folders; inside them, ignore them, or the check lists
  them as unknown every time.

### Duplicates

Torrents that an autograb or manual download skipped because you already have, or have already
selected, the same book in an equal or better format. A selection that was dropped for a better copy is
listed here too. A title opens the skipped torrent's details as MAM has them, with **Open on MAM**, and each entry shows what it duplicates: the torrent's
page when Fetchshelf has it, otherwise the queued selection or the torrent on MAM. Tick the entries you no
longer need and use **Remove selected**, which asks for confirmation first. The newest are first; click the **Title** or
**Skipped** heading to sort by it, and search for a title or an author with the box above the list. Pages hold 25 entries;
choose another number under *Per page* below the list, which the browser remembers.

### Lists

One row per `[[hardcover_list]]`, `[[file_list]]` and `[[bookmarks_list]]`: where its books come from, its `mode`
(*Auto* or *Followed*), how many books it has, how many still miss a format, how many have a format found and
waiting to be looked at (linked to them), and when it was last read. Lists removed from the configuration are shown below, with what was found for them.

#### Lists set on the page

> **Experimental.** Setting lists on this page is off unless `lists_in_ui = true` is in config.toml, and its pages
> are likely to change. For now, lists are best set in config.toml.
>
> With it off, lists already set on this page keep running and show as before, and their pages have
> what is needed for their books (**Download**, **Dismiss**, **Schedule search**, **Stop searching**), but no
> **Edit** or **Remove**; turn it on to change or remove them. A list in config.toml has no **Copy to the Lists page**,
> and `--check-config` lists them with a line saying so.

With [`lists_in_ui = true`](configuration.md#top-level-settings), lists can be set on this page as well as in config.toml: **Add a Hardcover list** (with
[`[hardcover]`](configuration.md#hardcover) set), **Add a list file**, and **Add the bookmarks list** while there is
none, in the file or here. Each opens the list editor: every setting of a
[`[[hardcover_list]]`](configuration.md#hardcover_list), [`[[file_list]]`](configuration.md#file_list) or
[`[[bookmarks_list]]`](configuration.md#bookmarks_list), and its grab blocks with every part of the
[shared torrent filter](configuration.md#the-shared-torrent-filter) and the [cost](configuration.md#cost). A list
file's file must be there when it is saved; a relative path is under config.toml's folder. **Save** checks the list
with the same rules as config.toml, says what is wrong beside the setting it is about, and the list's job runs from
then on, without a restart. Such a list shows *set on this page* on the Lists page, and its own page has **Edit** and
**Remove**. Changing what its books are searched with (the status, list, file or shelf, `prefer_format` or a grab
block) has them searched again, and its job run, soon; a new list's job first runs half a minute after it is saved,
unless its minutes between runs are 0. **Remove** takes the list away with its books and its job's history; torrents
it selected stay as they are. A list whose job is running can't be renamed or removed until the run ends.

A list in config.toml has **Copy to the Lists page** on its own page. The copy keeps the list's books, and waits: once
the list's block is removed from config.toml and Fetchshelf is restarted, the list is run from the page. Until then
the file's list is the one that runs, and **Remove the copy** takes the copy back.

A list set on the page that config.toml no longer allows, such as one naming a `client` the file has since dropped,
isn't run: the Lists page says why, and its own page has **Edit** to put it right. `--check-config` says so too.

A list's page shows its books in the order of the list. For each format the list looks for, it says what
Fetchshelf found: *In the library* (linked to the book on the [**Books** page](#browsing-your-books), or to the torrent
when the book isn't there), *Queued (number 12 of 40)* or *Queued, paused* while its torrent waits on the
**Queue** page (linked to its row; the pointer on it shows why it waits), *Downloading*, *Not found on MAM*,
*On MAM, but it costs more than the list's grab blocks allow*, *Not wanted* (the list prefers the other
format), *Found on MAM* and *Dismissed* (on a [followed list](#looking-through-a-list-instead-of-downloading-it-all))
or *Not searched for yet*. A format found, or too dear for the grab blocks, has a **details** link to the torrent on
the **Search** page and **Download** and **Wedge download**; a found one also **Dismiss**, and a dismissed one
**Undo dismiss**. A format still open to it has [**Match by hand**](#matching-a-book-by-hand), and one matched by
hand **Clear match**. Tick formats to do the same to several at once: the bar at the bottom of the window does it in the
background, one format at a time, with its progress above the books. A book still missing a format says when it is next searched, and since when
MAM has had nothing for it: such a book is searched daily for a week, then weekly. Every book has a **Search MAM**
link, for a Hardcover list a link to the book on Hardcover, and **Stop searching**, which marks it *(not searched for)*;
**Enable search again** takes that back. A list with `prefer_format` stops searching for a book by itself once it is
selected, in the library or found in that format; a found one keeps its **Download** buttons. A book still missing a format also has **Schedule search**, which has the list's next run search MAM for it
whenever it was last searched. Show only the books missing a format, or *To look at* for those with a format
found, with the dropdown, and tick **Include books no longer on the list** to see those too.

![A list file's page: each book with what was found for its audiobook and its ebook, and the Stop searching and Schedule search buttons](images/list-details.png)

The bookmarks list's page shows the bookmarks newest first. Each has one format, the torrent's own, and a
**Torrent details** link to it on the **Search** page instead of **Search MAM**. A bookmark can also show *On MAM,
but none of the list's grab blocks' filters takes it*. A bookmark has no search schedule, as it is looked at again
on every run of the list.

### Config

Shows the Fetchshelf version and the settings in effect. For each autograb there is a **Run now** button that
runs that block once. Each autograb, list, `[follow]` and `[upgrade]` shows its own `unsat_buffer`,
`wedge_buffer` and `max_active_downloads` (as *Max waiting*), or what applies without them: *global* with the
top-level value, and *no cap*. Each `[[tag]]` rule shows every condition of its filter under *Matches*: its categories, media
types, languages, flags, sizes and so on, each part it sets on a line of its own. For each rule there is
**Preview applying to existing torrents**, which opens a dialog over the page. It starts with the rule it is for,
called by its number in the table's first column (and its `name`, if it has one), with what it matches and applies.
Below that it lists the torrents you already have whose category or tags the rule would change, with their category
now and after, and the tags it would add. It changes nothing; **Apply to these N torrents** below the list then does.
A torrent that already has the rule's category and tags, or that qBittorrent doesn't have, is only counted. A new
category on a linked book can move it to another library, which the list points out: the book may be flagged
*Different library*. For each `[[notify]]` block there is **Send a test message**. **Enable** under *Log of MAM
calls* starts [logging the calls to MAM](#logging-the-calls-to-mam).

## Background jobs

Fetchshelf does its work in jobs, listed on the **Jobs** page.

![The Jobs page: the account's main numbers, then each job with its last run, its result and when it runs next, and a Run now button](images/jobs.png)

| Job | What it does | Runs |
|---|---|---|
| Autograb (one per `[[autograb]]`) | Searches MAM and selects what qualifies. | Every `search_interval` minutes, or the block's own interval. |
| Hardcover list (one per `[[hardcover_list]]`) | Reads the list from Hardcover, searches MAM for the books still missing a format and selects what qualifies, or, with `mode = "follow"`, lists it on the list's page. | Same. |
| File list (one per `[[file_list]]`) | Reads the list file, then does what a Hardcover list does. | Same. |
| Bookmarks list (`[[bookmarks_list]]`) | Reads the MAM bookmarks and selects those its `grab` blocks take. | Same. |
| Follow | Searches MAM for the followed series and authors, and selects what qualifies (see [Completing series and following authors](#completing-series-and-following-authors)). | Every [`[follow]`](configuration.md#follow) `search_interval` minutes, or the top-level one. |
| Upgrade | Searches MAM for better copies of linked books (see [Finding better copies](#finding-better-copies)). | Every [`[upgrade]`](configuration.md#upgrade) `search_interval` minutes, or the top-level one. |
| Bonus | Spends bonus points on wedges and upload credit (see [Spending bonus points](#spending-bonus-points)). | Every [`[bonus]`](configuration.md#bonus) `bonus_interval` minutes, every two hours by default. |
| Download | Starts selected torrents in qBittorrent within your limits. | As soon as an autograb, a list, Follow, Upgrade or the Search page selects something (unless `download_after_selection = false`), and every `download_interval` minutes (by default `search_interval`). If it is already running when something is selected, it runs once more straight after, so the new selection isn't left for the next interval. |
| Link | Links finished torrents into libraries. | Every `link_interval` minutes. |
| Clean | Retires lesser formats, and once a week removes the cached covers of books no longer in the library. | After each link run. |
| Audiobookshelf | Matches linked books to Audiobookshelf items. | Every `[audiobookshelf]` `interval` minutes. |
| Backup | Backs up the database into the [`[backup]`](configuration.md#backup) folder and deletes the oldest beyond `keep`. | Every `[backup]` `interval` minutes, once a day by default. |
| Library check | Compares the library folders with Fetchshelf's records (see [Checking the library](#checking-the-library)). | Only from the Jobs page or its own page. |
| Hardcover read | Marks the books on your Hardcover *Read* status as read (see [Read on Hardcover](#read-on-hardcover)). | Every `hardcover_read_interval` minutes, hourly by default, with `read_status_from_hardcover = true`. |
| Seeding | Estimates from qBittorrent's seeding time which torrents still need seeding (see [Seeding torrents until MAM counts them as satisfied](#seeding-torrents-until-mam-counts-them-as-satisfied)). | Every `[seeding]` `interval` minutes, hourly by default. |

Autograb and list jobs are named after the block's `name`, or `autograb[0]`,
`hardcover_list[0]`, `file_list[0]`, `bookmarks_list` and so on if it has none. Give your blocks names so the Jobs page is
easy to read. At the end of the jobs that come with a section of the configuration, the page lists each
kind of optional job you have not configured, such as *Hardcover list is not configured*.

- **Run now** starts a job immediately. This works for every job, whatever its interval.
- **Dry run**, for autograbs, lists, Follow and Upgrade, runs the job once without selecting or
  writing anything (see [Trying a block out safely](#trying-a-block-out-safely)). `dry_job_buttons = false` hides
  these buttons.
- **The history** of a job, opened from its name, lists its runs. Under a run of an autograb, a list,
  Follow or Upgrade, its lines say what it selected, or would have in a dry run, and what it turned down, at most
  100 of them. An autograb's lines account for every search result, including those already in the library or
  selected and those its filter rejects.
- **Cancel** replaces **Run now** while a job runs, and stops it. It asks for no confirmation, because
  nothing is lost that the next run doesn't redo: each job stops only where nothing is left half done.
  Download stops before a torrent's file is fetched, when nothing has been spent; a torrent whose file was
  fetched, perhaps with a wedge, is added to qBittorrent first. If adding it hangs for more than five
  seconds after the cancel, it is given up, stays queued, and the log says whether a wedge may have been
  spent on it. The same applies when Fetchshelf stops. Link finishes placing the torrent it is on and keeps everything it linked.
  Clean finishes retiring the copy it is on. Autograb and list jobs stop between MAM
  requests, and Audiobookshelf between books. Cancelling a job doesn't cancel a job it started, such as
  the Clean run after Link or a Download run after an autograb: cancel that one on its own. A cancelled
  job runs again at its next interval. **Cancel** stops only the run it was shown for: if that run has
  ended and another started before the page caught up, the new run carries on.
- An interval of `0` means the job never runs on a schedule. Some jobs are still started by others: Link
  when a download finishes, Download after a selection, and Clean after Link.
- Only one job talks to MAM at a time. If you press **Run now** while another is running, it waits its
  turn.
- The *last result* shows what the run did, such as *Success: 3 torrents linked* or *Success: 312 search
  results, 2 selected*, or the error. Hover over it for the numbers behind it. It is empty while the job runs, until
  that run ends. A failed job tries again at
  its next interval; while its runs keep failing, its row is shown in red with since when and how many runs
  in a row, and it is listed on the **Errors** page. One failing torrent never stops the others: the
  Download, Link, Clean, Audiobookshelf, list, Follow, Upgrade and Bonus jobs then show *Finished with errors*
  with the number of torrents or books that failed, and each is listed on the **Errors** page, except a
  download that failed because MAM couldn't be reached, which stays queued for the next run.
- With an empty `mam_id`, no job runs at all.

Selecting a job's name opens its **history**: its runs, newest first, 50 to a page, each with when it
started, how long it took, what started it (*Schedule*, *Startup*, *Manual*, *Dry run* or *Another job*), its result and
its summary. Hover over a summary for its numbers. Ticking **Only runs that didn't succeed** leaves out the
successful ones at once. The newest 200 runs of each job are kept. The Upgrade and Follow jobs' histories start with
**Coming up**: what the next run searches, what comes due later and by when it should all be searched, and what was
searched last.

### When a job first runs after a restart

A job whose last run ended less than one interval ago keeps its rhythm: it next runs one interval after
that run ended, as it would have without the restart. A run the restart cut off has no known end, so one
interval after its start counts instead, and a container that keeps restarting can't make a job run more
often than its interval.

A job that has never run, or is overdue, runs soon after start, one after another so they don't all reach
MAM at once: Link (with Audiobookshelf, Backup and Seeding) after 30 seconds, then, 30 seconds apart, each
autograb, each Hardcover list, each file list and the bookmarks list, each kind in the order of the
configuration, then Follow, Upgrade and Bonus, and the Download job after the last of them. The history
shows those runs as started by *Startup*, and *Next run in* on the Jobs page shows when each job will run.

## Getting notified

Fetchshelf runs in the background and is checked rarely, so a problem can sit unnoticed for days. It can send
a message to a phone or a chat when something needs attention. Add a `[[notify]]` block to `config.toml` for
each place to send to, and list the events wanted (see the
[reference](configuration.md#notify) for every setting, and one example block for each of ntfy, Gotify,
Discord, Apprise and a generic webhook):

```toml
web_url = "https://fetchshelf.example.net"      # optional: what messages link to

[[notify]]
name = "Phone"
url = "https://ntfy.sh/fetchshelf-x7k2"
format = "ntfy"
events = ["mam_refused", "job_failing", "job_recovered", "grabbed"]
```

What is worth sending depends on how much attention is wanted. Starting with `mam_refused`, `job_failing` and
`job_recovered` covers the cases where Fetchshelf stops working and nothing says so; `grabbed` and `linked`
are for following along.

- **Only changes are sent.** A job that fails every 10 minutes for a day sends one message when it starts
  failing and one when it works again.
- **A refused `mam_id` is one message,** not one per job it stopped: the message says until when MAM calls are
  paused and what to do. A block that wants it doesn't also get a failure for each job.
- **Bursts are merged.** Grabs, links and `unsatisfied_not_seeding` warnings within 30 seconds of each other
  are one message: "Grabbed 4 torrents: *A*, *B*, *C* and 1 more." A burst that never pauses is sent after 5
  minutes.
- **Hit-and-runs.** `hit_and_run` is sent when MAM counts more hit-and-runs than the last count Fetchshelf saw.
  The count is kept across restarts, so one that appears while Fetchshelf is stopped is still reported. The
  first time a block asks for the event, a hit-and-run that already exists is reported once.
- **Trying it.** The **Config** page lists each block, with the URL hidden, and **Send a test message**, which
  sends to that block straight away and shows the HTTP status or what went wrong. `--check-config` lists the
  blocks too, with the URLs hidden.
- **When delivery fails,** because the service doesn't answer, answers with a server error (5xx) or with
  "too many requests" (429), the message is tried once more after 10 seconds, then dropped, with a warning in
  the log. Any other refusal, such as a wrong address or token, drops it at once, also with a warning. Nothing waits for the network: a service that is down never slows a job, nor another block's
  messages. Messages are not stored, so those still waiting when Fetchshelf stops get 5 seconds to be sent,
  and are lost if that is not enough; the log says how many.
  The **Events** page and each job's history on the **Jobs** page have the same facts.
- **The URL is a secret.** A topic name or webhook id is all it takes to send to it, and for a public ntfy
  topic also to read what is sent. Choose a topic that is hard to guess, or keep the URL in a file with
  `url_file`.

## Common setups

The [numbered examples](config-examples/README.md) are complete configs for these.

| I want to... | Start with | Notes |
|---|---|---|
| Keep my own downloads tidy, nothing automatic | [`2-library-organizer.toml`](config-examples/2-library-organizer.toml) | Add libraries for each category you use. Optionally add `[audiobookshelf]`. |
| Download my bookmarked books automatically | [`3-downloader.toml`](config-examples/3-downloader.toml) | Check `min_ratio` and the buffers. Start with `dry_run = true`. |
| Follow an author or look for new content | [`4-targeted-searches.toml`](config-examples/4-targeted-searches.toml) | Use `search_in`, `max_authors` and a sensible `cost`. |
| See every available option | [`5-everything.toml`](config-examples/5-everything.toml) | Read it, do not copy it whole. |

Whichever you start from, work in this order: set `mam_id`, connect qBittorrent, get one library working
with a torrent you downloaded by hand, then add autograbs.

## Updating Fetchshelf

Before you update:

1. Read [RELEASES.md](../RELEASES.md). It lists what changed in each release and anything you must do when
   upgrading.
2. Back up your config and database folders (see [Backups](#backups-and-moving-to-a-new-machine)). Keep the
   backup until you are happy with the new version: it is the only way back. With a
   [`[backup]`](configuration.md#backup) section, Fetchshelf also backs up the database itself when the new
   version starts, before it changes anything, as `data-<date>-<old version>-before-<new version>.db`;
   `config.toml` still needs a copy of your own.

With Docker:

```sh
docker pull ghcr.io/crimsonking60/fetchshelf:latest
docker stop fetchshelf && docker rm fetchshelf
# then run the same docker run command as before
```

With Compose:

```sh
docker compose pull fetchshelf
docker compose up -d fetchshelf
```

- Your configuration and database live in the mounted folders, so they survive the update.
- The database is upgraded automatically when the new version starts.
- **Going back to an older version is not supported.** The upgrade changes the database and nothing undoes
  those changes. An older version starts on the changed database without any warning, but can then fail.
  To go back, stop Fetchshelf, restore the backup you took before upgrading, and start the older version. In the
  releases after 2026.11.11, an older version that starts on a database a newer one has used says so in the log.

  Restoring the backup winds back only Fetchshelf's own records, in `data.db`, to the moment you took it.
  Everything outside it stays as it is: the downloads in qBittorrent, the files in your library,
  Audiobookshelf, and your MAM account, including any wedges spent. Fetchshelf catches up with most of it
  by itself:

  - **Downloads and library files.** The Link job finds the finished torrents in qBittorrent that it no
    longer knows and that one of your libraries accepts, looks them up on MAM and records them again. Files already in the library are kept as
    they are, not linked a second time.
  - **The download queue.** A torrent queued before the backup but started after it shows on the
    **Queue** page as waiting again. The next download run sees it is already in qBittorrent and
    marks it as started, so nothing is downloaded twice. It does fetch the torrent file from MAM again
    to recognise it, but MAM does not charge a second wedge for a torrent you already used one on.
  - **Lost for good:** events, errors and duplicates recorded after the backup, and metadata you edited by
    hand since then. A re-found torrent gets MAM's metadata again, so redo such edits and use **Refresh
    and relink**.
  - Torrents selected after the backup but not yet started are forgotten; an autograb that still matches
    them selects them again on its next run.
  - **Folders Fetchshelf no longer knows, and records of books that are gone.** Once the Link job has caught up, run
    the [Library check](#checking-the-library): it lists the folders no book points at, such as a book's old folder
    when its name comes out differently now, and the books whose files were removed after the backup.
- To avoid surprise upgrades, use a version tag such as `ghcr.io/crimsonking60/fetchshelf:2026.10.2` instead of
  `latest`. To update, change the tag to the new version, then pull and recreate the container as above.
- After updating, open **Jobs** and check that the jobs run and finish without errors.

## Backups and moving to a new machine

What matters:

| What | Where | Why |
|---|---|---|
| `config.toml` | the `/config` folder | Your settings and secrets. |
| `data.db` | the `/database` folder | Everything Fetchshelf remembers: torrents, selections, events, errors. |
| `keys` | the `/database` folder | Keys that protect the web interface's forms. Not essential: without them, a page that was open before is refused once, and works again after a reload. |
| `covers` | the `/database` folder | The OPDS catalog's covers, read from the books. Not essential: they are read again when needed. |
| `instance-id` | the `/database` folder | A random name for this installation, used in the names of the browser cookies that protect its forms, so two Fetchshelf installations on one machine (on different ports) don't overwrite each other's cookies. Not essential: a new one is made if it is missing, and a page that was open before is refused once. |

Your library and downloads are separate; back them up the way you normally do. Fetchshelf's own data is
small.

### Backups while Fetchshelf runs

With a [`[backup]`](configuration.md#backup) section, Fetchshelf backs up `data.db` itself, safely while it
runs: once a day by default, keeping the last 7, and before a new version changes the database, keeping the
last 3. **Run now** on the **Backup** job takes one straight away. Put the folder on another disk if you can,
mounted into the container, so a failing disk doesn't take the database and its backups together:

```toml
[backup]
folder = "/backups/fetchshelf"
```

`config.toml` isn't part of these backups; keep a copy of it as well.

To restore one:

1. Stop Fetchshelf.
2. In the database folder, move `data.db` aside, and delete `data.db-wal` and `data.db-shm` if they are there:
   they belong to the old `data.db`, and SQLite would apply them to the restored one.
3. Copy the backup into the database folder as `data.db`, owned by the same `PUID` / `PGID` as before.
4. Start the version named in the backup, or a newer one: `data-20261210-031500-2026.12.1-before-2026.12.2.db`
   needs 2026.12.1. Restoring a `before-<version>` backup and starting the version named first is how to go back
   after an upgrade (see [Updating Fetchshelf](#updating-fetchshelf) for what restoring winds back). A backup
   without a version in its name is from 2026.11.11 or earlier; a `before-<version>` one of those was made by the
   version before `<version>`.

### Copying the folders by hand

Without a `[backup]` section, or to take `config.toml` along, **stop the container**, copy both folders, then
start it again. A copy of `data.db` taken while Fetchshelf writes to it can be unusable. With
[`database_wal = true`](database-setup.md#database_wal), the latest changes are also kept in a `data.db-wal` file next to `data.db` while Fetchshelf runs, so a copy
taken then can be missing them. When the container stops, they are written into `data.db` and the extra
files are removed. If `data.db-wal` or `data.db-shm` are still there after a stop, for example after a
crash, copy them as well and keep them next to `data.db`. See [Database setup](database-setup.md) for where
the database can safely live.

To move to another machine, install Fetchshelf there, stop it on both machines, copy `config.toml` and
everything in the database folder into the new config and database folders, and start it. Mount your media at the
**same paths** as before (or adjust `library_dir` and `path_mapping`), and use the same `PUID` / `PGID`, or
fix the ownership of the copied files.

## Security and privacy

- **Set a password.** Without one, anyone who can open the web interface can start downloads, remove records and,
  with the torrent page actions, delete data from qBittorrent. With
  [`password_hash`](configuration.md#logging-in-to-the-web-pages), every page asks for the password first. Even
  then, keep Fetchshelf on a trusted network or behind a reverse proxy with HTTPS, and never publish port 3157 to the
  internet. The OPDS catalog has a login of its own: without `username` and `password` in `[opds]`, anyone who can
  reach it can download your books (see [Reading on an e-reader](#reading-on-an-e-reader-opds)).
- **Set `allowed_hosts`.** A web page open in a browser on your network can point a name it controls at
  Fetchshelf's address and use Fetchshelf as if it were you, a trick called DNS rebinding. With
  `allowed_hosts` set to the names you reach Fetchshelf by, such as `["fetchshelf.lan"]`, any other name is
  refused with HTTP 400 before a page runs. Reaching it by IP address needs that address listed too (see
  [`allowed_hosts`](configuration.md#top-level-settings)).
- **Secrets in `config.toml`:** `mam_id`, the qBittorrent and Audiobookshelf credentials, the Hardcover token,
  the OPDS password, and each `[[notify]]` block's `url` and `token`.
  Keep the file readable only by you, never post it unredacted, and never commit it to a public repository.
  The **Config** page hides secrets, but the file itself does not. With `mam_id_file`, the session id lives
  in its own file instead; protect that file the same way.
- **What leaves your machine.** Fetchshelf talks to MAM (searches, downloads and your account state), qBittorrent
  and Audiobookshelf (on your network), Hardcover with your token when a `[[hardcover_list]]` is set, and the services
  your `[[notify]]` blocks name, which receive book titles and job names in the messages. With `covers` above 0, the
  ISBNs of linked books whose files have no cover go to Open Library, and the ASINs of such audiobooks to Audnexus,
  with the cover then fetched from Amazon's image host; with a `[hardcover]` token, their ISBNs, ASINs, titles and
  authors go to Hardcover too. `covers = true` in `[search]` sends the same of a search result you open
  ([Covers](#covers)). Requests to MAM, Hardcover, Open Library
  and Audnexus say they come from `Fetchshelf/<version>`. It sends no usage data anywhere else.
- **Logs.** At every level, logs leave out your `mam_id`, passwords, API tokens, session cookies and the
  full web addresses Fetchshelf requests. They do contain each job's start, finish and error message, the
  names of your autograbs and lists, MAM torrent ids, and, when MAM refuses a request, the start of MAM's
  reply. At the default level, `information`, they also contain the titles of the books that are linked,
  retired, matched in Audiobookshelf, given a cover or checked for a better copy. The `debug` level adds
  every search result a job looks at, including each one an autograb rejects; a `dry_run` block logs those
  at any level. Error messages can name hosts, folders and files on your
  system. Read a log before you share it and remove anything you consider private.

## Troubleshooting

First, look at the **Jobs**, **Errors** and **Events** pages and at `docker logs fetchshelf`. A count on the
menu's **Errors** link means a job keeps failing or something failed in the last day.
A log line written while a job runs starts with the job's name, as in `[Link] Wrote cover.jpg for …`, so
`docker logs fetchshelf 2>&1 | grep '\[Link\]'` shows one job's lines.

### The container is unhealthy

Run `docker inspect --format '{{json .State.Health}}' fetchshelf` to see the last checks and their answers.
`Unhealthy` means Fetchshelf runs but cannot open its database: check the permissions on `/database` (see
below). *Connection refused* means Fetchshelf is not answering at all: read `docker logs fetchshelf`.

### The container exits or restarts

Run `docker logs fetchshelf`. If the message says *Invalid configuration*, fix the setting it names
(a misspelled key or name, a missing `url`, a library with both or neither of `category` and
`download_dir`, a number out of range, and so on) and restart. While the container keeps restarting,
`docker exec` can't reach it; check the file with a one-off container instead:
`docker run --rm --entrypoint dotnet -v /path/to/config:/config:ro ghcr.io/crimsonking60/fetchshelf /app/Fetchshelf.Web.dll --check-config`.

### Permission errors on `/config` or `/database`

Set `PUID` and `PGID` to the owner of the host folders, or change the owner of the folders to match. If you
use `--user` or `user:` instead, make sure that user can write to both folders.

### Nothing runs

An empty `mam_id` means no jobs run. Also check the interval: `0` means the job doesn't run on a schedule,
only when you press **Run now** or another job starts it.

### MAM login fails, or "too many requests", or the account is blocked

*MAM refused the request (HTTP 403)* usually means the session has expired or does not match your address.
Fetchshelf then pauses its MAM requests for 30 minutes. Create a new session, update `mam_id` and restart,
which also ends the pause. For rate limiting, wait: the job tries again at its next interval. A blocked
account (HTTP 406) aborts downloads; wait and check your account on MAM.

A request that gets no answer from MAM (a dropped connection, or no reply within 30 seconds) or a temporary
server error (HTTP 502, 503 or 504) is tried once more after 2 seconds before the job gives up on it; the log
shows *trying again in 2 s*. Downloads that spend a wedge are not tried again, since the first attempt may already
have spent it.

### qBittorrent cannot be reached

Check the `url`, user name and password, and that the Web UI is enabled. In Docker, use the service or
container name rather than `localhost`, and make sure both containers share a network. Use
**Check qBittorrent** on the **Torrents** page to test.

### Linking fails or files do not appear

- *Cannot link: source file not found: …* Fetchshelf cannot see the path qBittorrent reported. Add or fix
  `path_mapping`, or mount the same folder in both containers.
- *Cross-device link* (with `method = "hardlink"`). Hardlinks need the same filesystem, and in Docker the
  same mount: two separate mounts count as different devices even on one disk. Mount the folder that holds
  both downloads and library, or use the default `hardlink_or_copy`.
- **No library accepts the torrent.** This is not an entry on the **Errors** page: the torrent simply stays
  unlinked. When Fetchshelf knows the torrent, the **Torrents** page marks it *No library* in its *Status*
  column. Check the torrent's category, save path or tags against your `[[tag]]` rules and `[[library]]`
  entries; with `download_dir`, it must be the folder qBittorrent saves to, as Fetchshelf sees it.
- *Torrent has no author; cannot be linked.* The torrent has no author in its metadata. Use **Edit** to add one: on the torrent's row on the
  **Torrents** page, or on the **Errors** page for a torrent added in qBittorrent that Fetchshelf has no
  record of yet.
- *No wanted file type.* None of the torrent's files has an extension from the format list for its media
  type: `audio_types`, `ebook_types`, `music_types` or `radio_types`.

### Nothing is being downloaded

The usual reasons, in order:

1. The autograb has `cost = "free"` (the default), and what it finds is not free.
2. The filter is too narrow, or the search returns nothing. Run the block with `dry_run = true` and read the
   log.
3. The budget is used up: no unsatisfied slots, not enough ratio budget, or the wedge reserve. The
   torrents stay on the **Queue** page, whose **Why it waits** column says which, with the numbers (see
   [Why a torrent waits](#why-a-torrent-waits)). The **Account** page shows each budget and what it is worked out
   from, and whether MAM calls are paused. Each download started takes a slot until MAM counts the torrent as
   satisfied, so a queue emptying doesn't free any.
4. The block's `max_active_downloads` is reached: as many of its torrents already wait on the **Queue** page, 20 for
   an autograb that sets none. Its run searches nothing, and its result on the **Jobs** page says so: *93 books,
   nothing searched: this run's limit is 0 selections (max_active_downloads 20 - 20 already queued)*. A list still
   reads its books then, and searches for them on its first run with room.
5. The book is already in your library, or a duplicate of one, in an equal or better format. Skipped
   torrents are listed on the **Duplicates** page.
6. The torrent has none of your wanted file types.
7. The block's interval is `0`.

### A book went into the wrong folder

Open its torrent page and use **Edit** to fix its metadata, then **Refresh and relink**, which keeps your
edits. Do not use **Refresh** afterwards: it replaces your edits with MAM's details. Remember that the
author used is the **first** author.

### Audiobookshelf does not find a book

Make sure an Audiobookshelf library contains the folder `library_dir` points to, at the same path as in
Fetchshelf or at the path `[audiobookshelf]` `path_mapping` maps it to, and that Audiobookshelf has scanned it. The matcher runs every `interval` minutes, or press
**Run now** on the **Audiobookshelf** job.

The log says what happened to each book:

- *Matched … to Audiobookshelf item …*: done.
- *… is not in Audiobookshelf yet* (a warning): the path fits an Audiobookshelf library, but the book is not
  there. Usually Audiobookshelf has not scanned it yet; the matcher tries again on its next run. With the library on
  a network share, Audiobookshelf's folder watcher sees no changes: set `scan_library = true` in `[audiobookshelf]`
  for Fetchshelf to ask for a scan after each change (see
  [Scanning the library](configuration.md#scanning-the-library)).
- *no Audiobookshelf library has a folder containing …* (an error): Audiobookshelf sees your library at a
  different path that no `path_mapping` maps, or the library is missing from Audiobookshelf. The path in the
  message is the one Fetchshelf expects Audiobookshelf to see, after `path_mapping`. The job then shows *Finished with errors*,
  and the book is listed on the **Errors** page.
- *Could not list the Audiobookshelf libraries* (an error): Fetchshelf cannot reach Audiobookshelf, or
  `token` is wrong. Check `url` and `token` in `[audiobookshelf]`.

### Audiobookshelf shows old chapters or files after a relink

Audiobookshelf's **Store metadata with item** is probably on, and it scanned the book halfway through the relink. Turn
it off (see [Turn off *Store metadata with item*](#turn-off-store-metadata-with-item)), **Relink** the book in
Fetchshelf, and then scan the library in Audiobookshelf. The relink writes a fresh `metadata.json`. If the item still
lists files that are gone, delete the item in Audiobookshelf (not its files) and scan again: it comes back from the
book's folder as it is now.

### Torrents wait to be linked

When Fetchshelf starts on a qBittorrent full of torrents it doesn't know yet, it looks each one up on MAM, at most
200 a run, to spare MAM. The Link job's *last result* says how many are left, such as *Nothing linked; 450 more to look
up on MAM in the next runs*; each run works through the next 200. A torrent MAM didn't know when last asked is
looked up again once a day has passed, and the result counts those too: *12 torrents MAM didn't know, looked up
again once a day*. Hover over the result for the numbers.

### A Hardcover list fails

The job's *last result* on the **Jobs** page, and the log, say why:

- *Hardcover rejected the token: it is wrong or has expired*: the token was mistyped, revoked, or its expiry
  date has passed. Create a new one and restart Fetchshelf.
- *The Hardcover token lacks the … permission*: create a token with `read:me`, `read:library` and, for a
  `list`, `read:lists`.
- *You have no Hardcover list with the slug …*: check `list` against the last part of the list's address.
- *Hardcover has no list … of the user @… that can be read*: check the user's name and the list's slug against
  the list's address, and that the list is public. A private list of another user can't be followed.
- *Hardcover's rate limit is used up*: Hardcover allows a limited number of requests a day. Run the list
  less often with `search_interval`.

- *Hardcover answered 503 Service Unavailable*, *Connection refused (api.hardcover.app:443)* or *Resource temporarily
  unavailable (api.hardcover.app:443)*: Hardcover, or the way to it, was down for a moment. Each request is tried
  twice more, 5 and 20 seconds later, before the run fails; the next run tries again. *Resource temporarily
  unavailable* means the name `api.hardcover.app` couldn't be looked up: when it also shows for other sites (MAM,
  Open Library) in the log, the DNS server the machine or container uses is the one to look at.

When Hardcover can't be reached, the run fails before it asks MAM anything, so the other jobs carry on as
usual.

### A list file fails

- *List file not found: …*: the file isn't where `path` says. A relative `path` is relative to the folder
  `config.toml` is in; under Docker, that is `/config` inside the container, not the folder on the host.
  `--check-config` shows the full path it looked for.
- *List file could not be read: …*: usually a permission problem. The file must be readable by the user
  Fetchshelf runs as (`PUID`/`PGID` under Docker).
- *n lines of the file could not be read*: the log names each line and why: a row with no title, or a quote
  that is never closed.
- **No books, or too many:** check `shelf` against the shelf column's values. A file without a shelf column is
  read whole, with a warning in the log.

### Getting more detail

Set `FETCHSHELF_LOG=debug` (the default is `information`) and, for a file you can attach to a report, set
`FETCHSHELF_LOG_DIR=/database/logs` and restart. Set it back afterwards: `debug` logs a lot more.

### Logging the calls to MAM

To see exactly what Fetchshelf asks MAM, such as the search an autograb sends, press **Enable** under *Log of MAM
calls* on the **Config** page. It takes effect at once, and lasts until **Disable** or a restart. To have it on from
startup, set [`log_mam_calls = true`](configuration.md#top-level-settings). Each call is then a line in the log:

```
MAM call: POST https://www.myanonamouse.net/tor/js/loadSearchJSONbasic.php {"description":true,…} -> HTTP 200
MAM call: GET https://www.myanonamouse.net/tor/download.php/<hash>?tid=123456 -> HTTP 200
```

Of the answer, only the HTTP status is logged, or why there was none. `mam_id` is never logged, and `<hash>` stands for
the personal token in a download link. The lines are at the `information` level, so `FETCHSHELF_LOG=warning` or `error`
leaves them out. The searches show what is being looked for, so the log is worth reading through before it is shared.

## Frequently asked questions

**Does it work without Audiobookshelf?** Yes. Fetchshelf downloads and organizes every kind of book the same
way without it, and writes the same metadata files. Use any reader, player or other app you like
with the library; Audiobookshelf can still read the files if you add it later.

**Is it only for audiobooks?** No. It handles ebooks, comics and manga, periodicals, musicology and radio as
well. Audiobookshelf is just the one app it has a direct integration with.

**Can I use it without qBittorrent?** No. Both halves work through qBittorrent.

**Does it ever delete my downloaded data?** Clean and **Unlink** only remove files that Fetchshelf itself
linked, `cover.jpg` (or `.png`, `.webp`), `metadata.json`, `metadata.opf` and `series.json` in a book's own library
folder, and the folders this leaves empty, up to but never including the `library_dir`. **Delete selected** on
the **Library check** page deletes the folders and files you tick there. The one action that
deletes torrent data is **Remove from qBittorrent with data** on a torrent's page, which you click yourself
and then confirm.

**How do I stop it downloading?** There are two ways:

- **Right away, without changing the configuration:** stop the container with `docker stop fetchshelf` (or
  `docker compose stop fetchshelf`). While it is stopped, nothing new is sent to qBittorrent, and finished
  downloads are not linked either. Start it again with `docker start fetchshelf` (or
  `docker compose start fetchshelf`).
- **Keep Fetchshelf running, but download nothing on its own:** in `config.toml`, set
  `search_interval = 0`, set any `search_interval` on an individual `[[autograb]]`, list, `[follow]` or
  `[upgrade]` to `0` as well, set `download_interval` to `0` if it is set, and restart. They then run only when you press **Run now**, and linking
  carries on as before. A `[bonus]` section keeps spending points on its `bonus_interval`; set that to `0`
  too to stop it.

Either way, torrents already in qBittorrent keep downloading; pause them in qBittorrent if you want them to
stop too. To keep downloading but review each torrent before it starts, set `add_torrents_stopped = true`
instead: new torrents then arrive in qBittorrent stopped.

**How do I download only audiobooks, or only ebooks?** Set `media_type = ["Audiobook"]` (or `["Ebook"]`) on
your autograbs, or `categories = { audio = true, ebook = false }`.

**Why doesn't an autograb find music or radio, or a bookmark I can see on MAM?** A block takes audiobooks and
ebooks in your top-level `languages` unless it says otherwise, and MAM leaves the rest out of the search. Add
`categories = { musicology = true, radio = true }` and, for any language, `languages = []`; see
[Filtering](#filtering).

**How do I avoid anthologies?** Use `max_authors`, for example `max_authors = 3`.

**How do I stop a job running on a schedule?** Set its `search_interval` (or `download_interval`, `link_interval`) to `0` and
start it with **Run now**.

**Can I use more than one qBittorrent?** Yes, list several `[[qbittorrent]]` entries. New downloads go to
the first, unless a `client` setting or the Search page chooses another. Linking works against all of them.

**Can I prefer one format over another?** Yes, with the order of the format lists: `audio_types`,
`ebook_types`, `music_types` and `radio_types`.

**Do config changes need a restart?** Yes.

## Getting help

- **Questions and ideas:** ask in [Discussions](https://github.com/crimsonking60/fetchshelf/discussions):
  **Q&A** for questions about using Fetchshelf, **Ideas** for suggestions you'd like feedback on. Or ask in the
  Fetchshelf thread in the MAM forums.
- **Bugs and feature requests:** [open an issue](https://github.com/crimsonking60/fetchshelf/issues/new/choose)
  with the **Bug report** or **Feature request** form. Search the existing issues first, including closed
  ones.
- **Security problems:** never in public. Use **Report a vulnerability** on the repository's **Security** tab;
  see the [security policy](../SECURITY.md).
- **Include in a report:** the Fetchshelf version (shown on the **Config** page, and in the first line of the
  log, `Fetchshelf 2026.10.2 starting`), what you expected and what happened, the relevant lines from the
  log, and your configuration with the secrets removed.
- **Remove secrets first:** replace `mam_id`, passwords, tokens and `[[notify]]` URLs with placeholders such
  as `replace-with-your-token`. Also check log lines for private paths and names.
