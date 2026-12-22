# Books: a comic reader for CBZ and CBR, with a check of the file

## Problem

An epub in a book's details has **Read**: the book a chapter at a time, under a check of the file. A comic (CBZ or
CBR) can only be downloaded, so finding out whether it is good, meaning it opens, every page is there and in order, and
it isn't one part of a split archive, takes a download and a comic reader.

Each CBZ and CBR file in a book's details gets **Read** as well. It opens a page that shows the comic one page at a
time, with a **Check** of the file above it, as the epub reader does.

Like the epub reader, it is meant for spot checks. There is no saved position, bookmarks or two-page spreads.
Komga and OPDS readers cover those.

## What real comics look like

A random sample of 800 comics from a real library was surveyed, read-only:

- About 70% are RAR archives (`.cbr`) and the rest are zips (`.cbz`). About 2% of the `.cbr` files are really zips.
- Solid RAR archives, where reaching a page means decompressing every page before it, are rare: 1 in about 580 RAR
  files. That one decoded in full in under half a second.
- Only about 4% have a `ComicInfo.xml`.
- About 10% of the zips hold files besides the images and `ComicInfo.xml`: text files, thumbnails databases and
  `__MACOSX` folders.
- The median comic is 28 MB with 25 pages. The largest are over 1 GB with hundreds of pages.

So random access to a page is cheap for almost every file, and no page cache is needed. A solid archive is read from
the start for each page and the check says so (see section 2).

## Design

### 1. Reading the archive (Data)

A new `ComicArchive` in `Fetchshelf.Data/Opds`, next to `ComicAsZip`, opens a comic by what it is, not by its
extension: RAR through SharpCompress (`ComicAsZip.IsRar` decides) and anything else as a zip. It gives:

- the entries: name, size, compressed size, and whether each is encrypted or split across volumes;
- whether the archive is solid, encrypted or incomplete (one part of a multi-volume set);
- `OpenEntry(name)`, a stream of one entry. For a solid RAR this reads forward from the start, as
  `ComicAsZip.WriteAsync` already does.

The pages are the entries with an image extension (`.jpg`, `.jpeg`, `.png`, `.gif`, `.webp`, `.avif`), outside
`__MACOSX/` and not hidden (a name starting with `.`), sorted in natural order by full name with
`ComicPageOrder` (Core). Natural order means `page2.jpg` comes before `page10.jpg`, case is ignored, and a folder sorts
with its contents. The cover keeps its current order, the first image by plain name. Changing it could change covers
already chosen, and that is a separate question.

The page list of a file is kept in memory (`IMemoryCache`), keyed by path, size and modification time, for a few
minutes. Moving between pages then doesn't read the archive's headers again.

### 2. Serving a page (endpoint)

`GET /books/{id}/ebook/{index}/page/{n}` (from 1), in `BookEndpoints`, behind the pages' login like the other book
endpoints:

- The book and file come from the catalog as in `BookFiles.Serve`, and the file must be a comic
  (`BookFiles.IsComic`). Nothing from the request becomes a path or an entry name: `n` only picks from the page list.
- The content type comes from the image's first bytes (`BookCoverExtractor.SniffImageType`, with AVIF added). An
  entry that isn't one of those images is answered 404. SVG is never a page, as it can carry scripts.
- A page larger than 50 MB uncompressed is refused, and the copy stops at that limit whatever the header claims.
- `Cache-Control: private, no-cache` with an ETag from the file's size and time, and `X-Content-Type-Options: nosniff`.
- Status pages are off for these 404s, as for covers: a missing page is the comic's problem, not a broken link.

**Security.** Only sniffed raster images are served, so nothing from a comic can run as a page or a script on
Fetchshelf's origin. `nosniff` keeps the browser from guessing otherwise. No sandbox or content policy is needed
beyond that.

### 3. The reader page

`Pages/Books/Comic.cshtml`, at `/books/{id}/ebook/{index}/comic?page=N`, laid out like the epub reader:

