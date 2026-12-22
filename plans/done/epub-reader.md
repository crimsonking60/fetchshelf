# Books: a simple epub reader, with a check of the file

## Problem

A book's details on the **Books** page offer its ebook files for download only. Finding out whether an epub is good,
meaning it opens, the text is there, it isn't DRM-locked and its details are filled in, takes a download and another app.
That is slow for a spot check, and it doesn't show what is inside the file: a broken table of contents, missing images,
metadata that says "Unknown", or scripts that have no business in a book.

Each epub file in the book's details gets a **Read** link. It opens a page that shows the book one chapter at a time,
with a **Check** of the file above it covering its structure, its metadata, and anything unusual such as scripts or
remote content.

It isn't meant for long-form reading: there is no pagination, reading position or bookmarks. Audiobookshelf and OPDS
readers cover those.

## Design

### 1. Reading the package (Core)

A new `EpubPackage` in `Fetchshelf.Core/Metadata`, built from a `ZipArchive` like `EpubMetadataReader`, with the same
safe XML settings (no DTDs, no resolver):

- the OPF's path, from `META-INF/container.xml`;
- the manifest: id, href (resolved against the OPF's folder and normalized to a zip entry name), media type,
  properties;
- the spine, in order, with `linear`;
- the chapter names, from the EPUB 3 `nav` document (`properties="nav"`, its `toc` list) or EPUB 2's `toc.ncx`, matched
  to spine items by href. A spine item without a name is shown by its file name.

`EpubMetadataReader.FromPackage` keeps reading the metadata. The container and OPF lookup it shares with
`BookCoverExtractor.EpubCoverEntry` moves into one helper the three use.

### 2. Serving the epub's files (endpoint)

`GET /books/{id}/ebook/{index}/content/{**path}`, in `BookEndpoints`, behind the pages' login like the other book
endpoints:

- The book and file come from the catalog as in `BookFiles.Serve`, so nothing from the request becomes a filesystem
  path. `path` is only looked up as an entry name in the zip (`ZipArchive.GetEntry`, after URL-decoding). A name with
  `..` segments, a leading `/` or a backslash is refused, and the zip is never extracted.
- The content type comes from the manifest's media type, or else from the extension, from an allow-list: XHTML, HTML,
  CSS, images including SVG, fonts. Anything else (`.js`, unknown types) is answered 404. The reader never needs it,
  and the check lists it.
- Entries larger than 50 MB uncompressed are refused, which also covers a zip bomb.
- `Cache-Control: private, no-cache` with an ETag from the epub file's size and time, so moving between chapters reuses
  images and CSS.

**Security.** Epub pages are untrusted HTML served from Fetchshelf's own origin, so every response from this endpoint
carries:

```
Content-Security-Policy: default-src 'self' data:; script-src 'none'; object-src 'none'; frame-src 'none';
  form-action 'none'; base-uri 'none'
X-Content-Type-Options: nosniff
```

- No script runs, whether a chapter is shown in the reader or its URL is opened directly. Inline scripts, event
  attributes, `javascript:` links and scripts in SVG are all covered by `script-src 'none'`.
- Nothing loads from elsewhere (`default-src 'self' data:`): a remote image or font, which could track the reader, is
  blocked and listed by the check.
- The reader's iframe has `sandbox="allow-same-origin"`, without `allow-scripts`, `allow-forms`, `allow-popups` or
  `allow-top-navigation`. A link in the book can't take over the page.
- `allow-same-origin` is needed because the login cookie is `SameSite=Lax`. A fully sandboxed (opaque-origin) chapter
  would ask for its images and CSS without the cookie when `password_hash` is set, and they would fail. With scripts off
  by the header and the sandbox, the same origin gives the chapter nothing to act with.
- `'self'` still lets a chapter make GET requests to other Fetchshelf URLs (an `<img>` pointing at a page). Fetchshelf's
  GETs change nothing (actions are POSTs with an antiforgery token), so this is harmless. Tests keep it that way for the
  new endpoint.
- *Considered and left out:* a sandboxed origin with a signed, short-lived token in the content URL in place of the
  cookie. It is stronger isolation, but it adds an anonymous endpoint and token handling that the measures above make
  unnecessary.

### 3. The reader page

`Pages/Books/Read.cshtml`, at `/books/{id}/ebook/{index}/read?chapter=N`:

- a header with the book's title, author and the file name, a link back to the book, and **Download**;
- the **Check** (section 4), collapsed when nothing is above *Note*, and open otherwise;
- a chapter dropdown (the spine, with names), **Previous** and **Next**, and the arrow keys. A small
  `wwwroot/js/epub-reader.js` swaps the iframe's `src` and the `chapter` in the address, so a chapter can be linked and
  reloaded. Without scripts, the dropdown and buttons are a GET form and links;
- the chapter in an iframe filling the rest of the window, with a white background, as most epub CSS assumes one, in
  dark mode too.

The book's details get **Read** beside each epub file's download link, in `_BookDetailPartial.cshtml`. PDF opens in
the browser already through its download link, and other ebook formats (mobi, azw3, cbz, cbr) get no **Read**.

A file that can't be opened as an epub still gets the page, with the check saying why and no reader.

### 4. The check (Core)

`EpubInspector.Inspect(ZipArchive, EpubPackage?)` in Core returns `EpubReport`: a list of findings, each with a
severity (**Error**: it won't read properly; **Warning**: it may not, or something is unusual; **Note**: worth
knowing), an area (Structure, Metadata, Content) and a sentence, plus a few counts (chapters, images, size). It is a
pure function over the zip's entries and contents, tested without files.

**Structure**

| Finding | Severity |
|---|---|
| Not a zip, or a damaged one | Error |
| No `META-INF/container.xml`, or no OPF it points at, or an OPF that isn't well-formed XML | Error |
| Empty spine, or a spine item missing from the manifest | Error |
| Manifest items missing from the zip, listed | Error for spine items, Warning for others |
| A chapter (spine item) that isn't well-formed XHTML, with the parser's line | Warning (browsers show it anyway, e-readers may not) |
| DRM: `META-INF/encryption.xml` or `rights.xml` encrypting content (Adobe ADEPT, Readium LCP, Apple FairPlay, Kindle-style) | Error: "DRM-protected: the text can't be read" |
| Font obfuscation only (IDPF or Adobe font algorithms on font files) | Note |
| `mimetype` missing, not the first entry, compressed, or not `application/epub+zip` | Warning |
| No table of contents (neither `nav` nor `toc.ncx`), or entries pointing at missing files | Warning |
| Files in the zip that the manifest doesn't list (`META-INF` and `mimetype` excepted) | Note, with the count and the first few |
| Epub version (2 or 3), fixed layout (`rendition:layout` pre-paginated), and total and largest-entry size | Note |

**Metadata**

These come from the OPF, through `EpubMetadataReader` and the package, and are compared with the book as Fetchshelf
knows it:

| Finding | Severity |
|---|---|
| No title, or no author (`dc:creator`) | Warning |
| A placeholder value: "Unknown", "Unknown Author", "Untitled", an empty or whitespace value, or a title that is the file name | Warning |
| Title or author unlike the book's (compared with the same normalization the library uses, so case, punctuation and "The" don't count) | Note, showing both |
| No `dc:language`, or a language unlike the book's | Note |
| No identifier, or an ISBN that fails its checksum | Note |
| No cover declared (neither `properties="cover-image"` nor `<meta name="cover">`), or a declared cover missing from the zip | Note |
| Present and shown as a summary line: publisher, date, series and number, description length | (shown, not a finding) |

