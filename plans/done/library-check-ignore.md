# Library check: ignore unknown folders and files

## Problem

The Library check lists every folder and file in a library that no record knows of: under **Unknown folders and
files**, with **Delete selected** as the only action. Some of that content is there on purpose, such as books placed by
hand, a folder another tool keeps, or a readme beside the author folders. It can't be deleted and it won't ever become
known, so it is listed again after every check, it keeps a count on the page's link in the top bar, and it hides the
findings that do need a look.

The findings get a second action: **Ignore selected**. An ignored folder or file is accepted as it is and left out of
every later check, until it is no longer ignored.

## Design

1. **What can be ignored.** Only unknown folders and files (`LibraryFindingKind.UnknownFolder` and `UnknownFile`). A
   book whose folder or files are gone, and a collection not split, are about records Fetchshelf keeps; they have
   their own actions and are left out (see *Left out*).

2. **Stored in the database.** A new `LibraryCheckIgnores` table, as user content like shelves and follows, not in
   `config.toml`:
   - `Id`; `Path` (the full path as the check shows it, unique); `Kind` (`Folder` or `File`); `LibraryName` (as the
     finding named it, for the list of ignored paths); `IgnoredAt`.
   - An EF migration adds it.

3. **The check leaves them out.** After `LibraryCheckComparer.Compare`, `LibraryChecker` drops the unknown findings
   that are ignored, before `results.Set`:
   - A finding is ignored when its path is an ignored path, or lies below an ignored folder. The comparer reports the
     outermost unknown folder, so this mostly matters when an ignored folder's parent becomes unknown too, such as an
     author folder emptied of its books: the parent is then reported on its own, with the ignored folder inside counted
     in its size.
   - Matching is by path only: an ignored folder whose contents change stays ignored.
   - The matching is a pure function in Core (`LibraryCheckIgnoreFilter.Apply(findings, ignores)`), returning the
     findings kept and how many were left out.
   - `LibraryCheckSummary` gets `Ignored`. The job's result adds "N ignored" when there are any, and the outcome's
     counts get `ignored`. The Library check's count in the top bar follows the findings, so it leaves them out
     already.

4. **Ignore selected on the page.** A button beside **Delete selected** in the bulk bar of **Unknown folders and
   files**:
   - It writes a row for each ticked finding, takes the findings off the list at once (`results.Remove`), and says
     "Ignored 3 folders or files; the next checks leave them out."
   - It's refused while a check runs, and for findings a newer check replaced, with the messages the other actions use
     (`Refusal`).
   - It needs no confirmation and isn't a bulk operation: it writes rows and touches no files.

5. **The ignored list.** A collapsed `<details>` section at the end of the page, **Ignored (N)**, shown when anything is
   ignored:
   - Each row shows its path, its library and when it was ignored. A path that no longer exists is marked *no longer
     there*, checked when the page is shown (`Directory.Exists`/`File.Exists`, one call per row).
   - The rows can be ticked, with **Stop ignoring selected**, which deletes the rows. The next check lists the path
     again if it's still unknown; the message says so.
   - It follows the page's **Library** filter.
   - Rows aren't removed on their own when their path is gone: a library folder that is missing for a while, such as
     an unmounted share, would otherwise lose them all. **Stop ignoring selected** removes them, and the *no longer
     there* mark shows which ones to remove.

6. **A changed `library_dir`.** Ignored paths are full paths, so after a library moves they no longer match. The
   folders are listed as unknown again at their new place, and the old rows show as *no longer there*. This is
   documented rather than handled: moving a library is rare, and ignoring again takes a tick and a click.

7. **Documentation.**
   - `docs/user-guide.md`, *Checking the library*: **Ignore selected**, the ignored list, matching by path (including
     below an ignored folder), and a moved library.
   - The page's explanation text gets one sentence on ignoring.
   - The README's Untested list gets an entry.
   - The release notes' Upgrading section mentions the migration.

## Left out

- **Ignoring books' findings** (folder or files gone, collection not split). They point at records, which **Remove
  record** or **Relink selected** resolve. If a lasting "accept this" turns out to be needed for them, such as a
  collection kept unsplit on purpose, it belongs on the record rather than on a path.
- **Patterns or globs** (`*.txt`, `Extras/`). Ticking the findings covers the request. A pattern setting could come
  later if many similar files turn up.
- **Ignoring in other jobs.** Clean and Link don't look at unknown content, so the ignore applies to the Library check
  only.

## Tests

- **Core**, `LibraryCheckIgnoreFilterTests`:
  - an ignored folder and an ignored file are left out, and counted;
  - a file or folder below an ignored folder is left out;
  - a folder whose name only starts with an ignored folder's name (`/lib/Ada` and `/lib/Ada Quill`) is kept;
  - books' findings are never left out, even at an ignored path.
- **Data**, `LibraryCheckerTests`: a check with ignores in the table leaves those findings out of the results and
  counts them in the summary.
- **Web**, `LibraryCheckPageTests`:
  - **Ignore selected** writes the rows and takes the findings off the list;
  - it's refused while a check runs;
  - the ignored list shows the rows, with *no longer there* for a missing path;
  - **Stop ignoring selected** deletes them;
  - the **Library** filter applies to the ignored list.
- **Web**, `JobOutcomesTests`: the result line with ignored findings.