- a header with the book's title, author and file name, a link back to the book, and **Download** (and **as CBZ** for
  a RAR, as in the book's details);
- the **Check** (section 4), collapsed when nothing is above *Note* and open otherwise;
- **Previous**, a page dropdown ("12 of 25", with the entry name), **Next**, and **Fit**: width, height or original
  size. Fit is remembered by the browser (localStorage, wrapped in try/catch);
- the page as an `<img>`. Clicking its left or right half, or pressing the arrow keys, moves a page.
  `wwwroot/js/comic-reader.js` swaps the image's `src` and the `page` in the address, and loads the next page ahead.
  Without scripts, the dropdown and buttons are a GET form and links;
- right to left: when `ComicInfo.xml` says `<Manga>YesAndRightToLeft</Manga>`, the left side and key move forward,
  and the buttons swap places. A note under the page says so.

The book's details get **Read** beside each CBZ and CBR file's download link, in `_BookDetailPartial.cshtml`. A file
that can't be opened still gets the page, with the check saying why and no reader.

### 4. The check (Core)

`ComicInspector.Inspect(ComicListing listing, Func<string, Stream?> open, ComicBookFacts? book)` in Core returns
`ComicReport`. It reuses `EpubSeverity`, `EpubArea` and `EpubFinding`, renamed to `BookCheckSeverity`, `BookCheckArea` and
`BookCheckFinding` so both readers share them and their page partial. `ComicListing` is a plain description of the
archive from section 1 (kind, entries, solid, encrypted, complete), so the inspector is tested without files.

**Structure**

| Finding | Severity |
|---|---|
| Neither a zip nor a RAR archive, or a damaged one | Error |
| Encrypted (the whole archive or its entries) | Error: "encrypted: the pages can't be read" |
| One part of a multi-volume RAR set | Error |
| No images | Error |
| Entries that fail to read (CRC errors, truncated data) | Error, listed |
| The extension says one kind and the file is the other (a `.cbr` that is a zip, a `.cbz` that is a RAR) | Note: readers that go by the extension may refuse it |
| Solid RAR | Note: "pages further in take longer to show" |
| Pages in nested folders (more than one folder holding pages) | Note, with the folders, as readers order them differently |
| Total size, page count, largest page | Note |

**Pages**

Each page's header is read (its first 256 KB at most) to find its type and size, by a small `ImageHeader` reader in
Core for JPEG, PNG, GIF and WebP. AVIF is counted without a size.

| Finding | Severity |
|---|---|
| A page whose bytes aren't the image its extension says (or no image at all) | Warning, listed |
| Gaps in the numbering when every page name ends in a number (`001, 002, 004`) | Warning, with the missing numbers |
| Page names that sort differently by plain name than in natural order (`1, 10, 2`) | Note: readers that sort plainly show them out of order |
| A page more than twice as wide as the median page (a double-page spread) | Note, with the count |
| A page much smaller than the median (under a quarter of its area), such as a stray thumbnail | Warning, listed |
| A page over 30 megapixels or over 20 MB | Note: slow to show on an e-reader |

For a solid RAR the headers are read in one pass from the start. Header reading stops after 2,000 pages or 2 GB read,
and the check says what it left out.

**Metadata** (only when `ComicInfo.xml` is there; its absence is a Note)

| Finding | Severity |
|---|---|
| `ComicInfo.xml` that isn't well-formed XML | Warning |
| Title or series unlike the book's, with the library's normalization | Note, showing both |
| Writer unlike the book's authors (as for epubs: `PersonNameKey`, "Last, First") | Note |
| `PageCount` unlike the number of pages found | Warning |
| Number unlike the book's series number | Note |
| Present and shown as a summary line: series and number, volume, year, publisher, manga | (shown, not a finding) |

**Unusual content**

