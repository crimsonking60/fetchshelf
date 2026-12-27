# Recommended order of the open plans

Rewritten 2026-12-27, for the open plans in `plans/` (not `plans/done/` or `plans/parked/`):

| Plan | Issue | What | Size |
|---|---|---|---|
| `370-drop-selections-no-longer-free.md` | #370 | Automatic free selections that are no longer free leave the queue; `mark_removed` runs with a full queue; freeness checked before the `.torrent` file is fetched | Medium (a migration) |
| `369-secrets-from-environment-and-files.md` | #369 | `${NAME}` and `${file:/path}` in any string value of `config.toml` | Small to medium |
| `373-audiobookshelf-library-scan.md` | #373 | `[audiobookshelf] scan_library`: one library scan per Audiobookshelf library after its files change | Small to medium |

The order follows three rules:

1. **Fix what is broken first.** A block whose queue fills with selections that are no longer free stops selecting
   anything until they are removed by hand.
2. **Self-contained before new integrations.** The configuration change touches only how the file is read; the
   Audiobookshelf scan adds calls to an outside service.
3. **What can't be tested here last.** The scan needs an admin token for a real Audiobookshelf, so it waits until it can
   be tried.

Each step is one plan, one feature branch and one pull request, as usual.

## Step 1: `370-drop-selections-no-longer-free.md`

Behaviour change for the queue: the release notes say so, and under Upgrading that older selections made by hand on
the Following or Lists pages count as automatic.

**Release point**, as it fixes a stall reported by a user.

## Step 2: `369-secrets-from-environment-and-files.md`

Its open question (substitution in the lists set on the Lists page) is decided in the plan: they are left out.

## Step 3: `373-audiobookshelf-library-scan.md`

Its open question (what Audiobookshelf does with a scan request while that library is being scanned) is checked when
it is taken up.

**Release point.**

## Parked

Parked plans are left out of the order until they are taken up again.

- **`parked/email-notifications.md`**, parked 2026-11-17.
- **`parked/freeleech-awareness.md`**, parked 2026-11-18: MAM's API has no way to tell when a freeleech window is on.
- **`parked/5-Windows-version.md`** (#5), parked 2026-11-19: not built until someone who wants a Windows version, and
  can test it, turns up.
- **`parked/grimmory-integration.md`**, parked 2026-11-30, after its check against a running Grimmory (v3.5.1); the
  findings are in the plan.
- **`parked/other-download-clients.md`**, parked 2026-12-01: not built until a sponsor who wants another download
  client, and can test it, turns up.
- **`parked/private-distribution.md`**, parked 2026-12-18.

## Dependencies

None: the three plans can be done in any order. The order above is by urgency.

## Plans that touch the same code

Done in the order above, each builds on the one before; done in parallel, they conflict here:

- **The configuration (`ConfigLoader`, `docs/configuration.md`):** `369` (how the file is read) and `373` (a new
  `[audiobookshelf]` key). Small: the key needs nothing from the substitution.
- **`EventStore`:** `373` only (the scan queue as an optional parameter beside the notifications).
- **The Download job and selection (`DownloadRunner`, `SelectionRunner`, `AutograbberRunner`):** `370` only.