**Unusual content**

This covers what a book doesn't need and a reader may run or fetch. Each finding names the files and gives a count:

| Finding | Severity |
|---|---|
| Scripts: `<script>` elements, `on…` event attributes, `javascript:` URLs, in XHTML and SVG files | Warning |
| JavaScript files in the zip (`.js`, or a manifest item of a script type), and manifest items with `properties="scripted"` | Warning |
| Remote resources: `src`, `href` (stylesheets), `poster`, CSS `url()` and `@import` pointing at `http(s)://` or `//` | Warning (tracking, or a book that looks wrong offline). Links in the text (`<a href>`) to websites are normal and not listed. |
| Embedded content: `<iframe>`, `<object>`, `<embed>`, `<form>`, `<meta http-equiv="refresh">` | Warning |
| Executable or unexpected files: `.exe`, `.dll`, `.bat`, `.cmd`, `.sh`, `.ps1`, `.vbs`, `.jar`, `.apk`, `.scr`, `.lnk`, and archives inside the epub | Warning |
| Entry names with `..`, absolute paths, backslashes, or control characters | Warning ("unsafe file names in the zip") |
| Entries with a compression ratio over 100:1 or uncompressed over 50 MB | Warning |

Scanning reads each XHTML, SVG and CSS entry once, as text, capped at 10 MB per entry and 200 MB in all. The reason
is given when a cap stops it ("checked the first …").