| Finding | Severity |
|---|---|
| Programs and archives inside (as in the epub check) | Warning |
| Unsafe entry names (`..`, absolute paths, backslashes, control characters) | Warning |
| Entries compressed over 100:1 or over 50 MB uncompressed | Warning |
| Other files besides pages and `ComicInfo.xml` (text, `Thumbs.db`, `__MACOSX`) | Note, with the count and the first few |

The check runs when the reader page is shown, off the request thread (`Task.Run`), as the epub check does. It isn't
stored.

### 5. Shared parts with the epub reader

- The findings types move to `Fetchshelf.Core/Metadata/BookCheck.cs` (renamed as in section 4). The check's markup
  moves from `Read.cshtml` into `_BookCheckPartial.cshtml`, which both pages use.
- The unsafe-name, executable and compression-ratio checks move into `BookCheckRules`, used by both inspectors.
- The reader page CSS is shared: `.epub-*` classes used by both are renamed `.book-reader-*` and `.book-check-*`.

### 6. Documentation

- `docs/user-guide.md`: the reading section becomes "Reading and checking an epub or a comic", with the comic reader's
  controls and what its check looks at.
- The README's Untested list gets an entry.
- No setting, migration or Upgrading step beyond "nothing to do".

## Left out

- **Two-page spreads, a saved position, bookmarks and zoom beyond Fit.** Komga and OPDS readers do this.
- **CB7 and CBT** (7z and tar comics). SharpCompress reads them, so they could follow if they turn up.
- **PDF comics.** They open in the browser through their download link.
- **Changing the cover's page order** to natural order.
- **A library-wide comic check** as a job. The inspector is built so one could use it later.
- **Repairing or renaming files**, such as a `.cbr` that is a zip. The check reports; Fetchshelf doesn't change book
  files.

## Tests

- **Core**, `ComicPageOrderTests`: natural order with numbers, case, leading zeros, folders and mixed names.
- **Core**, `ImageHeaderTests`: the size of a JPEG (with EXIF before the frame header), a PNG, a GIF and a WebP (lossy,
  lossless and extended), and null for a truncated or unknown header.
- **Core**, `ComicInspectorTests`, with listings built in memory, one or more per finding. In particular:
  - a clean comic gives no Warning or Error;
  - encrypted, multi-volume, no images, damaged entries;
  - a `.cbr` that is a zip, a solid RAR, nested folders;
  - a page that isn't an image, gaps in numbering, plain-versus-natural order, a spread, a thumbnail;
  - `ComicInfo.xml`: missing, not well-formed, a page count that differs, a writer unlike the book's, right to left;
  - programs, unsafe names, a high-ratio entry, extra files; the header-reading cap.
- **Data**, `ComicArchiveTests`: pages of a zip and of a RAR (stored, built by `TestRar`) in natural order, `__MACOSX`
  and hidden files left out, reading an entry of each, and a solid archive read forward. SharpCompress can't write RAR,
  so the solid case needs a small solid RAR fixture checked in under `tests/`, made by hand and a few KB in size.
- **Web**, `ComicReaderTests`:
  - **Read** is shown for CBZ and CBR files, and not for PDFs;
  - a page is served with its sniffed type and `nosniff`; a page past the end, a page whose bytes aren't an image, and
    an oversized page are 404;
  - the reader page lists the pages and shows the chosen one; Previous and Next links; right to left from `ComicInfo.xml`;
  - the check's findings are shown and opened on a Warning;
  - a damaged file shows the check's Error and no reader;
  - with `password_hash` set, the reader page and the page endpoint ask for the login (`LoginTests`).
- **Regression**: the epub reader's tests keep passing after the shared parts move.
- **By hand**, before the PR: in Chromium on the demo instance, a real CBZ and a real CBR (copied from the library,
  read-only) page through correctly with each Fit. A comic with `<Manga>YesAndRightToLeft</Manga>` moves backwards on
  the right side. The check is also run over a sample of the library's comics, read-only, to look for false positives
  before the PR, as was done for epubs.