The check runs when the reader page is shown, off the request thread (`Task.Run`), as the audio quality does. It isn't
stored, so the next showing checks the file again.

### 5. Documentation

- `docs/user-guide.md`: in the Books section, **Read** and the check. The section says what each area looks at, that
  scripts never run and remote content never loads, and that this is for spot checks, not reading.
- The README's Untested list gets an entry.
- No setting, migration or Upgrading step beyond "nothing to do".

## Left out

- **Pagination, reading position, bookmarks, search in the book, font size.** Audiobookshelf and OPDS readers do this.
- **A library-wide epub check** as a job or a Library check finding. The inspector is built so a job could use it
  later, if spot checks show that broken or DRM-locked files are common.
- **Repairing files** (fixing `mimetype`, stripping scripts, filling metadata). The check reports, Fetchshelf doesn't
  change book files.
- **Other formats.** PDF opens in the browser; mobi and azw3 would need a converter; cbz/cbr could get a page viewer
  later.
- **A JavaScript reader library** (epub.js, foliate-js). It would give book-like pagination, but it means a vendored
  dependency for a feature meant for spot checks. The browser's own rendering is enough.

## Tests

- **Core**, `EpubPackageTests` (epubs built in memory as zips):
  - the spine in order, hrefs resolved against an OPF in a subfolder, and names from `nav` and from `toc.ncx`;
  - a spine item without a name falls back to its file name.
- **Core**, `EpubInspectorTests`, one or more per finding in the tables. In particular:
  - a clean EPUB 2 and EPUB 3 book gives no Warning or Error;
  - not a zip; no container; missing OPF; empty spine; missing manifest files; a spine XHTML that isn't well-formed;
  - DRM (`encryption.xml` on content) is an Error, font obfuscation only a Note;
  - `mimetype` compressed or not first;
  - placeholder title and author; title and author unlike the book's, ignoring case and "The"; an ISBN failing its
    checksum; no cover, and a declared cover that's missing;
  - `<script>`, an `onload` attribute, a `javascript:` link and a script in SVG are found, and so are `.js` files and
    `properties="scripted"`;
  - remote `<img src>`, a remote stylesheet, CSS `url()` and `@import` are found, while an `<a href="https://…">` isn't;
  - `<iframe>`, `<form>` and `meta refresh`; an `.exe` and a nested zip; an entry named `../x`; a high-ratio entry;
  - the scan cap is reported.
- **Web**, `BookEndpointsTests` for the content endpoint:
  - a chapter is served with its media type, the CSP header and `nosniff`;
  - an image inside a subfolder resolves;
  - a `.js` entry, an unknown type, a missing entry and `..` in the path are 404;
  - an oversized entry is refused;
  - with `password_hash` set, it asks for the login like the other book endpoints.
- **Web**, `BooksPageTests` (or a new `BookReadPageTests`):
  - **Read** is shown for epub files only;
  - the reader page lists the chapters with names and shows the chosen chapter's URL in the iframe with
    `sandbox="allow-same-origin"`;
  - the check's findings are shown and opened when there is a Warning;
  - a damaged file shows the check's Error and no reader.
- **By hand**, before the PR: in Chromium (headless screenshot) and Firefox, a real epub with images and CSS shows
  correctly, with and without `password_hash`. A test epub with a `<script>` and a remote image shows that neither
  runs nor loads (the console shows the CSP refusals).
